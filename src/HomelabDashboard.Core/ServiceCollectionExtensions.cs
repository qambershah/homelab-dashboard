using System.Text.RegularExpressions;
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
            .Validate(o => string.IsNullOrWhiteSpace(o.Ntfy.Topic) || IsWebUrl(o.Ntfy.Url),
                "Ntfy Url must be an http(s) URL")
            .Validate(o => string.IsNullOrWhiteSpace(o.Ntfy.Topic) || Regex.IsMatch(o.Ntfy.Topic, "^[-_A-Za-z0-9]{1,64}$"),
                "Ntfy Topic must be 1-64 characters of A-Z a-z 0-9 - _")
            .Validate(o => string.IsNullOrWhiteSpace(o.Ntfy.DashboardUrl) || IsWebUrl(o.Ntfy.DashboardUrl),
                "Ntfy DashboardUrl must be an http(s) URL")
            .Validate(o => o.Ntfy.ConfirmAfterChecks is >= 1 and <= 20, "Ntfy ConfirmAfterChecks must be 1-20")
            .Validate(o => o.DnsServers.Select(d => Slug.From(d.Name)).Distinct().Count() == o.DnsServers.Count,
                "DNS server names must be unique (they become probe ids)")
            .Validate(o => o.Piholes.Select(p => Slug.From(p.Name)).Distinct().Count() == o.Piholes.Count,
                "Pi-hole names must be unique (they become probe ids)")
            .Validate(o => o.WebApps.All(a => IsWebUrl(a.Url) && (string.IsNullOrWhiteSpace(a.LinkUrl) || IsWebUrl(a.LinkUrl))),
                "A web app Url and LinkUrl must be http(s) URLs")
            .Validate(o => o.WebApps.Select(a => Slug.From(a.Name)).Distinct().Count() == o.WebApps.Count,
                "Web app names must be unique (they become probe ids)")
            .ValidateOnStart();

        services.AddHttpClient(PiholeProbe.HttpClientName, client =>
        {
            // The scheduler's per-probe timeout is the real limit; this only stops a stuck socket.
            client.Timeout = TimeSpan.FromSeconds(30);
            client.DefaultRequestHeaders.UserAgent.ParseAdd("homelab-dashboard/1.0");
        });

        services.AddHttpClient(AlertNotifier.HttpClientName, client =>
        {
            client.Timeout = TimeSpan.FromSeconds(15);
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

        for (var i = 0; i < snapshot.WebApps.Count; i++)
        {
            var index = i;
            services.AddSingleton<IProbe>(sp => new WebAppProbe(
                sp.GetRequiredService<IOptions<HomelabOptions>>().Value.WebApps[index],
                sp.GetRequiredService<IHttpClientFactory>()));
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

        services.AddSingleton(sp => new AlertNotifier(
            sp.GetRequiredService<StatusStore>(),
            sp.GetRequiredService<IOptions<HomelabOptions>>().Value.Ntfy,
            sp.GetRequiredService<IHttpClientFactory>(),
            sp.GetRequiredService<Microsoft.Extensions.Logging.ILogger<AlertNotifier>>(),
            TimeSpan.FromSeconds(sp.GetRequiredService<IOptions<HomelabOptions>>().Value.RefreshSeconds / 2.0)));
        services.AddHostedService(sp => sp.GetRequiredService<AlertNotifier>());
        return services;
    }

    private static bool IsWebUrl(string? value) =>
        Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https";
}
