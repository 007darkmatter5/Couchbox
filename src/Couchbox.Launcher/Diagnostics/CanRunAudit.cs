namespace Couchbox.Launcher.Diagnostics;

public enum MachineClass
{
    Unknown,
    Pi4,
    Pi5,
    UnknownPi,
    VirtualMachine,
    IntelPc,
    AmdPc,
    OtherPc,
}

/// <summary>Which Plex sentence applies. Only the text below is ever shown.</summary>
public enum PlexState
{
    None,
    IntelTranscode,
    IntelDecodeOnly,
    IntelNotWorking,
    IntelToolMissing,
    IntelNoDriver,
    AmdTranscode,
    AmdDecodeOnly,
    Pi4,
    Pi5,
    UnknownPi,
    VirtualMachine,
    SoftwareOnly,
}

public sealed record GameGroup(string Heading, string Systems);

/// <summary>
/// What "What this box can run" says, worked out from the report that is already on disk. Pure: it
/// reads only the Machine, GPU vendor, GPU driver, Video path and VA-API lines and never guesses.
/// </summary>
public sealed record CanRunAudit(
    MachineClass Machine,
    PlexState Plex,
    IReadOnlyList<string> PlexParagraphs,
    IReadOnlyList<GameGroup> Games,
    string? GamesNote,
    string? Message)
{
    public const string Intro =
        "This is what the hardware should be able to do. Plex and the emulators are not installed on this box until you add them later.";

    public const string PlexPassLine =
        "Hardware transcoding in Plex also needs a Plex Pass on the server account. This screen does not check for that, because Plex is not installed.";

    public const string GamesLine =
        "These lists come from the earlier Couchbox Games and Pi designs. This box has not run these games yet.";

    public const string IntelListNote =
        "This list was written for a box like the GEEKOM IT15. A weaker PC might do less.";

    public const string NoReportMessage =
        "There is no hardware report to read yet. Go back to Status and press Refresh report, then open this screen again.";

    public const string UnreadableMessage =
        "Couchbox couldn't read the hardware report. Go back to Status and press Refresh report, then open this screen again.";

    public const string UnknownMachineMessage =
        "Couchbox can't tell what kind of machine this is from the hardware report, so it won't guess. Go back to Status and press Refresh report to try again.";

    public const string UnknownPiGamesMessage =
        "Couchbox can't tell which Raspberry Pi board this is, so it doesn't show a games list.";

    private const string PiFirst =
        "This Raspberry Pi cannot hardware-transcode for Plex. A later Plex app on this box would be for playing files as they are, not for converting them for other TVs.";

    private const string TranscodeExplained =
        "That means it can convert a video into a different format for another TV or phone, using the graphics chip, not just the CPU.";

    public bool HasContent => Machine != MachineClass.Unknown;

    public static CanRunAudit From(ReportRead read) => read.Kind switch
    {
        ReportReadKind.Ok => FromText(read.Text),
        ReportReadKind.Missing => Notice(NoReportMessage),
        _ => Notice(UnreadableMessage),
    };

    public static CanRunAudit FromText(string? text)
    {
        var machine = Value(text, "Machine");
        var vendor = Value(text, "GPU vendor");
        var driver = Value(text, "GPU driver");
        var path = Value(text, "Video path");

        var cls = Classify(machine, vendor, driver, path);
        if (cls == MachineClass.Unknown)
        {
            return Notice(UnknownMachineMessage);
        }

        var state = PlexFor(cls, path);
        var paragraphs = PlexText(state);
        var games = GamesFor(cls);
        var note = cls switch
        {
            MachineClass.IntelPc or MachineClass.AmdPc or MachineClass.OtherPc => IntelListNote,
            MachineClass.UnknownPi => UnknownPiGamesMessage,
            _ => null,
        };
        return new CanRunAudit(cls, state, paragraphs, games, note, null);
    }

    public static MachineClass Classify(string? machine, string? vendor, string? driver, string? path)
    {
        if (Has(machine, "Raspberry Pi 4"))
        {
            return MachineClass.Pi4;
        }

        if (Has(machine, "Raspberry Pi 5"))
        {
            return MachineClass.Pi5;
        }

        if (Has(machine, "Raspberry Pi") || vendor?.StartsWith("Raspberry Pi", StringComparison.OrdinalIgnoreCase) == true)
        {
            return MachineClass.UnknownPi;
        }

        if (string.Equals(vendor, "virtual", StringComparison.OrdinalIgnoreCase)
            || path?.StartsWith("virtual GPU", StringComparison.OrdinalIgnoreCase) == true)
        {
            return MachineClass.VirtualMachine;
        }

        if (string.Equals(driver, "not found", StringComparison.OrdinalIgnoreCase))
        {
            return MachineClass.Unknown;
        }

        if (string.Equals(vendor, "Intel", StringComparison.OrdinalIgnoreCase))
        {
            return MachineClass.IntelPc;
        }

        if (string.Equals(vendor, "AMD", StringComparison.OrdinalIgnoreCase))
        {
            return MachineClass.AmdPc;
        }

        return string.Equals(vendor, "NVIDIA", StringComparison.OrdinalIgnoreCase)
            ? MachineClass.OtherPc
            : MachineClass.Unknown;
    }

    private static PlexState PlexFor(MachineClass cls, string? path) => cls switch
    {
        MachineClass.Pi4 => PlexState.Pi4,
        MachineClass.Pi5 => PlexState.Pi5,
        MachineClass.UnknownPi => PlexState.UnknownPi,
        MachineClass.VirtualMachine => PlexState.VirtualMachine,
        MachineClass.IntelPc => path switch
        {
            "Intel Quick Sync decode and transcode (VA-API)" => PlexState.IntelTranscode,
            "Intel Quick Sync decode; transcode would fall back to software" => PlexState.IntelDecodeOnly,
            "Intel graphics, but VA-API is not working here: software fallback" => PlexState.IntelNotWorking,
            "Intel VA-API driver is installed but was not tested (vainfo is not installed)" => PlexState.IntelToolMissing,
            "Intel graphics, but no VA-API driver is installed in this image: software fallback" => PlexState.IntelNoDriver,
            _ => PlexState.SoftwareOnly,
        },
        MachineClass.AmdPc => path switch
        {
            "VA-API on AMD (decode and transcode)" => PlexState.AmdTranscode,
            "VA-API on AMD (decode)" => PlexState.AmdDecodeOnly,
            _ => PlexState.SoftwareOnly,
        },
        _ => PlexState.SoftwareOnly,
    };

    private static IReadOnlyList<string> PlexText(PlexState state)
    {
        string[] body = state switch
        {
            PlexState.IntelTranscode =>
            [
                "This PC can hardware-transcode with Intel Quick Sync. " + TranscodeExplained,
                "Couchbox has not yet transcoded a real video on this box to confirm it.",
            ],
            PlexState.IntelDecodeOnly =>
            [
                "This PC can hardware-decode with Intel Quick Sync, so it should play videos smoothly. Turning a video into a different format (transcoding) would use the CPU, which is slower.",
            ],
            PlexState.IntelNotWorking =>
            [
                "This PC's Intel video hardware is not working here. Plex would have to transcode with the CPU, which is slower.",
            ],
            PlexState.IntelToolMissing =>
            [
                "This PC has Intel graphics, but Couchbox couldn't test hardware transcoding because the check tool is missing. It is not guessing.",
            ],
            PlexState.IntelNoDriver =>
            [
                "This PC has Intel graphics, but the hardware-transcode driver is not installed. Plex would use the CPU.",
            ],
            PlexState.AmdTranscode =>
            [
                "This PC can hardware-transcode with its AMD graphics. " + TranscodeExplained,
            ],
            PlexState.AmdDecodeOnly =>
            [
                "This PC can hardware-decode with its AMD graphics, so it should play videos smoothly. Turning a video into a different format (transcoding) would use the CPU, which is slower.",
            ],
            PlexState.Pi4 =>
            [
                PiFirst,
                "For playback: 1080p H.264 can use the Pi's hardware decoder. 4K HEVC can too, if the player knows how to use that decoder. 4K H.264 is too much for this board.",
            ],
            PlexState.Pi5 =>
            [
                PiFirst,
                "For playback: this board has no H.264 hardware decoder, so 1080p H.264 would use the CPU (fine for one stream). 4K HEVC can use the hardware decoder if the player knows how to use it. 4K H.264 is not a living-room experience on this board.",
            ],
            PlexState.UnknownPi =>
            [
                PiFirst,
                "How well videos play depends on the board, and Couchbox couldn't identify which Raspberry Pi this is.",
            ],
            PlexState.VirtualMachine =>
            [
                "This is a virtual machine, so video is software only. It is not a good box for Plex transcoding.",
            ],
            _ =>
            [
                "This PC has no hardware video help that Couchbox can use here, so video is software only. Plex would use the CPU.",
            ],
        };
        return [.. body, PlexPassLine];
    }

    private const string SmallSystems = "Master System, Game Gear, Genesis, Sega CD, 32X";

    private static IReadOnlyList<GameGroup> GamesFor(MachineClass cls)
    {
        const string HeadWell = "Should run well";
        const string HeadMight = "Might run";
        const string HeadHeavy = "Too heavy for this box";

        switch (cls)
        {
            case MachineClass.IntelPc:
            case MachineClass.AmdPc:
            case MachineClass.OtherPc:
                return
                [
                    new(HeadWell, "NES, SNES, Game Boy, Game Boy Color, Game Boy Advance, Nintendo 64, Nintendo DS, GameCube, " + SmallSystems
                        + ", Dreamcast, PlayStation, PSP, PC Engine, PC Engine CD, Neo Geo, arcade, Atari 2600, DOS, Virtual Boy, WonderSwan"),
                    new(HeadMight, "Wii, PlayStation 2 (lighter games only), Saturn"),
                    new(HeadHeavy, "3DS (not playable yet)"),
                ];
            case MachineClass.Pi4:
                return
                [
                    new(HeadWell, Pi4Well()),
                    new(HeadMight, "Nintendo DS, Nintendo 64, PSP, Saturn, Dreamcast, MAME"),
                    new(HeadHeavy, "GameCube, Wii, PlayStation 2, 3DS"),
                ];
            case MachineClass.Pi5:
                return
                [
                    new(HeadWell, Pi4Well() + ", Nintendo DS, Nintendo 64, PSP (at 1x)"),
                    new(HeadMight, "Saturn, Dreamcast, MAME, GameCube (lighter games only)"),
                    new(HeadHeavy, "Wii, PlayStation 2, 3DS"),
                ];
            case MachineClass.VirtualMachine:
                return
                [
                    new(HeadWell, "NES, SNES, Game Boy, Game Boy Color, Game Boy Advance, Master System, Game Gear, Genesis"),
                    new(HeadHeavy, "Nintendo 64, Nintendo DS, GameCube, Wii, PlayStation, PlayStation 2, PSP, Saturn, Dreamcast, arcade, MAME, DOS, 3DS"),
                ];
            default:
                return [];
        }
    }

    private static string Pi4Well() =>
        "NES, SNES, Game Boy, Game Boy Color, Game Boy Advance, " + SmallSystems
        + ", PlayStation (at 1x), PC Engine, PC Engine CD, Neo Geo, arcade, Atari 2600, DOS, Virtual Boy, WonderSwan";

    private static CanRunAudit Notice(string message) =>
        new(MachineClass.Unknown, PlexState.None, [], [], null, message);

    private static bool Has(string? value, string part) =>
        value?.Contains(part, StringComparison.OrdinalIgnoreCase) == true;

    /// <summary>The first "Key: value" line in the report, or null.</summary>
    private static string? Value(string? text, string key)
    {
        if (string.IsNullOrEmpty(text))
        {
            return null;
        }

        var prefix = key + ":";
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim();
            if (line.StartsWith(prefix, StringComparison.Ordinal))
            {
                var value = line[prefix.Length..].Trim();
                return value.Length == 0 ? null : value;
            }
        }

        return null;
    }
}
