using System.Security.Cryptography;
using System.Text;

namespace Couchbox.Launcher.Hardware;

/// <summary>The steps of a detection, in plain words for the Systems page.</summary>
public static class DetectStages
{
    public const string Processor = "Looking at the processor…";
    public const string Graphics = "Looking at the graphics…";
    public const string DrawTest = "Making sure the graphics work…";
    public const string Speed = "Testing the processor's speed (about 5 seconds)…";
    public const string Saving = "Working out what this box can play…";
}

/// <summary>
/// Finds out what this box is made of. The quick fingerprint (processor, graphics, memory) is cheap enough for every boot; the
/// full detection also asks Vulkan, draws a test frame and runs the speed test (about 5 seconds).
/// </summary>
public sealed class HardwareDetector(IHardwareSource source, TimeProvider? time = null)
{
    private readonly TimeProvider _time = time ?? TimeProvider.System;

    /// <summary>A short code for the processor, graphics and memory. Equal text for equal hardware, a different one when any changed.</summary>
    public static string Fingerprint(string? cpuInfo, string? lspci, string? meminfo)
    {
        var (model, threads) = HardwareParsers.ParseCpuInfo(cpuInfo);
        var gpus = HardwareParsers.ParseLspci(lspci).Select(g => g.VendorId + ":" + g.DeviceId).OrderBy(x => x, StringComparer.Ordinal);
        // Whole gigabytes, so the little the kernel keeps for itself never looks like new memory.
        var gb = (long)Math.Round(HardwareParsers.ParseMeminfo(meminfo) / 1024.0);
        var text = $"cpu={model}|threads={threads}|gpu={string.Join(',', gpus)}|ram={gb}";
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..16].ToLowerInvariant();
    }

    /// <summary>The fingerprint of this box as it is now (cheap: three small reads).</summary>
    public string QuickFingerprint() => Fingerprint(source.ReadCpuInfo(), source.ReadLspci(), source.ReadMeminfo());

    public async Task<HardwareProfile> DetectAsync(Action<string>? stage = null, CancellationToken ct = default)
    {
        stage?.Invoke(DetectStages.Processor);
        var cpuInfo = source.ReadCpuInfo();
        var lscpu = source.ReadLscpu();
        var meminfo = source.ReadMeminfo();
        var lspci = source.ReadLspci();
        var fingerprint = Fingerprint(cpuInfo, lspci, meminfo);

        var (infoModel, infoThreads) = HardwareParsers.ParseCpuInfo(cpuInfo);
        var (lscpuModel, lscpuCores, lscpuThreads) = HardwareParsers.ParseLscpu(lscpu);
        // A Raspberry Pi is named by its board ("Raspberry Pi 4 Model B"); lscpu only knows the core ("Cortex-A72").
        var board = source.Board();
        var model = board is "pi4" or "pi5" && infoModel.Length > 0 ? infoModel : lscpuModel.Length > 0 ? lscpuModel : infoModel;
        var threads = lscpuThreads > 0 ? lscpuThreads : infoThreads;
        var cores = lscpuCores > 0 ? lscpuCores : threads;

        stage?.Invoke(DetectStages.Graphics);
        var pci = HardwareParsers.ParseLspci(lspci);
        var summaryText = await source.VulkanSummaryAsync(ct);
        var (version, devices) = HardwareParsers.ParseVulkanSummary(summaryText);
        var real = devices.FirstOrDefault(d => !d.IsSoftware);
        var vulkan = summaryText is null ? "unknown" : real is not null ? "yes" : devices.Count > 0 ? "software" : "no";
        long? memory = null;
        if (real is not null)
        {
            var heaps = HardwareParsers.ParseVulkanMemoryMb(await source.VulkanFullAsync(ct));
            var index = devices.IndexOf(real);
            memory = index >= 0 && index < heaps.Count && heaps[index] > 0 ? heaps[index] : null;
        }

        // The draw test only means something when a real device answered; "unknown" when this box has no way to run it.
        var draw = "unknown";
        if (real is not null)
        {
            stage?.Invoke(DetectStages.DrawTest);
            var output = await source.DrawTestAsync(ct);
            draw = output is null ? "unknown" : HardwareParsers.ParseDrawFps(output) is > 0 ? "works" : "failed";
        }

        stage?.Invoke(DetectStages.Speed);
        var score = await source.ScoreAsync(ct);
        stage?.Invoke(DetectStages.Saving);

        // The graphics in use: Vulkan's pick, or the first display controller the PCI list shows.
        var first = pci.FirstOrDefault();
        var gpu = new GpuProfile(
            pci,
            real?.Name ?? first?.Name,
            real?.VendorId ?? first?.VendorId,
            real?.DeviceId ?? first?.DeviceId,
            vulkan,
            version,
            real?.Name,
            memory,
            draw,
            real?.Type);
        return new HardwareProfile(
            HardwareProfile.CurrentVersion,
            board is { Length: > 0 } ? board : "unknown",
            fingerprint,
            _time.GetUtcNow(),
            new CpuProfile(model, cores, threads, score),
            gpu,
            HardwareParsers.ParseMeminfo(meminfo));
    }
}
