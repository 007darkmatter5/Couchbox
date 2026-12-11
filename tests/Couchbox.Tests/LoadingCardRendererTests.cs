using Couchbox.Launcher.Apps;
using Xunit;

namespace Couchbox.Tests;

/// <summary>The Loading card picture: size, art, text.</summary>
public class LoadingCardRendererTests
{
    private static readonly LoadingCardFont Font = LoadingCardFont.Default!;

    private static byte[] Red(int w, int h) => CardKit.Solid(w, h, 220, 20, 20);

    [Fact]
    public void The_embedded_font_loads_and_covers_latin_1_and_the_ellipsis()
    {
        Assert.NotNull(LoadingCardFont.Default);
        Assert.Equal(64, Font.Size);
        foreach (var c in "AZaz09 .,!?:'-()&é…ÿÀ")
        {
            Assert.Equal(c, Font.Glyph(c).Char);
        }

        Assert.True(Font.Glyph('A').W > 0);
        Assert.Equal(0, Font.Glyph(' ').W);
        Assert.True(Font.Measure("Loading…", 34) > 100);
    }

    [Fact]
    public void An_unknown_character_is_drawn_as_a_question_mark()
    {
        Assert.Equal('?', Font.Glyph('日').Char);
        Assert.Equal('?', Font.Glyph('\u0080').Char);
        Assert.Equal(Font.Measure("?", 50), Font.Measure("日", 50));
        // Layout keeps the characters; each unknown one is drawn with the "?" glyph (a pair of surrogates, an emoji, counts once).
        Assert.Equal([ "日 本" ], Wrap("日 本"));
        Assert.Equal([ "a?b" ], Wrap("a😀b"));
    }

    [Fact]
    public void Characters_beyond_ASCII_have_their_own_glyphs()
    {
        Assert.Equal([ "Pokémon Ünïcode ñ ÿ ß ©" ], Wrap("Pokémon Ünïcode ñ ÿ ß ©"));
        Assert.NotEqual(Font.Glyph('e').AtlasX, Font.Glyph('é').AtlasX);
        Assert.NotEqual(Font.Glyph('?').AtlasX, Font.Glyph('é').AtlasX);
    }

    [Fact]
    public void The_card_is_a_1280_by_720_picture_with_the_dark_background()
    {
        var png = LoadingCardRenderer.RenderPng("Alien vs. Predator", null);
        var image = CardKit.Decode(png);
        Assert.Equal(1280, image.Width);
        Assert.Equal(720, image.Height);
        Assert.Equal(((byte)6, (byte)8, (byte)13), CardKit.At(image, 0, 0));
        Assert.Equal(((byte)6, (byte)8, (byte)13), CardKit.At(image, 1279, 719));
    }

    [Fact]
    public void Without_art_the_name_and_Loading_sit_in_the_middle_of_the_screen()
    {
        var (rgb, layout) = LoadingCardRenderer.RenderPixels("Alien vs. Predator", null);
        Assert.Null(layout.Art);
        Assert.Equal(["Alien vs. Predator"], layout.TitleLines);
        var top = layout.Title.Y;
        var bottom = layout.Loading.Y + layout.Loading.H;
        Assert.InRange((top + bottom) / 2, 358, 362);
        Assert.Equal(1280 * 720 * 3, rgb.Length);
    }

    [Fact]
    public void The_name_is_white_and_Loading_is_muted()
    {
        var png = LoadingCardRenderer.RenderPng("Alien vs. Predator", null);
        var (_, layout) = LoadingCardRenderer.RenderPixels("Alien vs. Predator", null);
        var image = CardKit.Decode(png);
        Assert.True(CardKit.Has(image, layout.Title, p => p == (255, 255, 255)));
        Assert.True(CardKit.Has(image, layout.Loading, p => p == (160, 168, 184)));
        Assert.False(CardKit.Has(image, layout.Loading, p => p.R > 160 || p.G > 168 || p.B > 184));
        Assert.False(CardKit.Has(image, layout.Title, p => p.R > 255));
    }

    [Fact]
    public void Art_is_centred_in_the_upper_part_and_the_text_is_below_it()
    {
        var (rgb, layout) = LoadingCardRenderer.RenderPixels("Alien vs. Predator", Red(300, 400));
        var art = layout.Art!.Value;
        Assert.Equal((1280 - art.W) / 2, art.X);
        Assert.Equal(LoadingCardRenderer.TopMargin, art.Y);
        Assert.InRange(art.W / (double)art.H, 0.74, 0.76);
        Assert.True(art.H <= 374);
        Assert.True(art.W <= 512);
        Assert.True(layout.Title.Y > art.Y + art.H);
        Assert.True(layout.Loading.Y > layout.Title.Y + layout.Title.H);
        Assert.True(layout.Loading.Y + layout.Loading.H < 720);
        var centre = (((art.Y + (art.H / 2)) * 1280) + 640) * 3;
        Assert.Equal(((byte)220, (byte)20, (byte)20), (rgb[centre], rgb[centre + 1], rgb[centre + 2]));
        var outside = ((art.Y * 1280) + art.X - 5) * 3;
        Assert.Equal(((byte)6, (byte)8, (byte)13), (rgb[outside], rgb[outside + 1], rgb[outside + 2]));
    }

    [Theory]
    [InlineData(1000, 200, 512, 102)]
    [InlineData(100, 1000, 37, 374)]
    [InlineData(10, 10, 20, 20)]
    [InlineData(512, 374, 512, 374)]
    [InlineData(2000, 2000, 374, 374)]
    public void Art_fits_inside_40_percent_of_the_width_and_52_percent_of_the_height_with_its_aspect(int w, int h, int expectW, int expectH)
    {
        var (_, layout) = LoadingCardRenderer.RenderPixels("X", Red(w, h));
        var art = layout.Art!.Value;
        Assert.InRange(art.W, expectW - 1, expectW + 1);
        Assert.InRange(art.H, expectH - 1, expectH + 1);
    }

    [Fact]
    public void Transparent_art_shows_the_card_background()
    {
        var (rgb, layout) = LoadingCardRenderer.RenderPixels("X", CardKit.RgbaPng(100, 100, 255, 255, 255, 0));
        var art = layout.Art!.Value;
        var i = (((art.Y + (art.H / 2)) * 1280) + 640) * 3;
        Assert.Equal(((byte)6, (byte)8, (byte)13), (rgb[i], rgb[i + 1], rgb[i + 2]));
    }

    [Fact]
    public void A_JPEG_cover_is_used_too()
    {
        // A tiny baseline JPEG would need an encoder; the writer here makes one from the same pixels.
        using var ms = new MemoryStream();
        var rgb = new byte[64 * 64 * 3];
        Array.Fill(rgb, (byte)200);
        new StbImageWriteSharp.ImageWriter().WriteJpg(rgb, 64, 64, StbImageWriteSharp.ColorComponents.RedGreenBlue, ms, 90);
        var (_, layout) = LoadingCardRenderer.RenderPixels("X", ms.ToArray());
        Assert.NotNull(layout.Art);
    }

    [Theory]
    [InlineData("not a picture at all")]
    [InlineData("")]
    public void A_broken_picture_gives_a_card_without_art_and_never_throws(string junk)
    {
        var (_, layout) = LoadingCardRenderer.RenderPixels("X", System.Text.Encoding.ASCII.GetBytes(junk));
        Assert.Null(layout.Art);
        var png = CardKit.Solid(300, 400, 1, 2, 3);
        var (_, truncated) = LoadingCardRenderer.RenderPixels("X", png[..(png.Length / 2)]);
        Assert.Null(truncated.Art);
        var (_, noise) = LoadingCardRenderer.RenderPixels("X", [.. new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }, .. Enumerable.Range(0, 200).Select(i => (byte)i)]);
        Assert.Null(noise.Art);
        Assert.NotEmpty(LoadingCardRenderer.RenderPng("X", [1, 2, 3]));
    }

    [Fact]
    public void A_picture_with_too_many_pixels_is_left_out()
    {
        var huge = CardKit.Solid(5000, 4000, 9, 9, 9);
        var (_, layout) = LoadingCardRenderer.RenderPixels("X", huge);
        Assert.Null(layout.Art);
    }

    private static IReadOnlyList<string> Wrap(string title) => LoadingCardRenderer.Wrap(Font, title, LoadingCardRenderer.TitleSize, 1024, 2);

    [Fact]
    public void A_short_name_is_one_line()
    {
        Assert.Equal(["Alien vs. Predator"], Wrap("Alien vs. Predator"));
        Assert.Equal([string.Empty], Wrap(string.Empty));
        Assert.Equal([string.Empty], Wrap("   \t "));
    }

    [Fact]
    public void A_long_name_wraps_at_a_space_into_two_lines_that_fit_80_percent_of_the_width()
    {
        var title = "The Legend of Zelda: A Link to the Past and the Four Swords";
        var lines = Wrap(title);
        Assert.Equal(2, lines.Count);
        Assert.All(lines, l => Assert.True(Font.Measure(l, LoadingCardRenderer.TitleSize) <= 1024));
        Assert.Equal(title, string.Join(" ", lines));
    }

    [Fact]
    public void A_name_that_needs_a_third_line_ends_in_an_ellipsis_and_still_fits()
    {
        var title = string.Join(" ", Enumerable.Repeat("Super Duper Mega Game", 12));
        var lines = Wrap(title);
        Assert.Equal(2, lines.Count);
        Assert.EndsWith("…", lines[1]);
        Assert.All(lines, l => Assert.True(Font.Measure(l, LoadingCardRenderer.TitleSize) <= 1024));
        Assert.DoesNotContain("…", lines[0]);
    }

    [Fact]
    public void One_very_long_word_is_broken_and_cut()
    {
        var lines = Wrap(new string('W', 300));
        Assert.Equal(2, lines.Count);
        Assert.EndsWith("…", lines[1]);
        Assert.All(lines, l => Assert.True(Font.Measure(l, LoadingCardRenderer.TitleSize) <= 1024));
        var (_, layout) = LoadingCardRenderer.RenderPixels(new string('W', 5000), null);
        Assert.Equal(2, layout.TitleLines.Count);
    }

    [Fact]
    public void Control_characters_are_spaces()
    {
        Assert.Equal(["a b c"], Wrap("a\tb\nc"));
    }

    [Fact]
    public void Drawing_the_text_stays_inside_the_picture_whatever_the_name()
    {
        foreach (var title in new[] { new string('W', 400), "日本語のタイトル", "  ", "Ünï ©", new string('i', 400) })
        {
            var png = LoadingCardRenderer.RenderPng(title, Red(300, 400));
            var image = CardKit.Decode(png);
            Assert.Equal((1280, 720), (image.Width, image.Height));
        }
    }

    [Fact]
    public void A_font_that_does_not_hold_together_throws_instead_of_drawing_nonsense()
    {
        Assert.Throws<InvalidDataException>(() => new LoadingCardFont(new byte[10], 10, 1, "size 64\n"));
    }
}

/// <summary>Is a screenshot a real picture, or still black?</summary>
public class LoadingPictureTests
{
    private static byte[] Rgb(int w, int h) => new byte[w * h * 3];

    [Fact]
    public void An_all_black_frame_is_not_real()
    {
        Assert.False(LoadingPicture.IsReal(CardKit.Black())!.Value);
        Assert.False(LoadingPicture.IsReal(Rgb(384, 224), 384, 224));
    }

    [Fact]
    public void A_real_frame_is_real()
    {
        Assert.True(LoadingPicture.IsReal(CardKit.Real())!.Value);
    }

    [Fact]
    public void A_few_noise_pixels_stay_black()
    {
        var rgb = Rgb(384, 224);
        for (var i = 0; i < 20; i++)
        {
            rgb[((i * 2) + (i * 2 * 384)) * 3] = 255;
        }

        Assert.False(LoadingPicture.IsReal(rgb, 384, 224));
    }

    [Fact]
    public void Dim_noise_below_the_channel_threshold_stays_black_however_much_of_it_there_is()
    {
        var rgb = Rgb(384, 224);
        Array.Fill(rgb, (byte)23);
        Assert.False(LoadingPicture.IsReal(rgb, 384, 224));
    }

    [Fact]
    public void A_channel_of_exactly_24_counts_and_any_channel_will_do()
    {
        foreach (var channel in new[] { 0, 1, 2 })
        {
            var rgb = Rgb(100, 100);
            for (var p = 0; p < 100; p++)
            {
                rgb[(p * 3) + channel] = 24;
            }

            Assert.True(LoadingPicture.IsReal(rgb, 100, 100), "channel " + channel);
            for (var p = 0; p < 100; p++)
            {
                rgb[(p * 3) + channel] = 23;
            }

            Assert.False(LoadingPicture.IsReal(rgb, 100, 100), "channel " + channel + " at 23");
        }
    }

    [Fact]
    public void The_share_of_bright_pixels_decides_at_about_0_3_percent()
    {
        // 100 x 100 = 10000 pixels all looked at: 0.3% is 30 of them.
        var rgb = Rgb(100, 100);
        for (var p = 0; p < 29; p++)
        {
            rgb[p * 3] = 200;
        }

        Assert.False(LoadingPicture.IsReal(rgb, 100, 100));
        rgb[29 * 3] = 200;
        Assert.True(LoadingPicture.IsReal(rgb, 100, 100));
    }

    [Fact]
    public void A_big_frame_is_sampled_not_walked_and_a_real_picture_is_still_found()
    {
        var rgb = Rgb(3840, 2160);
        for (var y = 0; y < 400; y++)
        {
            for (var x = 0; x < 3840; x++)
            {
                rgb[((y * 3840) + x) * 3 + 1] = 90;
            }
        }

        Assert.True(LoadingPicture.IsReal(rgb, 3840, 2160));
        Assert.False(LoadingPicture.IsReal(Rgb(3840, 2160), 3840, 2160));
    }

    [Fact]
    public void A_one_pixel_frame_works()
    {
        Assert.True(LoadingPicture.IsReal([255, 255, 255], 1, 1));
        Assert.False(LoadingPicture.IsReal([0, 0, 0], 1, 1));
    }

    [Fact]
    public void Bytes_that_are_not_a_PNG_are_unreadable_not_black()
    {
        Assert.Null(LoadingPicture.IsReal([]));
        Assert.Null(LoadingPicture.IsReal([1, 2, 3, 4]));
        var png = CardKit.Real();
        Assert.Null(LoadingPicture.IsReal(png[..(png.Length / 2)]));
    }

    [Fact]
    public void A_PNG_with_an_alpha_channel_is_read_too()
    {
        Assert.True(LoadingPicture.IsReal(CardKit.RgbaPng(64, 64, 255, 255, 255, 255))!.Value);
        Assert.False(LoadingPicture.IsReal(CardKit.RgbaPng(64, 64, 0, 0, 0, 255))!.Value);
    }
}
