using System.Diagnostics;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace HomelabDashboard.Core;

/// <summary>
/// Runs every probe in parallel on a fixed interval and publishes the results to the <see cref="StatusStore"/>.
/// Each probe gets its own timeout, and a probe that throws becomes a failed card instead of
/// stopping the loop, so one broken service can't hide the state of the others.
/// </summary>
public sealed class ProbeScheduler(
    IEnumerable<IProbe> probes,
    StatusStore store,
    IOptions<HomelabOptions> options,
    TimeProvider time,
    ILogger<ProbeScheduler> logger) : BackgroundService
{
    private readonly IReadOnlyList<IProbe> _probes = probes.ToList();
    private readonly SemaphoreSlim _cycle = new(1, 1);

    /// <summary>
    /// Runs all probes now. The timer waits for a running cycle; the Refresh button passes
    /// <paramref name="skipIfBusy"/> so many clicks or tabs can't queue up cycles.
    /// </summary>
    public async Task RunOnceAsync(CancellationToken cancellationToken, bool skipIfBusy = false)
    {
        if (skipIfBusy)
        {
            if (!await _cycle.WaitAsync(0, cancellationToken).ConfigureAwait(false))
            {
                return;
            }
        }
        else
        {
            await _cycle.WaitAsync(cancellationToken).ConfigureAwait(false);
        }

        try
        {
            var results = await Task.WhenAll(_probes.Select(p => RunProbeAsync(p, cancellationToken))).ConfigureAwait(false);
            store.Publish(results);
        }
        finally
        {
            _cycle.Release();
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        logger.LogInformation("Probing {Count} services every {Seconds}s", _probes.Count, options.Value.RefreshSeconds);
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(options.Value.RefreshSeconds), time);
        do
        {
            try
            {
                await RunOnceAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                // RunProbeAsync already contains probe failures; this is a bug in the store or a handler.
                logger.LogError(ex, "Probe cycle failed");
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false));
    }

    internal async Task<ProbeResult> RunProbeAsync(IProbe probe, CancellationToken cancellationToken)
    {
        var timeout = TimeSpan.FromSeconds(options.Value.ProbeTimeoutSeconds);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        cts.CancelAfter(timeout);

        var started = time.GetUtcNow();
        var stopwatch = Stopwatch.StartNew();
        ProbeResult result;
        try
        {
            result = await probe.RunAsync(cts.Token);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            result = ProbeResult.Create(probe, HealthState.Fail, $"No response within {timeout.TotalSeconds:0}s");
        }
        catch (HttpRequestException ex)
        {
            result = ProbeResult.Create(probe, HealthState.Fail, $"Unreachable: {ex.HttpRequestError switch
            {
                HttpRequestError.ConnectionError => "connection refused or host down",
                HttpRequestError.NameResolutionError => "name not found",
                _ => ex.Message,
            }}");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Probe {Probe} threw", probe.Id);
            result = ProbeResult.Create(probe, HealthState.Fail, $"Probe error: {ex.Message}");
        }

        return result with { CheckedAt = started, Duration = stopwatch.Elapsed };
    }

    public override void Dispose()
    {
        _cycle.Dispose();
        base.Dispose();
    }
}
