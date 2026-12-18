namespace Couchbox.Launcher.Apps;

/// <summary>Kept in Couchbox because the game library scanner and the file classifier use them; the Games library (tidy-up) in the Retro Games app uses them too.</summary>
public enum TidyStyle
{
    /// <summary>NES/Super Mario World (USA).sfc: friendly system folders, full No-Intro names. The default.</summary>
    Couchbox,

    /// <summary>nes/Super Mario World (USA).sfc: RetroArch / ES-DE folder names, full names. Arcade goes in mame/.</summary>
    EsDe,

    /// <summary>NES/Super Mario World.sfc: friendly folders, names without the region tag.</summary>
    Plain,
}

/// <summary>
/// One folder tidy-up works in: the chosen ROMs folder inside a Games network folder, or the box's own games folder.
/// <paramref name="Id"/> is the network folder's id, or "box". Paths in the undo log are relative to <paramref name="Path"/>.
/// </summary>
public sealed record TidyRoot(string Id, string Label, string Path, bool Writable, bool Offline = false)
{
    public bool IsBox => Id == BoxId;

    public const string BoxId = "box";

    /// <summary>The box's saves folder and its saved box art folder are roots in the log too (they always belong to this box).</summary>
    public const string SavesId = "@saves";

    public const string ArtId = "@art";
}

/// <summary>The reason codes of Needs attention (stored in the log) and their plain-words text.</summary>
public static class Reasons
{
    public const string CouldNotIdentify = "none";
    public const string NameOnly = "name-only";
    public const string Duplicate = "duplicate";
    public const string TargetTaken = "taken";
    public const string SavesTaken = "saves-taken";
    public const string NotAGameFile = "not-a-game";
    public const string SeveralGames = "several";
    public const string Converted = "converted";
    public const string ConversionFailed = "conversion-failed";
    public const string NeedsParent = "needs-parent";
    public const string NotPlayable = "not-playable";

    public const string CouldNotIdentifyText = "Couldn't identify";
    public const string TargetTakenText = "Target name taken";
    public const string SavesTakenText = "Its saves would replace another game's saves";
    public const string NotAGameFileText = "Not a game file";
    public const string SeveralGamesText = "More than one game inside";
    public const string ConvertedText = "Converted to .zip, original kept";
    public const string ExtractedText = "Disc taken out, original kept";
    public const string StrippedText = "512-byte copier header removed, original kept";
    public const string ConversionFailedText = "Conversion didn't check out";
    public const string NotPlayableText = "Not a game Couchbox can play";

    public static string NameOnlyText(string name) => $"Matched by name only ({name})";

    public static string DuplicateText(string name, string kept) => $"Duplicate of {name} (kept the {kept} copy)";

    public static string NeedsParentText(string zip) => $"Needs {zip}, which isn't in your library";
}
