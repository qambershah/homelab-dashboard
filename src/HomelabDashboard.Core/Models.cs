namespace HomelabDashboard.Core;

/// <summary>Health of a probe, ordered from best to worst so that "worst wins" is a simple Max().</summary>
public enum HealthState
{
    NotConfigured = 0,
    Ok = 1,
    Unknown = 2,
    Warn = 3,
    Fail = 4,
}

/// <summary>A labelled number or fact shown on a card, e.g. "Blocked today: 318".</summary>
public sealed record Metric(string Label, string Value);

/// <summary>A sub-check inside a probe, e.g. one VPN client or one line of the host report.</summary>
public sealed record ProbeItem(string Label, HealthState State, string Detail = "");

/// <summary>The outcome of one probe run. Immutable, so the UI can render it without locking.</summary>
public sealed record ProbeResult(
    string Id,
    string Title,
    string Category,
    HealthState State,
    string Summary,
    IReadOnlyList<Metric> Metrics,
    IReadOnlyList<ProbeItem> Items,
    DateTimeOffset CheckedAt,
    TimeSpan Duration,
    string? Link = null)
{
    public static ProbeResult Create(
        IProbe probe,
        HealthState state,
        string summary,
        IReadOnlyList<Metric>? metrics = null,
        IReadOnlyList<ProbeItem>? items = null,
        string? link = null) =>
        new(probe.Id, probe.Title, probe.Category, state, summary,
            metrics ?? [], items ?? [], default, default, link);
}

/// <summary>One point of history used for the latency sparkline and uptime figure.</summary>
public sealed record HistoryPoint(DateTimeOffset At, HealthState State, double DurationMs);

/// <summary>Everything the dashboard shows, captured at one moment.</summary>
public sealed record StatusSnapshot(
    DateTimeOffset GeneratedAt,
    HealthState Overall,
    IReadOnlyList<ProbeResult> Results,
    IReadOnlyDictionary<string, IReadOnlyList<HistoryPoint>> History)
{
    public static StatusSnapshot Empty { get; } =
        new(DateTimeOffset.MinValue, HealthState.Unknown, [], new Dictionary<string, IReadOnlyList<HistoryPoint>>());
}

public static class HealthStateExtensions
{
    /// <summary>Worst state among configured probes; NotConfigured never makes the system look broken.</summary>
    public static HealthState Worst(this IEnumerable<HealthState> states)
    {
        var configured = states.Where(s => s != HealthState.NotConfigured).ToList();
        return configured.Count == 0 ? HealthState.Unknown : configured.Max();
    }
}
