namespace Couchbox.Apps.Weather;

/// <summary>Weather pictures drawn as inline SVG (the box has no emoji font). Fixed markup, never built from outside text.</summary>
public static class WeatherIcons
{
    private const string Sun = "<circle cx='32' cy='32' r='11' fill='#ffd24a'/><g stroke='#ffd24a' stroke-width='3.5' stroke-linecap='round'><path d='M32 8v6M32 50v6M8 32h6M50 32h6M15 15l4 4M45 45l4 4M49 15l-4 4M19 45l-4 4'/></g>";
    private const string Moon = "<path d='M40 12a20 20 0 1 0 12 30A16 16 0 0 1 40 12z' fill='#cfd8ee'/>";
    private const string Cloud = "<path d='M18 46a10 10 0 0 1-1-19.9A14 14 0 0 1 44 24a11 11 0 0 1 2 22z' fill='#c9d3e6'/>";
    private const string DarkCloud = "<path d='M18 42a10 10 0 0 1-1-19.9A14 14 0 0 1 44 20a11 11 0 0 1 2 22z' fill='#8e9bb5'/>";
    private const string Drops = "<g stroke='#6fb7ff' stroke-width='3.5' stroke-linecap='round'><path d='M22 49l-3 7M32 49l-3 7M42 49l-3 7'/></g>";
    private const string Flakes = "<g fill='#e8f2ff'><circle cx='21' cy='52' r='2.6'/><circle cx='32' cy='55' r='2.6'/><circle cx='43' cy='52' r='2.6'/></g>";
    private const string Bolt = "<path d='M34 40l-8 12h6l-3 9 11-14h-6l4-7z' fill='#ffd24a'/>";
    private const string Fog = "<g stroke='#b4bfd4' stroke-width='4' stroke-linecap='round'><path d='M12 26h40M16 36h36M12 46h40'/></g>";

    public static string Svg(int code, bool isDay = true)
    {
        var body = code switch
        {
            0 => isDay ? Sun : Moon,
            1 => (isDay ? "<g transform='translate(-4 -6) scale(0.78)'>" + Sun + "</g>" : "<g transform='translate(-4 -6) scale(0.78)'>" + Moon + "</g>") + "<g transform='translate(12 14) scale(0.8)'>" + Cloud + "</g>",
            2 => (isDay ? "<g transform='translate(-4 -6) scale(0.7)'>" + Sun + "</g>" : "<g transform='translate(-4 -6) scale(0.7)'>" + Moon + "</g>") + "<g transform='translate(6 8) scale(0.9)'>" + Cloud + "</g>",
            3 => "<g transform='translate(0 4)'>" + Cloud + "</g>",
            45 or 48 => Fog,
            >= 51 and <= 57 => DarkCloud + Drops.Replace("stroke-width='3.5'", "stroke-width='2.5'"),
            >= 61 and <= 67 => DarkCloud + Drops,
            >= 71 and <= 77 => DarkCloud + Flakes,
            >= 80 and <= 82 => DarkCloud + Drops,
            85 or 86 => DarkCloud + Flakes,
            >= 95 => DarkCloud + Bolt,
            _ => Cloud,
        };
        return "<svg class='wx-icon' viewBox='0 0 64 64' aria-hidden='true' focusable='false'>" + body + "</svg>";
    }
}
