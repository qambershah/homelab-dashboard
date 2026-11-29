using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;

namespace HomelabDashboard.Core.Probes;

/// <summary>
/// WireGuard VPN status from wg-easy (v15). Uses the read-only JSON metrics endpoint (/metrics/json)
/// with its own Bearer token, rather than the admin login, so the dashboard never holds admin rights.
/// Without a token it only checks that the web UI is up.
/// </summary>
public sealed class WgEasyProbe(WgEasyOptions wg, IHttpClientFactory httpClientFactory, TimeProvider time) : IProbe
{
    public string Id => "vpn-wg-easy";

    public string Title => "VPN: WireGuard";

    public string Category => "Network";

    public async Task<ProbeResult> RunAsync(CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(wg.BaseUrl))
        {
            return ProbeResult.Create(this, HealthState.NotConfigured, "Set Homelab:WgEasy:BaseUrl to monitor the VPN");
        }

        var http = httpClientFactory.CreateClient(PiholeProbe.HttpClientName);
        if (string.IsNullOrWhiteSpace(wg.MetricsToken))
        {
            using var ui = await http.GetAsync(Url(""), cancellationToken);
            return (int)ui.StatusCode < 500
                ? ProbeResult.Create(this, HealthState.Ok, "Web UI is up (add a metrics token to see clients)")
                : ProbeResult.Create(this, HealthState.Fail, $"Web UI returned {(int)ui.StatusCode}");
        }

        using var request = new HttpRequestMessage(HttpMethod.Get, Url("metrics/json"));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", wg.MetricsToken);
        using var response = await http.SendAsync(request, cancellationToken);

        switch (response.StatusCode)
        {
            case HttpStatusCode.Unauthorized:
                return ProbeResult.Create(this, HealthState.Warn, "Metrics token rejected: check WGEASY_METRICS_TOKEN");
            case HttpStatusCode.BadRequest:
                return ProbeResult.Create(this, HealthState.Warn, "JSON metrics are switched off in wg-easy (Admin, Metrics)");
            case var code when !response.IsSuccessStatusCode:
                return ProbeResult.Create(this, HealthState.Fail, $"Metrics returned {(int)code}");
        }

        using var json = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(cancellationToken), cancellationToken: cancellationToken);
        return Summarise(json.RootElement);
    }

    internal ProbeResult Summarise(JsonElement root)
    {
        var now = time.GetUtcNow();
        var connectedWithin = TimeSpan.FromMinutes(wg.ConnectedWithinMinutes);
        var items = new List<ProbeItem>();
        var connected = 0;
        var enabled = 0;
        long rx = 0, tx = 0;

        var clients = root.GetPropertyOrDefault("clients");
        if (clients.ValueKind == JsonValueKind.Array)
        {
            foreach (var client in clients.EnumerateArray())
            {
                var name = client.GetStringOrNull("name") ?? "(unnamed)";
                var isEnabled = client.GetBoolOrNull("enabled") ?? true;
                rx += client.GetInt64OrNull("transferRx") ?? 0;
                tx += client.GetInt64OrNull("transferTx") ?? 0;

                if (!isEnabled)
                {
                    items.Add(new ProbeItem(name, HealthState.NotConfigured, "disabled"));
                    continue;
                }

                enabled++;
                var handshake = client.GetStringOrNull("latestHandshakeAt") is { } text && DateTimeOffset.TryParse(text, out var at)
                    ? at
                    : (DateTimeOffset?)null;

                if (handshake is { } last && now - last < connectedWithin)
                {
                    connected++;
                    items.Add(new ProbeItem(name, HealthState.Ok, $"connected, last handshake {Format.Ago(now - last)}"));
                }
                else
                {
                    // An idle client is normal (phone at home on Wi-Fi), so it's informational, not a warning.
                    items.Add(new ProbeItem(name, HealthState.Unknown, handshake is { } seen ? $"idle, last seen {Format.Ago(now - seen)}" : "never connected"));
                }
            }
        }

        var metrics = new List<Metric>
        {
            new("Connected", $"{connected} of {enabled}"),
            new("Received", Format.Bytes(rx)),
            new("Sent", Format.Bytes(tx)),
        };

        var summary = connected switch
        {
            0 => "Running, no clients connected",
            1 => "Running, 1 client connected",
            _ => $"Running, {connected} clients connected",
        };
        return ProbeResult.Create(this, HealthState.Ok, summary, metrics, items);
    }

    private Uri Url(string relative) => new(new Uri(wg.BaseUrl!.TrimEnd('/') + "/"), relative);
}
