using System.Diagnostics;
using System.Reflection;
using Couchbox.Core;

var options = new WebApplicationOptions
{
    Args = args,
    ContentRootPath = "/usr/lib/couchbox",
    WebRootPath = "/usr/lib/couchbox/wwwroot",
};

// `dotnet run` during development has no image layout. Fall back to the project directory.
if (!Directory.Exists(options.WebRootPath))
{
    options = new WebApplicationOptions { Args = args };
}

var builder = WebApplication.CreateBuilder(options);
builder.Services.AddSingleton<ForegroundApps>();
builder.Services.AddSingleton<PlexInstaller>();
var app = builder.Build();

app.Use(async (context, next) =>
{
    context.Response.Headers.CacheControl = "no-cache";
    await next();
});
app.UseDefaultFiles();
app.UseStaticFiles();

var version = Assembly.GetExecutingAssembly()
    .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "0.1.0-m1";

app.MapGet("/api/health", () => Results.Json(new { status = "ok", version }));
app.MapPost("/api/home", async (ForegroundApps apps) => Results.Json(await apps.HomeAsync()));
app.MapPost("/api/apps/plex", async (ForegroundApps apps) => Results.Json(await apps.LaunchPlexAsync()));
app.MapPost("/api/apps/plex/web", async (ForegroundApps apps) => Results.Json(await apps.LaunchWebAsync()));
app.MapPost("/api/apps/plex/install", (PlexInstaller installer) =>
{
    installer.Start();
    return Results.Json(installer.Snapshot());
});
app.MapGet("/api/apps/plex/install", (PlexInstaller installer) => Results.Json(installer.Snapshot()));
app.MapGet("/api/diagnostics", async () =>
{
    var (code, text) = await ProcessText.RunAsync("sudo", ["-n", "/usr/lib/couchbox/couchbox-diag"]);
    if (code != 0)
    {
        (code, text) = await ProcessText.RunAsync("/usr/lib/couchbox/couchbox-diag", []);
    }

    return Results.Text(text, "text/plain");
});

Console.WriteLine($"couchbox-core: listening http://127.0.0.1:8080");
app.Run();

internal static class ProcessText
{
    public static async Task<(int Code, string Text)> RunAsync(string file, IReadOnlyList<string> args)
    {
        var psi = new ProcessStartInfo(file)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var arg in args)
        {
            psi.ArgumentList.Add(arg);
        }

        try
        {
            using var process = Process.Start(psi);
            if (process is null)
            {
                return (1, $"{file} did not start");
            }

            var stdout = await process.StandardOutput.ReadToEndAsync();
            var stderr = await process.StandardError.ReadToEndAsync();
            await process.WaitForExitAsync();
            var text = string.IsNullOrWhiteSpace(stderr) ? stdout : stdout + stderr;
            return (process.ExitCode, text);
        }
        catch (Exception ex)
        {
            return (1, ex.Message);
        }
    }
}
