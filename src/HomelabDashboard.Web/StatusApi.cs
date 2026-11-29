using HomelabDashboard.Core;

namespace HomelabDashboard.Web;

public static class StatusApi
{
    /// <summary>
    /// GET /api/status: the full snapshot as JSON, for scripts and other tools.
    /// GET /healthz: liveness of this app only (200 once the first probe cycle has finished), so a
    /// broken Pi-hole never makes Docker restart the dashboard that is reporting it.
    /// </summary>
    public static IEndpointRouteBuilder MapStatusApi(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/status", (StatusStore store) =>
        {
            var snapshot = store.Current;
            return Results.Ok(new
            {
                snapshot.GeneratedAt,
                snapshot.Overall,
                Services = snapshot.Results.Select(r => new
                {
                    r.Id,
                    r.Title,
                    r.Category,
                    r.State,
                    r.Summary,
                    r.CheckedAt,
                    DurationMs = Math.Round(r.Duration.TotalMilliseconds, 1),
                    r.Metrics,
                    r.Items,
                }),
            });
        });

        app.MapGet("/healthz", (StatusStore store) =>
            store.Current.Results.Count > 0
                ? Results.Text("ok")
                : Results.Text("starting", statusCode: StatusCodes.Status503ServiceUnavailable));

        return app;
    }
}
