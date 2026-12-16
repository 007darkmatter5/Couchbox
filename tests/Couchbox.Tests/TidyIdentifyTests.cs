using Couchbox.Launcher.Apps;
using Xunit;

namespace Couchbox.Tests;

public class GameListsTests
{
    [Fact]
    public void The_shipped_lists_know_a_real_nes_game_by_content_with_and_without_its_header()
    {
        var nes = GameLists.For("nes")!;
        Assert.Equal(["Chase (World) (v1.2) (Aftermarket) (Unl)"], nes.FindContent(0x331BCC87, 24576));
        Assert.Equal(["Chase (World) (v1.2) (Aftermarket) (Unl)"], nes.FindContent(0x59BC1F59, 24592));
        Assert.True(nes.Names.Count > 6_000);
        Assert.True(GameLists.For("snes")!.Names.Count > 3_000);
        Assert.Null(GameLists.For("genesis"));
    }

    [Fact]
    public void Titles_meet_across_regions_and_the_search_needs_every_word()
    {
        var snes = GameLists.For("snes")!;
        Assert.Contains("Super Mario World (USA)", snes.FindTitle("super_mario_world.sfc".Replace(".sfc", "")));
        Assert.Contains("Super Mario World (USA)", snes.Search("mario world usa"));
        Assert.DoesNotContain("Super Mario Kart (USA)", snes.Search("mario world"));
        Assert.Equal("Super Mario World (USA)", snes.FindExactName("super mario world (usa)"));
    }

    [Fact]
    public void The_arcade_list_has_split_sets_with_the_set_they_need_and_marks_bios_sets()
    {
        var arcade = ArcadeLists.Arcade;
        Assert.Equal("aliens", arcade.Find("aliensu")!.Needs);
        Assert.Equal("ddsom", arcade.Find("ddsomu")!.Needs);
        Assert.Equal("ddtod", arcade.Find("ddtodu")!.Needs);
        Assert.Equal("tmnt", arcade.Find("tmntua")!.Needs);
        foreach (var whole in new[] { "altbeast", "avsp", "goldnaxe", "tmnt2", "aliens" })
        {
            Assert.NotNull(arcade.Find(whole));
            Assert.Null(arcade.Find(whole)!.Needs);
        }

        Assert.True(arcade.Find("NEOGEO")!.IsBios);
        Assert.Null(arcade.Find("mslug6"));
        Assert.Null(arcade.Find("dungdrag"));
        Assert.NotNull(arcade.Find("xmen"));
    }
}

public class TidyIdentifyTests : TidyTestBase
{
    private Candidate Look(string rel)
    {
        var full = P(rel);
        var c = TidyWalker.Classify(Root, new TidyWalker.Found(full, rel, new FileInfo(full).Length), Systems);
        if (c.Kind == CandidateKind.Cartridge)
        {
            c.Identity = new TidyIdentifier(new IdentifiedStore(Games)).Identify(c);
        }

        return c;
    }

    [Fact]
    public void A_plain_file_with_the_right_content_is_identified_whatever_it_is_called()
    {
        Put("junk/whatever.nes", Rom("nes", BoxBoy));
        var id = Look("junk/whatever.nes").Identity!;
        Assert.Equal(IdentityKind.Content, id.Kind);
        Assert.Equal(BoxBoy, id.Name);
        Assert.Equal("nes", id.SystemId);
    }

    [Fact]
    public void An_ines_file_whose_header_differs_from_the_list_is_found_by_the_data_after_the_header()
    {
        // Real example: the data after the 16-byte header has CRC32 331BCC87 and size 24576.
        var data = Forge(24576, "331BCC87", 5);
        var file = new byte[] { (byte)'N', (byte)'E', (byte)'S', 0x1A, 2, 1, 0x11, 0, 0, 0, 0, 0, 0, 0, 0, 0 }.Concat(data).ToArray();
        Put("x/chase.nes", file);
        var id = Look("x/chase.nes").Identity!;
        Assert.Equal(IdentityKind.Content, id.Kind);
        Assert.Equal("Chase (World) (v1.2) (Aftermarket) (Unl)", id.Name);
    }

    [Fact]
    public void An_snes_file_with_a_copier_header_is_found_without_its_first_512_bytes()
    {
        var game = Rom("snes", TriStar);
        Put("snes/tri.smc", new byte[512].Concat(game).ToArray());
        Assert.Equal(TriStar, Look("snes/tri.smc").Identity!.Name);
    }

    [Fact]
    public void A_zip_is_identified_from_its_table_of_contents_and_a_headered_game_inside_is_streamed()
    {
        Zip("a.zip", ("Tri-Star (USA) (Unl).sfc", Rom("snes", TriStar)));
        var plain = Look("a.zip");
        Assert.Equal(TriStar, plain.Identity!.Name);
        Assert.Equal(Crc32Util.Hex(Crc32Util.Of(Rom("snes", TriStar))), plain.Identity.Crc);

        Zip("b.zip", ("thing.smc", new byte[512].Concat(Rom("snes", Super8)).ToArray()));
        Assert.Equal(Super8, Look("b.zip").Identity!.Name);

        var chase = new byte[] { (byte)'N', (byte)'E', (byte)'S', 0x1A, 2, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 }.Concat(Forge(24576, "331BCC87", 3)).ToArray();
        Zip("c.zip", ("c.nes", chase));
        Assert.Equal("Chase (World) (v1.2) (Aftermarket) (Unl)", Look("c.zip").Identity!.Name);
    }

    [Fact]
    public void A_7z_game_is_identified_too()
    {
        SevenZip("s.7z", "Tri-Star (USA) (Unl).sfc", Rom("snes", TriStar));
        var c = Look("s.7z");
        Assert.True(c.IsSevenZip);
        Assert.Equal(TriStar, c.Identity!.Name);
    }

    [Fact]
    public void When_the_content_is_not_in_the_list_the_name_decides_if_exactly_one_game_has_it()
    {
        Put("a/Samsara Naga.nes", new byte[100]);
        var one = Look("a/Samsara Naga.nes").Identity!;
        Assert.Equal(IdentityKind.NameOnly, one.Kind);
        Assert.Equal("Samsara Naga (Japan)", one.Name);

        Put("a/Jane Austen's 8-bit Adventure.nes", new byte[100]);
        Assert.Equal(IdentityKind.Several, Look("a/Jane Austen's 8-bit Adventure.nes").Identity!.Kind);

        Put("a/zzz nothing like it.nes", new byte[100]);
        Assert.Equal(IdentityKind.None, Look("a/zzz nothing like it.nes").Identity!.Kind);
    }

    [Fact]
    public void A_game_a_person_named_wins_over_every_automatic_check()
    {
        var bytes = Rom("nes", BoxBoy);
        Put("a/b.nes", bytes);
        new IdentifiedStore(Games).Add(new IdentifiedGame(bytes.Length, Crc32Util.Hex(Crc32Util.Of(bytes)), "nes", NinjaMuncher));
        var id = Look("a/b.nes").Identity!;
        Assert.Equal(IdentityKind.User, id.Kind);
        Assert.Equal(NinjaMuncher, id.Name);
        if (!OperatingSystem.IsWindows())
        {
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(Games.IdentifiedFile));
        }
    }

    [Fact]
    public void Archives_are_sorted_into_what_they_are()
    {
        Zip("one.zip", ("a.sfc", new byte[10]));
        Zip("two.zip", ("a.sfc", new byte[10]), ("b.nes", new byte[10]));
        Zip("web.zip", ("readme.html", new byte[10]), ("a.jpg", new byte[10]));
        PutText("fake.zip", "<html>just a moment</html>");
        Zip("empty.zip");
        Assert.Equal(CandidateKind.Cartridge, Look("one.zip").Kind);
        Assert.Equal(CandidateKind.SeveralGames, Look("two.zip").Kind);
        Assert.Equal(CandidateKind.NotAGameFile, Look("web.zip").Kind);
        Assert.Equal(CandidateKind.NotAGameFile, Look("fake.zip").Kind);
        Assert.Equal(CandidateKind.NotAGameFile, Look("empty.zip").Kind);
        Put("broken.7z", [1, 2, 3, 4]);
        Assert.Equal(CandidateKind.NotAGameFile, Look("broken.7z").Kind);
    }
}
