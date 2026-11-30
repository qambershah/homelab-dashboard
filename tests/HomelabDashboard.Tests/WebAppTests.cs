using System.Net;
using System.Text.Json;
using HomelabDashboard.Core;
using HomelabDashboard.Web;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace HomelabDashboard.Tests;

/// <summary>Boots the real app in memory with fake probes: routing, DI, scheduler and endpoints together.</summary>
public sealed class WebAppTests : IClassFixture<WebAppTests.Factory>
{
    private readonly HttpClient _client;

    public WebAppTests(Factory factory) => _client = factory.CreateClient();

    public sealed class Factory : WebApplicationFactory<Program>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            // Not Development: that environment loads the local site config and would probe the real network.
            builder.UseEnvironment("Testing");
            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<IProbe>();
                services.AddSingleton<IProbe>(new StaticProbe("dns-a", "DNS: \"A\"", HealthState.Ok));
                services.AddSingleton<IProbe>(new StaticProbe("plex", "Plex", HealthState.Fail));
            });
        }
    }

    private sealed class StaticProbe(string id, string title, HealthState state) : IProbe
    {
        public string Id => id;
        public string Title => title;
        public string Category => "Test";
        public Task<ProbeResult> RunAsync(CancellationToken cancellationToken) =>
            Task.FromResult(ProbeResult.Create(this, state, $"{title} is {state}"));
    }

    private async Task WaitForFirstCycleAsync()
    {
        for (var i = 0; i < 50; i++)
        {
            using var response = await _client.GetAsync("/healthz");
            if (response.StatusCode == HttpStatusCode.OK)
            {
                return;
            }

            await Task.Delay(100);
        }

        Assert.Fail("/healthz never turned 200");
    }

    [Fact]
    public async Task Status_api_reports_the_probes_and_worst_state()
    {
        await WaitForFirstCycleAsync();
        using var json = JsonDocument.Parse(await _client.GetStringAsync("/api/status"));
        Assert.Equal("Fail", json.RootElement.GetProperty("overall").GetString());
        var ids = json.RootElement.GetProperty("services").EnumerateArray().Select(s => s.GetProperty("id").GetString()).Order();
        Assert.Equal(["dns-a", "plex"], ids);
    }

    [Fact]
    public async Task Metrics_are_in_prometheus_format_with_escaped_labels()
    {
        await WaitForFirstCycleAsync();
        using var response = await _client.GetAsync("/metrics");
        Assert.StartsWith("text/plain", response.Content.Headers.ContentType!.ToString());
        var body = await response.Content.ReadAsStringAsync();
        Assert.Contains("homelab_up 1\n", body);
        Assert.Contains("homelab_overall_state 4\n", body);
        Assert.Contains("homelab_probe_state{id=\"dns-a\",title=\"DNS: \\\"A\\\"\",category=\"Test\"} 1\n", body);
        Assert.Contains("homelab_probe_state{id=\"plex\",title=\"Plex\",category=\"Test\"} 4\n", body);
    }

    [Fact]
    public async Task Pages_carry_the_security_headers()
    {
        using var response = await _client.GetAsync("/");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("DENY", response.Headers.GetValues("X-Frame-Options").Single());
        Assert.Equal("nosniff", response.Headers.GetValues("X-Content-Type-Options").Single());
    }

    [Fact]
    public void Metrics_before_the_first_cycle_say_down()
    {
        var text = MetricsEndpoint.Render(StatusSnapshot.Empty);
        Assert.Contains("homelab_up 0\n", text);
        Assert.DoesNotContain("homelab_probe_state{", text);
    }
}
