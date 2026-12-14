using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Couchbox.Launcher.Diagnostics;

namespace Couchbox.Launcher.Apps;

/// <summary>One sound output the helper found: "TV (HDMI)", "Headphone jack", "Scarlett 8i6 USB".</summary>
/// <param name="Id">Stable name of the output, "card:device" (the card's own id, so it survives a reboot and a re-plug).</param>
/// <param name="Name">The plain name shown to people.</param>
/// <param name="Kind">hdmi, dp, analog, usb or other.</param>
/// <param name="Connected">yes, no or unknown (an HDMI port is "yes" only when a TV is on it).</param>
public sealed record SoundOutput(string Id, string Name, string Card, int Device, string Kind, string Connected)
{
    /// <summary>The ALSA device an app plays on (see <see cref="GameAudio.DeviceFor"/>).</summary>
    public string? PlayDevice => GameAudio.DeviceFor(Card, Device.ToString(CultureInfo.InvariantCulture));
}

/// <summary>
/// The list of every sound output (0.6.44), read from /run/couchbox-sound/outputs.tsv, which the root helper rewrites whenever a sound
/// card or a screen appears or goes (a USB interface plugged in shows up without a restart). Strict and size-capped; never throws.
/// </summary>
public static partial class SoundOutputs
{
    public const int MaxOutputs = 32;
    private const char Sep = '\u001f';

    [GeneratedRegex(@"^[A-Za-z0-9_-]{1,32}:[0-9]{1,2}$")]
    public static partial Regex IdPattern();

    public static IReadOnlyList<SoundOutput> Read(SoundPaths? paths = null)
    {
        var file = (paths ?? SoundPaths.Default).OutputsFile;
        var list = new List<SoundOutput>();
        try
        {
            var info = new FileInfo(file);
            if (!info.Exists || info.Length > SoundTestService.MaxBytes)
            {
                return list;
            }

            foreach (var line in File.ReadAllText(file, new UTF8Encoding(false)).Split('\n'))
            {
                var f = line.TrimEnd('\r').Split(Sep);
                if (f.Length < 6 || !IdPattern().IsMatch(f[0]) || list.Count >= MaxOutputs || list.Any(o => o.Id == f[0]))
                {
                    continue;
                }

                var name = new string(f[1].Where(c => !char.IsControl(c)).ToArray()).Trim();
                var colon = f[0].LastIndexOf(':');
                if (name.Length == 0 || !int.TryParse(f[3], NumberStyles.None, CultureInfo.InvariantCulture, out var device) || f[2] != f[0][..colon] || f[0][(colon + 1)..] != f[3])
                {
                    continue;
                }

                list.Add(new SoundOutput(f[0], name.Length > 60 ? name[..60] : name, f[2], device, f[4], f[5].Trim()));
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return [];
        }

        return list;
    }

    /// <summary>The output with this id, or null when it is not there now (unplugged).</summary>
    public static SoundOutput? Find(string? id, SoundPaths? paths = null) =>
        id is null ? null : Read(paths).FirstOrDefault(o => o.Id == id);

    /// <summary>The output behind an ALSA "plughw:CARD=x,DEV=n" or "sysdefault:CARD=x" device name (the Pi's HDMI), or null.</summary>
    public static SoundOutput? FindByDevice(string? device, SoundPaths? paths = null)
    {
        if (device is null)
        {
            return null;
        }

        return Read(paths).FirstOrDefault(o => o.PlayDevice == device);
    }
}

/// <summary>The saved choices: the box default (null = automatic: TV over HDMI first) and each app's own output.</summary>
public sealed record SoundChoice(string? Default, IReadOnlyDictionary<string, string> Apps)
{
    public static SoundChoice None { get; } = new(null, new Dictionary<string, string>());

    public string? For(string appId) => Apps.TryGetValue(appId, out var id) ? id : null;
}

/// <summary>
/// /var/lib/couchbox/sound/choice, the launcher user's own file: <c>default=ID</c> (the root helper reads only this line and makes it
/// ALSA's default output) and <c>app.APPID=ID</c> lines (read by the launcher when it starts that app). Small, strict, written through a
/// temp file and a rename. Anything unexpected reads as "no choice", which means the box's automatic pick and "Use box default".
/// </summary>
public sealed partial class SoundChoiceStore(SoundPaths? paths = null)
{
    public const int MaxBytes = 4 * 1024;
    private readonly SoundPaths _paths = paths ?? SoundPaths.Default;

    [GeneratedRegex(@"^[a-z0-9][a-z0-9-]{0,31}$")]
    public static partial Regex AppIdPattern();

    public SoundChoice Load()
    {
        try
        {
            var info = new FileInfo(_paths.ChoiceFile);
            if (!info.Exists || info.Length > MaxBytes)
            {
                return SoundChoice.None;
            }

            string? def = null;
            var apps = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var raw in File.ReadAllText(_paths.ChoiceFile).Split('\n'))
            {
                var line = raw.Trim();
                var eq = line.IndexOf('=');
                if (eq <= 0)
                {
                    continue;
                }

                var key = line[..eq];
                var value = line[(eq + 1)..];
                if (!SoundOutputs.IdPattern().IsMatch(value))
                {
                    continue;
                }

                if (key == "default")
                {
                    def = value;
                }
                else if (key.StartsWith("app.", StringComparison.Ordinal) && AppIdPattern().IsMatch(key[4..]))
                {
                    apps[key[4..]] = value;
                }
            }

            return new SoundChoice(def, apps);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return SoundChoice.None;
        }
    }

    /// <summary>Sets (or, with null, clears) the box default. False when it could not be saved.</summary>
    public bool SetDefault(string? id) => Save(c => new SoundChoice(id, c.Apps), id);

    /// <summary>Sets (or, with null, clears) one app's own output. False when it could not be saved.</summary>
    public bool SetApp(string appId, string? id)
    {
        if (!AppIdPattern().IsMatch(appId))
        {
            return false;
        }

        return Save(c =>
        {
            var apps = new Dictionary<string, string>(c.Apps, StringComparer.Ordinal);
            if (id is null)
            {
                apps.Remove(appId);
            }
            else
            {
                apps[appId] = id;
            }

            return new SoundChoice(c.Default, apps);
        }, id);
    }

    private bool Save(Func<SoundChoice, SoundChoice> change, string? id)
    {
        if (id is not null && !SoundOutputs.IdPattern().IsMatch(id))
        {
            return false;
        }

        try
        {
            var next = change(Load());
            var sb = new StringBuilder();
            if (next.Default is not null)
            {
                sb.Append("default=").Append(next.Default).Append('\n');
            }

            foreach (var (app, value) in next.Apps.OrderBy(a => a.Key, StringComparer.Ordinal))
            {
                sb.Append("app.").Append(app).Append('=').Append(value).Append('\n');
            }

            Directory.CreateDirectory(_paths.ChoiceDir);
            var tmp = _paths.ChoiceFile + ".tmp." + Environment.ProcessId;
            File.WriteAllText(tmp, sb.ToString(), new UTF8Encoding(false));
            File.Move(tmp, _paths.ChoiceFile, overwrite: true);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}

/// <summary>Where one app's sound goes when it starts: its own output when it has one and the output is there, else the box default.</summary>
public static class AppSound
{
    /// <summary>The ALSA device name for this app, or null for "no sound output" (the app is then left to ALSA's own default).</summary>
    public static string? Device(string appId, SoundPaths? paths = null) => Output(appId, paths)?.Device;

    /// <summary>Where this app's sound goes (device and plain name): its own output when it has one and it is there, else the box default.</summary>
    public static GameOutput? Output(string appId, SoundPaths? paths = null)
    {
        paths ??= SoundPaths.Default;
        if (new SoundChoiceStore(paths).Load().For(appId) is { } id
            && SoundOutputs.Find(id, paths) is { PlayDevice: { } own } found)
        {
            return new GameOutput(own, found.Name);
        }

        // Not chosen, or the chosen device is unplugged right now: the box default (it comes back by itself when the device does).
        return GameAudio.Read(paths);
    }
}

/// <summary>
/// The "Send sound to" line of an app's own settings page (shared by every app, 0.6.44). Select or Right steps to the next choice, Left to
/// the one before: Use box default, then every output. Saved at once.
/// </summary>
public sealed class AppSoundRow(string appId, SoundChoiceStore store, SoundPaths? paths = null)
{
    public const string Label = "Send sound to";
    public const string DefaultText = "Use box default";
    public const string SaveFailedText = "Couldn't save that. Nothing changed.";

    private readonly SoundPaths _paths = paths ?? SoundPaths.Default;

    /// <summary>"Use box default" or the output's name ("Scarlett 8i6 USB"); a saved output that is unplugged says so.</summary>
    public string Value()
    {
        var id = store.Load().For(appId);
        if (id is null)
        {
            return DefaultText;
        }

        var found = SoundOutputs.Find(id, _paths);
        return found?.Name ?? id[..id.LastIndexOf(':')] + " (not connected)";
    }

    /// <summary>"Send sound to: Use box default".</summary>
    public string Text() => Label + ": " + Value();

    /// <summary>Step the choice; true when it was saved.</summary>
    public bool Step(int direction)
    {
        var outputs = SoundOutputs.Read(_paths);
        var ids = new List<string?> { null };
        ids.AddRange(outputs.Select(o => o.Id));
        var current = store.Load().For(appId);
        var at = ids.IndexOf(current);
        if (at < 0)
        {
            at = 0; // saved device is unplugged: step from "Use box default"
        }

        var next = ids[(at + (direction >= 0 ? 1 : ids.Count - 1)) % ids.Count];
        return store.SetApp(appId, next);
    }
}
