using System.Net;
using System.Text.Json;
using HomelabDashboard.Core;
using HomelabDashboard.Core.Probes;
using Microsoft.Extensions.Time.Testing;

namespace HomelabDashboard.Tests;

public class HealthStateTests
{
    [Fact]
    public void Worst_ignores_not_configured_and_picks_the_worst()
    {
        Assert.Equal(HealthState.Fail, new[] { HealthState.Ok, HealthState.Fail, HealthState.Warn }.Worst());
        Assert.Equal(HealthState.Ok, new[] { HealthState.Ok, HealthState.NotConfigured }.Worst());
        Assert.Equal(HealthState.Unknown, new[] { HealthState.NotConfigured }.Worst());
    }
}

public class HostReportProbeTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 30, 2, 0, 0, TimeSpan.Zero);

    private const string Report = """
        # generated: 2026-11-30T01:55:00+00:00
        == DNS (Pi-hole)
          [32mOK[0m   Ubuntu-primary (192.168.1.10) resolves example.com -> 1.2.3.4
        == Pi (192.168.1.20)
          [33mWARN[0m SD card: 44 ext4 errors since boot
          [31mFAIL[0m pihole-FTL not running

        All critical checks passed.
        """;

    private static HostReportProbe Probe() => new(new HostReportOptions { Path = "x", MaxAgeMinutes = 25 }, new FakeTimeProvider(Now));

    [Fact]
    public void Parses_sections_states_and_strips_colour_codes()
    {
        var result = Probe().Parse(Report.Replace("[", "\u001b["), Now.AddHours(-5));

        Assert.Equal(HealthState.Fail, result.State);
        Assert.Equal(3, result.Items.Count);
        Assert.Equal("Pi (192.168.1.20): pihole-FTL not running", result.Items[0].Label); // worst first
        Assert.DoesNotContain(result.Items, i => i.Label.Contains('\u001b'));
        Assert.StartsWith("1 failure(s), 1 warning(s)", result.Summary);
    }

    [Fact]
    public void Old_report_is_stale_even_when_all_checks_passed()
    {
        var result = Probe().Parse("== X\n  OK   fine\n", Now.AddHours(-2));

        Assert.Equal(HealthState.Warn, result.State);
        Assert.StartsWith("Stale report", result.Summary);
    }
}

public class WgEasyProbeTests
{
    [Fact]
    public void Counts_recent_handshakes_as_connected_and_sums_transfer()
    {
        var now = new DateTimeOffset(2026, 11, 30, 2, 0, 0, TimeSpan.Zero);
        var probe = new WgEasyProbe(new WgEasyOptions { BaseUrl = "http://wg", MetricsToken = "t" },
            new FakeHttpClientFactory(new FakeHandler(_ => new HttpResponseMessage())), new FakeTimeProvider(now));

        using var json = JsonDocument.Parse("""
            { "clients": [
              { "name": "somephone", "enabled": true, "latestHandshakeAt": "2026-11-30T01:58:00.000Z", "transferRx": 1024, "transferTx": 2048 },
              { "name": "macQ", "enabled": true, "latestHandshakeAt": "2026-11-30T00:30:00.000Z", "transferRx": 1024, "transferTx": 0 },
              { "name": "old", "enabled": false, "latestHandshakeAt": null, "transferRx": null, "transferTx": null }
            ] }
            """);
        var result = probe.Summarise(json.RootElement);

        Assert.Equal(HealthState.Ok, result.State);
        Assert.Equal("Running, 1 client connected", result.Summary);
        Assert.Contains(result.Metrics, m => m is { Label: "Connected", Value: "1 of 2" });
        Assert.Contains(result.Metrics, m => m is { Label: "Received", Value: "2.0 KiB" });
        Assert.Equal(HealthState.NotConfigured, result.Items.Single(i => i.Label == "old").State);
    }
}

public class PiholeProbeTests
{
    private const string Session = """{ "session": { "valid": true, "totp": false, "sid": "abc", "validity": 1800, "message": "app-password correct" } }""";
    private const string Summary = """
        { "queries": { "total": 3103, "blocked": 318, "percent_blocked": 10.4 },
          "clients": { "active": 6, "total": 8 },
          "gravity": { "domains_being_blocked": 1536983, "last_update": 1764400000 } }
        """;

    [Fact]
    public async Task V6_logs_in_once_and_reuses_the_session()
    {
        var handler = new FakeHandler(r => r.RequestUri!.AbsolutePath == "/api/auth"
            ? FakeHandler.Json(Session)
            : r.Headers.GetValues("X-FTL-SID").Single() == "abc" ? FakeHandler.Json(Summary) : new HttpResponseMessage(HttpStatusCode.Unauthorized));
        var time = new FakeTimeProvider(DateTimeOffset.FromUnixTimeSeconds(1764400000 + 3600));
        var probe = new PiholeProbe(new PiholeOptions { Name = "Ubuntu", BaseUrl = "http://pihole:8080", Password = "app" },
            new FakeHttpClientFactory(handler), time);

        var first = await probe.RunAsync(CancellationToken.None);
        var second = await probe.RunAsync(CancellationToken.None);

        Assert.Equal(HealthState.Ok, first.State);
        Assert.Equal("10.4% of queries blocked", first.Summary);
        Assert.Contains(first.Metrics, m => m is { Label: "Blocked", Value: "318 (10.4%)" });
        Assert.Equal(HealthState.Ok, second.State);
        Assert.Single(handler.Requests, r => r.StartsWith("POST /api/auth"));
    }

    [Fact]
    public async Task V6_logs_in_again_when_the_session_is_dropped()
    {
        var logins = 0;
        var handler = new FakeHandler(r =>
        {
            if (r.RequestUri!.AbsolutePath == "/api/auth")
            {
                logins++;
                return FakeHandler.Json(Session.Replace("abc", $"sid{logins}"));
            }

            // Only the second session is accepted, as if Pi-hole restarted after the first login.
            return r.Headers.GetValues("X-FTL-SID").Single() == "sid2" ? FakeHandler.Json(Summary) : new HttpResponseMessage(HttpStatusCode.Unauthorized);
        });
        var probe = new PiholeProbe(new PiholeOptions { Name = "Ubuntu", BaseUrl = "http://pihole:8080", Password = "app" },
            new FakeHttpClientFactory(handler), new FakeTimeProvider(DateTimeOffset.FromUnixTimeSeconds(1764400000 + 3600)));

        var result = await probe.RunAsync(CancellationToken.None);

        Assert.Equal(HealthState.Ok, result.State);
        Assert.Equal(2, logins);
    }

    [Fact]
    public async Task V6_rate_limited_login_is_a_warning_not_an_outage()
    {
        var handler = new FakeHandler(_ => FakeHandler.Json("{}", (HttpStatusCode)429));
        var probe = new PiholeProbe(new PiholeOptions { Name = "Ubuntu", BaseUrl = "http://pihole:8080", Password = "app" },
            new FakeHttpClientFactory(handler), TimeProvider.System);

        var result = await probe.RunAsync(CancellationToken.None);

        Assert.Equal(HealthState.Warn, result.State);
        Assert.Equal("Login returned 429", result.Summary);
    }

    [Fact]
    public async Task V6_without_password_is_not_configured_and_makes_no_requests()
    {
        var handler = new FakeHandler(_ => throw new InvalidOperationException("no network expected"));
        var probe = new PiholeProbe(new PiholeOptions { Name = "Ubuntu", BaseUrl = "http://pihole:8080" },
            new FakeHttpClientFactory(handler), TimeProvider.System);

        var result = await probe.RunAsync(CancellationToken.None);

        Assert.Equal(HealthState.NotConfigured, result.State);
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task V5_reads_summaryRaw()
    {
        var handler = new FakeHandler(_ => FakeHandler.Json("""
            { "domains_being_blocked": 100, "dns_queries_today": 3103, "ads_blocked_today": 318,
              "ads_percentage_today": 10.248147, "unique_clients": 8, "status": "enabled" }
            """));
        var probe = new PiholeProbe(new PiholeOptions { Name = "Pi", BaseUrl = "http://pi", ApiVersion = PiholeApiVersion.V5 },
            new FakeHttpClientFactory(handler), TimeProvider.System);

        var result = await probe.RunAsync(CancellationToken.None);

        Assert.Equal(HealthState.Ok, result.State);
        Assert.Contains(result.Metrics, m => m is { Label: "Queries (24 h)", Value: "3,103" });
    }
}

public class DnsProbeTests
{
    private sealed class FakeResolver(Func<string, DnsAnswer> answer) : IDnsResolver
    {
        public Task<DnsAnswer> QueryAAsync(IPAddress server, string domain, TimeSpan timeout, CancellationToken cancellationToken) =>
            Task.FromResult(answer(domain));
    }

    private static DnsProbe Probe(Func<string, DnsAnswer> answer) =>
        new(new DnsServerOptions { Name = "Ubuntu Pi-hole", Address = "192.168.1.10" }, new HomelabOptions(), new FakeResolver(answer));

    [Fact]
    public async Task Ok_when_it_resolves_and_sinkholes_ads()
    {
        var result = await Probe(d => d == "doubleclick.net"
            ? new DnsAnswer(true, [IPAddress.Any], TimeSpan.FromMilliseconds(2))
            : new DnsAnswer(true, [IPAddress.Parse("1.2.3.4")], TimeSpan.FromMilliseconds(5))).RunAsync(CancellationToken.None);

        Assert.Equal(HealthState.Ok, result.State);
        Assert.Equal("dns-ubuntu-pi-hole", result.Id);
    }

    [Fact]
    public async Task Warn_when_ads_resolve_and_fail_when_silent()
    {
        var notBlocking = await Probe(_ => new DnsAnswer(true, [IPAddress.Parse("1.2.3.4")], TimeSpan.Zero)).RunAsync(CancellationToken.None);
        var silent = await Probe(_ => new DnsAnswer(false, [], TimeSpan.Zero, "timeout")).RunAsync(CancellationToken.None);

        Assert.Equal(HealthState.Warn, notBlocking.State);
        Assert.Equal(HealthState.Fail, silent.State);
    }
}
