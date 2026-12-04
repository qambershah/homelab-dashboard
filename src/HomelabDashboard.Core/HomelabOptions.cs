using System.ComponentModel.DataAnnotations;

namespace HomelabDashboard.Core;

/// <summary>
/// Bound from the "Homelab" configuration section. Secrets (Pi-hole app password, wg-easy metrics
/// token) come from environment variables, never from appsettings files in the repository.
/// Leave a section's address empty to switch that probe off; its card then shows "not configured".
/// </summary>
public sealed class HomelabOptions
{
    public const string SectionName = "Homelab";

    [Range(5, 3600)]
    public int RefreshSeconds { get; set; } = 30;

    [Range(1, 60)]
    public int ProbeTimeoutSeconds { get; set; } = 8;

    /// <summary>How many points of history to keep per probe (in memory only).</summary>
    [Range(10, 10_000)]
    public int HistoryLength { get; set; } = 120;

    /// <summary>A domain every resolver should answer.</summary>
    [Required]
    public string TestDomain { get; set; } = "example.com";

    /// <summary>A domain on the blocklists; Pi-hole should answer 0.0.0.0 or nothing.</summary>
    [Required]
    public string BlockedDomain { get; set; } = "doubleclick.net";

    public List<DnsServerOptions> DnsServers { get; set; } = [];

    public List<PiholeOptions> Piholes { get; set; } = [];

    public WgEasyOptions WgEasy { get; set; } = new();

    public PlexOptions Plex { get; set; } = new();

    /// <summary>Any other web app on the network; each becomes a card with a health check and a clickable link.</summary>
    public List<WebAppOptions> WebApps { get; set; } = [];

    public HostReportOptions HostReport { get; set; } = new();

    public NtfyOptions Ntfy { get; set; } = new();
}

public sealed class DnsServerOptions
{
    [Required]
    public string Name { get; set; } = "";

    /// <summary>IP address of the resolver.</summary>
    [Required]
    public string Address { get; set; } = "";
}

public enum PiholeApiVersion
{
    V6,
    V5,
}

public sealed class PiholeOptions
{
    [Required]
    public string Name { get; set; } = "";

    /// <summary>For example http://192.168.1.10:8080 (v6) or http://192.168.1.20 (v5).</summary>
    public string BaseUrl { get; set; } = "";

    public PiholeApiVersion ApiVersion { get; set; } = PiholeApiVersion.V6;

    /// <summary>
    /// v6: an app password (Settings, Web interface / API). v5: the API token, if the instance requires one.
    /// Empty on a v6 instance means the stats card shows "not configured".
    /// </summary>
    public string? Password { get; set; }
}

public sealed class WgEasyOptions
{
    /// <summary>The wg-easy web UI, e.g. http://192.168.1.10:51821. Empty turns the probe off.</summary>
    public string? BaseUrl { get; set; }

    /// <summary>The password set under Admin, Metrics in wg-easy (sent as a Bearer token).</summary>
    public string? MetricsToken { get; set; }

    /// <summary>wg-easy itself counts a peer as connected if its last handshake is under 10 minutes old.</summary>
    [Range(1, 1440)]
    public int ConnectedWithinMinutes { get; set; } = 10;
}

public sealed class PlexOptions
{
    public string? BaseUrl { get; set; }
}

public sealed class HostReportOptions
{
    /// <summary>
    /// A text file written by scripts/homelab-report.sh from cron (the output of homelab-check.sh).
    /// The app only reads it, so it needs no SSH keys or root access of its own.
    /// </summary>
    public string? Path { get; set; }

    /// <summary>A report older than this is shown as stale (the cron job has probably stopped).</summary>
    [Range(1, 1440)]
    public int MaxAgeMinutes { get; set; } = 25;
}

public sealed class NtfyOptions
{
    /// <summary>The ntfy server. The public one works; a self-hosted one is fine too.</summary>
    public string Url { get; set; } = "https://ntfy.sh";

    /// <summary>
    /// The topic to publish to. Empty turns alerts off. On the public server anyone who knows the
    /// topic can read it, so treat it like a password: long and random, set in deploy/.env.
    /// </summary>
    public string? Topic { get; set; }

    /// <summary>Access token, only needed for a protected topic or self-hosted server.</summary>
    public string? Token { get; set; }

    /// <summary>Opened when the notification is tapped, e.g. http://192.168.1.10:8090.</summary>
    public string? DashboardUrl { get; set; }

    /// <summary>Consecutive checks a new state must last before it is sent (2 x 30 s = 1 minute).</summary>
    [Range(1, 20)]
    public int ConfirmAfterChecks { get; set; } = 2;
}

public sealed class WebAppOptions
{
    [Required]
    public string Name { get; set; } = "";

    /// <summary>Address the dashboard itself uses for the health check, e.g. http://192.168.1.103:4173.</summary>
    [Required]
    public string Url { get; set; } = "";

    /// <summary>Address people click on, if different from <see cref="Url"/> (e.g. a Tailscale name). Defaults to Url.</summary>
    public string? LinkUrl { get; set; }

    /// <summary>Path requested for the health check.</summary>
    public string HealthPath { get; set; } = "/";

    /// <summary>If set, the response body must contain this text, otherwise the card shows a warning.</summary>
    public string? ExpectText { get; set; }

    /// <summary>Card group on the dashboard.</summary>
    public string Category { get; set; } = "Apps";
}
