namespace Couchbox.Launcher.Themes;

public static class TvTheme
{
    public const string Id = "tv";

    public static LauncherTheme Create() => new()
    {
        Id = Id,
        DisplayName = "TV",
        Background = "#0c0e13",
        Glow = "#243044",
        Surface = "#151922",
        Tile = "#171b24",
        TileFocus = "#222836",
        Text = "#f5f2ea",
        Muted = "#a8b0c0",
        Line = "#2a3142",
        Focus = "#f0b429",
        FocusText = "#1a1406",
        FontFamily = "Liberation Sans, DejaVu Sans, sans-serif",
        Radius = "28px",
        FocusScale = "1.06",
        BodyPx = 28,
        TileAccents = new Dictionary<string, string>
        {
            ["plex"] = "#e5a00d",
            ["games"] = "#3dbe8c",
            ["status"] = "#5aa7ff",
            ["settings"] = "#c4b5a0",
        },
    };
}
