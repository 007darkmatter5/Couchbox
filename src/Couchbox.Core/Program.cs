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

var version = ImageVersion();

app.MapGet("/api/health", () => Results.Json(new { status = "ok", version = ImageVersion() }));
app.MapPost("/api/home", async (ForegroundApps apps) => Results.Json(await apps.HomeAsync()));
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
    const string latest = "/var/lib/couchbox/diagnostics/latest.txt";
    if (request.Query.ContainsKey("refresh") || !File.Exists(latest))
    {
        using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(40));
        await ProcessText.RunAsync("/usr/lib/couchbox/couchbox-diag", [], cancel.Token);
    }

    if (!File.Exists(latest))
    {
        return Results.Text("The hardware report has not been written yet.", "text/plain");
    }

    return Results.Text(await File.ReadAllTextAsync(latest), "text/plain");
});
app.MapGet("/api/system", () => Results.Json(new { version = ImageVersion() }));
app.MapGet("/api/system/update/check", async () =>
{
    var (code, stdout, stderr) = await ProcessText.RunSplitAsync("/usr/lib/couchbox/couchbox-update", ["check"]);
    if (code != 0 || string.IsNullOrWhiteSpace(stdout))
    {
        var detail = string.IsNullOrWhiteSpace(stderr) ? "The update check failed." : stderr.Trim();
        return Results.Json(new
        {
            current = ImageVersion(),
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
app.Run();

static string ImageVersion()
{
    const string path = "/etc/os-release";
    if (File.Exists(path))
    {
        foreach (var line in File.ReadAllLines(path))
        {
            const string key = "IMAGE_VERSION=";
            if (!line.StartsWith(key, StringComparison.Ordinal))
            {
                continue;
            }

            var value = line[key.Length..].Trim().Trim('"');
            if (value.Length > 0)
            {
                return value;
            }
        }
    }

    return Assembly.GetExecutingAssembly()
        .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
        ?? "0.2.3";
}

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

        return new { state, target, message, log };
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
