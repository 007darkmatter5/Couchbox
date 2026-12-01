using Couchbox.Launcher.Components;
using Couchbox.Launcher.Focus;
using Microsoft.AspNetCore.DataProtection;
using MudBlazor.Services;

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
