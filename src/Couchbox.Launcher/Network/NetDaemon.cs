using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;

namespace Couchbox.Launcher.Network;

/// <summary>Turns one request line into one response line. Nothing here logs request contents.</summary>
public sealed class NetDispatcher
{
    private readonly NetCore _core;

    public NetDispatcher(NetCore core) => _core = core;

    public async Task<string> HandleAsync(string line, CancellationToken ct)
    {
        NetRequest? request;
        try
        {
            request = JsonSerializer.Deserialize<NetRequest>(line, NetJson.Options);
        }
        catch (JsonException)
        {
            request = null;
        }

        if (request is null)
        {
            return Serialize(NetResult.Fail(NetCodes.Invalid, "Bad request."));
        }

        try
        {
            return request.Op switch
            {
                "status" => Serialize(await _core.StatusAsync(ct)),
                "scan" => Serialize(await _core.ScanAsync(request.Interface, ct)),
                "connect" => Serialize(await _core.ConnectAsync(request.Interface, request.Ssid, request.Password, ct)),
                "forget" => Serialize(await _core.ForgetAsync(request.Interface, request.Ssid, ct)),
                "set" => Serialize(await _core.SetAsync(request, ct)),
                "confirm" => Serialize(await _core.ConfirmAsync(ct)),
                _ => Serialize(NetResult.Fail(NetCodes.Invalid, "Unknown request.")),
            };
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception e)
        {
            // The message is about our own code, never the request; still keep it to the type.
            Console.Error.WriteLine($"couchbox-net: {request.Op} failed: {e.GetType().Name}");
            return Serialize(NetResult.Fail(NetCodes.Failed, "Something went wrong."));
        }
    }

    private static string Serialize<T>(T value) => JsonSerializer.Serialize(value, NetJson.Options);
}

/// <summary>
/// <c>Couchbox.Launcher --netd [serve|apply]</c>. serve is the long-running root service behind the
/// socket (started by couchbox-netd.socket); apply runs once per boot before systemd-networkd.
/// </summary>
public static class NetdCli
{
    public const int MaxRequestBytes = 4096;

    public static async Task<int> RunAsync(string[] args, NetPaths? paths = null, ICommandRunner? runner = null)
    {
        paths ??= NetPaths.Default;
        var mode = args.Length > 0 ? args[0] : "serve";
        try
        {
            switch (mode)
            {
                case "apply":
                    NetCore.ApplyAtBoot(paths);
                    Console.WriteLine("couchbox-net: connection settings ready");
                    return 0;
                case "serve":
                    using (var stop = new CancellationTokenSource())
                    {
                        using var term = PosixSignalRegistration.Create(PosixSignal.SIGTERM, c =>
                        {
                            c.Cancel = true;
                            stop.Cancel();
                        });
                        await ServeAsync(paths, runner ?? new ProcessRunner(), null, stop.Token);
                    }

                    return 0;
                default:
                    Console.Error.WriteLine("usage: Couchbox.Launcher --netd [serve|apply]");
                    return 2;
            }
        }
        catch (Exception e)
        {
            Console.Error.WriteLine($"couchbox-net: {mode} failed: {e.Message}");
            return 1;
        }
    }

    /// <summary>The listening socket from systemd, or a fresh one that only root can use.</summary>
    public static Socket Listen(NetPaths paths)
    {
        if (Environment.GetEnvironmentVariable("LISTEN_PID") == Environment.ProcessId.ToString()
            && Environment.GetEnvironmentVariable("LISTEN_FDS") == "1")
        {
            return new Socket(new SafeSocketHandle((IntPtr)3, ownsHandle: true));
        }

        Directory.CreateDirectory(paths.SocketDir);
        File.Delete(paths.SocketPath);
        var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        socket.Bind(new UnixDomainSocketEndPoint(paths.SocketPath));
        File.SetUnixFileMode(paths.SocketPath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        socket.Listen(8);
        return socket;
    }

    public static async Task ServeAsync(NetPaths paths, ICommandRunner runner, Socket? listener, CancellationToken stop, NetCore? core = null)
    {
        core ??= new NetCore(runner, paths);
        core.ResumePending();
        listener ??= Listen(paths);
        var dispatcher = new NetDispatcher(core);
        Console.WriteLine("couchbox-net: ready");

        // The revert timer lives here, not in the browser page.
        var ticker = Task.Run(async () =>
        {
            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(2));
            try
            {
                while (await timer.WaitForNextTickAsync(stop))
                {
                    try
                    {
                        await core.TickAsync(stop);
                    }
                    catch (Exception e) when (e is not OperationCanceledException)
                    {
                        Console.Error.WriteLine($"couchbox-net: watch failed: {e.GetType().Name}");
                    }
                }
            }
            catch (OperationCanceledException)
            {
            }
        });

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

    private static async Task ServeClientAsync(Socket client, NetDispatcher dispatcher, CancellationToken stop)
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

    private static async Task<string?> ReadLineAsync(Stream stream, CancellationToken ct)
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
