using System.Globalization;
using System.Text.RegularExpressions;
using Couchbox.Launcher.Diagnostics;

namespace Couchbox.Launcher.Apps;

/// <summary>The ALSA device games play on, and the plain name of the output it belongs to.</summary>
public sealed record GameOutput(string Device, string Label);

/// <summary>
/// Picks the ALSA device RetroArch plays on, from what couchbox-sound chose for the whole box.
/// WHY: inside the flatpak sandbox ALSA's "default" is PulseAudio and Couchbox runs no sound server, and the
/// host's /etc/asound.conf (the TV or HDMI pick) is not visible there, so a game that asks for "default" is silent.
/// An explicit device name needs neither: /dev/snd is visible and the couch user is in the audio group.
/// Every read is strict, size-capped and never throws.
/// </summary>
public static partial class GameAudio
{
    /// <summary>The Raspberry Pi's HDMI sound cards (vc4hdmi0, vc4-hdmi-1 ...).</summary>
    [GeneratedRegex(@"^(vc4hdmi\d*|vc4-hdmi(-\d+)?)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PiHdmi();

    [GeneratedRegex(@"^[A-Za-z0-9_-]{1,32}$")]
    private static partial Regex CardId();

    /// <summary>The device name only, or null when no sound output was chosen.</summary>
    public static string? Device(SoundPaths? paths = null) => Read(paths)?.Device;

    /// <summary>The chosen output (device and label), or null for no file, a bad file, or "no sound output".</summary>
    public static GameOutput? Read(SoundPaths? paths = null)
    {
        var values = SoundTestService.ReadKeyValues((paths ?? SoundPaths.Default).OutputFile);
        if (values is null || !values.TryGetValue("state", out var state) || state != "ok" || !values.TryGetValue("card", out var card))
        {
            return null;
        }

        values.TryGetValue("device", out var device);
        return DeviceFor(card, device) is { } name ? new GameOutput(name, SoundTestService.Text(values, "label")) : null;
    }

    /// <summary>
    /// The Pi's vc4 HDMI needs alsa-lib's own vc4-hdmi.conf (it turns the sound into the IEC958 form vc4 wants; plughw cannot),
    /// and "sysdefault" reaches it where "default" would be Pulse. Every other card is fed directly through plughw,
    /// which converts rate and format by itself.
    /// </summary>
    public static string? DeviceFor(string? card, string? device)
    {
        if (card is null || !CardId().IsMatch(card))
        {
            return null;
        }

        if (PiHdmi().IsMatch(card))
        {
            return "sysdefault:CARD=" + card;
        }

        if (device is null || device.Length is 0 or > 2 || !device.All(char.IsAsciiDigit))
        {
            return null;
        }

        return $"plughw:CARD={card},DEV={int.Parse(device, CultureInfo.InvariantCulture)}";
    }
}
