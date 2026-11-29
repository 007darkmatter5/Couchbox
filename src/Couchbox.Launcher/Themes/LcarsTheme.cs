namespace Couchbox.Launcher.Themes;

public static class LcarsTheme
{
    public const string Id = "lcars";

    public static LauncherTheme Create() => new()
    {
        Id = Id,
        DisplayName = "LCARS",
        Background = "#000000",
        Glow = "#1a1208",
        Surface = "#000000",
        Tile = "#000000",
        TileFocus = "#140e08",
        Text = "#ffcc99",
        Muted = "#99ccff",
        Line = "#ff9900",
        Focus = "#ff9900",
        FocusText = "#000000",
        FontFamily = "Liberation Sans, DejaVu Sans, sans-serif",
        Radius = "999px",
        FocusScale = "1.04",
        BodyPx = 26,
        TileAccents = new Dictionary<string, string>
        {
            ["plex"] = "#ff9900",
            ["games"] = "#ffcc99",
            ["status"] = "#6699ff",
            ["settings"] = "#cc9966",
        },
    };
}
