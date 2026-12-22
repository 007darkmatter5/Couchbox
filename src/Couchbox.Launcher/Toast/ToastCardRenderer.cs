using Couchbox.Launcher.Apps;

namespace Couchbox.Launcher.Toast;

/// <summary>Where the card sits inside the transparent surface (pixels), and the surface itself.</summary>
public sealed record ToastSurface(int Width, int Height, int CardX, int CardY, int CardW, int CardH, byte[] Bgra);

/// <summary>
/// Draws a notification as a 32-bit premultiplied BGRA picture: a rounded dark card with a thin edge and an amber stripe, a small
/// amber title over a white sentence, in the same Liberation Sans Bold the Loading card uses. cage draws an X11 override-redirect window at
/// the top left whatever position it asks for, so the surface is as wide as the screen (and as tall as it, for the bottom corners) with
/// the card placed inside it and everything else fully transparent. Pure managed code; sizes follow the screen height, so 1080p and 4K look alike.
/// </summary>
public static class ToastCardRenderer
{
    public static readonly (byte R, byte G, byte B) Amber = (255, 176, 32);
    public static readonly (byte R, byte G, byte B) Panel = (16, 22, 36);
    public static readonly (byte R, byte G, byte B) Edge = (58, 70, 98);
    public static readonly (byte R, byte G, byte B) White = (255, 255, 255);
    public const int PanelAlpha = 240;

    /// <summary>Size of everything in pixels for a screen this tall (1.0 at 1080 lines).</summary>
    public static float Unit(int screenHeight) => Math.Max(0.5f, screenHeight / 1080f);

    /// <summary>Surface for the card. Null only when the font is missing (nothing can be drawn).</summary>
    public static ToastSurface? Render(ToastCard card, int screenW, int screenH, LoadingCardFont? font = null)
    {
        font ??= LoadingCardFont.Default;
        if (font is null || screenW < 320 || screenH < 240)
        {
            return null;
        }

        var u = Unit(screenH);
        var margin = (int)MathF.Round(Math.Max(20, screenH * 0.03f));
        var radius = 20f * u;
        var stripe = (int)MathF.Round(8 * u);
        var pad = (int)MathF.Round(26 * u);
        var titleSize = 24f * u;
        var textSize = 32f * u;
        var cardW = (int)Math.Clamp(screenW * 0.30f, 360f * u, 900f * u);
        cardW = Math.Min(cardW, screenW - (2 * margin));
        var textW = cardW - stripe - (2 * pad);

        var title = card.Title.Length > 0 ? Drawable(card.Title).ToUpperInvariant() : "";
        var titleLines = title.Length > 0 ? LoadingCardRenderer.Wrap(font, title, titleSize, textW, 1) : [];
        var message = Drawable(card.Message.Length > 0 ? card.Message : card.Title);
        if (card.Message.Length == 0)
        {
            titleLines = [];
        }

        var lines = LoadingCardRenderer.Wrap(font, message, textSize, textW, 2);
        var titleLine = font.LineHeight(titleSize);
        var textLine = font.LineHeight(textSize);
        var gap = titleLines.Count > 0 ? (int)MathF.Round(6 * u) : 0;
        var cardH = (int)MathF.Round(2 * pad * 0.8f) + (titleLines.Count * titleLine) + gap + (lines.Count * textLine);

        var onRight = card.Corner is ToastCorner.TopRight or ToastCorner.BottomRight;
        var onTop = card.Corner is ToastCorner.TopRight or ToastCorner.TopLeft;
        var surfaceW = screenW;
        var surfaceH = onTop ? cardH + margin : screenH;
        var cardX = onRight ? screenW - cardW - margin : margin;
        var cardY = onTop ? margin : screenH - cardH - margin;
        var bgra = new byte[surfaceW * surfaceH * 4];

        FillCard(bgra, surfaceW, cardX, cardY, cardW, cardH, radius, stripe);

        var penX = cardX + stripe + pad;
        var y = cardY + (int)MathF.Round(pad * 0.8f);
        foreach (var line in titleLines)
        {
            DrawLine(bgra, surfaceW, surfaceH, font, line, titleSize, penX, y, Amber);
            y += titleLine;
        }

        y += gap;
        foreach (var line in lines)
        {
            DrawLine(bgra, surfaceW, surfaceH, font, line, textSize, penX, y, White);
            y += textLine;
        }

        return new ToastSurface(surfaceW, surfaceH, cardX, cardY, cardW, cardH, bgra);
    }

    /// <summary>The font holds U+0020..U+00FF and the ellipsis: dashes and curly quotes (common in titles) become their plain look-alikes instead of "?".</summary>
    public static string Drawable(string text) => text
        .Replace('\u2013', '-').Replace('\u2014', '-').Replace('\u2212', '-')
        .Replace('\u2018', '\'').Replace('\u2019', '\'').Replace('\u201C', '"').Replace('\u201D', '"')
        .Replace('\u00A0', ' ');

    private static void FillCard(byte[] bgra, int stride, int x0, int y0, int w, int h, float radius, int stripe)
    {
        for (var y = 0; y < h; y++)
        {
            for (var x = 0; x < w; x++)
            {
                var outer = Coverage(x, y, w, h, radius, 0);
                if (outer <= 0f)
                {
                    continue;
                }

                var inner = Coverage(x, y, w, h, radius, 2f);
                var (r, g, b) = Panel;
                if (x < stripe)
                {
                    (r, g, b) = Amber;
                }
                else if (inner < 1f)
                {
                    // The two outer pixels are the thin edge.
                    r = Lerp(Edge.R, r, inner);
                    g = Lerp(Edge.G, g, inner);
                    b = Lerp(Edge.B, b, inner);
                }

                var alpha = (x < stripe ? 255 : PanelAlpha) * outer;
                var i = (((y0 + y) * stride) + x0 + x) * 4;
                bgra[i] = (byte)MathF.Round(b * alpha / 255f);
                bgra[i + 1] = (byte)MathF.Round(g * alpha / 255f);
                bgra[i + 2] = (byte)MathF.Round(r * alpha / 255f);
                bgra[i + 3] = (byte)MathF.Round(alpha);
            }
        }
    }

    private static byte Lerp(byte from, byte to, float t) => (byte)MathF.Round(from + ((to - from) * Math.Clamp(t, 0f, 1f)));

    /// <summary>How much of this pixel is inside the rounded rectangle shrunk by <paramref name="inset"/> (0 outside, 1 inside, soft on the edge).</summary>
    public static float Coverage(int x, int y, int w, int h, float radius, float inset)
    {
        var px = x + 0.5f;
        var py = y + 0.5f;
        var r = Math.Max(0f, radius - inset);
        var left = inset;
        var top = inset;
        var right = w - inset;
        var bottom = h - inset;
        var cx = Math.Clamp(px, left + r, right - r);
        var cy = Math.Clamp(py, top + r, bottom - r);
        var d = MathF.Sqrt(((px - cx) * (px - cx)) + ((py - cy) * (py - cy))) - r;
        if (px < left || px > right || py < top || py > bottom)
        {
            return 0f;
        }

        return Math.Clamp(0.5f - d, 0f, 1f);
    }

    private static void DrawLine(byte[] bgra, int stride, int height, LoadingCardFont font, string text, float size, float penX, int top, (byte R, byte G, byte B) color)
    {
        var scale = size / font.Size;
        var baseline = top + (font.Ascent * scale);
        var pen = penX;
        foreach (var c in text)
        {
            var g = font.Glyph(c);
            if (g.W > 0 && g.H > 0)
            {
                DrawGlyph(bgra, stride, height, font, g, pen, baseline, scale, color);
            }

            pen += g.Advance * scale;
        }
    }

    private static void DrawGlyph(byte[] bgra, int stride, int height, LoadingCardFont font, LoadingGlyph g, float pen, float baseline, float scale, (byte R, byte G, byte B) color)
    {
        var x0 = pen + (g.XOff * scale);
        var y0 = baseline + (g.YTop * scale);
        var x1 = x0 + (g.W * scale);
        var y1 = y0 + (g.H * scale);
        var px0 = Math.Max(0, (int)MathF.Floor(x0) - 1);
        var px1 = Math.Min(stride - 1, (int)MathF.Ceiling(x1) + 1);
        var py0 = Math.Max(0, (int)MathF.Floor(y0) - 1);
        var py1 = Math.Min(height - 1, (int)MathF.Ceiling(y1) + 1);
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

                var i = ((py * stride) + px) * 4;
                // Premultiplied "over": result = colour * cover + under * (1 - cover).
                bgra[i] = (byte)Math.Clamp(MathF.Round((color.B * cover) + (bgra[i] * (1 - cover))), 0, 255);
                bgra[i + 1] = (byte)Math.Clamp(MathF.Round((color.G * cover) + (bgra[i + 1] * (1 - cover))), 0, 255);
                bgra[i + 2] = (byte)Math.Clamp(MathF.Round((color.R * cover) + (bgra[i + 2] * (1 - cover))), 0, 255);
                bgra[i + 3] = (byte)Math.Clamp(MathF.Round((255 * cover) + (bgra[i + 3] * (1 - cover))), 0, 255);
            }
        }
    }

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
}
