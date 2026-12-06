using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Couchbox.Launcher.Network;
using Microsoft.Win32.SafeHandles;

namespace Couchbox.Launcher.Folders;

/// <summary>Turns one request line into one response line. Nothing here logs request contents.</summary>
public sealed class FolderDispatcher
{
    private readonly FolderCore _core;
    private readonly Action<string> _log;

    public FolderDispatcher(FolderCore core, Action<string>? log = null)
    {
        _core = core;
        _log = log ?? (line => Console.Error.WriteLine(line));
    }

    public async Task<string> HandleAsync(string line, CancellationToken ct)
    {
        FolderRequest? request;
        try
        {
            request = JsonSerializer.Deserialize<FolderRequest>(line, FolderJson.Options);
        }
        catch (JsonException)
        {
            request = null;
        }

        if (request is null)
        {
            return Serialize(FolderResult.Fail(FolderCodes.Invalid, "Bad request."));
        }

        try
        {
            return request.Op switch
            {
                "list" => Serialize(_core.List()),
                "status" => Serialize(await _core.StatusAsync(ct)),
                "test" => Serialize(await _core.TestAsync(request, ct)),
                "add" => Serialize(await _core.AddAsync(request, ct)),
                "discover" => Serialize(_core.StartDiscover()),
                "discoverResult" => Serialize(_core.DiscoverResult()),
                "shares" => Serialize(await _core.SharesAsync(request, ct)),
                "browse" => Serialize(await _core.BrowseAsync(request, ct)),
                "setAccess" => Serialize(await _core.SetAccessAsync(request.Id, request.Access, ct)),
                "refresh" => Serialize(_core.RequestRefresh()),
                "remove" => Serialize(await _core.RemoveAsync(request.Id, ct)),
                _ => Serialize(FolderResult.Fail(FolderCodes.Invalid, "Unknown request.")),
            };
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception e)
        {
            // Only the kind of error, never its text: it could be about a path or a sign-in file.
            _log($"couchbox-mounts: {request.Op} failed: {e.GetType().Name}");
            return Serialize(FolderResult.Fail(FolderCodes.Failed, "Something went wrong."));
        }
    }

    private static string Serialize<T>(T value) => JsonSerializer.Serialize(value, FolderJson.Options);
}

/// <summary>
/// <c>Couchbox.Launcher --mountd [serve|apply]</c>. serve is the long-running root service behind the
/// socket (started by couchbox-mountd.socket); apply runs once per boot, after the data partition.
/// </summary>
public static class MountdCli
{
    public const int MaxRequestBytes = 4096;
    public static readonly TimeSpan StatusEvery = TimeSpan.FromSeconds(30);

    public static async Task<int> RunAsync(string[] args, FolderPaths? paths = null, IFolderSystem? system = null)
    {
        paths ??= FolderPaths.Default;
        system ??= new RealFolderSystem();
        var mode = args.Length > 0 ? args[0] : "serve";
        try
        {
            switch (mode)
            {
                case "apply":
                    await new FolderCore(system, paths).ApplyAtBootAsync();
                    // The helper may have looked at the folders before the units existed: ask it to look again now,
                    // rather than leave the TV on "Checking" until its next 30-second turn. Best effort, a few seconds.
                    await new SocketFolderClient(paths).RefreshAsync();
                    Console.WriteLine("couchbox-mounts: network folders ready");
                    return 0;
                case "serve":
                    using (var stop = new CancellationTokenSource())
                    {
                        using var term = PosixSignalRegistration.Create(PosixSignal.SIGTERM, c =>
                        {
                            c.Cancel = true;
                            stop.Cancel();
                        });
                        await ServeAsync(paths, system, null, stop.Token);
                    }

                    return 0;
                default:
                    Console.Error.WriteLine("usage: Couchbox.Launcher --mountd [serve|apply]");
                    return 2;
            }
        }
        catch (Exception e)
        {
            Console.Error.WriteLine($"couchbox-mounts: {mode} failed: {e.GetType().Name}");
            return 1;
        }
    }

    /// <summary>The listening socket from systemd, or a fresh one that only root can use.</summary>
    public static Socket Listen(FolderPaths paths)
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

    public static async Task ServeAsync(FolderPaths paths, IFolderSystem system, Socket? listener, CancellationToken stop, FolderCore? core = null)
    {
        core ??= new FolderCore(system, paths);
        listener ??= Listen(paths);
        var dispatcher = new FolderDispatcher(core);
        Console.WriteLine("couchbox-mounts: ready");

        // The 30-second look at each folder lives here, not in the page, and runs apart from the socket.
        var ticker = Task.Run(() => core.RunStatusLoopAsync(StatusEvery, stop));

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
            await ticker;
        }
    }

    private static async Task ServeClientAsync(Socket client, FolderDispatcher dispatcher, CancellationToken stop)
    {
        try
        {
            using var stream = new NetworkStream(client, ownsSocket: false);
            using var read = CancellationTokenSource.CreateLinkedTokenSource(stop);
            read.CancelAfter(TimeSpan.FromSeconds(10));
            var line = await ReadLineAsync(stream, read.Token);
            if (line is null)
            {
                return;
            }

            var response = await dispatcher.HandleAsync(line, stop);
            await stream.WriteAsync(Encoding.UTF8.GetBytes(response + "\n"), stop);
        }
        catch (Exception e) when (e is IOException or SocketException or OperationCanceledException or ObjectDisposedException)
        {
        }
    }

    public static async Task<string?> ReadLineAsync(Stream stream, CancellationToken ct)
    {
        var buffer = new byte[MaxRequestBytes];
        var length = 0;
        var one = new byte[1];
        while (length < buffer.Length)
        {
            if (await stream.ReadAsync(one, ct) == 0)
            {
                break;
            }

            if (one[0] == (byte)'\n')
            {
                return Encoding.UTF8.GetString(buffer, 0, length);
            }

            buffer[length++] = one[0];
        }

        return length > 0 && length < buffer.Length ? Encoding.UTF8.GetString(buffer, 0, length) : null;
    }
}
