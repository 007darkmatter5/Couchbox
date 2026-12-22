using Couchbox.Launcher.Look;
using Couchbox.Launcher.Remote;
using Microsoft.AspNetCore.DataProtection;
using Couchbox.Launcher.Folders;
using Couchbox.Launcher.Pin;
using Couchbox.Launcher.Updates;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.Hosting;

namespace Couchbox.Launcher.Web;

/// <summary>The same singletons the TV uses. The door reads and changes them; it makes none of its own.</summary>
public sealed record WebShared(PinStore Pin, IFolderClient Folders, UpdateService Updates, FolderChangeNotifier Changes, RemoteMode Remote, LookStore Look, Couchbox.Launcher.Apps.RomsFolderService? Roms = null,
    Couchbox.Launcher.Controls.ControlsStore? Controls = null,
    Couchbox.Launcher.Look.RotationControl? Rotation = null, IReadOnlyList<IWebPart>? Parts = null, IReadOnlyList<WebAbsent>? Absent = null,
    Couchbox.Launcher.Apps.IRebootClient? Reboot = null,
    Couchbox.Launcher.Toast.ToastController? Toasts = null);

/// <summary>
/// The LAN listener: a second, separate web host inside this program, on port 80 (COUCHBOX_WEB_PORT in tests),
/// on every address. The TV's own host stays on 127.0.0.1:8080. Stopping it closes the port.
/// </summary>
public sealed class WebDoor : IWebDoor
{
    private readonly WebShared _shared;
    private WebApplication? _app;

    public WebDoor(WebShared shared) => _shared = shared;

    public async Task<string?> StartAsync(int port, WebSettingsService owner)
    {
        await StopAsync();
        WebApplication? app = null;
        try
        {
            var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { Args = [] });
            // Not the TV's address: this host listens only where it is told below.
            builder.WebHost.UseSetting(WebHostDefaults.ServerUrlsKey, string.Empty);
            builder.WebHost.ConfigureKestrel(options =>
            {
                options.AddServerHeader = false;
                options.Limits.MaxRequestBodySize = WebPages.DefaultBodyLimit;
                options.Limits.KeepAliveTimeout = TimeSpan.FromSeconds(30);
                // 0.0.0.0, and [::] too when this machine has IPv6.
                options.ListenAnyIP(port);
            });
            builder.Logging.SetMinimumLevel(LogLevel.Warning);
            builder.Services.Configure<HostOptions>(o => o.ShutdownTimeout = TimeSpan.FromSeconds(2));
            // The picture upload is the one big form. Buffer it in memory: over the default 64 KB a file would spill to
            // a temp file, which fails when the temp folder is not writable. Only this host, and only the upload can be this big.
            builder.Services.Configure<FormOptions>(o =>
            {
                o.MultipartBodyLengthLimit = WebPages.UploadBodyLimit;
                o.MemoryBufferThreshold = (int)WebPages.UploadBodyLimit;
            });
            builder.Services.AddDataProtection().UseEphemeralDataProtectionProvider();
            builder.Services.AddAntiforgery(o =>
            {
                o.Cookie.Name = "cbx-af";
                o.Cookie.HttpOnly = true;
                o.Cookie.SameSite = SameSiteMode.Strict;
                o.Cookie.SecurePolicy = CookieSecurePolicy.None; // plain HTTP on the home network
                o.FormFieldName = WebPages.AntiforgeryField;
            });

            app = builder.Build();
            WebPages.Map(app, owner, _shared);
            await app.StartAsync();
            _app = app;
            return null;
        }
        catch (Exception e)
        {
            Console.Error.WriteLine($"couchbox-launcher: web settings: could not listen on port {port}: {e.GetType().Name}: {e.Message}");
            if (app is not null)
            {
                try
                {
                    await app.DisposeAsync();
                }
                catch (Exception)
                {
                    // Already failed; nothing more to free.
                }
            }

            return $"The web page could not start. Port {port} may be busy or not allowed.";
        }
    }

    public async Task StopAsync()
    {
        var app = Interlocked.Exchange(ref _app, null);
        if (app is null)
        {
            return;
        }

        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            await app.StopAsync(cts.Token);
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            await app.DisposeAsync();
        }
    }
}
