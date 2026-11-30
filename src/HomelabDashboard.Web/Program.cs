using Microsoft.AspNetCore.DataProtection;
using System.Text.Json.Serialization;
using HomelabDashboard.Core;
using HomelabDashboard.Web;
using HomelabDashboard.Web.Components;

// Container health check: `dotnet HomelabDashboard.Web.dll --healthcheck` asks the running app for /healthz.
// The runtime image has no curl or shell, so the app checks itself.
if (args.Contains("--healthcheck"))
{
    return await HealthCheckCommand.RunAsync();
}

var builder = WebApplication.CreateBuilder(args);

// Site-specific settings (addresses of this homelab) live in a JSON file outside the image.
// Environment variables are added again afterwards so secrets passed that way still win.
// The path is made absolute because the default file provider refuses paths outside the content root.
var siteConfig = Path.GetFullPath(
    builder.Configuration["HOMELAB_CONFIG"] ?? "/config/homelab.json",
    builder.Environment.ContentRootPath);
builder.Configuration.AddJsonFile(siteConfig, optional: true, reloadOnChange: false);
builder.Configuration.AddEnvironmentVariables();

builder.Services.AddRazorComponents().AddInteractiveServerComponents();
builder.Services.AddHomelabProbes(builder.Configuration);

// Blazor's circuit and antiforgery keys. In the container the filesystem is read-only, so keys go
// to a small volume; otherwise every restart would drop open browser tabs' connections.
if (builder.Configuration["DATAPROTECTION_KEYS_PATH"] is { Length: > 0 } keysPath)
{
    builder.Services.AddDataProtection().PersistKeysToFileSystem(new DirectoryInfo(keysPath));
}
builder.Services.ConfigureHttpJsonOptions(o =>
{
    o.SerializerOptions.Converters.Add(new JsonStringEnumConverter());
    o.SerializerOptions.WriteIndented = true;
});

var app = builder.Build();

if (!File.Exists(siteConfig))
{
    app.Logger.LogWarning("Site config {Path} not found: only probes configured by environment variables will run", siteConfig);
}

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error", createScopeForErrors: true);
}

// Served over plain HTTP on the LAN and VPN only (no HTTPS redirect or HSTS), so the
// headers that matter are the ones that stop other sites framing or sniffing the page.
app.Use(async (context, next) =>
{
    var headers = context.Response.Headers;
    headers.XContentTypeOptions = "nosniff";
    headers.XFrameOptions = "DENY";
    headers["Referrer-Policy"] = "no-referrer";
    await next();
});

app.UseStatusCodePagesWithReExecute("/not-found", createScopeForStatusCodePages: true);
app.UseAntiforgery();

app.MapStaticAssets();
app.MapStatusApi();
app.MapMetrics();
app.MapRazorComponents<App>().AddInteractiveServerRenderMode();

app.Run();
return 0;

/// <summary>Exposed for WebApplicationFactory in the tests.</summary>
public partial class Program;
