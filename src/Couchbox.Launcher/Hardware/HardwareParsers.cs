using System.Globalization;
using System.Text.RegularExpressions;

namespace Couchbox.Launcher.Hardware;

/// <summary>Reads the text of the system tools. Every parser is forgiving: an odd or empty text gives an empty answer, never an exception.</summary>
public static partial class HardwareParsers
{
    /// <summary>The first model line, and how many logical processors /proc/cpuinfo lists. Arm boards have "Model" or "Hardware" instead of "model name".</summary>
    public static (string Model, int Threads) ParseCpuInfo(string? text)
    {
        string? model = null;
        string? board = null;
        var threads = 0;
        foreach (var raw in Lines(text))
        {
            var (key, value) = Split(raw);
            if (key == "processor" && int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out _))
            {
                threads++;
            }
            else if (model is null && key is "model name" or "cpu model" && value.Length > 0)
            {
                model ??= value;
            }
            else if (key is "model" or "hardware" && value.Length > 0 && !int.TryParse(value, out _))
            {
                board ??= value;
            }
        }

        return (Clean(model ?? board ?? string.Empty), threads);
    }

    /// <summary>Model, cores (sockets times cores per socket) and threads from lscpu.</summary>
    public static (string Model, int Cores, int Threads) ParseLscpu(string? text)
    {
        string? model = null;
        int cpus = 0, perCore = 0, perSocket = 0, sockets = 0;
        foreach (var raw in Lines(text))
        {
            var (key, value) = Split(raw);
            switch (key)
            {
                case "model name":
                    model ??= value;
                    break;
                case "cpu(s)":
                    cpus = Number(value);
                    break;
                case "thread(s) per core":
                    perCore = Number(value);
                    break;
                case "core(s) per socket":
                    perSocket = Number(value);
                    break;
                case "socket(s)":
                    sockets = Number(value);
                    break;
            }
        }

        var cores = perSocket > 0 && sockets > 0 ? perSocket * sockets : perCore > 0 && cpus > 0 ? cpus / perCore : cpus;
        return (Clean(model ?? string.Empty), cores, cpus);
    }

    /// <summary>MemTotal in megabytes (0 when it is not there).</summary>
    public static long ParseMeminfo(string? text)
    {
        foreach (var raw in Lines(text))
        {
            var (key, value) = Split(raw);
            if (key == "memtotal")
            {
                var m = Digits().Match(value);
                if (m.Success && long.TryParse(m.Value, NumberStyles.None, CultureInfo.InvariantCulture, out var kb))
                {
                    return kb / 1024;
                }
            }
        }

        return 0;
    }

    /// <summary>The display controllers of "lspci -nn" (VGA, 3D and Display classes), in the order listed.</summary>
    public static List<PciGpu> ParseLspci(string? text)
    {
        var list = new List<PciGpu>();
        foreach (var raw in Lines(text))
        {
            var m = PciLine().Match(raw);
            if (m.Success && list.Count < 8)
            {
                list.Add(new PciGpu(m.Groups["v"].Value.ToLowerInvariant(), m.Groups["d"].Value.ToLowerInvariant(), Clean(m.Groups["name"].Value)));
            }
        }

        return list;
    }

    /// <summary>The instance version and devices of "vulkaninfo --summary".</summary>
    public static (string? Version, List<VulkanDevice> Devices) ParseVulkanSummary(string? text)
    {
        string? version = null;
        var devices = new List<VulkanDevice>();
        Dictionary<string, string>? current = null;
        var inDevices = false;
        foreach (var raw in Lines(text))
        {
            var line = raw.Trim();
            if (line.StartsWith("Vulkan Instance Version:", StringComparison.Ordinal))
            {
                version = line["Vulkan Instance Version:".Length..].Trim();
                continue;
            }

            if (line == "Devices:")
            {
                inDevices = true;
                continue;
            }

            if (!inDevices)
            {
                continue;
            }

            if (GpuHeader().IsMatch(line))
            {
                Flush(current, devices);
                current = new Dictionary<string, string>();
                continue;
            }

            var eq = line.IndexOf('=');
            if (current is not null && eq > 0)
            {
                current[line[..eq].Trim()] = line[(eq + 1)..].Trim();
            }
        }

        Flush(current, devices);
        return (version, devices);
    }

    private static void Flush(Dictionary<string, string>? d, List<VulkanDevice> into)
    {
        if (d is null || !d.TryGetValue("deviceName", out var name) || name.Length == 0 || into.Count >= 8)
        {
            return;
        }

        string? Get(string k) => d.TryGetValue(k, out var v) && v.Length > 0 ? v : null;
        into.Add(new VulkanDevice(Clean(name), Hex(Get("vendorID")), Hex(Get("deviceID")), Get("deviceType") ?? string.Empty, Get("apiVersion"), Get("driverName")));
    }

    /// <summary>
    /// Video memory of each device from a full "vulkaninfo": the device-local heaps added up, in device order. A box where the
    /// graphics share the main memory shows that memory here. Empty when no heap lines are there.
    /// </summary>
    public static List<long> ParseVulkanMemoryMb(string? text)
    {
        var result = new List<long>();
        long? size = null;
        var local = 0L;
        var inBlock = false;
        void Close()
        {
            if (inBlock)
            {
                result.Add(local / (1024 * 1024));
            }

            inBlock = false;
            local = 0;
            size = null;
        }

        foreach (var raw in Lines(text))
        {
            var line = raw.Trim();
            if (line.StartsWith("VkPhysicalDeviceMemoryProperties", StringComparison.Ordinal))
            {
                Close();
                inBlock = true;
                continue;
            }

            if (!inBlock)
            {
                continue;
            }

            if (line.StartsWith("memoryTypes", StringComparison.Ordinal) || GpuHeader().IsMatch(line) || line.StartsWith("VkPhysicalDevice", StringComparison.Ordinal) && !line.StartsWith("VkPhysicalDeviceMemory", StringComparison.Ordinal))
            {
                Close();
                continue;
            }

            if (line.StartsWith("size", StringComparison.Ordinal))
            {
                var m = Digits().Match(line[(line.IndexOf('=') + 1)..]);
                size = m.Success && long.TryParse(m.Value, NumberStyles.None, CultureInfo.InvariantCulture, out var s) ? s : null;
            }
            else if (line.Contains("MEMORY_HEAP_DEVICE_LOCAL_BIT", StringComparison.Ordinal) && size is { } sz)
            {
                local += sz;
                size = null;
            }
        }

        Close();
        return result;
    }

    /// <summary>The frames per second the draw test (vkmark) printed, or null when it printed none.</summary>
    public static int? ParseDrawFps(string? text)
    {
        var m = Fps().Match(text ?? string.Empty);
        return m.Success && int.TryParse(m.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var fps) ? fps : null;
    }

    private static string? Hex(string? v) => v is null ? null : v.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? v[2..].ToLowerInvariant().PadLeft(4, '0') : v.ToLowerInvariant();

    private static int Number(string v) => int.TryParse(v.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : 0;

    private static string Clean(string text)
    {
        var s = Spaces().Replace(new string(text.Where(c => !char.IsControl(c)).ToArray()), " ").Trim();
        return s.Length > 80 ? s[..80] : s;
    }

    private static IEnumerable<string> Lines(string? text) =>
        string.IsNullOrEmpty(text) ? [] : (text.Length > 4_000_000 ? text[..4_000_000] : text).Split('\n').Select(l => l.TrimEnd('\r'));

    private static (string Key, string Value) Split(string line)
    {
        var colon = line.IndexOf(':');
        return colon <= 0 ? (string.Empty, string.Empty) : (line[..colon].Trim().ToLowerInvariant(), line[(colon + 1)..].Trim());
    }

    [GeneratedRegex(@"^\S+\s+(?:VGA compatible controller|3D controller|Display controller)\s*\[0[0-9a-f]{3}\]:\s*(?<name>.*?)\s*\[(?<v>[0-9a-fA-F]{4}):(?<d>[0-9a-fA-F]{4})\](?:\s*\(rev [0-9a-f]+\))?\s*$")]
    private static partial Regex PciLine();

    [GeneratedRegex(@"^GPU\d+:")]
    private static partial Regex GpuHeader();

    [GeneratedRegex(@"\d+")]
    private static partial Regex Digits();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();

    [GeneratedRegex(@"FPS:\s*(\d+)")]
    private static partial Regex Fps();
}
