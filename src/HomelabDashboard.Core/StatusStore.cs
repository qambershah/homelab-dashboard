namespace HomelabDashboard.Core;

/// <summary>
/// Holds the latest result of every probe plus a short in-memory history.
/// Writers replace whole immutable snapshots, so readers (Blazor circuits, the JSON API) never lock
/// and never see a half-updated set of results.
/// </summary>
public sealed class StatusStore(TimeProvider time, int historyLength = 120)
{
    private readonly Lock _gate = new();
    private readonly Dictionary<string, Queue<HistoryPoint>> _history = [];
    private volatile StatusSnapshot _current = StatusSnapshot.Empty;

    /// <summary>Raised after each update. Handlers run on the scheduler's thread and must not block.</summary>
    public event Action<StatusSnapshot>? Changed;

    public StatusSnapshot Current => _current;

    public void Publish(IReadOnlyList<ProbeResult> results)
    {
        StatusSnapshot snapshot;
        lock (_gate)
        {
            foreach (var result in results)
            {
                if (!_history.TryGetValue(result.Id, out var points))
                {
                    points = new Queue<HistoryPoint>(historyLength);
                    _history[result.Id] = points;
                }

                points.Enqueue(new HistoryPoint(result.CheckedAt, result.State, result.Duration.TotalMilliseconds));
                while (points.Count > historyLength)
                {
                    points.Dequeue();
                }
            }

            var history = _history.ToDictionary(
                pair => pair.Key,
                pair => (IReadOnlyList<HistoryPoint>)pair.Value.ToArray());

            snapshot = new StatusSnapshot(
                time.GetUtcNow(),
                results.Select(r => r.State).Worst(),
                results,
                history);
            _current = snapshot;
        }

        Changed?.Invoke(snapshot);
    }
}
