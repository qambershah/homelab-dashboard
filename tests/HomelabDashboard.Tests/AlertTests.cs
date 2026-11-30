using System.Net;
using System.Text.Json;
using HomelabDashboard.Core;
using Microsoft.Extensions.Logging.Abstractions;

namespace HomelabDashboard.Tests;

public class AlertTrackerTests
{
    private static ProbeResult R(string id, HealthState state) =>
        new(id, id.ToUpperInvariant(), "cat", state, $"{id} is {state}", [], [], default, default);

    [Fact]
    public void Baseline_is_silent_for_ok_and_warn_but_a_failure_is_reported_after_confirmation()
    {
        var t = new AlertTracker(confirmAfter: 2);
        Assert.Empty(t.Evaluate([R("a", HealthState.Ok), R("b", HealthState.Warn), R("c", HealthState.Fail)]));
        var changes = t.Evaluate([R("a", HealthState.Ok), R("b", HealthState.Warn), R("c", HealthState.Fail)]);
        var c = Assert.Single(changes);
        Assert.Equal(("c", HealthState.Ok, HealthState.Fail), (c.Id, c.From, c.To));
    }

    [Fact]
    public void A_single_blip_is_ignored_and_a_lasting_change_is_reported_once()
    {
        var t = new AlertTracker(confirmAfter: 2);
        t.Evaluate([R("a", HealthState.Ok)]);
        Assert.Empty(t.Evaluate([R("a", HealthState.Fail)]));
        Assert.Empty(t.Evaluate([R("a", HealthState.Ok)]));      // blip over
        Assert.Empty(t.Evaluate([R("a", HealthState.Fail)]));
        Assert.Single(t.Evaluate([R("a", HealthState.Fail)]));   // confirmed
        Assert.Empty(t.Evaluate([R("a", HealthState.Fail)]));    // not repeated
        Assert.Empty(t.Evaluate([R("a", HealthState.Ok)]));
        var recovered = Assert.Single(t.Evaluate([R("a", HealthState.Ok)]));
        Assert.Equal(HealthState.Fail, recovered.From);
    }

    [Fact]
    public void Flapping_between_two_bad_states_needs_a_consistent_run()
    {
        var t = new AlertTracker(confirmAfter: 2);
        t.Evaluate([R("a", HealthState.Ok)]);
        Assert.Empty(t.Evaluate([R("a", HealthState.Warn)]));
        Assert.Empty(t.Evaluate([R("a", HealthState.Fail)]));
        Assert.Equal(HealthState.Fail, Assert.Single(t.Evaluate([R("a", HealthState.Fail)])).To);
    }

    [Fact]
    public void A_refresh_right_after_a_timed_check_does_not_count_twice()
    {
        var t0 = new DateTimeOffset(2026, 11, 30, 12, 0, 0, TimeSpan.Zero);
        ProbeResult At(int seconds, HealthState s) => R("a", s) with { CheckedAt = t0.AddSeconds(seconds) };
        var t = new AlertTracker(confirmAfter: 2, minGap: TimeSpan.FromSeconds(15));
        t.Evaluate([At(0, HealthState.Ok)]);
        Assert.Empty(t.Evaluate([At(30, HealthState.Fail)]));
        Assert.Empty(t.Evaluate([At(33, HealthState.Fail)]));   // manual refresh
        Assert.Single(t.Evaluate([At(60, HealthState.Fail)]));
    }

    [Fact]
    public void Unknown_and_not_configured_are_ignored()
    {
        var t = new AlertTracker(confirmAfter: 1);
        t.Evaluate([R("a", HealthState.Ok)]);
        Assert.Empty(t.Evaluate([R("a", HealthState.Unknown), R("b", HealthState.NotConfigured)]));
        Assert.Empty(t.Evaluate([R("a", HealthState.Ok)]));
    }
}

public class AlertNotifierTests
{
    [Fact]
    public async Task Posts_json_to_the_server_root_with_token_and_click_link()
    {
        string? body = null;
        HttpRequestMessage? seen = null;
        var handler = new FakeHandler(req =>
        {
            seen = req;
            body = req.Content!.ReadAsStringAsync().Result;
            return new HttpResponseMessage(HttpStatusCode.OK);
        });
        var options = new NtfyOptions { Url = "https://ntfy.example", Topic = "secret-topic", Token = "tk", DashboardUrl = "http://10.0.0.1:8090" };
        var notifier = new AlertNotifier(new StatusStore(TimeProvider.System), options, new FakeHttpClientFactory(handler), NullLogger<AlertNotifier>.Instance);

        await notifier.SendAsync([new AlertChange("dns", "Pi DNS", HealthState.Ok, HealthState.Fail, "no answer")], CancellationToken.None);

        Assert.Equal("https://ntfy.example/", seen!.RequestUri!.ToString());
        Assert.Equal("Bearer tk", seen.Headers.Authorization!.ToString());
        using var json = JsonDocument.Parse(body!);
        var root = json.RootElement;
        Assert.Equal("secret-topic", root.GetProperty("topic").GetString());
        Assert.Equal("Pi DNS: FAIL", root.GetProperty("title").GetString());
        Assert.Equal(4, root.GetProperty("priority").GetInt32());
        Assert.Contains("OK -> FAIL", root.GetProperty("message").GetString());
        Assert.Equal("http://10.0.0.1:8090", root.GetProperty("click").GetString());
    }

    [Fact]
    public void Several_changes_make_one_message_with_the_worst_priority()
    {
        var notifier = new AlertNotifier(new StatusStore(TimeProvider.System), new NtfyOptions { Topic = "t" },
            new FakeHttpClientFactory(new FakeHandler(_ => new HttpResponseMessage(HttpStatusCode.OK))), NullLogger<AlertNotifier>.Instance);
        var msg = notifier.BuildMessage([
            new AlertChange("a", "A", HealthState.Fail, HealthState.Ok, "back"),
            new AlertChange("b", "B", HealthState.Ok, HealthState.Warn, "slow"),
        ]);
        Assert.Equal("Homelab: 2 changes (WARN)", msg.Title);
        Assert.Equal(3, msg.Priority);
        Assert.Null(msg.Click);
    }
}
