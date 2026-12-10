using System.Collections.Concurrent;
using System.Text;
using System.Text.RegularExpressions;

namespace Couchbox.Launcher.Apps;

/// <summary>One of RetroArch's own joypad profiles (a .cfg of "key = value" lines), read from the app's files on the box.</summary>
public sealed class StockProfile
{
    private static readonly Regex Line = new("^\\s*([A-Za-z0-9_]+)\\s*=\\s*(?:\"(.*)\"|([^\\s\"#][^#]*?))\\s*$", RegexOptions.Compiled);

    public StockProfile(string file, string text)
    {
        File = file;
        Text = text;
        foreach (var raw in text.Replace("\r", string.Empty).Split('\n'))
        {
            var m = Line.Match(raw);
            if (m.Success)
            {
                var value = m.Groups[2].Success ? m.Groups[2].Value : m.Groups[3].Value;
                Lines.Add(new KeyValuePair<string, string>(m.Groups[1].Value, value));
                Values[m.Groups[1].Value] = value;
            }
        }
    }

    /// <summary>The path under the udev folder ("Microsoft X-Box 360 pad.cfg"), with "/" between folders.</summary>
    public string File { get; }

    /// <summary>The file's text exactly as read.</summary>
    public string Text { get; }

    public List<KeyValuePair<string, string>> Lines { get; } = [];

    public Dictionary<string, string> Values { get; } = new(StringComparer.Ordinal);

    public string? DisplayName => Values.TryGetValue("input_device_display_name", out var name) && ControllerKey.NameIsSafe(name) ? name : null;

    private static string Postfix(int i) => i == 0 ? string.Empty : "_alt" + i;

    /// <summary>The numbers (0 = the profile itself, 1..9 = input_device_alt1..9) of the entries that fit the controller by exact name and by ids.</summary>
    public IEnumerable<int> FullMatches(ControllerKey key)
    {
        for (var i = 0; i < 10; i++)
        {
            if (IdScore(i, key) == 30 && Values.TryGetValue("input_device" + Postfix(i), out var device) && device == key.Name)
            {
                yield return i;
            }
        }
    }

    private int IdScore(int i, ControllerKey key)
    {
        var suffix = Postfix(i);
        return Values.TryGetValue("input_vendor_id" + suffix, out var v) && Values.TryGetValue("input_product_id" + suffix, out var p)
            && int.TryParse(v, out var vid) && int.TryParse(p, out var pid) && vid != 0 && pid != 0
            && vid == key.VendorNumber && pid == key.ProductNumber ? 30 : 0;
    }

    /// <summary>
    /// How well RetroArch 1.22.2 thinks this profile fits a device. Like it, one entry for the profile itself and the alternatives
    /// _alt1 to _alt9 (no others) are tried: 30 for the vendor and product ids, 20 for the exact name. When that is 20 or more and the
    /// entry has an input_phys (plus its postfix), 10 more if the device's physical location contains it, else 10 less (an empty
    /// <paramref name="phys"/> never contains a value). Then the entry's number is added when the score is above 0. The best entry counts.
    /// </summary>
    public int Affinity(ControllerKey key, string phys = "")
    {
        var best = 0;
        for (var i = 0; i < 10; i++)
        {
            var suffix = Postfix(i);
            var score = IdScore(i, key);
            if (Values.TryGetValue("input_device" + suffix, out var device) && device == key.Name)
            {
                score += 20;
            }

            if (score >= 20 && Values.TryGetValue("input_phys" + suffix, out var want) && want.Length > 0)
            {
                score += phys.Contains(want, StringComparison.Ordinal) ? 10 : -10;
            }

            if (score > 0)
            {
                best = Math.Max(best, score + i);
            }
        }

        return best;
    }

    /// <summary>The stock text with the input_device lines of the given entries (0 = the profile itself) removed; every other byte stays.</summary>
    public string WithoutDevice(IEnumerable<int> entries)
    {
        var drop = entries.Select(i => "input_device" + Postfix(i)).ToHashSet(StringComparer.Ordinal);
        var kept = new List<string>();
        foreach (var raw in Text.Split('\n'))
        {
            var m = Line.Match(raw.TrimEnd('\r'));
            if (m.Success && drop.Contains(m.Groups[1].Value))
            {
                continue;
            }

            kept.Add(raw);
        }

        return string.Join('\n', kept);
    }
}

/// <summary>The stock profiles on the box (RetroArch's udev autoconfig folder inside its flatpak), read once and kept.</summary>
public static class StockProfiles
{
    public const int MaxFiles = 5000;
    public const int MaxFileBytes = 32 * 1024;

    private static readonly ConcurrentDictionary<string, IReadOnlyList<StockProfile>> Cache = new();

    /// <summary>Every .cfg under the folder (folders inside too), in name order. Unreadable or missing: empty (and tried again next time).</summary>
    public static IReadOnlyList<StockProfile> Load(string dir)
    {
        if (Cache.TryGetValue(dir, out var cached))
        {
            return cached;
        }

        var list = new List<StockProfile>();
        try
        {
            if (Directory.Exists(dir))
            {
                var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true };
                foreach (var path in Directory.EnumerateFiles(dir, "*.cfg", options).Take(MaxFiles))
                {
                    try
                    {
                        if (new FileInfo(path).Length > MaxFileBytes)
                        {
                            continue;
                        }

                        var relative = Path.GetRelativePath(dir, path).Replace(Path.DirectorySeparatorChar, '/');
                        list.Add(new StockProfile(relative, File.ReadAllText(path)));
                    }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                    {
                    }
                }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }

        list.Sort((a, b) => string.CompareOrdinal(a.File, b.File));
        if (list.Count > 0)
        {
            Cache[dir] = list;
        }

        return list;
    }

    /// <summary>The profile RetroArch would take for the controller (the best score, at least 20; the first by name when equal), or null.</summary>
    public static StockProfile? Best(IReadOnlyList<StockProfile> stock, ControllerKey key, string phys = "")
    {
        StockProfile? best = null;
        var bestScore = 19;
        foreach (var profile in stock)
        {
            var score = profile.Affinity(key, phys);
            if (score > bestScore)
            {
                best = profile;
                bestScore = score;
            }
        }

        return best;
    }

    /// <summary>What the family sees: the profile's own display name when one fits, else the kernel's name tidied.</summary>
    public static string Friendly(IReadOnlyList<StockProfile> stock, ControllerKey key, string phys = "") =>
        Best(stock, key, phys)?.DisplayName is { } name ? Tidy(name) : Tidy(key.Name);

    public static string Tidy(string name) => Regex.Replace(name.Trim(), @"\s+", " ");
}

/// <summary>A controller as the Controller map page lists it: connected now, with a profile games can use or not.</summary>
public sealed record ConnectedController(ControllerKey Key, int Count, int Event, string Friendly, bool KnownToGames, string Phys = "");

/// <summary>What the Controller map page asks about the controllers on the box (tests swap it for a fixed list).</summary>
public interface IControllerSource
{
    IReadOnlyList<ConnectedController> Connected();

    /// <summary>The name to show for a controller that is not connected (its profile's, else the kernel's tidied).</summary>
    string FriendlyName(ControllerKey key);
}

public sealed class ControllerSource(GamesPaths games, AppsPaths apps) : IControllerSource
{
    public IReadOnlyList<ConnectedController> Connected()
    {
        var stock = StockProfiles.Load(apps.StockAutoconfigDir);
        return ControllerDevices.Scan(games.ProcInputDevices)
            .Select(d => new ConnectedController(d.Key, d.Count, d.Event, StockProfiles.Friendly(stock, d.Key, d.Phys), StockProfiles.Best(stock, d.Key, d.Phys) is not null, d.Phys))
            .ToList();
    }

    public string FriendlyName(ControllerKey key) => StockProfiles.Friendly(StockProfiles.Load(apps.StockAutoconfigDir), key);
}

/// <summary>
/// The autoconfig folder one game gets. RetroArch picks a joypad profile per device (name and ids) in whatever port it lands, so a
/// controller with its own map gets a profile of its own: the stock one with the buttons permuted. Written fresh before every game
/// in the run folder: one symlink per stock profile, except that a stock file with an entry fitting a controller that has
/// its own profile by exact name and ids is a real copy without that entry's input_device line; and one generated couchbox-N.cfg for
/// each controller. Every generated profile names its controller exactly (ids and name), so it scores 50 and a stock entry for
/// it, at most 30 (ids) + 10 (location) + 9 (alternative number), can never tie or win.
/// </summary>
public static class ControllerAutoconfig
{
    public const string FolderName = "autoconfig";

    /// <summary>Where RetroArch's own autoconfig folder is inside the flatpak sandbox (the stock setting).</summary>
    public const string StockDirInApp = "/app/share/libretro/autoconfig";

    private static readonly string[] IdentityKeys = ["input_driver", "input_device", "input_vendor_id", "input_product_id", "input_device_display_name"];
    private static readonly HashSet<string> BindingKeys = BuildBindingKeys();

    private static HashSet<string> BuildBindingKeys()
    {
        var set = new HashSet<string>(StringComparer.Ordinal);
        foreach (var name in ControllerPads.RetroNames)
        {
            set.Add("input_" + name + "_btn");
            set.Add("input_" + name + "_axis");
        }

        return set;
    }

    public static string Root(GamesPaths games) => Path.Combine(games.RunDir, FolderName);

    private static bool ValueIsSafe(string value) => value.IndexOfAny(['"', '\n', '\r', '\\']) < 0;

    /// <summary>
    /// The text of the generated profile for one controller: the stock one's driver, ids and every non-button key as they are (no
    /// alternatives, no labels), and the button bindings permuted by the map. A null map is the standard layout.
    /// </summary>
    public static string Profile(StockProfile stock, ControllerKey key, string friendly, SystemPad pad, ControllerMap? map)
    {
        // For every RetroPad id: the stock binding set (btn and axis).
        var sets = new Dictionary<int, List<(string Kind, string Value)>>();
        for (var id = 0; id < ControllerPads.RetroNames.Length; id++)
        {
            var list = new List<(string, string)>();
            foreach (var kind in new[] { "btn", "axis" })
            {
                if (stock.Values.TryGetValue("input_" + ControllerPads.RetroNames[id] + "_" + kind, out var value) && ValueIsSafe(value))
                {
                    list.Add((kind, value));
                }
            }

            sets[id] = list;
        }

        // Place's RetroPad id -> the RetroPad id of the console button now read from it.
        var fed = new Dictionary<int, int>();
        if (map is not null)
        {
            foreach (var b in pad.Buttons)
            {
                if (ControllerPads.Position(map.PositionOf(b.Id)) is { } place)
                {
                    fed[place.RetroId] = b.RetroId;
                }
            }
        }

        var source = new Dictionary<int, int>();
        foreach (var (placeId, target) in fed)
        {
            source[target] = placeId;
        }

        var text = new StringBuilder();
        text.Append("# Couchbox ").Append(pad.Name).Append(" map\n");
        text.Append("input_driver = \"udev\"\n");
        text.Append("input_device = \"").Append(key.Name).Append("\"\n");
        text.Append("input_vendor_id = \"").Append(key.VendorNumber).Append("\"\n");
        text.Append("input_product_id = \"").Append(key.ProductNumber).Append("\"\n");
        var shown = friendly.Replace("\"", string.Empty).Replace("\\", string.Empty);
        text.Append("input_device_display_name = \"").Append(shown).Append(" (Couchbox ").Append(pad.Name).Append(map is null || map.IsDefault ? " standard" : " map").Append(")\"\n");

        for (var id = 0; id < ControllerPads.RetroNames.Length; id++)
        {
            List<(string Kind, string Value)> set;
            if (source.TryGetValue(id, out var from))
            {
                set = sets[from];
            }
            else if (fed.ContainsKey(id))
            {
                // Its own place now feeds another button and nothing feeds this one: one press never does two things.
                set = [];
            }
            else
            {
                set = sets[id];
            }

            foreach (var (kind, value) in set)
            {
                text.Append("input_").Append(ControllerPads.RetroNames[id]).Append('_').Append(kind).Append(" = \"").Append(value).Append("\"\n");
            }
        }

        foreach (var (k, value) in stock.Lines)
        {
            if (BindingKeys.Contains(k) || IdentityKeys.Contains(k) || k.EndsWith("_label", StringComparison.Ordinal) || k.StartsWith("input_phys", StringComparison.Ordinal)
                || Regex.IsMatch(k, @"_alt\d*$") || !ValueIsSafe(value))
            {
                continue;
            }

            text.Append(k).Append(" = \"").Append(value).Append("\"\n");
        }

        return text.ToString();
    }

    /// <summary>
    /// Clears the folder of an earlier game, then writes this game's if its console has a controller with a map of its own and the
    /// stock profiles can be read. Returns the folder to give RetroArch (joypad_autoconfig_dir) or null for its own. Never throws:
    /// a game must start even if the folder can't be written (it then plays with the standard layout).
    /// </summary>
    public static string? Prepare(GamesPaths games, AppsPaths apps, GameEntry? game, ControllerMapStore? store)
    {
        var root = Root(games);
        try
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }

            if (game is null || store is null || ControllerPads.For(game.SystemId) is not { } pad)
            {
                return null;
            }

            var connected = ControllerDevices.Scan(games.ProcInputDevices);
            store.AdoptLegacy(connected.FirstOrDefault()?.Key);
            var mapped = new List<(ControllerKey Key, ControllerMap? Map)>();
            foreach (var record in store.LoadAll().OrderBy(r => r.Key.Vendor, StringComparer.Ordinal).ThenBy(r => r.Key.Product, StringComparer.Ordinal).ThenBy(r => r.Key.Name, StringComparer.Ordinal))
            {
                if (record.Maps.TryGetValue(pad.SystemId, out var map) && !map.IsDefault)
                {
                    mapped.Add((record.Key, map));
                }
            }

            if (mapped.Count == 0)
            {
                return null;
            }

            var stock = StockProfiles.Load(apps.StockAutoconfigDir);
            if (stock.Count == 0)
            {
                return null;
            }

            // Every connected controller without a map of its own gets a standard profile of its own too, so a stray match with
            // a mapped controller of the same kind never decides for it.
            var all = new List<(ControllerKey Key, ControllerMap? Map)>(mapped);
            foreach (var c in connected)
            {
                if (!mapped.Any(m => m.Key == c.Key))
                {
                    all.Add((c.Key, null));
                }
            }

            var physOf = connected.ToDictionary(c => c.Key, c => c.Phys);

            var generated = new List<string>();
            // Stock files with an entry that fits a generated controller by exact name and ids get that entry's input_device line
            // taken out (it would score up to 49 next to the generated profile's 50, but never tie or win); the rest is untouched.
            var rewritten = new Dictionary<string, SortedSet<int>>(StringComparer.Ordinal);
            foreach (var (key, map) in all)
            {
                var phys = physOf.GetValueOrDefault(key, string.Empty);
                if (StockProfiles.Best(stock, key, phys) is not { } basis)
                {
                    continue;
                }

                generated.Add(Profile(basis, key, StockProfiles.Friendly(stock, key, phys), pad, map));
                foreach (var p in stock)
                {
                    foreach (var entry in p.FullMatches(key))
                    {
                        if (!rewritten.TryGetValue(p.File, out var set))
                        {
                            rewritten[p.File] = set = [];
                        }

                        set.Add(entry);
                    }
                }
            }

            if (generated.Count == 0)
            {
                return null;
            }

            var udev = Path.Combine(root, pad.SystemId, "udev");
            Directory.CreateDirectory(udev);
            foreach (var p in stock)
            {
                var link = Path.Combine(udev, p.File.Replace('/', Path.DirectorySeparatorChar));
                Directory.CreateDirectory(Path.GetDirectoryName(link)!);
                if (rewritten.TryGetValue(p.File, out var entries))
                {
                    File.WriteAllText(link, p.WithoutDevice(entries));
                }
                else
                {
                    File.CreateSymbolicLink(link, StockDirInApp + "/udev/" + p.File);
                }
            }

            for (var n = 0; n < generated.Count; n++)
            {
                File.WriteAllText(Path.Combine(udev, "couchbox-" + (n + 1) + ".cfg"), generated[n]);
            }

            return Path.Combine(root, pad.SystemId);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
        {
            try
            {
                if (Directory.Exists(root))
                {
                    Directory.Delete(root, recursive: true);
                }
            }
            catch (Exception inner) when (inner is IOException or UnauthorizedAccessException)
            {
            }

            return null;
        }
    }
}
