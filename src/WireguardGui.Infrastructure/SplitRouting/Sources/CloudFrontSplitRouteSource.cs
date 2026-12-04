using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;
using WireguardGui.Application.Abstractions;
using WireguardGui.Application.Contracts;
using WireguardGui.Domain;

namespace WireguardGui.Infrastructure.SplitRouting.Sources;

/// <summary>
/// Twitch отдаёт HLS-сегменты, статику и usher не со своих серверов, а с Amazon CloudFront
/// (<c>*.j.cloudfront.hls.ttvnw.net</c>, <c>*.abs.hls.ttvnw.net</c>, <c>*.live-video.net</c>,
/// <c>usher.ttvnw.net</c>, <c>static.twitchcdn.net</c>, <c>pubsub-edge.twitch.tv</c>).
/// CloudFront возвращает браузеру разные адреса одного и того же PoP на каждый DNS-ответ,
/// поэтому поштучный учёт адресов (DNS-монитор systemd-resolved, refresh по домену) всегда
/// опаздывает ровно на одно соединение: адрес уже выдан, а правило ещё не установлено, и
/// первый SYN уходит мимо туннеля. Для российского провайдера это DPI-шейпинг Twitch —
/// измерено 5 КБ/с напрямую против 1.3 МБ/с через туннель, то есть «картинка пропала,
/// бесконечная загрузка» до следующего переподключения плеера. Источник отдаёт целиком
/// опубликованный AWS список префиксов CloudFront (<see cref="SplitRoutingConstants.AwsIpRangesUrl"/>),
/// так что адрес маршрутизируется ещё до первого обращения к нему.
/// Включается вместе с галочкой Twitch: без него Twitch работает «через раз».
/// </summary>
internal sealed class CloudFrontSplitRouteSource(
    HttpClient httpClient,
    IAppDataPaths appDataPaths,
    ILogger<CloudFrontSplitRouteSource> logger) : ISplitRouteSource
{
    private const string CloudFrontService = "CLOUDFRONT";

    /// <summary>Список префиксов CloudFront меняется редко (несколько раз в год), поэтому
    /// суточный кэш экономит загрузку ~1 МБ на каждый refresh, оставаясь актуальным.</summary>
    private static readonly TimeSpan CacheMaxAge = TimeSpan.FromHours(24);

    public int Priority => 1;

    private string CachePath => Path.Combine(appDataPaths.DataRoot, "cloudfront-ipranges-cache.json");

    public bool IsEnabled(SplitRoutingSettings settings) => settings.Twitch;

    public async Task<IReadOnlyList<string>> CollectAsync(
        SplitRoutingSettings settings,
        IProgress<SplitRoutingProgress>? progress,
        CancellationToken cancellationToken)
    {
        progress?.Report(new SplitRoutingProgress("Progress_Routes_CloudFront"));

        if (IsCacheFresh())
        {
            var fresh = await LoadCacheAsync(cancellationToken).ConfigureAwait(false);
            if (fresh.Count > 0)
            {
                logger.LogInformation("CloudFront: {Count} routes from cache", fresh.Count);
                return fresh;
            }
        }

        var fetched = await FetchRoutesAsync(cancellationToken).ConfigureAwait(false);
        if (fetched.Count > 0)
        {
            await SaveCacheAsync(fetched, cancellationToken).ConfigureAwait(false);
            logger.LogInformation("CloudFront: {Count} routes from ip-ranges.json", fetched.Count);
            return fetched;
        }

        var cached = await LoadCacheAsync(cancellationToken).ConfigureAwait(false);
        if (cached.Count > 0)
        {
            logger.LogWarning(
                "CloudFront: ip-ranges.json is unavailable, {Count} stale routes from cache",
                cached.Count);
            return cached;
        }

        logger.LogWarning(
            "CloudFront: no routes, Twitch video CDN addresses stay on the DNS monitor alone");
        return [];
    }

    private async Task<IReadOnlyList<string>> FetchRoutesAsync(CancellationToken cancellationToken)
    {
        try
        {
            var response = await httpClient
                .GetFromJsonAsync<AwsIpRangesResponse>(SplitRoutingConstants.AwsIpRangesUrl, cancellationToken)
                .ConfigureAwait(false);

            var routes = new HashSet<string>(StringComparer.Ordinal);
            foreach (var prefix in response?.Prefixes ?? [])
            {
                if (IsCloudFront(prefix.Service) && !string.IsNullOrWhiteSpace(prefix.IpPrefix))
                    routes.Add(prefix.IpPrefix!);
            }

            foreach (var prefix in response?.Ipv6Prefixes ?? [])
            {
                if (IsCloudFront(prefix.Service) && !string.IsNullOrWhiteSpace(prefix.Ipv6Prefix))
                    routes.Add(prefix.Ipv6Prefix!);
            }

            return routes.OrderBy(route => route, StringComparer.Ordinal).ToList();
        }
        catch (TaskCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            // HttpClient.Timeout кидает TaskCanceledException — он же подкласс
            // OperationCanceledException, поэтому фильтр по отмене запроса обязателен.
            logger.LogWarning(ex, "CloudFront ip-ranges.json request timed out");
            return [];
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Failed to fetch CloudFront IP ranges");
            return [];
        }
    }

    private static bool IsCloudFront(string? service) =>
        string.Equals(service, CloudFrontService, StringComparison.Ordinal);

    private bool IsCacheFresh()
    {
        try
        {
            if (!File.Exists(CachePath))
                return false;

            var written = File.GetLastWriteTimeUtc(CachePath);
            return DateTime.UtcNow - written < CacheMaxAge;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogDebug(ex, "CloudFront cache timestamp is unavailable");
            return false;
        }
    }

    private async Task<IReadOnlyList<string>> LoadCacheAsync(CancellationToken cancellationToken)
    {
        try
        {
            if (!File.Exists(CachePath))
                return [];

            var json = await File.ReadAllTextAsync(CachePath, cancellationToken).ConfigureAwait(false);
            return JsonSerializer.Deserialize<List<string>>(json) ?? [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            logger.LogWarning(ex, "CloudFront cache is unreadable, refetching ip-ranges.json");
            return [];
        }
    }

    private async Task SaveCacheAsync(IReadOnlyList<string> routes, CancellationToken cancellationToken)
    {
        try
        {
            Directory.CreateDirectory(appDataPaths.DataRoot);
            await File.WriteAllTextAsync(
                CachePath,
                JsonSerializer.Serialize(routes),
                cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(ex, "Failed to store the CloudFront IP ranges cache");
        }
    }

    private sealed class AwsIpRangesResponse
    {
        [JsonPropertyName("prefixes")]
        public List<AwsPrefix>? Prefixes { get; set; }

        [JsonPropertyName("ipv6_prefixes")]
        public List<AwsIpv6Prefix>? Ipv6Prefixes { get; set; }
    }

    private sealed class AwsPrefix
    {
        [JsonPropertyName("ip_prefix")]
        public string? IpPrefix { get; set; }

        [JsonPropertyName("service")]
        public string? Service { get; set; }
    }

    private sealed class AwsIpv6Prefix
    {
        [JsonPropertyName("ipv6_prefix")]
        public string? Ipv6Prefix { get; set; }

        [JsonPropertyName("service")]
        public string? Service { get; set; }
    }
}
