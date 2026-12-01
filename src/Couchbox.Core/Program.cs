using System.Diagnostics;
using Couchbox.Core;
using Couchbox.Games;
using Couchbox.Launcher.Components;
using Couchbox.Launcher.Hosting;
using Microsoft.AspNetCore.DataProtection;
using Couchbox.Launcher.Settings;
using Couchbox.Launcher.Themes;
using MudBlazor.Services;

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
builder.Services.AddSingleton<LauncherChoice>();
builder.Services.AddSingleton<ThemeChoice>();
builder.Services.AddSingleton<IThemeCatalog, ThemeCatalog>();
builder.Services.AddSingleton<InputActionQueue>();
builder.Services.AddHttpClient<ArtFetcher>();
builder.Services.AddSingleton<ILauncherHost, CoreLauncherHost>();
builder.Services.AddMudServices();
builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents();
// A half-written key from a power cut must not stop the page from rendering.
var keyDirectory = DataProtectionKeys.Directory();
Directory.CreateDirectory(keyDirectory);
var droppedKeys = DataProtectionKeys.DropBroken(keyDirectory);
if (droppedKeys > 0)
{
    Console.WriteLine("couchbox-core: dropped " + droppedKeys + " broken data-protection key(s)");
}

builder.Services.AddDataProtection();
builder.Services.Configure<Microsoft.AspNetCore.DataProtection.KeyManagement.KeyManagementOptions>(options =>
{
    options.XmlRepository = new DurableKeyRepository(keyDirectory);
});
var app = builder.Build();

app.Use(async (context, next) =>
{
    context.Response.Headers.CacheControl = "no-cache";
    await next();
});
var launcherChoice = app.Services.GetRequiredService<LauncherChoice>();
launcherChoice.MigrateClassicOnce();
app.Use(async (context, next) =>
{
    if ((HttpMethods.IsGet(context.Request.Method) || HttpMethods.IsHead(context.Request.Method)) && context.Request.Path == "/")
    {
        var target = launcherChoice.Read() == LauncherChoice.Classic
            ? "/classic/index.html"
            : "/launcher";
        context.Response.Redirect(target);
        return;
    }

    await next();
});
app.UseDefaultFiles();
app.UseStaticFiles();
app.UseAntiforgery();

var version = ImageInfo.Version();

app.MapGet("/api/health", () => Results.Json(new { status = "ok", version = ImageInfo.Version() }));
app.MapGet("/api/games/{id}/art", (string id) =>
{
    var db = Environment.GetEnvironmentVariable("COUCHBOX_GAMES_DB");
    var root = string.IsNullOrWhiteSpace(db)
        ? "/var/lib/couchbox/games"
        : Path.GetDirectoryName(db) ?? "/var/lib/couchbox/games";
    var path = ArtFetcher.ArtPath(Path.Combine(root, "art"), id);
    return File.Exists(path) ? Results.File(path, "image/png") : Results.NotFound();
});
app.MapPost("/api/home", async (ForegroundApps apps) => Results.Json(await apps.HomeAsync()));
app.MapPost("/api/input/action", (InputActionQueue queue, InputActionBody body) =>
{
    if (!string.IsNullOrWhiteSpace(body.Action))
    {
        queue.Enqueue(body.Source, body.Action);
    }

    return Results.Json(new { ok = true });
});
app.MapGet("/api/input/action", (InputActionQueue queue) => Results.Json(queue.Drain()));
app.MapGet("/api/input/pending", (InputActionQueue queue) =>
    Results.Json(new { pending = queue.Pending, consumed = queue.Consumed }));
app.MapPost("/api/apps/plex", async (ForegroundApps apps) => Results.Json(await apps.LaunchPlexAsync()));
app.MapPost("/api/apps/plex/web", async (ForegroundApps apps) => Results.Json(await apps.LaunchWebAsync()));
app.MapPost("/api/apps/plex/install", (PlexInstaller installer) =>
{
    installer.Start();
    return Results.Json(installer.Snapshot());
});
app.MapGet("/api/apps/plex/install", (PlexInstaller installer) => Results.Json(installer.Snapshot()));
app.MapGet("/api/diagnostics", async (HttpRequest request) =>
{
    // The boot service already writes this file. Re-running the collector through
    // sudo blocks the page: on a box with no DNS, sudo's name lookup never
    // finishes, so the UI stays on "Collecting" even though the file is there.
    var refresh = request.Query.ContainsKey("refresh");
    return Results.Text(await DiagnosticsReport.ReadAsync(refresh), "text/plain");
});
app.MapGet("/api/settings/launcher", (LauncherChoice choice) =>
    Results.Json(new { launcher = choice.Read() }));
app.MapPost("/api/settings/launcher", (LauncherChoice choice, LauncherRequest body) =>
{
    choice.Write(body.Launcher);
    return Results.Json(new { launcher = choice.Read() });
});
app.MapGet("/api/system", () => Results.Json(new { version = ImageInfo.Version() }));
app.MapGet("/api/system/update/check", async () =>
{
    var (code, stdout, stderr) = await ProcessText.RunSplitAsync("/usr/lib/couchbox/couchbox-update", ["check"]);
    if (code != 0 || string.IsNullOrWhiteSpace(stdout))
    {
        var detail = string.IsNullOrWhiteSpace(stderr) ? "The update check failed." : stderr.Trim();
        return Results.Json(new
        {
            current = ImageInfo.Version(),
            available = (string?)null,
            url = (string?)null,
            message = detail,
        });
    }

    return Results.Text(stdout, "application/json");
});
app.MapGet("/api/system/update", () => Results.Json(UpdateStatus.Read()));
app.MapPost("/api/system/update", () =>
{
    _ = Process.Start(new ProcessStartInfo
    {
        FileName = "sudo",
        ArgumentList = { "-n", "/usr/lib/couchbox/couchbox-update", "apply" },
        UseShellExecute = false,
    });
    return Results.Json(new { started = true });
});
app.MapPost("/api/system/reboot", () =>
{
    _ = Process.Start(new ProcessStartInfo
    {
        FileName = "sudo",
        ArgumentList = { "-n", "/usr/lib/couchbox/couchbox-update", "reboot" },
        UseShellExecute = false,
    });
    return Results.Json(new { rebooting = true });
});
app.MapPost("/api/boot/good", async () =>
{
    if (File.Exists("/usr/lib/couchbox/fail-health"))
    {
        Console.WriteLine("couchbox-core: health check failed; not blessing this boot");
        return Results.Json(new { blessed = false });
    }

    var (code, _, stderr) = await ProcessText.RunSplitAsync(
        "sudo",
        ["-n", "/usr/lib/couchbox/couchbox-update", "bless"]);
    Console.WriteLine(code == 0
        ? "couchbox-core: boot marked good"
        : $"couchbox-core: bless failed {stderr}".Trim());
    return Results.Json(new { blessed = code == 0 });
});

Console.WriteLine($"couchbox-core: version {version}");
Console.WriteLine("couchbox-core: listening http://127.0.0.1:8080");
Console.Out.Flush();
app.MapRazorComponents<App>()
    .AddInteractiveServerRenderMode();
app.Run();

internal sealed record LauncherRequest(string? Launcher);

internal sealed record InputActionBody(string? Action, string? Source);

internal static class UpdateStatus
{
    public static object Read()
    {
        var state = "idle";
        var target = "";
        var message = "";
        const string path = "/run/couchbox/update.state";
        if (File.Exists(path))
        {
            foreach (var line in File.ReadAllLines(path))
            {
                var split = line.Split('=', 2);
                if (split.Length != 2)
                {
                    continue;
                }

                switch (split[0])
                {
                    case "state":
                        state = split[1];
                        break;
                    case "target":
                        target = split[1];
                        break;
                    case "message":
                        message = split[1];
                        break;
                }
            }
        }

        var log = "";
        const string logPath = "/var/lib/couchbox/update.log";
        if (File.Exists(logPath))
        {
            var lines = File.ReadAllLines(logPath);
            log = string.Join('\n', lines.TakeLast(40));
        }

        var phase = "";
        var written = "0";
        var total = "0";
        const string progressPath = "/run/couchbox/update.progress";
        if (File.Exists(progressPath))
        {
            foreach (var line in File.ReadAllLines(progressPath))
            {
                var split = line.Split('=', 2);
                if (split.Length != 2)
                {
                    continue;
                }

                switch (split[0])
                {
                    case "phase":
                        phase = split[1];
                        break;
                    case "written":
                        written = split[1];
                        break;
                    case "total":
                        total = split[1];
                        break;
                }
            }
        }

        return new { state, target, message, log, phase, written, total };
    }
}

internal static class ProcessText
{
    public static Task<(int Code, string Text)> RunAsync(string file, IReadOnlyList<string> args) =>
        RunAsync(file, args, CancellationToken.None);

    public static async Task<(int Code, string Text)> RunAsync(
        string file,
        IReadOnlyList<string> args,
        CancellationToken cancel)
    {
        var (code, stdout, stderr) = await RunSplitAsync(file, args, cancel);
        var text = string.IsNullOrWhiteSpace(stderr) ? stdout : stdout + stderr;
        return (code, text);
    }

    public static Task<(int Code, string Stdout, string Stderr)> RunSplitAsync(string file, IReadOnlyList<string> args) =>
        RunSplitAsync(file, args, CancellationToken.None);

    public static async Task<(int Code, string Stdout, string Stderr)> RunSplitAsync(
        string file,
        IReadOnlyList<string> args,
        CancellationToken cancel)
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
                return (1, "", $"{file} did not start");
            }

            var stdoutTask = process.StandardOutput.ReadToEndAsync(cancel);
            var stderrTask = process.StandardError.ReadToEndAsync(cancel);
            try
            {
                await process.WaitForExitAsync(cancel);
            }
            catch (OperationCanceledException)
            {
                try
                {
                    process.Kill(entireProcessTree: true);
                }
                catch (Exception)
                {
                    // The process already exited.
                }

                return (124, "", "timed out");
            }

            return (process.ExitCode, await stdoutTask, await stderrTask);
        }
        catch (Exception ex)
        {
            return (1, "", ex.Message);
        }
    }
}
