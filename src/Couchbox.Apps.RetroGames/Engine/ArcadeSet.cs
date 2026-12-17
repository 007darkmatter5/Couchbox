namespace Couchbox.Launcher.Apps;

/// <summary>One arcade set: its short name, whether it is a BIOS, the set it needs, and its title.</summary>
public sealed record ArcadeSet(string Name, bool IsBios, string? Needs, string Description);
