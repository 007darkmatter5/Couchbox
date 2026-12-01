using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Couchbox.Games;

namespace Couchbox.Core;

public sealed class ForegroundApps
{
    private readonly object _gate = new();
    private Process? _process;
    private string _mode = "none";
    private string? _stateDir;
    private int _playReturned;
    private int _coreReady;
    private readonly RetroArchPlan.StateLoadWatch _loads = new();
    private readonly string _failuresPath = "/var/lib/couchbox/plex-htpc-failures";

    public async Task<object> HomeAsync()
    {
        Process? process;
        string mode;
        lock (_gate)
        {
            process = _process;
            mode = _mode;
            _process = null;
            _mode = "none";
        }

        if (mode == "htpc")
        {
            ProcessTextQuiet("flatpak", "kill", "tv.plex.PlexHTPC");
        }

        if (mode == "retroarch")
        {
            if (process is not null && !process.HasExited)
            {
                await AskRetroArchToSaveAndQuit(process, _stateDir);
            }

            lock (_gate)
            {
                _playReturned = 1;
            }
        }

        WriteForeground("none");

        if (process is null || process.HasExited)
        {
            return new { closed = false };
        }

        await KillTreeAsync(process);
        Console.WriteLine("couchbox-core: home closed the foreground app");
        return new { closed = true };
    }

    public async Task<object> LaunchPlexAsync()
    {
        if (FailureCount() >= 2)
        {
            var web = await LaunchWebAsync();
            return new
            {
                mode = "web",
                message = "Plex HTPC closed immediately twice. Opening Plex Web instead.",
                web,
            };
        }

        if (!await HtpcInstalledAsync())
        {
            return new
            {
                mode = "needs-install",
                message = "Plex HTPC is not installed yet. Download it, or open Plex Web.",
            };
        }

        var launched = await StartTrackedAsync(
            "htpc",
            "/usr/bin/flatpak",
            ["run", "--system", "--socket=wayland", "--socket=pulseaudio", "tv.plex.PlexHTPC"]);
        if (launched)
        {
            Console.WriteLine("couchbox-core: launch plex mode=htpc");
            WatchEarlyExit();
            return new { mode = "htpc", message = "Opening Plex HTPC." };
        }

        return await LaunchWebAsync();
    }

    public async Task<object> LaunchWebAsync()
    {
        var url = "https://app.plex.tv/desktop";
        var args = new List<string>
        {
            "--ozone-platform=wayland",
            "--app=" + url,
            "--start-fullscreen",
            "--no-first-run",
            "--no-default-browser-check",
            "--disable-translate",
            "--disable-features=Translate,DisableLoadExtensionCommandLineSwitch",
            "--user-data-dir=/var/lib/couchbox/chromium-plex",
            "--disable-dev-shm-usage",
            "--load-extension=/usr/lib/couchbox/home-button",
            "--disable-extensions-except=/usr/lib/couchbox/home-button",
            url,
        };
        if (File.Exists("/run/couchbox/chromium-no-sandbox"))
        {
            args.Insert(0, "--no-sandbox");
        }

        var launched = await StartTrackedAsync("web", "/usr/bin/chromium", args);
        Console.WriteLine(launched
            ? "couchbox-core: launch plex mode=web"
            : "couchbox-core: launch plex mode=web failed");
        return new
        {
            mode = launched ? "web" : "error",
            message = launched
                ? "Opening Plex Web."
                : "Plex Web did not start. The diagnostics report has the details.",
        };
    }

    public bool TakePlayReturned()
    {
        lock (_gate)
        {
            if (_playReturned == 0)
            {
                return false;
            }

            _playReturned = 0;
            return true;
        }
    }

    public async Task<bool> LaunchRetroArchAsync(string file, IReadOnlyList<string> args, string stateDirectory, string stdinPrelude)
    {
        lock (_gate)
        {
            _stateDir = stateDirectory;
        }

        Interlocked.Exchange(ref _coreReady, 0);
        _loads.Reset();
        ResumeMissed = false;
        var started = await StartTrackedAsync("retroarch", file, args, redirectInput: true);
        if (!started)
        {
            return false;
        }

        Process? process;
        lock (_gate)
        {
            process = _process;
        }

        WriteForeground("retroarch");
        if (process is not null && stdinPrelude.Length > 0)
        {
            await LoadWhenCoreIsReady(process, stdinPrelude);
        }

        if (process is not null)
        {
            RememberState(process);
            KeepStateDurable(process);
        }

        return true;
    }

    private void RememberState(Process process)
    {
        _ = Task.Run(async () =>
        {
            try
            {
                while (!process.HasExited)
                {
                    await Task.Delay(TimeSpan.FromSeconds(30));
                    if (process.HasExited)
                    {
                        return;
                    }

                    lock (_gate)
                    {
                        if (!ReferenceEquals(_process, process) || _mode != "retroarch")
                        {
                            return;
                        }
                    }

                    // A pad unplug can segfault RetroArch. A recent state is the recovery.
                    SendRetroArch(process, RetroArchPlan.SaveCommand, quiet: true);
                }
            }
            catch (Exception ex) when (ex is OperationCanceledException or InvalidOperationException)
            {
            }
        });
    }

    private void KeepStateDurable(Process process)
    {
        _ = Task.Run(async () =>
        {
            string? dir;
            lock (_gate)
            {
                dir = _stateDir;
            }

            if (string.IsNullOrEmpty(dir))
            {
                return;
            }

            long pendingSize = -1;
            var pendingWrite = DateTime.MinValue;
            var pendingSince = DateTimeOffset.MinValue;
            long sealedSize = -1;
            var sealedWrite = DateTime.MinValue;
            try
            {
                while (!process.HasExited)
                {
                    await Task.Delay(TimeSpan.FromMilliseconds(400));
                    var path = RetroArchPlan.StateFile(dir);
                    if (!File.Exists(path))
                    {
                        continue;
                    }

                    var info = new FileInfo(path);
                    if (info.Length <= 0)
                    {
                        pendingSize = -1;
                        continue;
                    }

                    if (info.Length != pendingSize || info.LastWriteTimeUtc != pendingWrite)
                    {
                        pendingSize = info.Length;
                        pendingWrite = info.LastWriteTimeUtc;
                        pendingSince = DateTimeOffset.UtcNow;
                        continue;
                    }

                    if (DateTimeOffset.UtcNow - pendingSince < TimeSpan.FromMilliseconds(300))
                    {
                        continue;
                    }

                    if (pendingSize == sealedSize && pendingWrite == sealedWrite)
                    {
                        continue;
                    }

                    RetroArchPlan.SealState(dir);
                    sealedSize = pendingSize;
                    sealedWrite = pendingWrite;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or OperationCanceledException)
            {
            }
        });
    }

    private async Task LoadWhenCoreIsReady(Process process, string loadCommand)
    {
        // Never send GET_STATUS. RetroArch 1.20 segfaults on that UDP command.
        string? stateDir;
        lock (_gate)
        {
            stateDir = _stateDir;
        }

        var deadline = DateTimeOffset.UtcNow + RetroArchPlan.ResumeWait;
        var sentAt = DateTimeOffset.MinValue;
        DateTimeOffset? loadedAt = null;
        var triedGood = false;
        while (DateTimeOffset.UtcNow < deadline && !process.HasExited)
        {
            if (_loads.Failed)
            {
                if (!triedGood && stateDir is not null && RetroArchPlan.ReplaceWithGoodCopy(stateDir))
                {
                    triedGood = true;
                    _loads.Reset();
                    loadedAt = null;
                    SendRetroArch(process, loadCommand, quiet: true);
                    sentAt = DateTimeOffset.UtcNow;
                }
                else
                {
                    AnnounceResumeMissed(process);
                    return;
                }
            }
            else if (_loads.Loaded)
            {
                // "Failed to load state" is the next log line after a bad file.
                loadedAt ??= DateTimeOffset.UtcNow;
                if (DateTimeOffset.UtcNow - loadedAt >= TimeSpan.FromMilliseconds(800))
                {
                    Console.WriteLine("couchbox-core: retroarch load sent");
                    return;
                }
            }
            else
            {
                loadedAt = null;
                var ready = Volatile.Read(ref _coreReady) == 1;
                var now = DateTimeOffset.UtcNow;
                if (ready && now - sentAt >= TimeSpan.FromSeconds(3))
                {
                    SendRetroArch(process, loadCommand, quiet: true);
                    sentAt = now;
                }
            }

            await Task.Delay(TimeSpan.FromMilliseconds(250));
        }

        if (_loads.Loaded && !_loads.Failed)
        {
            Console.WriteLine("couchbox-core: retroarch load sent");
            return;
        }

        AnnounceResumeMissed(process);
    }

    private void AnnounceResumeMissed(Process process)
    {
        ResumeMissed = true;
        Console.WriteLine("couchbox-core: retroarch load was not accepted");
        CoverFailedLoad(process);
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(1));
            }
            catch (OperationCanceledException)
            {
                return;
            }

            if (ResumeMissed)
            {
                CoverFailedLoad(process);
            }
        });
    }

    private static void CoverFailedLoad(Process process)
    {
        try
        {
            if (process.HasExited)
            {
                return;
            }
        }
        catch (InvalidOperationException)
        {
            return;
        }

        SendRetroArch(process, RetroArchPlan.ShowResumeMissed, quiet: true);
    }

    public bool ResumeMissed { get; private set; }

    private void WatchForegroundExit(Process? process)
    {
        if (process is null)
        {
            return;
        }

        process.EnableRaisingEvents = true;
        process.Exited += (_, _) =>
        {
            lock (_gate)
            {
                if (!ReferenceEquals(_process, process))
                {
                    return;
                }

                _process = null;
                _mode = "none";
            }

            WriteForeground("none");
            Console.WriteLine("couchbox-core: foreground exited");
        };
    }

    private static async Task AskRetroArchToSaveAndQuit(Process process, string? stateDir)
    {
        var baseline = RetroArchPlan.CaptureState(stateDir);
        var saved = false;
        var deadline = DateTimeOffset.UtcNow.AddSeconds(8);
        while (DateTimeOffset.UtcNow < deadline && !saved && !process.HasExited)
        {
            SendRetroArch(process, RetroArchPlan.SaveCommand);
            var slice = deadline - DateTimeOffset.UtcNow;
            if (slice <= TimeSpan.Zero)
            {
                break;
            }

            saved = await RetroArchPlan.WaitForSettledState(
                stateDir,
                baseline,
                slice < TimeSpan.FromSeconds(1) ? slice : TimeSpan.FromSeconds(1),
                TimeSpan.FromMilliseconds(300));
        }
        Console.WriteLine(saved
            ? "couchbox-core: retroarch state saved"
            : "couchbox-core: retroarch state was not written");
        if (saved && stateDir is not null)
        {
            try
            {
                RetroArchPlan.SealState(stateDir);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }

        SendRetroArch(process, RetroArchPlan.QuitCommand);
        await Task.Delay(TimeSpan.FromMilliseconds(400));
        if (!process.HasExited)
        {
            // quit_press_twice asks for a second QUIT. Send it only while the process is still there.
            SendRetroArch(process, RetroArchPlan.QuitCommand);
        }
        try
        {
            using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            await process.WaitForExitAsync(cancel.Token);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            Console.WriteLine($"couchbox-core: retroarch quit failed: {ex.Message}");
        }
    }

    private void PumpRetroArchLog(Process process, StreamReader reader)
    {
        try
        {
            while (reader.ReadLine() is { } line)
            {
                if (RetroArchPlan.CoreReadyLine(line))
                {
                    Interlocked.Exchange(ref _coreReady, 1);
                }

                _loads.Note(line);
                if (ResumeMissed && RetroArchPlan.LoadedStateOsd(line))
                {
                    CoverFailedLoad(process);
                }

                if (line.Contains("command", StringComparison.OrdinalIgnoreCase) || line.Contains("state", StringComparison.OrdinalIgnoreCase) || line.Contains("error", StringComparison.OrdinalIgnoreCase) || line.Contains("Saved", StringComparison.Ordinal) || line.Contains("INPUT_DESCRIPTOR", StringComparison.Ordinal))
                {
                    Console.WriteLine($"couchbox-core: retroarch: {line}");
                }
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException)
        {
        }
    }

    private static bool SendRetroArch(Process process, string command, bool quiet = false)
    {
        var verb = command.Trim();
        var accepted = false;
        try
        {
            using var client = Process.Start(new ProcessStartInfo(process.StartInfo.FileName)
            {
                ArgumentList = { "--command", verb },
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
            });
            if (client is null)
            {
                accepted = false;
            }
            else if (!client.WaitForExit(2000) || !client.HasExited)
            {
                try
                {
                    client.Kill(entireProcessTree: true);
                }
                catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
                {
                }

                if (!quiet)
                {
                    Console.WriteLine($"couchbox-core: retroarch --command {verb} still running");
                }
            }
            else
            {
                accepted = client.ExitCode == 0;
                if (!quiet)
                {
                    Console.WriteLine($"couchbox-core: retroarch --command {verb} exit={client.ExitCode}");
                }
            }
        }
        catch (Exception ex)
        {
            if (!quiet)
            {
                Console.WriteLine($"couchbox-core: retroarch --command {verb} failed: {ex.Message}");
            }
        }

        try
        {
            using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
            var endpoint = new IPEndPoint(IPAddress.Loopback, RetroArchPlan.CommandPort);
            socket.SendTo(Encoding.ASCII.GetBytes(verb), endpoint);
            socket.SendTo(Encoding.ASCII.GetBytes(command), endpoint);
        }
        catch (Exception ex)
        {
            if (!quiet)
            {
                Console.WriteLine($"couchbox-core: retroarch network command failed: {ex.Message}");
            }
        }

        try
        {
            process.StandardInput.Write(command);
            process.StandardInput.Flush();
        }
        catch (Exception ex)
        {
            if (!quiet)
            {
                Console.WriteLine($"couchbox-core: retroarch stdin failed: {ex.Message}");
            }
        }

        return accepted;
    }

    private static void WriteForeground(string mode)
    {
        try
        {
            Directory.CreateDirectory("/run/couchbox");
            File.WriteAllText("/run/couchbox/foreground", mode + "\n");
        }
        catch (Exception ex)
        {
            Console.WriteLine($"couchbox-core: could not record foreground: {ex.Message}");
        }
    }

    private async Task<bool> StartTrackedAsync(string mode, string file, IReadOnlyList<string> args, bool redirectInput = false)
    {
        await HomeAsync();
        var psi = new ProcessStartInfo(file)
        {
            WorkingDirectory = "/home/couch",
            RedirectStandardInput = redirectInput,
            RedirectStandardOutput = redirectInput,
            RedirectStandardError = redirectInput,
        };
        foreach (var arg in args)
        {
            psi.ArgumentList.Add(arg);
        }

        ApplySession(psi);
        try
        {
            var process = Process.Start(psi);
            if (process is null)
            {
                return false;
            }

            lock (_gate)
            {
                _process = process;
                _mode = mode;
            }

            WatchForegroundExit(process);

            if (redirectInput)
            {
                _ = Task.Run(() => PumpRetroArchLog(process, process.StandardError));
                _ = Task.Run(() => PumpRetroArchLog(process, process.StandardOutput));
            }

            return true;
        }
        catch (Exception ex)
        {
            Console.WriteLine($"couchbox-core: could not start {file}: {ex.Message}");
            return false;
        }
    }

    private void WatchEarlyExit()
    {
        Process? process;
        lock (_gate)
        {
            process = _process;
        }

        if (process is null)
        {
            return;
        }

        var started = DateTimeOffset.UtcNow;
        _ = Task.Run(async () =>
        {
            try
            {
                await process.WaitForExitAsync();
            }
            catch
            {
                return;
            }

            if (DateTimeOffset.UtcNow - started > TimeSpan.FromSeconds(5))
            {
                WriteFailures(0);
                return;
            }

            var count = FailureCount() + 1;
            WriteFailures(count);
            Console.WriteLine($"couchbox-core: plex htpc exited early ({count})");
        });
    }

    private static async Task<bool> HtpcInstalledAsync()
    {
        var psi = new ProcessStartInfo("/usr/bin/flatpak", "info tv.plex.PlexHTPC")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        try
        {
            using var process = Process.Start(psi);
            if (process is null)
            {
                return false;
            }

            await process.WaitForExitAsync();
            return process.ExitCode == 0;
        }
        catch
        {
            return false;
        }
    }

    private int FailureCount()
    {
        try
        {
            return int.TryParse(File.ReadAllText(_failuresPath).Trim(), out var n) ? n : 0;
        }
        catch
        {
            return 0;
        }
    }

    private void WriteFailures(int count)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_failuresPath)!);
            File.WriteAllText(_failuresPath, count.ToString());
        }
        catch (Exception ex)
        {
            Console.WriteLine($"couchbox-core: could not record htpc failures: {ex.Message}");
        }
    }

    private static void ApplySession(ProcessStartInfo psi)
    {
        psi.Environment["HOME"] = "/home/couch";
        psi.Environment["USER"] = "couch";
        psi.Environment["XDG_RUNTIME_DIR"] = "/run/user/1000";
        psi.Environment["WAYLAND_DISPLAY"] = "wayland-0";
        psi.Environment["XDG_SESSION_TYPE"] = "wayland";
        if (!File.Exists("/run/couchbox/session.env"))
        {
            return;
        }

        foreach (var raw in File.ReadAllLines("/run/couchbox/session.env"))
        {
            var line = raw.Trim();
            var eq = line.IndexOf('=');
            if (eq <= 0)
            {
                continue;
            }

            psi.Environment[line[..eq]] = line[(eq + 1)..];
        }
    }

    private static async Task KillTreeAsync(Process process)
    {
        var pids = CollectTree(process.Id);
        pids.Reverse();
        Signal(pids, "-TERM");
        try
        {
            await process.WaitForExitAsync(new CancellationTokenSource(TimeSpan.FromSeconds(3)).Token);
        }
        catch (OperationCanceledException)
        {
            Signal(CollectTree(process.Id).Concat(pids), "-KILL");
        }
    }

    private static List<int> CollectTree(int root)
    {
        var children = new Dictionary<int, List<int>>();
        foreach (var dir in Directory.EnumerateDirectories("/proc"))
        {
            if (!int.TryParse(Path.GetFileName(dir), out var pid))
            {
                continue;
            }

            string stat;
            try
            {
                stat = File.ReadAllText(Path.Combine(dir, "stat"));
            }
            catch
            {
                continue;
            }

            var close = stat.LastIndexOf(')');
            if (close < 0)
            {
                continue;
            }

            var rest = stat[(close + 1)..].Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (rest.Length > 1 && int.TryParse(rest[1], out var ppid))
            {
                if (!children.TryGetValue(ppid, out var list))
                {
                    list = [];
                    children[ppid] = list;
                }

                list.Add(pid);
            }
        }

        var result = new List<int>();
        var stack = new Stack<int>();
        stack.Push(root);
        while (stack.Count > 0)
        {
            var pid = stack.Pop();
            result.Add(pid);
            if (children.TryGetValue(pid, out var kids))
            {
                foreach (var kid in kids)
                {
                    stack.Push(kid);
                }
            }
        }

        return result;
    }

    private static void Signal(IEnumerable<int> pids, string signal)
    {
        foreach (var pid in pids.Distinct())
        {
            ProcessTextQuiet("/bin/kill", signal, pid.ToString());
        }
    }

    private static void ProcessTextQuiet(string file, params string[] args)
    {
        try
        {
            var psi = new ProcessStartInfo(file) { RedirectStandardError = true, RedirectStandardOutput = true };
            foreach (var arg in args)
            {
                psi.ArgumentList.Add(arg);
            }

            using var process = Process.Start(psi);
            process?.WaitForExit(2000);
        }
        catch
        {
        }
    }
}
