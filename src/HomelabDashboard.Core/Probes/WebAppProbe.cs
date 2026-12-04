using System.Diagnostics;

namespace HomelabDashboard.Core.Probes;

/// <summary>
/// Health of any web app: it must answer the health path with a 2xx (and, optionally, contain some expected text).
/// The card carries a link so the app can be opened with one click.
/// </summary>
public sealed class WebAppProbe(WebAppOptions app, IHttpClientFactory httpClientFactory) : IProbe
{
    public string Id => "web-" + Slug.From(app.Name);

    public string Title => app.Name;

    public string Category => string.IsNullOrWhiteSpace(app.Category) ? "Apps" : app.Category;

    internal string? Link =>
        Uri.TryCreate(string.IsNullOrWhiteSpace(app.LinkUrl) ? app.Url : app.LinkUrl, UriKind.Absolute, out var uri)
        && uri.Scheme is "http" or "https"
            ? uri.ToString()
            : null;

    public async Task<ProbeResult> RunAsync(CancellationToken cancellationToken)
    {
        var path = string.IsNullOrWhiteSpace(app.HealthPath) ? "/" : app.HealthPath.TrimStart('/');
        var url = new Uri(new Uri(app.Url.TrimEnd('/') + "/"), path);
        var watch = Stopwatch.StartNew();
        HttpResponseMessage response;
        try
        {
            response = await httpClientFactory.CreateClient(PiholeProbe.HttpClientName).GetAsync(url, cancellationToken);
        }
        catch (HttpRequestException ex)
        {
            return ProbeResult.Create(this, HealthState.Fail, $"Not reachable: {ex.Message}", link: Link);
        }

        using (response)
        {
            var body = await response.Content.ReadAsStringAsync(cancellationToken);
            return Evaluate((int)response.StatusCode, body, watch.Elapsed);
        }
    }

    internal ProbeResult Evaluate(int statusCode, string body, TimeSpan elapsed)
    {
        var metrics = new List<Metric> { new("Response", Format.Ms(elapsed.TotalMilliseconds)) };
        if (statusCode is < 200 or > 299)
        {
            return ProbeResult.Create(this, HealthState.Fail, $"Returned {statusCode}", metrics, link: Link);
        }

        if (!string.IsNullOrEmpty(app.ExpectText) && !body.Contains(app.ExpectText, StringComparison.Ordinal))
        {
            return ProbeResult.Create(this, HealthState.Warn, "Answered, but the page is not what was expected", metrics, link: Link);
        }

        return ProbeResult.Create(this, HealthState.Ok, "Up", metrics, link: Link);
    }
}
