using StbImageSharp;
using StbImageWriteSharp;
using ReadColor = StbImageSharp.ColorComponents;
using WriteColor = StbImageWriteSharp.ColorComponents;

namespace Couchbox.Launcher.Apps;

public readonly record struct CardRect(int X, int Y, int W, int H);

/// <summary>Where everything went on the card (pixels of the 1280 x 720 picture). Art is null when the card has none.</summary>
public sealed record LoadingCardLayout(CardRect? Art, IReadOnlyList<string> TitleLines, CardRect Title, CardRect Loading);

/// <summary>
/// Draws the Loading card: 1280 x 720, 24-bit RGB (RetroArch stretches the overlay to the screen). Dark background like the
/// launcher's; the game's box art scaled to fit (at most 40% of the width and 52% of the height, aspect kept, centred, in the upper
/// part), the game's name below it (white, at most two lines in 80% of the width, ellipsis if longer) and "Loading…" (muted).
/// Without art the name block sits in the middle of the screen. All text comes from <see cref="LoadingCardFont"/>.
/// Pure managed code and no file access: it is the same on a PC and a Pi.
/// </summary>
public static class LoadingCardRenderer
{
    public const int Width = 1280;
    public const int Height = 720;
    public const string LoadingText = "Loading…";

    public static readonly (byte R, byte G, byte B) Background = (6, 8, 13);
    public static readonly (byte R, byte G, byte B) TitleColor = (255, 255, 255);
    public static readonly (byte R, byte G, byte B) MutedColor = (160, 168, 184);

    public const float TitleSize = 56;
    public const float LoadingSize = 34;
    public const int MaxTitleLines = 2;

    /// <summary>Longer names are cut before they are laid out (a title this long ends in an ellipsis anyway).</summary>
    public const int MaxTitleChars = 200;

    public const int TopMargin = 56;
    public const int ArtGap = 40;
    public const int TitleGap = 22;
    public const double ArtMaxWidth = 0.40;
    public const double ArtMaxHeight = 0.52;
    public const double TextMaxWidth = 0.80;

    /// <summary>Art bigger than this many pixels is not used (decoding it would take too long); the card is then drawn without art.</summary>
    public const long MaxArtPixels = 16_000_000;

    /// <summary>Art is enlarged at most this much, so a tiny icon is not blown up into mush.</summary>
    public const double MaxUpscale = 2.0;

    /// <summary>The card as PNG bytes. A broken picture is left out (the card is still made); a missing font throws.</summary>
    public static byte[] RenderPng(string title, byte[]? art, LoadingCardFont? font = null)
    {
        var (rgb, _) = RenderPixels(title, art, font);
        using var ms = new MemoryStream(Width * Height / 8);
        new ImageWriter().WritePng(rgb, Width, Height, WriteColor.RedGreenBlue, ms);
        return ms.ToArray();
    }

    public static (byte[] Rgb, LoadingCardLayout Layout) RenderPixels(string title, byte[]? art, LoadingCardFont? font = null)
    {
        font ??= LoadingCardFont.Default ?? throw new InvalidOperationException("The card font is missing.");
        var rgb = new byte[Width * Height * 3];
        for (var i = 0; i < rgb.Length; i += 3)
        {
            rgb[i] = Background.R;
            rgb[i + 1] = Background.G;
            rgb[i + 2] = Background.B;
        }

        var picture = Decode(art);
        var lines = Wrap(font, title, TitleSize, (int)(Width * TextMaxWidth), MaxTitleLines);
        var titleLine = font.LineHeight(TitleSize);
        var loadingLine = font.LineHeight(LoadingSize);
        var textHeight = (lines.Count * titleLine) + TitleGap + loadingLine;

        CardRect? artRect = null;
        int textTop;
        if (picture is not null)
        {
            var maxW = (int)(Width * ArtMaxWidth);
            var maxH = (int)(Height * ArtMaxHeight);
            var scale = Math.Min(Math.Min((double)maxW / picture.Width, (double)maxH / picture.Height), MaxUpscale);
            var w = Math.Max(1, (int)Math.Round(picture.Width * scale));
            var h = Math.Max(1, (int)Math.Round(picture.Height * scale));
            artRect = new CardRect((Width - w) / 2, TopMargin, w, h);
            DrawArt(rgb, picture, artRect.Value);
            textTop = TopMargin + h + ArtGap;
        }
        else
        {
            textTop = Math.Max(0, (Height - textHeight) / 2);
        }

        var titleWidth = 0;
        for (var i = 0; i < lines.Count; i++)
        {
            var width = DrawCentered(rgb, font, lines[i], TitleSize, textTop + (i * titleLine), TitleColor);
            titleWidth = Math.Max(titleWidth, width);
        }

        var loadingTop = textTop + (lines.Count * titleLine) + TitleGap;
        var loadingWidth = DrawCentered(rgb, font, LoadingText, LoadingSize, loadingTop, MutedColor);
        return (rgb, new LoadingCardLayout(
            artRect,
            lines,
            new CardRect((Width - titleWidth) / 2, textTop, titleWidth, lines.Count * titleLine),
            new CardRect((Width - loadingWidth) / 2, loadingTop, loadingWidth, loadingLine)));
    }

    /// <summary>
    /// The name cut into at most <paramref name="maxLines"/> lines that each fit <paramref name="maxWidth"/>. Words stay whole
    /// unless one is wider than a line. Whatever does not fit ends the last line with an ellipsis. Control characters count as spaces.
    /// </summary>
    public static IReadOnlyList<string> Wrap(LoadingCardFont font, string title, float pixelSize, int maxWidth, int maxLines)
    {
        var words = Clean(title.Length > MaxTitleChars ? title[..MaxTitleChars] : title).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var lines = new List<string>();
        var current = string.Empty;
        foreach (var raw in words)
        {
            var word = raw;
            var candidate = current.Length == 0 ? word : current + " " + word;
            if (font.Measure(candidate, pixelSize) <= maxWidth)
            {
                current = candidate;
                continue;
            }

            if (current.Length > 0)
            {
                lines.Add(current);
                current = string.Empty;
            }

            // A word wider than a whole line is broken where it stops fitting.
            while (font.Measure(word, pixelSize) > maxWidth)
            {
                var take = 1;
                while (take < word.Length && font.Measure(word[..(take + 1)], pixelSize) <= maxWidth)
                {
                    take++;
                }

                lines.Add(word[..take]);
                word = word[take..];
                if (lines.Count > maxLines)
                {
                    break;
                }
            }

            current = word;
            if (lines.Count > maxLines)
            {
                break;
            }
        }

        if (current.Length > 0)
        {
            lines.Add(current);
        }

        if (lines.Count == 0)
        {
            return [string.Empty];
        }

        if (lines.Count <= maxLines)
        {
            return lines;
        }

        var last = lines[maxLines - 1];
        while (last.Length > 0 && font.Measure(last + LoadingCardFont.Ellipsis, pixelSize) > maxWidth)
        {
            last = last[..^1];
        }

        lines = lines.GetRange(0, maxLines);
        lines[maxLines - 1] = last.TrimEnd() + LoadingCardFont.Ellipsis;
        return lines;
    }

    // Control characters become spaces; a surrogate pair (an emoji) becomes one "?" so it is not drawn as two.
    private static string Clean(string title)
    {
        var sb = new System.Text.StringBuilder(title.Length);
        for (var i = 0; i < title.Length; i++)
        {
            var c = title[i];
            if (char.IsHighSurrogate(c) && i + 1 < title.Length && char.IsLowSurrogate(title[i + 1]))
            {
                sb.Append('?');
                i++;
            }
            else
            {
                sb.Append(char.IsControl(c) ? ' ' : c);
            }
        }

        return sb.ToString();
    }

    private static int DrawCentered(byte[] rgb, LoadingCardFont font, string text, float pixelSize, int top, (byte R, byte G, byte B) color)
    {
        var width = (int)MathF.Ceiling(font.Measure(text, pixelSize));
        var scale = pixelSize / font.Size;
        var pen = (Width - font.Measure(text, pixelSize)) / 2f;
        var baseline = top + (font.Ascent * scale);
        foreach (var c in text)
        {
            var g = font.Glyph(c);
            if (g.W > 0 && g.H > 0)
            {
                DrawGlyph(rgb, font, g, pen, baseline, scale, color);
            }

            pen += g.Advance * scale;
        }

        return width;
    }

    // The glyph's coverage is read from the atlas with bilinear filtering (the atlas is 64 px, the card text smaller).
    private static void DrawGlyph(byte[] rgb, LoadingCardFont font, LoadingGlyph g, float pen, float baseline, float scale, (byte R, byte G, byte B) color)
    {
        var x0 = pen + (g.XOff * scale);
        var y0 = baseline + (g.YTop * scale);
        var x1 = x0 + (g.W * scale);
        var y1 = y0 + (g.H * scale);
        var px0 = Math.Max(0, (int)MathF.Floor(x0) - 1);
        var px1 = Math.Min(Width - 1, (int)MathF.Ceiling(x1) + 1);
        var py0 = Math.Max(0, (int)MathF.Floor(y0) - 1);
        var py1 = Math.Min(Height - 1, (int)MathF.Ceiling(y1) + 1);
        for (var py = py0; py <= py1; py++)
        {
            var v = ((py + 0.5f - y0) / scale) - 0.5f + g.AtlasY;
            for (var px = px0; px <= px1; px++)
            {
                var u = ((px + 0.5f - x0) / scale) - 0.5f + g.AtlasX;
                var cover = Sample(font, g, u, v);
                if (cover <= 0f)
                {
                    continue;
                }

                var i = ((py * Width) + px) * 3;
                rgb[i] = Mix(rgb[i], color.R, cover);
                rgb[i + 1] = Mix(rgb[i + 1], color.G, cover);
                rgb[i + 2] = Mix(rgb[i + 2], color.B, cover);
            }
        }
    }

    private static byte Mix(byte under, byte over, float cover) => (byte)Math.Clamp((int)MathF.Round(under + ((over - under) * cover)), 0, 255);

    // Only the glyph's own bitmap counts: the pixels next to it in the atlas belong to other glyphs.
    private static float Sample(LoadingCardFont font, LoadingGlyph g, float u, float v)
    {
        var x = (int)MathF.Floor(u);
        var y = (int)MathF.Floor(v);
        var fx = u - x;
        var fy = v - y;
        var a = Texel(font, g, x, y);
        var b = Texel(font, g, x + 1, y);
        var c = Texel(font, g, x, y + 1);
        var d = Texel(font, g, x + 1, y + 1);
        return (((a * (1 - fx)) + (b * fx)) * (1 - fy)) + (((c * (1 - fx)) + (d * fx)) * fy);
    }

    private static float Texel(LoadingCardFont font, LoadingGlyph g, int x, int y) =>
        x < g.AtlasX || y < g.AtlasY || x >= g.AtlasX + g.W || y >= g.AtlasY + g.H || x >= font.AtlasWidth || y >= font.AtlasHeight
            ? 0f
            : font.Atlas[(y * font.AtlasWidth) + x] / 255f;

    private static ImageResult? Decode(byte[]? art)
    {
        if (art is null || art.Length == 0)
        {
            return null;
        }

        try
        {
            var info = ImageInfo.FromStream(new MemoryStream(art));
            if (info is null || info.Value.Width <= 0 || info.Value.Height <= 0 || (long)info.Value.Width * info.Value.Height > MaxArtPixels)
            {
                return null;
            }

            var image = ImageResult.FromMemory(art, ReadColor.RedGreenBlueAlpha);
            return image.Width > 0 && image.Height > 0 && image.Data.Length >= (long)image.Width * image.Height * 4 ? image : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    // Area average when shrinking, bilinear when enlarging; transparent parts show the card background.
    private static void DrawArt(byte[] rgb, ImageResult src, CardRect to)
    {
        var data = src.Data;
        var sw = src.Width;
        var sh = src.Height;
        var rx = (double)sw / to.W;
        var ry = (double)sh / to.H;
        for (var y = 0; y < to.H; y++)
        {
            var sy0 = y * ry;
            var sy1 = (y + 1) * ry;
            for (var x = 0; x < to.W; x++)
            {
                var sx0 = x * rx;
                var sx1 = (x + 1) * rx;
                double r, g, b;
                if (rx <= 1 && ry <= 1)
                {
                    (r, g, b) = Bilinear(data, sw, sh, ((sx0 + sx1) / 2) - 0.5, ((sy0 + sy1) / 2) - 0.5);
                }
                else
                {
                    double sr = 0, sg = 0, sb = 0;
                    var n = 0;
                    var ix1 = Math.Min(sw, Math.Max((int)Math.Ceiling(sx1), (int)sx0 + 1));
                    var iy1 = Math.Min(sh, Math.Max((int)Math.Ceiling(sy1), (int)sy0 + 1));
                    for (var iy = (int)sy0; iy < iy1; iy++)
                    {
                        for (var ix = (int)sx0; ix < ix1; ix++)
                        {
                            var (pr, pg, pb) = Pixel(data, ((iy * sw) + ix) * 4);
                            sr += pr;
                            sg += pg;
                            sb += pb;
                            n++;
                        }
                    }

                    (r, g, b) = n == 0 ? (Background.R, Background.G, Background.B) : (sr / n, sg / n, sb / n);
                }

                var i = (((to.Y + y) * Width) + to.X + x) * 3;
                rgb[i] = (byte)Math.Clamp((int)Math.Round(r), 0, 255);
                rgb[i + 1] = (byte)Math.Clamp((int)Math.Round(g), 0, 255);
                rgb[i + 2] = (byte)Math.Clamp((int)Math.Round(b), 0, 255);
            }
        }
    }

    private static (double R, double G, double B) Pixel(byte[] data, int at)
    {
        var a = data[at + 3] / 255.0;
        return (
            (data[at] * a) + (Background.R * (1 - a)),
            (data[at + 1] * a) + (Background.G * (1 - a)),
            (data[at + 2] * a) + (Background.B * (1 - a)));
    }

    private static (double R, double G, double B) Bilinear(byte[] data, int w, int h, double x, double y)
    {
        var x0 = (int)Math.Floor(x);
        var y0 = (int)Math.Floor(y);
        var fx = x - x0;
        var fy = y - y0;
        double r = 0, g = 0, b = 0;
        for (var k = 0; k < 4; k++)
        {
            var sx = Math.Clamp(x0 + (k & 1), 0, w - 1);
            var sy = Math.Clamp(y0 + (k >> 1), 0, h - 1);
            var weight = ((k & 1) == 0 ? 1 - fx : fx) * ((k >> 1) == 0 ? 1 - fy : fy);
            var (pr, pg, pb) = Pixel(data, ((sy * w) + sx) * 4);
            r += pr * weight;
            g += pg * weight;
            b += pb * weight;
        }

        return (r, g, b);
    }
}
