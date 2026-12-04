using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using WireguardGui.Application.Abstractions;
using WireguardGui.Domain;
using WireguardGui.Infrastructure.SplitRouting.Sources;

namespace WireguardGui.Infrastructure.Tests.SplitRouting;

public class CloudFrontSplitRouteSourceTests
{
    private const string SampleIpRanges = """
        {
          "syncToken": "1",
          "createDate": "2026-12-04-00-00-00",
          "prefixes": [
            { "ip_prefix": "54.230.114.0/24", "region": "GLOBAL", "service": "CLOUDFRONT", "network_border_group": "GLOBAL" },
            { "ip_prefix": "18.65.194.0/24", "region": "GLOBAL", "service": "CLOUDFRONT", "network_border_group": "GLOBAL" },
            { "ip_prefix": "3.5.0.0/16", "region": "eu-central-1", "service": "EC2", "network_border_group": "eu-central-1" },
            { "ip_prefix": "52.0.0.0/8", "region": "us-east-1", "service": "S3", "network_border_group": "us-east-1" }
          ],
          "ipv6_prefixes": [
            { "ipv6_prefix": "2600:9000:2000::/36", "region": "GLOBAL", "service": "CLOUDFRONT", "network_border_group": "GLOBAL" },
            { "ipv6_prefix": "2a05:d014::/32", "region": "eu-central-1", "service": "EC2", "network_border_group": "eu-central-1" }
          ]
        }
        """;

    private static readonly string[] CloudFrontPrefixes =
    [
        "18.65.194.0/24",
        "2600:9000:2000::/36",
        "54.230.114.0/24",
    ];

    [Fact]
    public async Task CollectAsync_KeepsOnlyCloudFrontPrefixes()
    {
        using var paths = new TempDataPaths();
        var source = CreateSource(paths, HttpStatusCode.OK, SampleIpRanges);

        var routes = await source.CollectAsync(CreateSettings(twitch: true), null, CancellationToken.None);

        Assert.Equal(CloudFrontPrefixes, routes);
    }

    [Fact]
    public async Task CollectAsync_WritesFetchedRoutesToCache()
    {
        using var paths = new TempDataPaths();
        var source = CreateSource(paths, HttpStatusCode.OK, SampleIpRanges);

        await source.CollectAsync(CreateSettings(twitch: true), null, CancellationToken.None);

        var cachePath = Path.Combine(paths.DataRoot, "cloudfront-ipranges-cache.json");
        Assert.True(File.Exists(cachePath));
        Assert.Contains("54.230.114.0/24", await File.ReadAllTextAsync(cachePath));
    }

    [Fact]
    public async Task CollectAsync_FreshCache_TakesRoutesFromCacheWithoutApiCall()
    {
        using var paths = new TempDataPaths();
        await WriteCacheAsync(paths, ["54.230.114.0/24"]);
        var handler = new StubHttpMessageHandler(HttpStatusCode.OK, SampleIpRanges);
        var source = CreateSource(paths, handler);

        var routes = await source.CollectAsync(CreateSettings(twitch: true), null, CancellationToken.None);

        Assert.Equal(["54.230.114.0/24"], routes);
        Assert.Equal(0, handler.Requests);
    }

    [Fact]
    public async Task CollectAsync_StaleCacheAndApiFailure_FallsBackToCache()
    {
        using var paths = new TempDataPaths();
        await WriteCacheAsync(paths, ["54.230.114.0/24"], TimeSpan.FromDays(3));
        var source = CreateSource(paths, HttpStatusCode.ServiceUnavailable, "maintenance");

        var routes = await source.CollectAsync(CreateSettings(twitch: true), null, CancellationToken.None);

        Assert.Equal(["54.230.114.0/24"], routes);
    }

    [Fact]
    public async Task CollectAsync_NoCacheAndApiFailure_ReturnsNoRoutes()
    {
        using var paths = new TempDataPaths();
        var source = CreateSource(paths, HttpStatusCode.ServiceUnavailable, "maintenance");

        var routes = await source.CollectAsync(CreateSettings(twitch: true), null, CancellationToken.None);

        Assert.Empty(routes);
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public void IsEnabled_FollowsTwitchFlag(bool twitch, bool expected)
    {
        using var paths = new TempDataPaths();
        var source = CreateSource(paths, HttpStatusCode.OK, SampleIpRanges);

        Assert.Equal(expected, source.IsEnabled(CreateSettings(twitch)));
    }

    private static CloudFrontSplitRouteSource CreateSource(
        TempDataPaths paths,
        HttpStatusCode status,
        string body) =>
        CreateSource(paths, new StubHttpMessageHandler(status, body));

    private static CloudFrontSplitRouteSource CreateSource(
        TempDataPaths paths,
        StubHttpMessageHandler handler) =>
        new(
            new HttpClient(handler),
            paths,
            NullLogger<CloudFrontSplitRouteSource>.Instance);

    private static SplitRoutingSettings CreateSettings(bool twitch) =>
        SplitRoutingSettings.CreateDefault() with
        {
            Enabled = true,
            Twitch = twitch,
        };

    private static async Task WriteCacheAsync(
        TempDataPaths paths,
        string[] routes,
        TimeSpan? age = null)
    {
        Directory.CreateDirectory(paths.DataRoot);
        var cachePath = Path.Combine(paths.DataRoot, "cloudfront-ipranges-cache.json");
        await File.WriteAllTextAsync(cachePath, JsonSerializer.Serialize(routes));

        if (age is not null)
            File.SetLastWriteTimeUtc(cachePath, DateTime.UtcNow - age.Value);
    }

    private sealed class StubHttpMessageHandler(HttpStatusCode status, string body) : HttpMessageHandler
    {
        public int Requests { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            Requests++;
            return Task.FromResult(new HttpResponseMessage(status)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json"),
            });
        }
    }

    private sealed class TempDataPaths : IAppDataPaths, IDisposable
    {
        public TempDataPaths() =>
            DataRoot = Path.Combine(Path.GetTempPath(), "wg-cloudfront-" + Guid.NewGuid().ToString("N"));

        public string DataRoot { get; }

        public void Dispose()
        {
            try
            {
                if (Directory.Exists(DataRoot))
                    Directory.Delete(DataRoot, recursive: true);
            }
            catch (IOException)
            {
            }
        }
    }
}
