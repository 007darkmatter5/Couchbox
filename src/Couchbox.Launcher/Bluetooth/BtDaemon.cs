using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Couchbox.Launcher.Bluetooth;

/// <summary>Where the helper listens. Tests point <see cref="RunDir"/> at a temporary folder.</summary>
public sealed class BtPaths
{
    public static BtPaths Default { get; } = new();

    public string RunDir { get; init; } = "/run/couchbox-bt";

    public string SocketPath => Path.Combine(RunDir, "bt.sock");
}

/// <summary>
/// <c>Couchbox.Launcher --btd serve</c>: the long-running root service behind /run/couchbox-bt/bt.sock (started by
/// couchbox-btd.socket). At start and on SIGTERM it leaves the radio ON and pairing mode OFF, so nothing stays
/// discoverable because the helper died or was stopped.
/// </summary>
public static class BtdCli
{
    public const int MaxRequestBytes = 4096;
    public static readonly TimeSpan ShutdownBudget = TimeSpan.FromSeconds(5);

    public static async Task<int> RunAsync(string[] args, BtPaths? paths = null, IBtAdapter? adapter = null)
    {
        paths ??= BtPaths.Default;
        var mode = args.Length > 0 ? args[0] : "serve";
        try
        {
            switch (mode)
            {
                case "serve":
                    using (var stop = new CancellationTokenSource())
                    {
                        using var term = PosixSignalRegistration.Create(PosixSignal.SIGTERM, c =>
                        {
                            c.Cancel = true;
                            stop.Cancel();
                        });
                        var real = adapter is null ? new BluezAdapter() : null;
                        var core = new BluetoothCore(adapter ?? real!);
                        if (real is not null)
                        {
                            // bluetoothd restarted: it forgot our pairing mode, so turn it off again.
                            real.Restarted += () => _ = Task.Run(() => SafeAsync(() => core.RadioRestartedAsync(stop.Token)));
                        }

                        try
                        {
                            await ServeAsync(paths, core, null, stop.Token);
                        }
                        finally
                        {
                            real?.Dispose();
                        }
                    }

                    return 0;
                default:
                    Console.Error.WriteLine("usage: Couchbox.Launcher --btd serve");
                    return 2;
            }
        }
        catch (Exception e)
        {
            Console.Error.WriteLine($"couchbox-bt: {mode} failed: {e.GetType().Name}");
            return 1;
        }
    }

    /// <summary>The listening socket from systemd, or a fresh one that only root can use.</summary>
    public static Socket Listen(BtPaths paths)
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

    public static async Task ServeAsync(BtPaths paths, BluetoothCore core, Socket? listener, CancellationToken stop)
    {
        listener ??= Listen(paths);
        var dispatcher = new BtDispatcher(core);
        Console.WriteLine("couchbox-bt: ready");

        // Boot (radio on, pairing mode off), then the once-a-second tick that enforces the 120 s and the poll drop.
        var ticker = Task.Run(() => core.RunAsync(stop));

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

            // Stopping must never leave the box discoverable.
            using var budget = new CancellationTokenSource(ShutdownBudget);
            await SafeAsync(() => core.ShutdownAsync(budget.Token));
        }
    }

    private static async Task SafeAsync(Func<Task> action)
    {
        try
        {
            await action();
        }
        catch (Exception e)
        {
            Console.Error.WriteLine($"couchbox-bt: step failed: {e.GetType().Name}");
        }
    }

    private static async Task ServeClientAsync(Socket client, BtDispatcher dispatcher, CancellationToken stop)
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

    /// <summary>One line of at most <see cref="MaxRequestBytes"/> bytes; null when it is longer or empty.</summary>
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
