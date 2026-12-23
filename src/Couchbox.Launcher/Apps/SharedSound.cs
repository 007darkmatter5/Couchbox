using Couchbox.Launcher.Diagnostics;
using Couchbox.Launcher.Network;

namespace Couchbox.Launcher.Apps;

/// <summary>
/// 0.6.65 (PC image): the box has one shared ALSA dmix, "couchbox_out", on the chosen sound card (couchbox-sound writes it into ALSA's default
/// when PipeWire is installed). Steam (through PipeWire), Plex, the toast chime and RetroArch all play on it, so none finds the card busy.
/// RetroArch used to open the card exclusively ("plughw"); here it is sent to the dmix instead, with the same sandbox setup Plex has.
/// On the Pi images the host has no such dmix and nothing in this class changes anything.
/// </summary>
public static class SharedSound
{
    public const string Device = "couchbox_out";
    public const string RetroArchEngineId = "retroarch";
    public const string RetroArchAppId = "org.libretro.RetroArch";

    /// <summary>True when the host's ALSA default is the shared dmix (the file couchbox-sound wrote names it).</summary>
    public static bool IsActive(SoundPaths? paths = null)
    {
        try
        {
            var file = (paths ?? SoundPaths.Default).HostConfFile;
            var info = new FileInfo(file);
            return info.Exists && info.Length <= 16 * 1024 && File.ReadAllText(file).Contains("pcm." + Device, StringComparison.Ordinal);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>Where RetroArch's sandbox reads its ALSA setup (flatpak's config folder of the app).</summary>
    public static string RetroArchRc(SoundPaths? paths = null) =>
        Path.Combine((paths ?? SoundPaths.Default).HomeDir, ".var", "app", RetroArchAppId, "config", "alsa", "asoundrc");

    /// <summary>
    /// The device RetroArch plays on. Without the shared dmix, or when RetroArch has an output of its own (not the box default's card), the
    /// device is returned as it was. Otherwise the dmix setup is written into RetroArch's sandbox and "couchbox_out" is returned.
    /// Never throws: any problem keeps the old device.
    /// </summary>
    public static string? ForRetroArch(string? device, SoundPaths? paths, Action<string> log)
    {
        paths ??= SoundPaths.Default;
        if (device is null || !IsActive(paths) || device != GameAudio.Device(paths))
        {
            return device;
        }

        try
        {
            if (PlexFiles.AsoundRc(device, paths) is not { } text)
            {
                return device;
            }

            AtomicFile.Write(RetroArchRc(paths), text);
            return Device;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            log($"couchbox-games: could not write the shared sound setup ({e.GetType().Name}); RetroArch plays on the card directly");
            return device;
        }
    }
}
