using StbImageSharp;
using StbImageWriteSharp;
using ReadColor = StbImageSharp.ColorComponents;
using WriteColor = StbImageWriteSharp.ColorComponents;

namespace Couchbox.Tests.Look;

/// <summary>Pictures made in code, so no test file sits in the repo.</summary>
internal static class TestPictures
{
    public delegate (byte R, byte G, byte B, byte A) Pixel(int x, int y);

    public static byte[] Rgba(int w, int h, Pixel pixel)
    {
        var data = new byte[w * h * 4];
        for (var y = 0; y < h; y++)
        {
            for (var x = 0; x < w; x++)
            {
                var (r, g, b, a) = pixel(x, y);
                var o = ((y * w) + x) * 4;
                data[o] = r;
                data[o + 1] = g;
                data[o + 2] = b;
                data[o + 3] = a;
            }
        }

        return data;
    }

    public static byte[] Png(int w, int h, Pixel pixel)
    {
        using var ms = new MemoryStream();
        new ImageWriter().WritePng(Rgba(w, h, pixel), w, h, WriteColor.RedGreenBlueAlpha, ms);
        return ms.ToArray();
    }

    public static byte[] Jpeg(int w, int h, Pixel pixel)
    {
        using var ms = new MemoryStream();
        new ImageWriter().WriteJpg(Rgba(w, h, pixel), w, h, WriteColor.RedGreenBlueAlpha, ms, 90);
        return ms.ToArray();
    }

    public static Pixel Solid(byte r, byte g, byte b, byte a = 255) => (_, _) => (r, g, b, a);

    public static (byte, byte, byte, byte) Gradient(int x, int y) => ((byte)(x % 256), (byte)(y % 256), 128, 255);

    /// <summary>Red on the left half, blue on the right half, a green block in the top left corner: easy to tell turned from not.</summary>
    public static Pixel Marked(int w, int h) => (x, y) =>
        x < w / 4 && y < h / 4 ? ((byte)0, (byte)255, (byte)0, (byte)255)
        : x < w / 2 ? ((byte)255, (byte)0, (byte)0, (byte)255)
        : ((byte)0, (byte)0, (byte)255, (byte)255);

    public static ImageResult Decode(byte[] bytes) => ImageResult.FromMemory(bytes, ReadColor.RedGreenBlueAlpha);

    public static (byte R, byte G, byte B) At(ImageResult image, int x, int y)
    {
        var o = ((y * image.Width) + x) * 4;
        return (image.Data[o], image.Data[o + 1], image.Data[o + 2]);
    }

    /// <summary>Puts an EXIF APP1 with the orientation tag right after the JPEG's start marker.</summary>
    public static byte[] WithOrientation(byte[] jpeg, int orientation, bool littleEndian)
    {
        var tiff = new List<byte>();
        void U16(int v)
        {
            if (littleEndian)
            {
                tiff.Add((byte)v);
                tiff.Add((byte)(v >> 8));
            }
            else
            {
                tiff.Add((byte)(v >> 8));
                tiff.Add((byte)v);
            }
        }

        void U32(int v)
        {
            if (littleEndian)
            {
                U16(v & 0xFFFF);
                U16(v >> 16);
            }
            else
            {
                U16(v >> 16);
                U16(v & 0xFFFF);
            }
        }

        tiff.Add((byte)(littleEndian ? 'I' : 'M'));
        tiff.Add((byte)(littleEndian ? 'I' : 'M'));
        U16(42);
        U32(8);
        U16(1); // one entry
        U16(0x0112);
        U16(3); // SHORT
        U32(1);
        U16(orientation);
        U16(0);
        U32(0); // no next directory

        var body = new List<byte>("Exif\0\0"u8.ToArray());
        body.AddRange(tiff);
        var length = body.Count + 2;

        var result = new List<byte> { 0xFF, 0xD8, 0xFF, 0xE1, (byte)(length >> 8), (byte)length };
        result.AddRange(body);
        result.AddRange(jpeg.AsSpan(2).ToArray());
        return result.ToArray();
    }

    /// <summary>A PNG that only has a signature and a header (no picture data) claiming this size.</summary>
    public static byte[] PngHeaderOnly(int w, int h)
    {
        var bytes = new List<byte> { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13 };
        bytes.AddRange("IHDR"u8.ToArray());
        foreach (var v in new[] { w, h })
        {
            bytes.AddRange([(byte)(v >> 24), (byte)(v >> 16), (byte)(v >> 8), (byte)v]);
        }

        bytes.AddRange([8, 6, 0, 0, 0]);
        return bytes.ToArray();
    }
}
