using Couchbox.Launcher.Look;
using Xunit;

namespace Couchbox.Tests.Look;

public class BackgroundImageTests
{
    private static LookProcessed Ok(byte[] bytes)
    {
        var r = BackgroundImage.Process(bytes);
        Assert.True(r.Ok, "failed with " + r.Failure);
        return r;
    }

    // ---- Inspect ---------------------------------------------------------------------

    [Fact]
    public void Inspect_reads_png_size_from_the_header()
    {
        var info = BackgroundImage.Inspect(TestPictures.Png(30, 20, TestPictures.Solid(1, 2, 3)));
        Assert.Equal(new PictureInfo(PictureKind.Png, 30, 20, 1), info);
    }

    [Fact]
    public void Inspect_reads_jpeg_size_without_decoding()
    {
        var info = BackgroundImage.Inspect(TestPictures.Jpeg(50, 40, TestPictures.Solid(1, 2, 3)));
        Assert.Equal(PictureKind.Jpeg, info.Kind);
        Assert.Equal(50, info.Width);
        Assert.Equal(40, info.Height);
        Assert.Equal(1, info.Orientation);
    }

    [Theory]
    [InlineData(1, true)]
    [InlineData(3, true)]
    [InlineData(6, false)]
    [InlineData(8, false)]
    [InlineData(8, true)]
    public void Inspect_reads_exif_orientation_in_both_byte_orders(int orientation, bool little)
    {
        var jpeg = TestPictures.WithOrientation(TestPictures.Jpeg(16, 8, TestPictures.Solid(1, 2, 3)), orientation, little);
        var info = BackgroundImage.Inspect(jpeg);
        Assert.Equal(orientation, info.Orientation);
        Assert.Equal(16, info.Width);
        Assert.Equal(8, info.Height);
    }

    [Fact]
    public void Inspect_ignores_an_orientation_outside_1_to_8()
    {
        var jpeg = TestPictures.WithOrientation(TestPictures.Jpeg(16, 8, TestPictures.Solid(1, 2, 3)), 9, true);
        Assert.Equal(1, BackgroundImage.Inspect(jpeg).Orientation);
    }

    [Fact]
    public void Inspect_says_none_for_anything_else()
    {
        Assert.Equal(PictureKind.None, BackgroundImage.Inspect("GIF89a......"u8).Kind);
        Assert.Equal(PictureKind.None, BackgroundImage.Inspect([]).Kind);
        Assert.Equal(PictureKind.None, BackgroundImage.Inspect([0xFF]).Kind);
    }

    [Fact]
    public void Inspect_copes_with_a_cut_short_header()
    {
        var png = TestPictures.Png(30, 20, TestPictures.Solid(1, 2, 3));
        Assert.Equal(0, BackgroundImage.Inspect(png.AsSpan(0, 10)).Width);
        var jpeg = TestPictures.Jpeg(30, 20, TestPictures.Solid(1, 2, 3));
        Assert.Equal(0, BackgroundImage.Inspect(jpeg.AsSpan(0, 5)).Width);
    }

    // ---- Process: kept ---------------------------------------------------------------

    [Fact]
    public void A_1920x1080_png_is_kept_as_it_is()
    {
        var png = TestPictures.Png(1920, 1080, TestPictures.Solid(10, 20, 30));
        var r = Ok(png);
        Assert.Same(png, r.Bytes);
        Assert.Equal(".png", r.Extension);
    }

    [Fact]
    public void A_tiny_png_and_a_1x1_are_kept()
    {
        var tiny = TestPictures.Png(4, 4, TestPictures.Solid(10, 20, 30));
        Assert.Same(tiny, Ok(tiny).Bytes);
        var one = TestPictures.Png(1, 1, TestPictures.Solid(10, 20, 30));
        var r = Ok(one);
        Assert.Same(one, r.Bytes);
        Assert.Equal(".png", r.Extension);
    }

    [Fact]
    public void A_small_upright_jpeg_keeps_its_extension_and_bytes()
    {
        var jpeg = TestPictures.Jpeg(640, 360, TestPictures.Gradient);
        var r = Ok(jpeg);
        Assert.Same(jpeg, r.Bytes);
        Assert.Equal(".jpg", r.Extension);
    }

    // ---- Process: shrunk -------------------------------------------------------------

    [Fact]
    public void A_4000x3000_jpeg_becomes_1920x1440()
    {
        var r = Ok(TestPictures.Jpeg(4000, 3000, TestPictures.Gradient));
        Assert.Equal(".jpg", r.Extension);
        var back = TestPictures.Decode(r.Bytes!);
        Assert.Equal(1920, back.Width);
        Assert.Equal(1440, back.Height);
    }

    [Fact]
    public void A_wide_panorama_still_covers_the_screen_height()
    {
        // 8000x1200: the height needs 1080, so the scale is 0.9, not 0.24.
        var r = Ok(TestPictures.Jpeg(8000, 1200, TestPictures.Solid(90, 120, 150)));
        var back = TestPictures.Decode(r.Bytes!);
        Assert.Equal(7200, back.Width);
        Assert.Equal(1080, back.Height);
    }

    [Fact]
    public void A_big_png_is_saved_as_a_jpeg()
    {
        var r = Ok(TestPictures.Png(3840, 2160, TestPictures.Solid(200, 100, 50)));
        Assert.Equal(".jpg", r.Extension);
        var back = TestPictures.Decode(r.Bytes!);
        Assert.Equal(1920, back.Width);
        Assert.Equal(1080, back.Height);
        var (red, green, blue) = TestPictures.At(back, 960, 540);
        Assert.InRange(red, 195, 205);
        Assert.InRange(green, 95, 105);
        Assert.InRange(blue, 45, 55);
    }

    [Fact]
    public void A_big_file_is_shrunk_even_when_the_picture_is_small()
    {
        // Over 3 MB of file but already small in pixels: the rule keeps only files up to 3 MB.
        var rng = new Random(1);
        var noisy = TestPictures.Png(1800, 1000, (_, _) => ((byte)rng.Next(256), (byte)rng.Next(256), (byte)rng.Next(256), 255));
        Assert.True(noisy.Length > BackgroundImage.KeepAsIsBytes, "test picture should be over 3 MB, was " + noisy.Length);
        var r = Ok(noisy);
        Assert.Equal(".jpg", r.Extension);
        Assert.NotSame(noisy, r.Bytes);
        var back = TestPictures.Decode(r.Bytes!);
        Assert.Equal(1800, back.Width);
        Assert.Equal(1000, back.Height);
    }

    [Fact]
    public void Transparency_is_put_on_the_dark_background_colour()
    {
        var r = Ok(TestPictures.Png(3840, 2160, TestPictures.Solid(255, 255, 255, 0)));
        var back = TestPictures.Decode(r.Bytes!);
        var (red, green, blue) = TestPictures.At(back, 100, 100);
        Assert.InRange(red, 3, 12);
        Assert.InRange(green, 4, 13);
        Assert.InRange(blue, 8, 17);
    }

    [Fact]
    public void Half_transparent_pixels_are_blended_with_the_background()
    {
        var r = Ok(TestPictures.Png(3840, 2160, TestPictures.Solid(255, 255, 255, 128)));
        var (red, _, _) = TestPictures.At(TestPictures.Decode(r.Bytes!), 100, 100);
        Assert.InRange(red, 125, 140);
    }

    [Fact]
    public void Shrink_averages_the_area()
    {
        // Left half black, right half white, shrunk 4 to 1 in x and y: two columns of exact black and white.
        var src = TestPictures.Rgba(8, 4, (x, _) => x < 4 ? ((byte)0, (byte)0, (byte)0, (byte)255) : ((byte)255, (byte)255, (byte)255, (byte)255));
        var rgb = BackgroundImage.Shrink(src, 8, 4, 2, 1);
        Assert.Equal(new byte[] { 0, 0, 0, 255, 255, 255 }, rgb);

        // 3 pixels down to 2: the middle pixel is shared half and half.
        var three = TestPictures.Rgba(3, 1, (x, _) => x == 0 ? ((byte)0, (byte)0, (byte)0, (byte)255) : x == 1 ? ((byte)90, (byte)90, (byte)90, (byte)255) : ((byte)180, (byte)180, (byte)180, (byte)255));
        var two = BackgroundImage.Shrink(three, 3, 1, 2, 1);
        Assert.Equal(30, two[0]);
        Assert.Equal(150, two[3]); // (0.5 * 90 + 1 * 180) / 1.5
    }

    // ---- Process: turned -------------------------------------------------------------

    [Theory]
    [InlineData(1, 64, 32)]
    [InlineData(2, 64, 32)]
    [InlineData(3, 64, 32)]
    [InlineData(4, 64, 32)]
    [InlineData(5, 32, 64)]
    [InlineData(6, 32, 64)]
    [InlineData(7, 32, 64)]
    [InlineData(8, 32, 64)]
    public void The_turn_gives_the_right_size(int orientation, int width, int height)
    {
        var (rgb, w, h) = BackgroundImage.Turn(new byte[64 * 32 * 3], 64, 32, orientation);
        Assert.Equal((width, height), (w, h));
        Assert.Equal(64 * 32 * 3, rgb.Length);
    }

    [Fact]
    public void An_exif_rotated_jpeg_is_turned_upright()
    {
        // 64x32: red left, blue right, green block top left. Orientation 6 means "turn 90 degrees clockwise to
        // see it upright": the picture becomes 32x64, the left (red) half is on top, green block in the top right.
        var jpeg = TestPictures.WithOrientation(TestPictures.Jpeg(64, 32, TestPictures.Marked(64, 32)), 6, littleEndian: true);
        var r = Ok(jpeg);
        Assert.Equal(".jpg", r.Extension);
        var back = TestPictures.Decode(r.Bytes!);
        Assert.Equal(32, back.Width);
        Assert.Equal(64, back.Height);
        var (tr, _, tb) = TestPictures.At(back, 8, 20);
        Assert.True(tr > 200 && tb < 60, "top half should be red");
        var (br, _, bb) = TestPictures.At(back, 8, 50);
        Assert.True(bb > 200 && br < 60, "bottom half should be blue");
        var (gr, gg, _) = TestPictures.At(back, 28, 4);
        Assert.True(gg > 200 && gr < 60, "green block should be top right");
    }

    [Fact]
    public void Orientation_3_turns_the_picture_half_way()
    {
        var jpeg = TestPictures.WithOrientation(TestPictures.Jpeg(64, 32, TestPictures.Marked(64, 32)), 3, littleEndian: false);
        var back = TestPictures.Decode(Ok(jpeg).Bytes!);
        Assert.Equal(64, back.Width);
        var (_, gg, _) = TestPictures.At(back, 60, 28);
        Assert.True(gg > 200, "green block should be bottom right");
        var (lr, _, lb) = TestPictures.At(back, 10, 16);
        Assert.True(lb > 200 && lr < 60, "left half should now be blue");
    }

    // ---- Process: refused ------------------------------------------------------------

    [Fact]
    public void Junk_is_not_a_picture()
    {
        Assert.Equal(LookFailure.NotAPicture, BackgroundImage.Process(new byte[] { 1, 2, 3, 4, 5, 6, 7, 8, 9, 10 }).Failure);
        Assert.Equal(LookFailure.NotAPicture, BackgroundImage.Process([]).Failure);
    }

    [Fact]
    public void A_text_file_named_png_is_not_a_picture()
    {
        // The name never reaches the check: only the bytes do.
        Assert.Equal(LookFailure.NotAPicture, BackgroundImage.Process("This is my holiday list.\n"u8.ToArray()).Failure);
    }

    [Fact]
    public void A_gif_is_not_accepted()
    {
        Assert.Equal(LookFailure.NotAPicture, BackgroundImage.Process("GIF89a\x01\x00\x01\x00\x00\x00\x00;"u8.ToArray()).Failure);
    }

    [Fact]
    public void A_header_claiming_20000x20000_is_refused_before_any_decode()
    {
        var header = TestPictures.PngHeaderOnly(20000, 20000);
        Assert.Equal(LookFailure.TooManyPixels, BackgroundImage.Process(header).Failure);
    }

    [Fact]
    public void Exactly_40_megapixels_gets_past_the_pixel_check()
    {
        // 8000 x 5000 = 40,000,000 passes the cap (the header has no data, so the decode then fails).
        Assert.Equal(LookFailure.Unreadable, BackgroundImage.Process(TestPictures.PngHeaderOnly(8000, 5000)).Failure);
        Assert.Equal(LookFailure.TooManyPixels, BackgroundImage.Process(TestPictures.PngHeaderOnly(8001, 5000)).Failure);
    }

    [Fact]
    public void A_13_mb_blob_is_too_big_whatever_it_starts_with()
    {
        var blob = new byte[13 * 1024 * 1024];
        TestPictures.PngHeaderOnly(10, 10).CopyTo(blob, 0);
        Assert.Equal(LookFailure.TooBigFile, BackgroundImage.Process(blob).Failure);
    }

    [Fact]
    public void A_truncated_jpeg_is_unreadable()
    {
        var jpeg = TestPictures.Jpeg(1000, 800, TestPictures.Gradient);
        var cut = jpeg.AsSpan(0, jpeg.Length / 2).ToArray();
        Assert.Equal(LookFailure.Unreadable, BackgroundImage.Process(cut).Failure);
    }

    [Fact]
    public void A_truncated_png_is_unreadable()
    {
        var png = TestPictures.Png(600, 400, (x, y) => ((byte)(x * 31 + y * 17), (byte)(x ^ y), (byte)(x * y), 255));
        var cut = png.AsSpan(0, png.Length / 2).ToArray();
        Assert.Equal(LookFailure.Unreadable, BackgroundImage.Process(cut).Failure);
    }

    [Fact]
    public void A_signature_and_nothing_else_is_unreadable()
    {
        Assert.Equal(LookFailure.Unreadable, BackgroundImage.Process([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]).Failure);
        Assert.Equal(LookFailure.Unreadable, BackgroundImage.Process([0xFF, 0xD8, 0xFF]).Failure);
    }

    [Fact]
    public void Every_failure_has_a_plain_sentence()
    {
        foreach (var f in Enum.GetValues<LookFailure>())
        {
            var text = LookText.For(f);
            Assert.False(string.IsNullOrWhiteSpace(text));
        }

        Assert.Equal(Enum.GetValues<LookFailure>().Length, Enum.GetValues<LookFailure>().Select(LookText.For).Distinct().Count());
    }
}
