using Couchbox.Launcher.Components;
using Couchbox.Launcher.Focus;
using Microsoft.AspNetCore.DataProtection;
using Couchbox.Launcher.Updates;
using MudBlazor.Services;

// The root half of the updater runs from systemd as this same binary, before
// any web host exists: Couchbox.Launcher --updater now|auto|boot-check
if (args.Length >= 1 && args[0] == "--updater")
{
    return await UpdaterCli.RunAsync(args[1..]);
}

var builder = WebApplication.CreateBuilder(args);

var keyDirectory = Environment.GetEnvironmentVariable("COUCHBOX_KEYS");
if (string.IsNullOrWhiteSpace(keyDirectory) && Directory.Exists("/var/lib/couchbox"))
{
    keyDirectory = "/var/lib/couchbox/keys";
}

if (!string.IsNullOrWhiteSpace(keyDirectory))
{
    Directory.CreateDirectory(keyDirectory);
    builder.Services.AddDataProtection()
        .PersistKeysToFileSystem(new DirectoryInfo(keyDirectory));
}

builder.Services.AddScoped<LauncherNavigation>();
builder.Services.AddSingleton(UpdatePaths.Default);
builder.Services.AddSingleton<IUpdateChecker>(sp => new FeedClient(sp.GetRequiredService<UpdatePaths>()));
builder.Services.AddSingleton<UpdateService>();
builder.Services.AddMudServices();
builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents();

var app = builder.Build();

app.UseAntiforgery();
app.UseStaticFiles();
app.MapStaticAssets();
app.MapGet("/health", () => Results.Json(new { status = "ok" }));
app.MapRazorComponents<App>()
    .AddInteractiveServerRenderMode();

app.Lifetime.ApplicationStarted.Register(() =>
    Console.WriteLine("couchbox-launcher: listening on http://127.0.0.1:8080"));

app.Run();
return 0;
