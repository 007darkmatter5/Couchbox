using MudBlazor;

namespace Couchbox.Launcher.Themes;

/// <summary>
/// Colors, type, shape, and motion for one look. A theme is not a second set of screens.
/// M3c adds another instance and registers it. Pages only read the active theme.
/// </summary>
public sealed class LauncherTheme
{
    public required string Id { get; init; }

    public required string DisplayName { get; init; }

    public required string Background { get; init; }

    public required string Glow { get; init; }

    public required string Surface { get; init; }

    public required string Tile { get; init; }

    public required string TileFocus { get; init; }

    public required string Text { get; init; }

    public required string Muted { get; init; }

    public required string Line { get; init; }

    public required string Focus { get; init; }

    public required string FocusText { get; init; }

    public required string FontFamily { get; init; }

    public required string Radius { get; init; }

    public required string FocusScale { get; init; }

    public required int BodyPx { get; init; }

    public required IReadOnlyDictionary<string, string> TileAccents { get; init; }

    public string AccentFor(string id) =>
        TileAccents.TryGetValue(id, out var color) ? color : Line;

    public string ToRootCss() =>
        $$"""
        :root {
          --cb-bg: {{Background}};
          --cb-glow: {{Glow}};
          --cb-surface: {{Surface}};
          --cb-tile: {{Tile}};
          --cb-tile-focus: {{TileFocus}};
          --cb-text: {{Text}};
          --cb-muted: {{Muted}};
          --cb-line: {{Line}};
          --cb-focus: {{Focus}};
          --cb-focus-text: {{FocusText}};
          --cb-font: {{FontFamily}};
          --cb-radius: {{Radius}};
          --cb-scale: {{FocusScale}};
          --cb-body: {{BodyPx}}px;
        }
        """;

    public MudTheme ToMudTheme() => new()
    {
        PaletteDark = new PaletteDark
        {
            Primary = Focus,
            Background = Background,
            Surface = Surface,
            TextPrimary = Text,
            TextSecondary = Muted,
            AppbarBackground = Background,
            DrawerBackground = Surface,
        },
        Typography = new Typography
        {
            Default = new DefaultTypography
            {
                FontFamily = [FontFamily],
                FontSize = $"{BodyPx}px",
            },
        },
        LayoutProperties = new LayoutProperties
        {
            DefaultBorderRadius = Radius,
        },
    };
}
