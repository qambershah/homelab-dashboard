using System.Globalization;
using System.Text.RegularExpressions;

namespace HomelabDashboard.Core.Probes;

/// <summary>
/// Shows the latest output of homelab-check.sh, which a cron job on the host writes to a file
/// (scripts/homelab-report.sh). That script already knows how to check things a container can't
/// see safely, such as swap, ufw and the Pi's SD card over SSH. Reading a file keeps the dashboard
/// free of SSH keys and host privileges.
/// </summary>
public sealed partial class HostReportProbe(HostReportOptions report, TimeProvider time) : IProbe
{
    public string Id => "host-report";

    public string Title => "Host checks";

    public string Category => "Host";

    public async Task<ProbeResult> RunAsync(CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(report.Path))
        {
            return ProbeResult.Create(this, HealthState.NotConfigured, "Set Homelab:HostReport:Path and install the cron job");
        }

        if (!File.Exists(report.Path))
        {
            return ProbeResult.Create(this, HealthState.Warn, "No report yet: is the homelab-report cron job installed?");
        }

        var text = await File.ReadAllTextAsync(report.Path, cancellationToken);
        var fallbackTime = new DateTimeOffset(File.GetLastWriteTimeUtc(report.Path), TimeSpan.Zero);
        return Parse(text, fallbackTime);
    }

    internal ProbeResult Parse(string text, DateTimeOffset fallbackGeneratedAt)
    {
        var generatedAt = fallbackGeneratedAt;
        var section = "";
        var items = new List<ProbeItem>();

        foreach (var rawLine in text.Split('\n'))
        {
            var line = AnsiEscape().Replace(rawLine, "").TrimEnd('\r');

            var header = GeneratedHeader().Match(line);
            if (header.Success && DateTimeOffset.TryParse(header.Groups[1].Value, CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed))
            {
                generatedAt = parsed;
                continue;
            }

            var sectionMatch = SectionHeader().Match(line);
            if (sectionMatch.Success)
            {
                section = sectionMatch.Groups[1].Value.Trim();
                continue;
            }

            var check = CheckLine().Match(line);
            if (!check.Success)
            {
                continue;
            }

            var lineState = check.Groups[1].Value switch
            {
                "OK" => HealthState.Ok,
                "WARN" => HealthState.Warn,
                _ => HealthState.Fail,
            };
            var label = section.Length > 0 ? $"{section}: {check.Groups[2].Value.Trim()}" : check.Groups[2].Value.Trim();
            items.Add(new ProbeItem(label, lineState));
        }

        var age = time.GetUtcNow() - generatedAt;
        var metrics = new List<Metric>
        {
            new("Report from", Format.Ago(age)),
            new("Checks", items.Count.ToString(CultureInfo.InvariantCulture)),
        };

        if (items.Count == 0)
        {
            return ProbeResult.Create(this, HealthState.Warn, "Report file has no check lines", metrics);
        }

        // Problems first, so the card shows what needs attention without scrolling.
        items = items.OrderByDescending(i => i.State).ToList();
        var warnings = items.Count(i => i.State == HealthState.Warn);
        var failures = items.Count(i => i.State == HealthState.Fail);
        var state = items.Select(i => i.State).Worst();
        var summary = (failures, warnings) switch
        {
            (0, 0) => $"All {items.Count} checks passed",
            (0, _) => $"{warnings} warning(s), {items.Count - warnings} OK",
            _ => $"{failures} failure(s), {warnings} warning(s)",
        };

        if (age > TimeSpan.FromMinutes(report.MaxAgeMinutes))
        {
            summary = $"Stale report ({Format.Ago(age)}): is the cron job running? Last result: {summary}";
            state = (HealthState)Math.Max((int)state, (int)HealthState.Warn);
        }

        return ProbeResult.Create(this, state, summary, metrics, items);
    }

    [GeneratedRegex(@"\x1B\[[0-9;]*[A-Za-z]")]
    private static partial Regex AnsiEscape();

    [GeneratedRegex(@"^#\s*generated:\s*(\S+)")]
    private static partial Regex GeneratedHeader();

    [GeneratedRegex(@"^==\s*(.+)$")]
    private static partial Regex SectionHeader();

    [GeneratedRegex(@"^\s+(OK|WARN|FAIL)\s+(.+)$")]
    private static partial Regex CheckLine();
}
