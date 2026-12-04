using System.Net;
using HomelabDashboard.Core;
using HomelabDashboard.Core.Probes;

namespace HomelabDashboard.Tests;

public class WebAppProbeTests
{
    private static WebAppProbe Probe(Func<HttpRequestMessage, HttpResponseMessage> respond, string? expect = null, string? link = null) =>
        new(new WebAppOptions { Name = "Interview Trainer", Url = "http://192.168.1.10:4173", LinkUrl = link, ExpectText = expect },
            new FakeHttpClientFactory(new FakeHandler(respond)));

    [Fact]
    public async Task Up_when_2xx_and_carries_a_click_through_link()
    {
        var result = await Probe(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("<title>Eng Interview Trainer</title>") },
            expect: "Eng Interview Trainer").RunAsync(default);

        Assert.Equal(HealthState.Ok, result.State);
        Assert.Equal("web-interview-trainer", result.Id);
        Assert.Equal("http://192.168.1.10:4173/", result.Link);
    }

    [Fact]
    public async Task Link_url_overrides_the_probe_url_for_clicking()
    {
        var result = await Probe(_ => new HttpResponseMessage(HttpStatusCode.OK), link: "https://box.tailnet.ts.net").RunAsync(default);

        Assert.Equal("https://box.tailnet.ts.net/", result.Link);
    }

    [Fact]
    public async Task Fails_on_server_error_and_warns_on_unexpected_page()
    {
        Assert.Equal(HealthState.Fail, (await Probe(_ => new HttpResponseMessage(HttpStatusCode.BadGateway)).RunAsync(default)).State);
        Assert.Equal(HealthState.Warn,
            (await Probe(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("hello") }, expect: "Trainer").RunAsync(default)).State);
    }

    [Fact]
    public async Task Fails_when_the_connection_is_refused()
    {
        var result = await Probe(_ => throw new HttpRequestException("Connection refused")).RunAsync(default);

        Assert.Equal(HealthState.Fail, result.State);
        Assert.Contains("Not reachable", result.Summary);
    }
}
