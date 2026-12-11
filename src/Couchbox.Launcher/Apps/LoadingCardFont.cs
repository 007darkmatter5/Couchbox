using System.Globalization;
using StbImageSharp;

namespace Couchbox.Launcher.Apps;

/// <summary>One glyph of the atlas: pen step, where its bitmap sits from the pen and the baseline (at 64 px), and where it is in the atlas.</summary>
public readonly record struct LoadingGlyph(char Char, float Advance, int XOff, int YTop, int W, int H, int AtlasX, int AtlasY);

/// <summary>
/// The Loading card's font: an embedded 8-bit coverage atlas of Liberation Sans Bold at 64 px (SIL OFL, see
/// Apps/LoadingCard/OFL.txt) and its metrics, both made by scripts/gen-loading-font.py. U+0020..U+00FF and the ellipsis;
/// any other character is drawn as "?". There is no font renderer in the app: this lays text out and scales it.
/// </summary>
public sealed class LoadingCardFont
{
    public const char Ellipsis = '…';

    private static readonly Lazy<LoadingCardFont?> Embedded = new(LoadEmbedded);

    private readonly Dictionary<char, LoadingGlyph> _glyphs;

    public LoadingCardFont(byte[] atlas, int atlasWidth, int atlasHeight, string metrics)
    {
        Atlas = atlas;
        AtlasWidth = atlasWidth;
        AtlasHeight = atlasHeight;
        _glyphs = [];
        foreach (var raw in metrics.Split('\n'))
        {
            var f = raw.Trim().Split(' ');
            if (f.Length == 2 && f[0] == "size")
            {
                Size = int.Parse(f[1], CultureInfo.InvariantCulture);
            }
            else if (f.Length == 2 && f[0] == "ascent")
            {
                Ascent = int.Parse(f[1], CultureInfo.InvariantCulture);
            }
            else if (f.Length == 2 && f[0] == "descent")
            {
                Descent = int.Parse(f[1], CultureInfo.InvariantCulture);
            }
            else if (f.Length == 9 && f[0] == "g")
            {
                var cp = int.Parse(f[1], CultureInfo.InvariantCulture);
                _glyphs[(char)cp] = new LoadingGlyph(
                    (char)cp,
                    float.Parse(f[2], CultureInfo.InvariantCulture),
                    int.Parse(f[3], CultureInfo.InvariantCulture),
                    int.Parse(f[4], CultureInfo.InvariantCulture),
                    int.Parse(f[5], CultureInfo.InvariantCulture),
                    int.Parse(f[6], CultureInfo.InvariantCulture),
                    int.Parse(f[7], CultureInfo.InvariantCulture),
                    int.Parse(f[8], CultureInfo.InvariantCulture));
            }
        }

        if (Size <= 0 || !_glyphs.ContainsKey('?') || !_glyphs.ContainsKey(' '))
        {
            throw new InvalidDataException("font metrics are incomplete");
        }
    }

    /// <summary>The font in this assembly, or null if it can't be read (then there is no card).</summary>
    public static LoadingCardFont? Default => Embedded.Value;

    public byte[] Atlas { get; }

    public int AtlasWidth { get; }

    public int AtlasHeight { get; }

    /// <summary>The pixel size the atlas was drawn at.</summary>
    public int Size { get; private set; }

    public int Ascent { get; private set; }

    public int Descent { get; private set; }

    /// <summary>The glyph for a character; anything the atlas does not hold gives "?".</summary>
    public LoadingGlyph Glyph(char c)
    {
        if (c == ' ')
        {
            c = ' ';
        }

        return _glyphs.TryGetValue(c, out var g) ? g : _glyphs['?'];
    }

    /// <summary>The width of the text in pixels when the font is drawn at <paramref name="pixelSize"/> (the em size, not the line height).</summary>
    public float Measure(string text, float pixelSize)
    {
        var scale = pixelSize / Size;
        var width = 0f;
        foreach (var c in text)
        {
            width += Glyph(c).Advance * scale;
        }

        return width;
    }

    /// <summary>The distance from one baseline to the next at this pixel size.</summary>
    public int LineHeight(float pixelSize) => (int)MathF.Ceiling((Ascent + Descent) * pixelSize / Size);

    private static LoadingCardFont? LoadEmbedded()
    {
        try
        {
            var assembly = typeof(LoadingCardFont).Assembly;
            using var png = assembly.GetManifestResourceStream("LoadingCard.font.png");
            using var txt = assembly.GetManifestResourceStream("LoadingCard.font.txt");
            if (png is null || txt is null)
            {
                return null;
            }

            var image = ImageResult.FromStream(png, ColorComponents.Grey);
            using var reader = new StreamReader(txt);
            return new LoadingCardFont(image.Data, image.Width, image.Height, reader.ReadToEnd());
        }
        catch (Exception)
        {
            return null;
        }
    }
}
