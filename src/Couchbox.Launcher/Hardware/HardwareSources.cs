using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text;

namespace Couchbox.Launcher.Hardware;

/// <summary>Where the detection reads its facts from: the real box, or a folder of saved texts (tests and the VM).</summary>
public interface IHardwareSource
{
    /// <summary>pc, pi4 or pi5; null when it can't be told.</summary>
    string? Board();

    string? ReadCpuInfo();

    string? ReadLscpu();

    string? ReadMeminfo();

    string? ReadLspci();

    /// <summary>"vulkaninfo --summary" (null: the tool is not on this box, or it printed nothing).</summary>
    Task<string?> VulkanSummaryAsync(CancellationToken ct);

    /// <summary>The full "vulkaninfo" (for the video memory).</summary>
    Task<string?> VulkanFullAsync(CancellationToken ct);

    /// <summary>The short Vulkan draw test: its output, or null when this box has no way to run one.</summary>
    Task<string?> DrawTestAsync(CancellationToken ct);

    /// <summary>The single-thread speed score, or null when it could not be measured.</summary>
    Task<int?> ScoreAsync(CancellationToken ct);
}

/// <summary>Where the detection's files and tools are. Tests point these elsewhere.</summary>
public sealed record HardwarePaths
{
    public string StateDir { get; init; } = "/var/lib/couchbox/hardware";

    public string File => Path.Combine(StateDir, "hardware.json");

    public string CpuInfo { get; init; } = "/proc/cpuinfo";

    public string MemInfo { get; init; } = "/proc/meminfo";

    /// <summary>The list of kinds of system Retro Games can play and what each one needs (shipped in the image).</summary>
    public string NeedsFile { get; init; } = "/usr/share/couchbox/systems.json";

    /// <summary>A folder of saved tool output: when set, detection reads it instead of the real box (see <see cref="FixtureHardwareSource"/>).</summary>
    public string? FixtureDir { get; init; } = Environment.GetEnvironmentVariable("COUCHBOX_HW_FIXTURE") is { Length: > 0 } f ? f : null;

    public static HardwarePaths Default { get; } = new();
}

/// <summary>The real box: /proc, lscpu, lspci, vulkaninfo and the draw test, run without a shell, each with a time limit.</summary>
public sealed class SystemHardwareSource(HardwarePaths paths, Func<string?> board, Func<CancellationToken, Task<int?>>? score = null) : IHardwareSource
{
    public static readonly TimeSpan ToolLimit = TimeSpan.FromSeconds(15);
    public const int MaxOutput = 4_000_000;

    public string? Board() => board();

    public string? ReadCpuInfo() => ReadFile(paths.CpuInfo);

    public string? ReadMeminfo() => ReadFile(paths.MemInfo);

    public string? ReadLscpu() => RunAsync("lscpu", [], ToolLimit, CancellationToken.None).GetAwaiter().GetResult();

    public string? ReadLspci() => RunAsync("lspci", ["-nn"], ToolLimit, CancellationToken.None).GetAwaiter().GetResult();

    public Task<string?> VulkanSummaryAsync(CancellationToken ct) => RunAsync("vulkaninfo", ["--summary"], ToolLimit, ct);

    public Task<string?> VulkanFullAsync(CancellationToken ct) => RunAsync("vulkaninfo", [], ToolLimit, ct);

    // vkmark draws into a window that is never shown (its headless mode), for one second.
    public Task<string?> DrawTestAsync(CancellationToken ct) =>
        RunAsync("vkmark", ["--winsys", "headless", "-b", "vertex:duration=1.0", "-s", "320x240"], ToolLimit, ct);

    public Task<int?> ScoreAsync(CancellationToken ct) => (score ?? CpuBenchmark.RunAsync)(ct);

    private static string? ReadFile(string path)
    {
        try
        {
            using var s = File.OpenRead(path);
            var buf = new byte[MaxOutput];
            var n = s.Read(buf, 0, buf.Length);
            return Encoding.UTF8.GetString(buf, 0, n);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Runs a tool by name (no shell). Null when it is not installed, takes too long, or exits with an error and printed nothing.</summary>
    public static async Task<string?> RunAsync(string tool, string[] args, TimeSpan limit, CancellationToken ct)
    {
        try
        {
            var info = new ProcessStartInfo(tool) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
            foreach (var a in args)
            {
                info.ArgumentList.Add(a);
            }

            using var process = Process.Start(info);
            if (process is null)
            {
                return null;
            }

            using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
            stop.CancelAfter(limit);
            var err = process.StandardError.ReadToEndAsync(CancellationToken.None);
            var output = ReadCappedAsync(process.StandardOutput, stop.Token);
            try
            {
                await process.WaitForExitAsync(stop.Token);
            }
            catch (OperationCanceledException)
            {
                try
                {
                    process.Kill(entireProcessTree: true);
                }
                catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception)
                {
                }

                ct.ThrowIfCancellationRequested();
                return null;
            }

            var text = await output;
            _ = err;
            // A failed tool still prints what it found; the draw test needs the output either way. Exit code is judged by the parsers.
            return string.IsNullOrWhiteSpace(text) ? null : text;
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or IOException or InvalidOperationException)
        {
            return null;
        }
    }

    private static async Task<string> ReadCappedAsync(StreamReader reader, CancellationToken ct)
    {
        var sb = new StringBuilder();
        var buf = new char[8192];
        try
        {
            int n;
            while ((n = await reader.ReadAsync(buf.AsMemory(), ct)) > 0)
            {
                if (sb.Length < MaxOutput)
                {
                    sb.Append(buf, 0, n);
                }
            }
        }
        catch (OperationCanceledException)
        {
        }

        return sb.ToString();
    }
}

/// <summary>
/// A folder of saved texts standing in for the box: board.txt, cpuinfo.txt, lscpu.txt, meminfo.txt, lspci.txt,
/// vulkan-summary.txt, vulkan-full.txt, drawtest.txt and score.txt. A missing file means the tool is not there. Used by the tests and,
/// with COUCHBOX_HW_FIXTURE set, by a test box to see how another machine would be tagged.
/// </summary>
public sealed class FixtureHardwareSource(string dir) : IHardwareSource
{
    public string? Board() => Read("board.txt")?.Trim();

    public string? ReadCpuInfo() => Read("cpuinfo.txt");

    public string? ReadLscpu() => Read("lscpu.txt");

    public string? ReadMeminfo() => Read("meminfo.txt");

    public string? ReadLspci() => Read("lspci.txt");

    public Task<string?> VulkanSummaryAsync(CancellationToken ct) => Task.FromResult(Read("vulkan-summary.txt"));

    public Task<string?> VulkanFullAsync(CancellationToken ct) => Task.FromResult(Read("vulkan-full.txt"));

    public Task<string?> DrawTestAsync(CancellationToken ct) => Task.FromResult(Read("drawtest.txt"));

    public Task<int?> ScoreAsync(CancellationToken ct) =>
        Task.FromResult(int.TryParse(Read("score.txt")?.Trim(), out var s) && s > 0 ? s : (int?)null);

    private string? Read(string name)
    {
        try
        {
            var file = Path.Combine(dir, name);
            return File.Exists(file) && new FileInfo(file).Length <= SystemHardwareSource.MaxOutput ? File.ReadAllText(file) : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}

/// <summary>
/// The processor speed test: about five seconds on one thread of mixed whole-number and fraction work, on a thread that gives way to
/// everything else. The score is how many thousand rounds it finished each second, divided by <see cref="Scale"/>, so
/// a recent desktop core scores about 3000 and a Raspberry Pi 4 core a few hundred.
/// </summary>
public static class CpuBenchmark
{
    public static readonly TimeSpan Duration = TimeSpan.FromSeconds(5);
    public static readonly TimeSpan WarmUp = TimeSpan.FromMilliseconds(400);
    public const double Scale = 200.0;

    public static Task<int?> RunAsync(CancellationToken ct) => RunAsync(Duration, ct);

    public static Task<int?> RunAsync(TimeSpan duration, CancellationToken ct)
    {
        var done = new TaskCompletionSource<int?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                done.TrySetResult(Measure(duration, ct));
            }
            catch (Exception e) when (e is OperationCanceledException)
            {
                done.TrySetCanceled(ct);
            }
            catch (Exception)
            {
                done.TrySetResult(null);
            }
        })
        {
            IsBackground = true,
            Priority = ThreadPriority.BelowNormal,
            Name = "couchbox-cpu-score",
        };
        thread.Start();
        return done.Task;
    }

    private static int? Measure(TimeSpan duration, CancellationToken ct)
    {
        var state = 0x9E3779B97F4A7C15UL;
        var table = new uint[4096];
        for (var i = 0; i < table.Length; i++)
        {
            table[i] = (uint)(i * 2654435761u);
        }

        var acc = 0.5;
        var clock = Stopwatch.StartNew();
        while (clock.Elapsed < WarmUp)
        {
            ct.ThrowIfCancellationRequested();
            Round(ref state, table, ref acc, 20_000);
        }

        long rounds = 0;
        var begin = clock.Elapsed;
        while (clock.Elapsed - begin < duration)
        {
            ct.ThrowIfCancellationRequested();
            Round(ref state, table, ref acc, 20_000);
            rounds += 20;
        }

        var seconds = (clock.Elapsed - begin).TotalSeconds;
        GC.KeepAlive(table);
        if (seconds <= 0 || double.IsNaN(acc))
        {
            return null;
        }

        return (int)Math.Round(rounds / seconds / Scale);
    }

    // One round is 1000 steps: a shift-and-xor generator, a table lookup that depends on it, a multiply, and some fraction work.
    [MethodImpl(MethodImplOptions.AggressiveOptimization | MethodImplOptions.NoInlining)]
    private static void Round(ref ulong state, uint[] table, ref double acc, int steps)
    {
        var s = state;
        var a = acc;
        var sum = 0u;
        for (var i = 0; i < steps; i++)
        {
            s ^= s << 13;
            s ^= s >> 7;
            s ^= s << 17;
            var t = table[(int)(s & 4095)];
            sum = unchecked(sum * 31 + t);
            a = a * 0.999999 + (t & 255) * 0.000001;
        }

        state = s ^ sum;
        acc = a;
    }
}
