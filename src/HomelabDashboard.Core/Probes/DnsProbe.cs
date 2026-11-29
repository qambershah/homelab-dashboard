using System.Diagnostics;
using System.Net;
using DnsClient;

namespace HomelabDashboard.Core.Probes;

/// <summary>The result of one A-record lookup against one resolver.</summary>
public sealed record DnsAnswer(bool Answered, IReadOnlyList<IPAddress> Addresses, TimeSpan Elapsed, string? Error = null);

/// <summary>Seam over the DNS library so the probe logic can be unit-tested without a network.</summary>
public interface IDnsResolver
{
    Task<DnsAnswer> QueryAAsync(IPAddress server, string domain, TimeSpan timeout, CancellationToken cancellationToken);
}

public sealed class DnsClientResolver : IDnsResolver
{
    public async Task<DnsAnswer> QueryAAsync(IPAddress server, string domain, TimeSpan timeout, CancellationToken cancellationToken)
    {
        var client = new LookupClient(new LookupClientOptions(server)
        {
            UseCache = false,
            Timeout = timeout,
            Retries = 1,
            ThrowDnsErrors = false,
            ContinueOnDnsError = false,
        });

        var stopwatch = Stopwatch.StartNew();
        try
        {
            var response = await client.QueryAsync(domain, QueryType.A, cancellationToken: cancellationToken);
            var addresses = response.Answers.ARecords().Select(a => a.Address).ToList();

            // NXDOMAIN is still an answer: the resolver is up, the name just doesn't exist (or is blocked that way).
            var answered = !response.HasError || response.Header.ResponseCode == DnsHeaderResponseCode.NotExistentDomain;
            return new DnsAnswer(answered, addresses, stopwatch.Elapsed, response.HasError ? response.ErrorMessage : null);
        }
        catch (DnsResponseException ex)
        {
            return new DnsAnswer(false, [], stopwatch.Elapsed, ex.Message);
        }
    }
}

/// <summary>
/// Checks one resolver end to end: does it answer, how fast, and does it block a known ad domain.
/// This works for any Pi-hole version and needs no credentials.
/// </summary>
public sealed class DnsProbe(DnsServerOptions server, HomelabOptions options, IDnsResolver resolver) : IProbe
{
    public string Id => $"dns-{Slug.From(server.Name)}";

    public string Title => $"DNS: {server.Name}";

    public string Category => "DNS";

    public async Task<ProbeResult> RunAsync(CancellationToken cancellationToken)
    {
        if (!IPAddress.TryParse(server.Address, out var ip))
        {
            return ProbeResult.Create(this, HealthState.Fail, $"'{server.Address}' is not an IP address");
        }

        // Two lookups with one retry each must fit inside the scheduler's per-probe budget.
        var timeout = TimeSpan.FromSeconds(Math.Max(1, options.ProbeTimeoutSeconds / 4.0));
        var lookup = await resolver.QueryAAsync(ip, options.TestDomain, timeout, cancellationToken);

        var metrics = new List<Metric> { new("Server", server.Address) };
        if (!lookup.Answered)
        {
            return ProbeResult.Create(this, HealthState.Fail, $"Not answering ({lookup.Error ?? "timeout"})", metrics);
        }

        metrics.Add(new Metric("Lookup time", Format.Ms(lookup.Elapsed.TotalMilliseconds)));
        metrics.Add(new Metric(options.TestDomain, lookup.Addresses.FirstOrDefault()?.ToString() ?? "no A record"));

        var blocked = await resolver.QueryAAsync(ip, options.BlockedDomain, timeout, cancellationToken);
        var isBlocked = blocked.Answered && (blocked.Addresses.Count == 0 || blocked.Addresses.All(IsSinkhole));
        var items = new List<ProbeItem>
        {
            new($"Resolves {options.TestDomain}", HealthState.Ok, lookup.Addresses.FirstOrDefault()?.ToString() ?? ""),
            isBlocked
                ? new ProbeItem($"Blocks {options.BlockedDomain}", HealthState.Ok, "ad domain sinkholed")
                : new ProbeItem($"Blocks {options.BlockedDomain}", HealthState.Warn,
                    blocked.Answered ? $"answered {string.Join(", ", blocked.Addresses)}" : "no answer"),
        };

        return isBlocked
            ? ProbeResult.Create(this, HealthState.Ok, "Answering and blocking ads", metrics, items)
            : ProbeResult.Create(this, HealthState.Warn, "Answering, but not blocking ads", metrics, items);
    }

    private static bool IsSinkhole(IPAddress address) =>
        address.Equals(IPAddress.Any) || address.Equals(IPAddress.IPv6Any);
}
