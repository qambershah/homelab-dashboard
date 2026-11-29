using System.Xml.Linq;

namespace HomelabDashboard.Core.Probes;

/// <summary>Plex Media Server liveness and version via /identity, which needs no Plex token.</summary>
public sealed class PlexProbe(PlexOptions plex, IHttpClientFactory httpClientFactory) : IProbe
{
    public string Id => "media-plex";

    public string Title => "Plex Media Server";

    public string Category => "Media";

    public async Task<ProbeResult> RunAsync(CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(plex.BaseUrl))
        {
            return ProbeResult.Create(this, HealthState.NotConfigured, "Set Homelab:Plex:BaseUrl to monitor Plex");
        }

        var url = new Uri(new Uri(plex.BaseUrl.TrimEnd('/') + "/"), "identity");
        using var response = await httpClientFactory.CreateClient(PiholeProbe.HttpClientName).GetAsync(url, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            return ProbeResult.Create(this, HealthState.Fail, $"Returned {(int)response.StatusCode}");
        }

        var body = await response.Content.ReadAsStringAsync(cancellationToken);
        return Parse(body);
    }

    internal ProbeResult Parse(string identityXml)
    {
        XElement container;
        try
        {
            container = XElement.Parse(identityXml);
        }
        catch (System.Xml.XmlException)
        {
            return ProbeResult.Create(this, HealthState.Warn, "Answered, but not with Plex's identity XML");
        }

        var version = (string?)container.Attribute("version") ?? "unknown";
        var claimed = (string?)container.Attribute("claimed") == "1";
        var metrics = new List<Metric> { new("Version", version) };
        var items = new List<ProbeItem>
        {
            new("Signed in to a Plex account", claimed ? HealthState.Ok : HealthState.Warn, claimed ? "claimed" : "not claimed"),
        };

        return ProbeResult.Create(this, claimed ? HealthState.Ok : HealthState.Warn, $"Running, version {version}", metrics, items);
    }
}
