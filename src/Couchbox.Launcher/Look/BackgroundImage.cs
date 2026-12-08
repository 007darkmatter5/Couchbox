using StbImageSharp;
using StbImageWriteSharp;
using ReadColor = StbImageSharp.ColorComponents;
using WriteColor = StbImageWriteSharp.ColorComponents;

namespace Couchbox.Launcher.Look;

public enum PictureKind
{
    None,
    Png,
    Jpeg,
}

/// <summary>What the first bytes say. Width and height are 0 when the header is cut short.</summary>
public readonly record struct PictureInfo(PictureKind Kind, int Width, int Height, int Orientation);

/// <summary>The outcome of <see cref="BackgroundImage.Process"/>: the final bytes, or why not.</summary>
public sealed record LookProcessed(LookFailure Failure, byte[]? Bytes, string? Extension)
{
    public bool Ok => Failure == LookFailure.None;

    public static LookProcessed Fail(LookFailure failure) => new(failure, null, null);
}

/// <summary>
/// Checks a picture by its first bytes, then makes it a sensible size for a 1920 x 1080 screen. Pure managed code
/// (no native library, same on pc and Pi). Nothing here touches a file.
/// </summary>
public static class BackgroundImage
{
    public const int MaxFileBytes = 12 * 1024 * 1024;
    public const long MaxPixels = 40_000_000;
    public const int TargetWidth = 1920;
    public const int TargetHeight = 1080;
    public const int KeepAsIsBytes = 3 * 1024 * 1024;
    public const int JpegQuality = 85;

    // The Home background colour: transparent parts of a picture show this.
    private const int BgR = 0x07, BgG = 0x08, BgB = 0x0c;

    private static ReadOnlySpan<byte> PngSignature => [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    // ---- header ----------------------------------------------------------------------

    public static PictureInfo Inspect(ReadOnlySpan<byte> head)
    {
        if (head.StartsWith(PngSignature))
        {
            // IHDR is the first chunk: length(4) "IHDR"(4) width(4) height(4).
            if (head.Length < 24 || !head.Slice(12, 4).SequenceEqual("IHDR"u8))
            {
                return new PictureInfo(PictureKind.Png, 0, 0, 1);
            }

            return new PictureInfo(PictureKind.Png, ReadBe32(head, 16), ReadBe32(head, 20), 1);
        }

        if (head.Length >= 2 && head[0] == 0xFF && head[1] == 0xD8)
        {
            return InspectJpeg(head, out _);
        }

        return new PictureInfo(PictureKind.None, 0, 0, 1);
    }

    private static int ReadBe32(ReadOnlySpan<byte> s, int at)
    {
        var v = ((uint)s[at] << 24) | ((uint)s[at + 1] << 16) | ((uint)s[at + 2] << 8) | s[at + 3];
        return v > int.MaxValue ? int.MaxValue : (int)v;
    }

    // scanStart is where the first scan's data begins (-1 if the walk never got there).
    private static PictureInfo InspectJpeg(ReadOnlySpan<byte> s, out int scanStart)
    {
        scanStart = -1;
        int width = 0, height = 0;
        var orientation = 1;
        var i = 2;
        while (i + 1 < s.Length && s[i] == 0xFF)
        {
            var marker = s[i + 1];
            if (marker == 0xFF)
            {
                i++; // fill byte
                continue;
            }

            if (marker == 0x01 || (marker >= 0xD0 && marker <= 0xD8))
            {
                i += 2; // no length
                continue;
            }

            if (marker == 0xD9 || i + 3 >= s.Length)
            {
                break; // end of picture before any size was seen
            }

            var len = (s[i + 2] << 8) | s[i + 3];
            if (len < 2)
            {
                break;
            }

            if (marker == 0xDA)
            {
                scanStart = i + 2 + len;
                break; // the scan starts and no size was seen
            }

            var body = i + 4;
            var end = Math.Min(s.Length, i + 2 + len);
            var isSof = marker is >= 0xC0 and <= 0xCF && marker != 0xC4 && marker != 0xC8 && marker != 0xCC;
            if (isSof)
            {
                if (body + 5 > s.Length)
                {
                    break;
                }

                if (width == 0)
                {
                    height = (s[body + 1] << 8) | s[body + 2];
                    width = (s[body + 3] << 8) | s[body + 4];
                }
            }

            if (marker == 0xE1)
            {
                orientation = ReadExifOrientation(s[body..end], orientation);
            }

            i += 2 + len;
        }

        return new PictureInfo(PictureKind.Jpeg, width, height, orientation);
    }

    // APP1 "Exif\0\0" + a TIFF block: byte order, 42, offset of the first directory, then 12-byte entries.
    private static int ReadExifOrientation(ReadOnlySpan<byte> app1, int fallback)
    {
        if (app1.Length < 14 || !app1[..6].SequenceEqual("Exif\0\0"u8))
        {
            return fallback;
        }

        var tiff = app1[6..];
        bool little;
        if (tiff[0] == 'I' && tiff[1] == 'I')
        {
            little = true;
        }
        else if (tiff[0] == 'M' && tiff[1] == 'M')
        {
            little = false;
        }
        else
        {
            return fallback;
        }

        if (U16(tiff, 2, little) != 42)
        {
            return fallback;
        }

        var ifd = U32(tiff, 4, little);
        if (ifd < 8 || ifd + 2 > tiff.Length)
        {
            return fallback;
        }

        var count = U16(tiff, (int)ifd, little);
        for (var n = 0; n < count; n++)
        {
            var entry = (int)ifd + 2 + (n * 12);
            if (entry + 12 > tiff.Length)
            {
                break;
            }

            if (U16(tiff, entry, little) == 0x0112)
            {
                var v = U16(tiff, entry + 8, little);
                return v is >= 1 and <= 8 ? v : fallback;
            }
        }

        return fallback;
    }

    private static int U16(ReadOnlySpan<byte> s, int at, bool little) =>
        little ? s[at] | (s[at + 1] << 8) : (s[at] << 8) | s[at + 1];

    private static long U32(ReadOnlySpan<byte> s, int at, bool little) => little
        ? s[at] | ((long)s[at + 1] << 8) | ((long)s[at + 2] << 16) | ((long)s[at + 3] << 24)
        : ((long)s[at] << 24) | ((long)s[at + 1] << 16) | ((long)s[at + 2] << 8) | s[at + 3];

    // ---- process ---------------------------------------------------------------------

    /// <summary>Check, decode, shrink, turn and re-encode. Slow and memory-hungry for big pictures: call it on a pool thread.</summary>
    public static LookProcessed Process(byte[] bytes)
    {
        if (bytes.Length > MaxFileBytes)
        {
            return LookProcessed.Fail(LookFailure.TooBigFile);
        }

        var info = Inspect(bytes);
        if (info.Kind == PictureKind.None)
        {
            return LookProcessed.Fail(LookFailure.NotAPicture);
        }

        if (info.Width <= 0 || info.Height <= 0)
        {
            return LookProcessed.Fail(LookFailure.Unreadable);
        }

        if ((long)info.Width * info.Height > MaxPixels)
        {
            return LookProcessed.Fail(LookFailure.TooManyPixels);
        }

        // The decoder does not complain about a JPEG that stops half way (it fills in grey), so look for the end
        // marker ourselves. FF D9 cannot appear inside scan data (an FF there is always stuffed as FF 00).
        if (info.Kind == PictureKind.Jpeg)
        {
            InspectJpeg(bytes, out var scanStart);
            if (scanStart < 0 || scanStart >= bytes.Length || bytes.AsSpan(scanStart).IndexOf(new byte[] { 0xFF, 0xD9 }) < 0)
            {
                return LookProcessed.Fail(LookFailure.Unreadable);
            }
        }

        try
        {
            var image = ImageResult.FromMemory(bytes, ReadColor.RedGreenBlueAlpha);
            var w = image.Width;
            var h = image.Height;
            if (w <= 0 || h <= 0 || image.Data.Length < (long)w * h * 4)
            {
                return LookProcessed.Fail(LookFailure.Unreadable);
            }

            var turned = info.Orientation >= 5;
            var cover = Math.Max((double)TargetWidth / (turned ? h : w), (double)TargetHeight / (turned ? w : h));

            // Already no bigger than needed, small file, upright: leave the user's file alone.
            if (cover >= 1 && bytes.Length <= KeepAsIsBytes && info.Orientation == 1)
            {
                return new LookProcessed(LookFailure.None, bytes, info.Kind == PictureKind.Png ? ".png" : ".jpg");
            }

            var scale = Math.Min(1.0, cover);
            var tw = Math.Max(1, (int)Math.Round(w * scale));
            var th = Math.Max(1, (int)Math.Round(h * scale));
            var rgb = Shrink(image.Data, w, h, tw, th);
            image = null!; // the decoded source can be collected before the turn and the encode

            if (info.Orientation != 1)
            {
                (rgb, tw, th) = Turn(rgb, tw, th, info.Orientation);
            }

            using var ms = new MemoryStream();
            new ImageWriter().WriteJpg(rgb, tw, th, WriteColor.RedGreenBlue, ms, JpegQuality);
            return new LookProcessed(LookFailure.None, ms.ToArray(), ".jpg");
        }
        catch (Exception)
        {
            return LookProcessed.Fail(LookFailure.Unreadable);
        }
    }

    /// <summary>
    /// Area-average (box) resize of RGBA to opaque RGB, one destination row at a time. Colours are weighted by
    /// alpha and the missing alpha is filled with the dark background colour, so transparency is composited here.
    /// </summary>
    public static byte[] Shrink(byte[] rgba, int w, int h, int tw, int th)
    {
        var result = new byte[checked(tw * th * 3)];

        // For each destination column: the first source column and the weight of each source column it covers.
        var xFirst = new int[tw];
        var xStart = new int[tw + 1];
        var weights = new List<double>(w + tw);
        var xRatio = (double)w / tw;
        for (var dx = 0; dx < tw; dx++)
        {
            var a = dx * xRatio;
            var b = Math.Min(w, (dx + 1) * xRatio);
            var first = Math.Min(w - 1, (int)a);
            xFirst[dx] = first;
            xStart[dx] = weights.Count;
            for (var sx = first; sx < w && sx < b; sx++)
            {
                var wt = Math.Min(sx + 1, b) - Math.Max(sx, a);
                if (wt > 0)
                {
                    weights.Add(wt);
                }
            }

            if (weights.Count == xStart[dx])
            {
                weights.Add(1);
            }
        }

        xStart[tw] = weights.Count;
        var xw = weights.ToArray();

        var accR = new double[tw];
        var accG = new double[tw];
        var accB = new double[tw];
        var accA = new double[tw];
        var accW = new double[tw];
        var yRatio = (double)h / th;

        for (var dy = 0; dy < th; dy++)
        {
            Array.Clear(accR);
            Array.Clear(accG);
            Array.Clear(accB);
            Array.Clear(accA);
            Array.Clear(accW);

            var ya = dy * yRatio;
            var yb = Math.Min(h, (dy + 1) * yRatio);
            var firstRow = Math.Min(h - 1, (int)ya);
            var any = false;
            for (var sy = firstRow; sy < h && (sy < yb || !any); sy++)
            {
                var wy = Math.Min(sy + 1, yb) - Math.Max(sy, ya);
                if (wy <= 0)
                {
                    if (any)
                    {
                        continue;
                    }

                    wy = 1;
                }

                any = true;
                var row = sy * w * 4;
                for (var dx = 0; dx < tw; dx++)
                {
                    var p = row + (xFirst[dx] * 4);
                    double r = 0, g = 0, b = 0, al = 0, wsum = 0;
                    for (var k = xStart[dx]; k < xStart[dx + 1]; k++, p += 4)
                    {
                        var wt = xw[k];
                        var a = rgba[p + 3] / 255.0 * wt;
                        r += rgba[p] * a;
                        g += rgba[p + 1] * a;
                        b += rgba[p + 2] * a;
                        al += a;
                        wsum += wt;
                    }

                    accR[dx] += r * wy;
                    accG[dx] += g * wy;
                    accB[dx] += b * wy;
                    accA[dx] += al * wy;
                    accW[dx] += wsum * wy;
                }
            }

            var o = dy * tw * 3;
            for (var dx = 0; dx < tw; dx++)
            {
                var total = accW[dx];
                var clear = total - accA[dx]; // how much of the area was see-through
                result[o++] = ToByte((accR[dx] + (BgR * clear)) / total);
                result[o++] = ToByte((accG[dx] + (BgG * clear)) / total);
                result[o++] = ToByte((accB[dx] + (BgB * clear)) / total);
            }
        }

        return result;
    }

    private static byte ToByte(double v) => v <= 0 ? (byte)0 : v >= 255 ? (byte)255 : (byte)(v + 0.5);

    /// <summary>Applies an EXIF orientation (2 to 8) to RGB pixels. Returns the new buffer and its size.</summary>
    public static (byte[] Rgb, int Width, int Height) Turn(byte[] rgb, int w, int h, int orientation)
    {
        var swap = orientation >= 5;
        var dw = swap ? h : w;
        var dh = swap ? w : h;
        var result = new byte[rgb.Length];
        for (var dy = 0; dy < dh; dy++)
        {
            for (var dx = 0; dx < dw; dx++)
            {
                int sx, sy;
                switch (orientation)
                {
                    case 2: sx = w - 1 - dx; sy = dy; break;
                    case 3: sx = w - 1 - dx; sy = h - 1 - dy; break;
                    case 4: sx = dx; sy = h - 1 - dy; break;
                    case 5: sx = dy; sy = dx; break;
                    case 6: sx = dy; sy = h - 1 - dx; break;
                    case 7: sx = w - 1 - dy; sy = h - 1 - dx; break;
                    case 8: sx = w - 1 - dy; sy = dx; break;
                    default: sx = dx; sy = dy; break;
                }

                var s = ((sy * w) + sx) * 3;
                var d = ((dy * dw) + dx) * 3;
                result[d] = rgb[s];
                result[d + 1] = rgb[s + 1];
                result[d + 2] = rgb[s + 2];
            }
        }

        return (result, dw, dh);
    }
}
