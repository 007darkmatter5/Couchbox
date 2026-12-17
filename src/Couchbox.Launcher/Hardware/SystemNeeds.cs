using System.Text.Json;
using System.Text.Json.Serialization;

namespace Couchbox.Launcher.Hardware;

/// <summary>How well a system should run on this box.</summary>
public enum SystemTag
{
    /// <summary>No detection result yet.</summary>
    Checking,

    /// <summary>The data file has no entry for this system.</summary>
    NotRated,

    Works,
    Cautioned,
    WontWork,
}

public static class SystemTags
{
    public static string Label(this SystemTag tag) => tag switch
    {
        SystemTag.Works => "Works",
        SystemTag.Cautioned => "Cautioned",
        SystemTag.WontWork => "Won't work",
        SystemTag.NotRated => "Not rated",
        _ => "Checking…",
    };

    /// <summary>Works systems start on, Cautioned and Won't work ones start off. A system that is not rated yet starts on, so nothing is hidden for no reason.</summary>
    public static bool DefaultOn(this SystemTag tag) => tag is not (SystemTag.Cautioned or SystemTag.WontWork);
}

/// <summary>What a system needs for one tag: the processor score and the least graphics tier (none, basic, good, strong). Both optional.</summary>
public sealed record SystemLevel(
    [property: JsonPropertyName("minScore")] int? MinScore = null,
    [property: JsonPropertyName("minGraphics")] string? MinGraphics = null);

/// <summary>One system's row in the data file.</summary>
public sealed record SystemNeed(
    [property: JsonPropertyName("needsVulkan")] bool NeedsVulkan = false,
    [property: JsonPropertyName("works")] SystemLevel? Works = null,
    [property: JsonPropertyName("cautioned")] SystemLevel? Cautioned = null,
    [property: JsonPropertyName("resolution")] Dictionary<string, string>? Resolution = null,
    [property: JsonPropertyName("reasons")] Dictionary<string, string>? Reasons = null);

/// <summary>A rule that sorts the detected graphics into a tier. The first rule that matches wins.</summary>
public sealed record GraphicsRule(
    [property: JsonPropertyName("tier")] string Tier,
    [property: JsonPropertyName("deviceTypeContains")] string? DeviceTypeContains = null,
    [property: JsonPropertyName("nameContains")] List<string>? NameContains = null,
    [property: JsonPropertyName("vendorId")] string? VendorId = null,
    [property: JsonPropertyName("deviceIds")] List<string>? DeviceIds = null);

/// <summary>
/// The per-system needs data file (/usr/share/couchbox/systems.json in the image). One row for each system by its id (nes, snes,
/// arcade; n64 and gamecube later), the graphics tier rules, and the plain-English reasons. Everything a person reads comes from here.
/// </summary>
public sealed class SystemNeeds
{
    public const int MaxBytes = 128 * 1024;

    /// <summary>The graphics tiers, weakest first.</summary>
    public static readonly string[] Tiers = ["none", "basic", "good", "strong"];

    public static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true, ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };

    [JsonPropertyName("version")]
    public int Version { get; init; }

    [JsonPropertyName("graphics")]
    public List<GraphicsRule> Graphics { get; init; } = [];

    /// <summary>Texts shared by all systems; a system's own "reasons" win. {name} is the system's name.</summary>
    [JsonPropertyName("reasons")]
    public Dictionary<string, string> Reasons { get; init; } = [];

    [JsonPropertyName("systems")]
    public Dictionary<string, SystemNeed> Systems { get; init; } = [];

    /// <summary>
    /// The data file at this path, or null when it is missing, too big or not valid. <paramref name="appRows"/> are the per-system rows apps bring
    /// (<see cref="ISystemNeedsSource"/>: {"systems":{...}}); they are merged in by system id, an app's row winning over the file's.
    /// A row set that is not valid is skipped, never the whole file.
    /// </summary>
    public static SystemNeeds? Load(string path, IEnumerable<string?>? appRows = null)
    {
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists || info.Length > MaxBytes)
            {
                return null;
            }

            var needs = JsonSerializer.Deserialize<SystemNeeds>(File.ReadAllBytes(path), Json);
            if (needs is not { Version: 1 })
            {
                return null;
            }

            foreach (var json in appRows ?? [])
            {
                try
                {
                    if (json is { Length: > 0 and <= MaxBytes } && JsonSerializer.Deserialize<SystemNeeds>(json, Json) is { } extra)
                    {
                        foreach (var (id, row) in extra.Systems)
                        {
                            needs.Systems[id] = row;
                        }
                    }
                }
                catch (JsonException)
                {
                }
            }

            return needs;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    /// <summary>The graphics tier of this box: none without a working Vulkan device, then the first matching rule, else basic.</summary>
    public string TierFor(GpuProfile gpu)
    {
        if (gpu.Vulkan != "yes" || gpu.DrawTest == "failed")
        {
            return "none";
        }

        foreach (var rule in Graphics)
        {
            if (Array.IndexOf(Tiers, rule.Tier) < 0)
            {
                continue;
            }

            if (rule.DeviceTypeContains is { Length: > 0 } t && gpu.VulkanDeviceType?.Contains(t, StringComparison.OrdinalIgnoreCase) != true)
            {
                continue;
            }

            if (rule.VendorId is { Length: > 0 } v && !string.Equals(gpu.VendorId, v, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (rule.DeviceIds is { Count: > 0 } ids && !ids.Any(i => string.Equals(i, gpu.VendorId + ":" + gpu.DeviceId, StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            if (rule.NameContains is { Count: > 0 } names && !names.Any(n => gpu.VulkanDeviceName?.Contains(n, StringComparison.OrdinalIgnoreCase) == true))
            {
                continue;
            }

            return rule.Tier;
        }

        return "basic";
    }

    /// <summary>The suggested resolution ("4x") of a system for a graphics tier, whatever its tag (Retro Games uses it when the system is on); null when the data file has none.</summary>
    public string? ResolutionFor(string systemId, string tier) =>
        Systems.TryGetValue(systemId, out var need) && need.Resolution is { } res && res.TryGetValue(tier, out var value) ? value : null;

    private string Text(SystemNeed need, string key, string name, string fallback)
    {
        var text = need.Reasons is { } own && own.TryGetValue(key, out var a) ? a : Reasons.TryGetValue(key, out var b) ? b : fallback;
        return text.Replace("{name}", name, StringComparison.Ordinal);
    }

    /// <summary>The tag, the plain reason and the suggested resolution (null when none applies) of one system on this hardware.</summary>
    public SystemRating Rate(string systemId, string systemName, HardwareProfile? hardware)
    {
        if (hardware is null)
        {
            return new SystemRating(SystemTag.Checking, "Checking this box…", null);
        }

        if (!Systems.TryGetValue(systemId, out var need))
        {
            return new SystemRating(SystemTag.NotRated, "Couchbox hasn't rated this system for this kind of box yet.", null);
        }

        var tier = TierFor(hardware.Gpu);
        var tierRank = Array.IndexOf(Tiers, tier);
        string T(string key, string fallback) => Text(need, key, systemName, fallback);

        if (need.NeedsVulkan && !hardware.VulkanUsable)
        {
            return new SystemRating(SystemTag.WontWork, T("wontVulkan", "Needs Vulkan graphics, which this box doesn't have."), null);
        }

        var score = hardware.Cpu.Score;
        // Meets: true, false, or null when the processor speed could not be measured.
        bool? Meets(SystemLevel? level, out bool graphicsFailed)
        {
            graphicsFailed = level?.MinGraphics is { } g && Array.IndexOf(Tiers, g) is var r and >= 0 && tierRank < r;
            if (graphicsFailed)
            {
                return false;
            }

            if (level?.MinScore is { } min)
            {
                return score is { } s ? s >= min : null;
            }

            return true;
        }

        var cautionedGraphics = false;
        var works = Meets(need.Works, out var worksGraphics);
        if (works == true)
        {
            string? resolution = null;
            if (need.Resolution is { } res)
            {
                res.TryGetValue(tier, out resolution);
            }

            return new SystemRating(SystemTag.Works, T("works", "Runs well on this box."), resolution);
        }

        if (works is null)
        {
            // Everything else passes but the speed test gave no number.
            return new SystemRating(SystemTag.Cautioned, T("cautionedUnknownScore", "Couldn't measure the processor, so some games may slow down."), null);
        }

        var cautioned = need.Cautioned is null ? false : Meets(need.Cautioned, out cautionedGraphics);
        if (cautioned == true)
        {
            return new SystemRating(SystemTag.Cautioned, worksGraphics ? T("cautionedGraphics", "Some games may slow down: the graphics are below the recommended level.") : T("cautionedScore", "Some games may slow down: the processor is below the recommended speed."), null);
        }

        if (cautioned is null)
        {
            return new SystemRating(SystemTag.Cautioned, T("cautionedUnknownScore", "Couldn't measure the processor, so some games may slow down."), null);
        }

        // Neither level is met: the graphics when they are what is missing, else the processor.
        var graphicsMissing = need.Cautioned is null ? worksGraphics : cautionedGraphics;
        return new SystemRating(SystemTag.WontWork, graphicsMissing ? T("wontGraphics", "The graphics are too slow for this system.") : T("wontScore", "The processor is too slow for this system."), null);
    }
}

/// <param name="Resolution">The suggested resolution ("4x") when the data file gives one for this box's graphics and it applies to the system; else null.</param>
public sealed record SystemRating(SystemTag Tag, string Reason, string? Resolution)
{
    /// <summary>"Works, 4x" or just the tag.</summary>
    public string TagText => Resolution is { Length: > 0 } r && Tag == SystemTag.Works ? Tag.Label() + ", " + r : Tag.Label();
}
