using HomelabDashboard.Core.Probes;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace HomelabDashboard.Core;

public static class ServiceCollectionExtensions
{
    /// <summary>
    /// Registers the options, one probe per configured service, the store and the background scheduler.
    /// Probes are created from configuration at startup, so adding a second Pi-hole is a config change, not a code change.
    /// </summary>
    public static IServiceCollection AddHomelabProbes(this IServiceCollection services, IConfiguration configuration)
    {
        var section = configuration.GetSection(HomelabOptions.SectionName);
        services.AddOptions<HomelabOptions>()
            .Bind(section)
            .ValidateDataAnnotations()
            .Validate(o => o.Piholes.All(p => string.IsNullOrWhiteSpace(p.BaseUrl) || Uri.TryCreate(p.BaseUrl, UriKind.Absolute, out _)),
                "A Pi-hole BaseUrl must be an absolute URL")
            .ValidateOnStart();

        services.AddHttpClient(PiholeProbe.HttpClientName, client =>
        {
            // The scheduler's per-probe timeout is the real limit; this only stops a stuck socket.
            client.Timeout = TimeSpan.FromSeconds(30);
            client.DefaultRequestHeaders.UserAgent.ParseAdd("homelab-dashboard/1.0");
        });

        services.AddSingleton(TimeProvider.System);
        services.AddSingleton<IDnsResolver, DnsClientResolver>();
        services.AddSingleton(sp => new StatusStore(
            sp.GetRequiredService<TimeProvider>(),
            sp.GetRequiredService<IOptions<HomelabOptions>>().Value.HistoryLength));

        // Bind once here to know how many probes to create; the instances read the validated options.
        var snapshot = section.Get<HomelabOptions>() ?? new HomelabOptions();

        for (var i = 0; i < snapshot.DnsServers.Count; i++)
        {
            var index = i;
            services.AddSingleton<IProbe>(sp =>
            {
                var o = sp.GetRequiredService<IOptions<HomelabOptions>>().Value;
                return new DnsProbe(o.DnsServers[index], o, sp.GetRequiredService<IDnsResolver>());
            });
        }

        for (var i = 0; i < snapshot.Piholes.Count; i++)
        {
            // A password set by environment variable without a matching site config entry: skip, don't crash-loop.
            if (string.IsNullOrWhiteSpace(snapshot.Piholes[i].BaseUrl))
            {
                continue;
            }

            var index = i;
            services.AddSingleton<IProbe>(sp => new PiholeProbe(
                sp.GetRequiredService<IOptions<HomelabOptions>>().Value.Piholes[index],
                sp.GetRequiredService<IHttpClientFactory>(),
                sp.GetRequiredService<TimeProvider>()));
        }

        services.AddSingleton<IProbe>(sp => new WgEasyProbe(
            sp.GetRequiredService<IOptions<HomelabOptions>>().Value.WgEasy,
            sp.GetRequiredService<IHttpClientFactory>(),
            sp.GetRequiredService<TimeProvider>()));
        services.AddSingleton<IProbe>(sp => new PlexProbe(
            sp.GetRequiredService<IOptions<HomelabOptions>>().Value.Plex,
            sp.GetRequiredService<IHttpClientFactory>()));
        services.AddSingleton<IProbe>(sp => new HostReportProbe(
            sp.GetRequiredService<IOptions<HomelabOptions>>().Value.HostReport,
            sp.GetRequiredService<TimeProvider>()));

        services.AddSingleton<ProbeScheduler>();
        services.AddHostedService(sp => sp.GetRequiredService<ProbeScheduler>());
        return services;
    }
}
