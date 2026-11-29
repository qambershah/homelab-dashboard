namespace HomelabDashboard.Core;

/// <summary>
/// A single, independent health check. Implementations should not throw for expected failures
/// (timeouts, refused connections); the scheduler still catches anything that escapes.
/// </summary>
public interface IProbe
{
    /// <summary>Stable identifier, used as the history key and in the JSON API.</summary>
    string Id { get; }

    string Title { get; }

    /// <summary>Groups cards on the dashboard: DNS, Network, Media, Host.</summary>
    string Category { get; }

    Task<ProbeResult> RunAsync(CancellationToken cancellationToken);
}
