using System.Net.Http.Json;
using System.Threading.Channels;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace HomelabDashboard.Core;

/// <summary>A probe whose state changed and stayed changed long enough to be worth a notification.</summary>
public sealed record AlertChange(string Id, string Title, HealthState From, HealthState To, string Summary);

/// <summary>
/// Decides which state changes deserve a notification. A new state must be seen on
/// <c>confirmAfter</c> consecutive cycles before it is reported, so one slow DNS answer or a
/// container restart doesn't wake anyone up. Checks closer together than <paramref name="minGap"/>
/// (a manual refresh right after a timed check) don't count twice, so confirmation still takes real time.
/// Not thread-safe: one consumer calls it.
/// </summary>
public sealed class AlertTracker(int confirmAfter, TimeSpan minGap = default)
{
    private readonly Dictionary<string, Entry> _entries = [];

    public IReadOnlyList<AlertChange> Evaluate(IEnumerable<ProbeResult> results)
    {
        var changes = new List<AlertChange>();
        foreach (var result in results)
        {
            // NotConfigured and Unknown say nothing about the service itself.
            if (result.State is HealthState.NotConfigured or HealthState.Unknown)
            {
                continue;
            }

            if (!_entries.TryGetValue(result.Id, out var entry))
            {
                // First sight is the baseline, so a restart doesn't repeat known warnings.
                // A failure is still worth hearing about, so start from Ok and let it be confirmed.
                entry = new Entry { Reported = result.State == HealthState.Fail ? HealthState.Ok : result.State };
                _entries[result.Id] = entry;
            }

            if (result.State == entry.Reported)
            {
                entry.PendingCount = 0;
                continue;
            }

            if (entry.PendingCount > 0 && result.State == entry.Pending)
            {
                if (result.CheckedAt - entry.LastCountedAt < minGap)
                {
                    continue;
                }

                entry.PendingCount++;
            }
            else
            {
                entry.Pending = result.State;
                entry.PendingCount = 1;
            }

            entry.LastCountedAt = result.CheckedAt;

            if (entry.PendingCount >= confirmAfter)
            {
                changes.Add(new AlertChange(result.Id, result.Title, entry.Reported, result.State, result.Summary));
                entry.Reported = result.State;
                entry.PendingCount = 0;
            }
        }

        return changes;
    }

    private sealed class Entry
    {
        public HealthState Reported { get; set; }
        public HealthState Pending { get; set; }
        public int PendingCount { get; set; }
        public DateTimeOffset LastCountedAt { get; set; }
    }
}

/// <summary>
/// Sends confirmed state changes to an ntfy topic (phone push). Off unless a topic is configured.
/// Snapshots arrive on the scheduler's thread and are only queued there; evaluation and the HTTP
/// call happen on this service's own loop, so a slow ntfy server never delays probing.
/// </summary>
public sealed class AlertNotifier(
    StatusStore store,
    NtfyOptions options,
    IHttpClientFactory httpFactory,
    ILogger<AlertNotifier> logger,
    TimeSpan minGap = default) : BackgroundService
{
    public const string HttpClientName = "ntfy";

    private static readonly TimeSpan[] RetryDelays = [TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(30)];

    private readonly AlertTracker _tracker = new(options.ConfirmAfterChecks, minGap);

    private readonly Channel<StatusSnapshot> _queue = Channel.CreateBounded<StatusSnapshot>(
        new BoundedChannelOptions(16) { FullMode = BoundedChannelFullMode.DropOldest, SingleReader = true });

    public bool Enabled => !string.IsNullOrWhiteSpace(options.Topic);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!Enabled)
        {
            logger.LogInformation("ntfy alerts off (no topic configured)");
            return;
        }

        void OnChanged(StatusSnapshot s) => _queue.Writer.TryWrite(s);
        store.Changed += OnChanged;
        try
        {
            await foreach (var snapshot in _queue.Reader.ReadAllAsync(stoppingToken))
            {
                try
                {
                    var changes = _tracker.Evaluate(snapshot.Results);
                    if (changes.Count > 0)
                    {
                        await SendAsync(changes, stoppingToken);
                    }
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    // An unhandled exception here would stop the whole dashboard; alerts are secondary.
                    logger.LogError(ex, "ntfy: alert cycle failed");
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
        finally
        {
            store.Changed -= OnChanged;
        }
    }

    internal async Task SendAsync(IReadOnlyList<AlertChange> changes, CancellationToken cancellationToken)
    {
        var message = BuildMessage(changes);
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Post, options.Url.TrimEnd('/') + "/")
                {
                    Content = JsonContent.Create(message),
                };
                if (!string.IsNullOrWhiteSpace(options.Token))
                {
                    request.Headers.Authorization = new("Bearer", options.Token);
                }

                using var response = await httpFactory.CreateClient(HttpClientName).SendAsync(request, cancellationToken);
                var status = (int)response.StatusCode;
                if (status is >= 400 and < 500 and not 429)
                {
                    // Bad topic or token: retrying won't help.
                    logger.LogWarning("ntfy: rejected with {Status}; check the topic and token", status);
                    return;
                }

                response.EnsureSuccessStatusCode();
                logger.LogInformation("ntfy: sent {Count} change(s)", changes.Count);
                return;
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                if (attempt >= RetryDelays.Length)
                {
                    // Often the reason is the outage itself (no DNS, no internet). The dashboard still shows it.
                    logger.LogWarning(ex, "ntfy: giving up on {Count} change(s)", changes.Count);
                    return;
                }

                await Task.Delay(RetryDelays[attempt], cancellationToken);
            }
        }
    }

    internal NtfyMessage BuildMessage(IReadOnlyList<AlertChange> changes)
    {
        var worst = changes.Select(c => c.To).Max();
        var title = changes.Count == 1
            ? $"{changes[0].Title}: {Label(changes[0].To)}"
            : $"Homelab: {changes.Count} changes ({Label(worst)})";
        var body = string.Join('\n', changes.Select(c => $"{c.Title}: {Label(c.From)} -> {Label(c.To)}. {c.Summary}"));
        var (priority, tag) = worst switch
        {
            HealthState.Fail => (4, "rotating_light"),
            HealthState.Warn => (3, "warning"),
            _ => (3, "white_check_mark"),
        };
        return new NtfyMessage(
            options.Topic!, title, body, priority, [tag],
            string.IsNullOrWhiteSpace(options.DashboardUrl) ? null : options.DashboardUrl);
    }

    private static string Label(HealthState state) => state switch
    {
        HealthState.Ok => "OK",
        HealthState.Warn => "WARN",
        HealthState.Fail => "FAIL",
        _ => state.ToString(),
    };
}

/// <summary>ntfy's JSON publish format (POST to the server root).</summary>
public sealed record NtfyMessage(
    [property: System.Text.Json.Serialization.JsonPropertyName("topic")] string Topic,
    [property: System.Text.Json.Serialization.JsonPropertyName("title")] string Title,
    [property: System.Text.Json.Serialization.JsonPropertyName("message")] string Message,
    [property: System.Text.Json.Serialization.JsonPropertyName("priority")] int Priority,
    [property: System.Text.Json.Serialization.JsonPropertyName("tags")] string[] Tags,
    [property: System.Text.Json.Serialization.JsonPropertyName("click"),
               System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    string? Click);
