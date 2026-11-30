using System.Globalization;
using System.Text;
using HomelabDashboard.Core;

namespace HomelabDashboard.Web;

/// <summary>
/// GET /metrics in the Prometheus text format, written by hand: a few gauges don't justify a
/// metrics library. Same exposure as /api/status (LAN and VPN only, via ufw).
/// </summary>
public static class MetricsEndpoint
{
    public static IEndpointRouteBuilder MapMetrics(this IEndpointRouteBuilder app)
    {
        app.MapGet("/metrics", (StatusStore store) =>
            Results.Text(Render(store.Current), "text/plain; version=0.0.4; charset=utf-8"));
        return app;
    }

    /// <summary>State gauges use the <see cref="HealthState"/> numbers: 0 not configured, 1 ok, 2 unknown, 3 warn, 4 fail.</summary>
    internal static string Render(StatusSnapshot snapshot)
    {
        var sb = new StringBuilder();
        sb.Append("# HELP homelab_up 1 if the dashboard has completed at least one probe cycle.\n# TYPE homelab_up gauge\n");
        sb.Append("homelab_up ").Append(snapshot.Results.Count > 0 ? '1' : '0').Append('\n');

        sb.Append("# HELP homelab_overall_state Worst probe state (0 not configured, 1 ok, 2 unknown, 3 warn, 4 fail).\n# TYPE homelab_overall_state gauge\n");
        sb.Append("homelab_overall_state ").Append((int)snapshot.Overall).Append('\n');

        sb.Append("# HELP homelab_probe_state Probe state (0 not configured, 1 ok, 2 unknown, 3 warn, 4 fail).\n# TYPE homelab_probe_state gauge\n");
        foreach (var r in snapshot.Results)
        {
            sb.Append("homelab_probe_state").Append(Labels(r)).Append(' ').Append((int)r.State).Append('\n');
        }

        sb.Append("# HELP homelab_probe_duration_seconds How long the last run of the probe took.\n# TYPE homelab_probe_duration_seconds gauge\n");
        foreach (var r in snapshot.Results)
        {
            sb.Append("homelab_probe_duration_seconds").Append(Labels(r)).Append(' ')
              .Append(r.Duration.TotalSeconds.ToString("0.###", CultureInfo.InvariantCulture)).Append('\n');
        }

        return sb.ToString();
    }

    private static string Labels(ProbeResult r) =>
        $"{{id=\"{Escape(r.Id)}\",title=\"{Escape(r.Title)}\",category=\"{Escape(r.Category)}\"}}";

    // Prometheus label values escape backslash, double quote and newline.
    private static string Escape(string value) =>
        value.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\n", "\\n");
}
