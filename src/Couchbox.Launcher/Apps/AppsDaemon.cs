using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Couchbox.Launcher.Folders;
using Microsoft.Win32.SafeHandles;

namespace Couchbox.Launcher.Apps;

/// <summary>
/// Turns one request line into one response line. It knows status, install and remove (only for an id in the
/// list in use, never a path, URL or command from the client), and "refresh" and "catalog" for the Store list.
/// </summary>
public sealed class AppsDispatcher
{
    private readonly AppsCore _core;
    private readonly StoreFeedService? _feed;
    private readonly Action<string> _log;

    public AppsDispatcher(AppsCore core, Action<string>? log = null, StoreFeedService? feed = null)
    {
        _core = core;
        _feed = feed;
        _log = log ?? (line => Console.Error.WriteLine(line));
    }

    public async Task<string> HandleAsync(string line, CancellationToken ct)
    {
        AppsRequest? request;
        try
        {
            request = JsonSerializer.Deserialize<AppsRequest>(line, AppsJson.Options);
        }
        catch (JsonException)
        {
            request = null;
        }

        if (request is null)
        {
            return Serialize(AppsResult.Fail(AppsCodes.Invalid, "Bad request."));
        }

        try
        {
            return request.Op switch
            {
                "status" => Serialize(_core.GetStatus()),
                "install" => Serialize(await _core.StartInstallAsync(request.Id, ct, request.ScreensOnly, request.Channel)),
                "return-to-stable" => Serialize(_core.StartReturnToStable(request.Id)),
                "beta-switch" => Serialize(_core.SetIncludeBeta(request.On)),
                "remove" => Serialize(_core.StartRemove(request.Id)),
                "restart-launcher" => Serialize(_core.RestartLauncher()),
                "reboot" => Serialize(_core.RebootBox()),
                "ts-status" => Serialize(AppsResult.WithTailscale(await _core.Tailscale.StatusAsync())),
                "ts-signin" => Serialize(await _core.Tailscale.SignInAsync()),
                "ts-cancel" => Serialize(await _core.Tailscale.CancelSignInAsync()),
                "ts-on" => Serialize(await _core.Tailscale.SetOnAsync(true)),
                "ts-off" => Serialize(await _core.Tailscale.SetOnAsync(false)),
                "ts-signout" => Serialize(await _core.Tailscale.SignOutAsync()),
                "ts-webdoor-on" => Serialize(await _core.Tailscale.SetWebDoorAsync(true)),
                "ts-webdoor-off" => Serialize(await _core.Tailscale.SetWebDoorAsync(false)),
                "refresh" when _feed is not null => Serialize(AppsResult.WithFeed(_feed.Request())),
                "catalog" when _feed is not null => Serialize(AppsResult.WithFeed(_feed.Info())),
                _ => Serialize(AppsResult.Fail(AppsCodes.Invalid, "Unknown request.")),
            };
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception e)
        {
            _log($"couchbox-apps: {request.Op} failed: {e.GetType().Name}");
            return Serialize(AppsResult.Fail(AppsCodes.Failed, "Something went wrong."));
        }
    }

    private static string Serialize<T>(T value) => JsonSerializer.Serialize(value, AppsJson.Options);
}

/// <summary>
/// <c>Couchbox.Launcher --appsd serve</c>: the long-running root service behind
/// /run/couchbox-apps/apps.sock (started by couchbox-appsd.socket). One JSON line in, one out.
/// </summary>
public static class AppsdCli
{
    public static async Task<int> RunAsync(string[] args, AppsPaths? paths = null, IAppsSystem? system = null)
    {
        paths ??= AppsPaths.Default;
        system ??= new RealAppsSystem(paths);
        var mode = args.Length > 0 ? args[0] : "serve";
        try
        {
            if (mode == "boot")
            {
                // Start the installed system apps again after a boot (see couchbox-system-apps.service). Never fails the boot.
                await new AppsCore(system, paths).BootSystemAppsAsync();
                return 0;
            }

            if (mode != "serve")
            {
                Console.Error.WriteLine("usage: Couchbox.Launcher --appsd serve|boot");
                return 2;
            }

            using var stop = new CancellationTokenSource();
            using var term = PosixSignalRegistration.Create(PosixSignal.SIGTERM, c =>
            {
                c.Cancel = true;
                stop.Cancel();
            });
            await ServeAsync(paths, system, null, stop.Token);
            return 0;
        }
        catch (Exception e)
        {
            Console.Error.WriteLine($"couchbox-apps: {mode} failed: {e.GetType().Name}");
            return 1;
        }
    }

    /// <summary>The listening socket from systemd, or a fresh one that only root can use.</summary>
    public static Socket Listen(AppsPaths paths)
    {
        if (Environment.GetEnvironmentVariable("LISTEN_PID") == Environment.ProcessId.ToString()
            && Environment.GetEnvironmentVariable("LISTEN_FDS") == "1")
        {
            return new Socket(new SafeSocketHandle((IntPtr)3, ownsHandle: true));
        }

        Directory.CreateDirectory(paths.RunDir);
        File.Delete(paths.SocketPath);
        var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        socket.Bind(new UnixDomainSocketEndPoint(paths.SocketPath));
        File.SetUnixFileMode(paths.SocketPath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        socket.Listen(8);
        return socket;
    }

    public static async Task ServeAsync(AppsPaths paths, IAppsSystem system, Socket? listener, CancellationToken stop, AppsCore? core = null, StoreFeedService? feed = null)
    {
        core ??= new AppsCore(system, paths);
        feed ??= new StoreFeedService(paths, new RealStoreFeedHttp());
        // Whatever a job that was cut short (a power cut, a crash) left behind in staging goes now.
        core.SweepStaging();
        listener ??= Listen(paths);
        var dispatcher = new AppsDispatcher(core, null, feed);
        Console.WriteLine("couchbox-apps: ready");

        using var slots = new SemaphoreSlim(8);
        try
        {
            while (!stop.IsCancellationRequested)
            {
                var client = await listener.AcceptAsync(stop);
                if (!await slots.WaitAsync(0, stop))
                {
                    client.Dispose();
                    continue;
                }

                _ = Task.Run(async () =>
                {
                    try
                    {
                        await ServeClientAsync(client, dispatcher, stop);
                    }
                    finally
                    {
                        client.Dispose();
                        slots.Release();
                    }
                });
            }
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            listener.Dispose();
        }
    }

    private static async Task ServeClientAsync(Socket client, AppsDispatcher dispatcher, CancellationToken stop)
    {
        try
        {
            using var stream = new NetworkStream(client, ownsSocket: false);
            using var read = CancellationTokenSource.CreateLinkedTokenSource(stop);
            read.CancelAfter(TimeSpan.FromSeconds(10));
            var line = await MountdCli.ReadLineAsync(stream, read.Token);
            if (line is null)
            {
                return;
            }

            // The preflight (the network look) can take a few seconds, so the answer gets its own limit.
            var response = await dispatcher.HandleAsync(line, stop);
            await stream.WriteAsync(Encoding.UTF8.GetBytes(response + "\n"), stop);
        }
        catch (Exception e) when (e is IOException or SocketException or OperationCanceledException or ObjectDisposedException)
        {
        }
    }
}
