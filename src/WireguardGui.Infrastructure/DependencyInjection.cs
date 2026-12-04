using Microsoft.Extensions.DependencyInjection;
using WireguardGui.Application.Abstractions;
using WireguardGui.Infrastructure.SplitRouting;
using WireguardGui.Infrastructure.SplitRouting.Sources;
using WireguardGui.Infrastructure.Storage;
using WireguardGui.Infrastructure.System;
using WireguardGui.Infrastructure.WireGuard;

namespace WireguardGui.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddWireguardGuiInfrastructure(this IServiceCollection services)
    {
        services.AddSingleton<IAppDataPaths, AppDataPaths>();
        services.AddSingleton<DomainDnsResolver>();
        // ISplitRouteSource order: lower Priority value = higher route priority when truncating.
        services.AddSingleton<ISplitRouteSource, TelegramSplitRouteSource>();
        services.AddSingleton<ISplitRouteSource, CloudflareSplitRouteSource>();
        services.AddSingleton<ISplitRouteSource, CustomDomainsSplitRouteSource>();
        services.AddSingleton<TwitchStreamHostCache>();
        services.AddHttpClient<TwitchStreamHostDiscoverer>(client =>
        {
            client.Timeout = TimeSpan.FromSeconds(30);
            client.DefaultRequestHeaders.UserAgent.ParseAdd("WireguardGui/1.2");
        });
        services.AddSingleton<TwitchSplitRouteSource>();
        services.AddSingleton<ISplitRouteSource>(sp => sp.GetRequiredService<TwitchSplitRouteSource>());
        services.AddHttpClient<YouTubeSplitRouteSource>(client =>
            client.Timeout = TimeSpan.FromSeconds(30));
        services.AddSingleton<ISplitRouteSource>(sp => sp.GetRequiredService<YouTubeSplitRouteSource>());
        services.AddHttpClient<CloudFrontSplitRouteSource>(client =>
            client.Timeout = TimeSpan.FromSeconds(30));
        services.AddSingleton<ISplitRouteSource>(sp => sp.GetRequiredService<CloudFrontSplitRouteSource>());
        services.AddSingleton<ISplitRouteBuilder, SplitRouteBuilder>();
        services.AddSingleton<IProcessRunner, ProcessRunner>();
        services.AddSingleton<ISystemCapabilityProbe, SystemCapabilityProbe>();
        services.AddSingleton<IDistroProbe>(sp => new OsReleaseDistroProbe(
            sp.GetRequiredService<IProcessRunner>()));
        services.AddSingleton<IBackendInstaller, AmneziaWgInstaller>();
        services.AddSingleton<IBackendVersionProbe>(sp => new AmneziaWgVersionProbe(
            sp.GetRequiredService<IProcessRunner>()));
        services.AddSingleton<IProfileStore, JsonProfileStore>();
        services.AddSingleton<IProfileImporter, ProfileImporter>();
        services.AddSingleton<IConfigKindProbe, ConfigKindProbe>();
        services.AddSingleton<ISettingsStore, JsonSettingsStore>();
        services.AddSingleton<IWireGuardConfigValidator, WireGuardConfigValidator>();
        services.AddSingleton<IWireGuardConfigParser, WireGuardConfigParser>();
        services.AddSingleton<IWireGuardConfigRepository, WireGuardConfigRepository>();
        services.AddSingleton<IProfileConfigDnsSync, ProfileConfigDnsSync>();
        services.AddSingleton<IDomainRouteDnsProxy, DomainRouteDnsProxy>();
        services.AddSingleton<ISystemResumeWatcher, SystemResumeWatcher>();
        services.AddSingleton<IpRuleManager>();
        services.AddSingleton<NftSetManager>();
        services.AddSingleton<TunnelHealthProbe>();
        services.AddSingleton<TunnelDnsManager>();
        services.AddSingleton<EndpointRouteGuard>();
        services.AddSingleton<IPolicyRoutingSetup, PolicyRoutingSetup>();
        services.AddSingleton<IResolvedDnsRouteMonitor, ResolvedDnsRouteMonitor>();
        services.AddSingleton<ISplitRoutingConfigUpdater, SplitRoutingConfigUpdater>();
        services.AddSingleton<NativeWireGuardBackend>();
        services.AddSingleton<AmneziaWgBackend>();
        services.AddSingleton<NmcliWireGuardBackend>();
        services.AddSingleton<IWireGuardBackendFactory, WireGuardBackendFactory>();
        return services;
    }
}
