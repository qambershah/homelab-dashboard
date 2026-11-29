using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace HomelabDashboard.Core.Probes;

/// <summary>
/// Reads query and blocking statistics from a Pi-hole.
/// v6: logs in with an app password (POST /api/auth), keeps the session id and reuses it until it
/// expires, so the probe doesn't fill Pi-hole's limited session table. v5: GET /admin/api.php?summaryRaw.
/// </summary>
public sealed class PiholeProbe(PiholeOptions pihole, IHttpClientFactory httpClientFactory, TimeProvider time) : IProbe
{
    public const string HttpClientName = "probes";

    // Refresh the session a little before Pi-hole would expire it.
    private static readonly TimeSpan SessionSafetyMargin = TimeSpan.FromSeconds(60);

    private string? _sid;
    private DateTimeOffset _sidExpiresAt;

    public string Id => $"pihole-{Slug.From(pihole.Name)}";

    public string Title => $"Pi-hole: {pihole.Name}";

    public string Category => "DNS";

    public Task<ProbeResult> RunAsync(CancellationToken cancellationToken) =>
        pihole.ApiVersion == PiholeApiVersion.V6 ? RunV6Async(cancellationToken) : RunV5Async(cancellationToken);

    private async Task<ProbeResult> RunV6Async(CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(pihole.Password))
        {
            return ProbeResult.Create(this, HealthState.NotConfigured,
                "Add a Pi-hole app password to show statistics (DNS health is checked separately)");
        }

        var http = CreateClient();
        var (sid, loginError) = await GetSessionAsync(http, forceNew: false, cancellationToken);
        if (sid is null)
        {
            return ProbeResult.Create(this, HealthState.Warn, loginError!);
        }

        var response = await GetAsync(http, "api/stats/summary", sid, cancellationToken);
        if (response.StatusCode == HttpStatusCode.Unauthorized)
        {
            // Session was dropped (Pi-hole restarted, password changed): log in once more.
            response.Dispose();
            (sid, loginError) = await GetSessionAsync(http, forceNew: true, cancellationToken);
            if (sid is null)
            {
                return ProbeResult.Create(this, HealthState.Warn, loginError!);
            }

            response = await GetAsync(http, "api/stats/summary", sid, cancellationToken);
        }

        using (response)
        {
            // The summary doesn't say whether blocking is on; /api/dns/blocking does.
            using var blocking = await GetAsync(http, "api/dns/blocking", sid, cancellationToken);
            bool? enabled = null;
            if (blocking.IsSuccessStatusCode)
            {
                using var blockingJson = await JsonDocument.ParseAsync(await blocking.Content.ReadAsStreamAsync(cancellationToken), cancellationToken: cancellationToken);
                enabled = blockingJson.RootElement.GetStringOrNull("blocking") is { } b ? b == "enabled" : null;
            }

            return await ReadV6SummaryAsync(response, enabled ?? true, cancellationToken);
        }
    }

    private async Task<HttpResponseMessage> GetAsync(HttpClient http, string path, string sid, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, Url(path));
        request.Headers.Add("X-FTL-SID", sid);
        return await http.SendAsync(request, cancellationToken);
    }

    private async Task<ProbeResult> ReadV6SummaryAsync(HttpResponseMessage response, bool enabled, CancellationToken cancellationToken)
    {
        if (!response.IsSuccessStatusCode)
        {
            return ProbeResult.Create(this, HealthState.Fail, $"Stats API returned {(int)response.StatusCode}");
        }

        using var json = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(cancellationToken), cancellationToken: cancellationToken);
        var root = json.RootElement;
        var queries = root.GetPropertyOrDefault("queries");
        var clients = root.GetPropertyOrDefault("clients");
        var gravity = root.GetPropertyOrDefault("gravity");

        var gravityUpdated = gravity.GetInt64OrNull("last_update") is { } unix
            ? DateTimeOffset.FromUnixTimeSeconds(unix)
            : (DateTimeOffset?)null;

        return Summarise(
            total: queries.GetInt64OrNull("total"),
            blocked: queries.GetInt64OrNull("blocked"),
            percentBlocked: queries.GetDoubleOrNull("percent_blocked"),
            activeClients: clients.GetInt64OrNull("active"),
            domainsOnBlocklist: gravity.GetInt64OrNull("domains_being_blocked"),
            gravityUpdated: gravityUpdated,
            enabled: enabled);
    }

    private async Task<ProbeResult> RunV5Async(CancellationToken cancellationToken)
    {
        var query = string.IsNullOrWhiteSpace(pihole.Password)
            ? "admin/api.php?summaryRaw"
            : $"admin/api.php?summaryRaw&auth={Uri.EscapeDataString(pihole.Password)}";

        using var response = await CreateClient().GetAsync(Url(query), cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            return ProbeResult.Create(this, HealthState.Fail, $"API returned {(int)response.StatusCode}");
        }

        using var json = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(cancellationToken), cancellationToken: cancellationToken);
        var root = json.RootElement;
        if (root.ValueKind != JsonValueKind.Object || root.GetInt64OrNull("dns_queries_today") is null)
        {
            // Newer v5 releases answer [] without a valid token.
            return string.IsNullOrWhiteSpace(pihole.Password)
                ? ProbeResult.Create(this, HealthState.NotConfigured, "Statistics need the API token on this Pi-hole")
                : ProbeResult.Create(this, HealthState.Warn, "API token rejected");
        }

        var gravity = root.GetPropertyOrDefault("gravity_last_updated");
        var gravityUpdated = gravity.GetInt64OrNull("absolute") is { } unix
            ? DateTimeOffset.FromUnixTimeSeconds(unix)
            : (DateTimeOffset?)null;

        return Summarise(
            total: root.GetInt64OrNull("dns_queries_today"),
            blocked: root.GetInt64OrNull("ads_blocked_today"),
            percentBlocked: root.GetDoubleOrNull("ads_percentage_today"),
            activeClients: root.GetInt64OrNull("unique_clients"),
            domainsOnBlocklist: root.GetInt64OrNull("domains_being_blocked"),
            gravityUpdated: gravityUpdated,
            enabled: root.GetStringOrNull("status") is null or "enabled");
    }

    private ProbeResult Summarise(long? total, long? blocked, double? percentBlocked, long? activeClients,
        long? domainsOnBlocklist, DateTimeOffset? gravityUpdated, bool enabled)
    {
        var metrics = new List<Metric>();
        if (total is { } t) metrics.Add(new("Queries (24 h)", Format.Number(t)));
        if (blocked is { } b) metrics.Add(new("Blocked", percentBlocked is { } p ? $"{Format.Number(b)} ({Format.Percent(p)})" : Format.Number(b)));
        if (activeClients is { } c) metrics.Add(new("Clients", Format.Number(c)));
        if (domainsOnBlocklist is { } d) metrics.Add(new("Blocklist size", Format.Number(d)));

        var items = new List<ProbeItem>();
        var state = HealthState.Ok;
        if (!enabled)
        {
            state = HealthState.Warn;
            items.Add(new ProbeItem("Blocking", HealthState.Warn, "disabled"));
        }

        if (gravityUpdated is { } updated)
        {
            var age = time.GetUtcNow() - updated;
            // Pi-hole refreshes its lists weekly; two weeks without an update means the cron job is broken.
            var stale = age > TimeSpan.FromDays(14);
            items.Add(new ProbeItem("Blocklists updated", stale ? HealthState.Warn : HealthState.Ok, Format.Ago(age)));
            if (stale)
            {
                state = HealthState.Warn;
            }
        }

        var summary = !enabled
            ? "Blocking is switched off"
            : percentBlocked is { } pct ? $"{Format.Percent(pct)} of queries blocked" : "Statistics available";
        return ProbeResult.Create(this, state, summary, metrics, items);
    }

    private async Task<(string? Sid, string? Error)> GetSessionAsync(HttpClient http, bool forceNew, CancellationToken cancellationToken)
    {
        if (!forceNew && _sid is not null && time.GetUtcNow() < _sidExpiresAt)
        {
            return (_sid, null);
        }

        _sid = null;
        using var response = await http.PostAsJsonAsync(Url("api/auth"), new { password = pihole.Password }, cancellationToken);
        if (response.StatusCode is not (HttpStatusCode.OK or HttpStatusCode.Unauthorized))
        {
            // e.g. 429 after too many logins: Pi-hole is up, so this is a warning, not an outage.
            return (null, $"Login returned {(int)response.StatusCode}");
        }

        using var json = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(cancellationToken), cancellationToken: cancellationToken);
        var session = json.RootElement.GetPropertyOrDefault("session");
        if (session.ValueKind != JsonValueKind.Object || session.GetBoolOrNull("valid") is not true)
        {
            return (null, "Login refused: check the app password");
        }

        _sid = session.GetStringOrNull("sid");
        var validity = TimeSpan.FromSeconds(session.GetInt64OrNull("validity") ?? 300);
        _sidExpiresAt = time.GetUtcNow() + validity - SessionSafetyMargin;
        return (_sid, null);
    }

    private HttpClient CreateClient() => httpClientFactory.CreateClient(HttpClientName);

    private Uri Url(string relative) => new(new Uri(pihole.BaseUrl.TrimEnd('/') + "/"), relative);
}
