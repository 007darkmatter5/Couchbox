using Couchbox.Launcher.Folders;
using Couchbox.Launcher.Look;
using Xunit;

namespace Couchbox.Tests.Look;

/// <summary>Rotating backgrounds (0.6.27): the choices file, the keys file and the one place both pages change them.</summary>
public sealed class RotationSettingsTests : IDisposable
{
    private readonly RotationRig _rig = new();

    public void Dispose() => _rig.Dispose();

    private RotationControl Control(FakeNet? net = null)
    {
        var http = new RotationHttp(new HttpClient(net ?? _rig.Net), "0.6.27");
        var engine = _rig.Engine();
        var folders = new PicturesFolderService(new MockFolderClient(), new FolderPaths { SharesDir = Path.Combine(_rig.Root, "shares") }, _rig.Settings);
        return new RotationControl(_rig.Settings, _rig.Keys, new RotationKeyChecker(http), engine, folders);
    }

    [Fact]
    public void Rotation_is_off_by_default_with_the_documented_defaults()
    {
        var s = _rig.Settings.Current;
        Assert.False(s.Enabled);
        Assert.True(s.Nasa);
        Assert.True(s.Wikimedia);
        Assert.False(s.Unsplash);
        Assert.False(s.Pexels);
        Assert.False(s.Folders);
        Assert.Equal(["Space", "Nature", "Mountains"], s.Themes);
        Assert.Equal(RotationFrequency.EveryHour, s.Frequency);
        Assert.Null(s.CustomWord);
        Assert.False(File.Exists(Path.Combine(_rig.LookDir, "rotation.json")));
    }

    [Theory]
    [InlineData("{ not json")]
    [InlineData("")]
    [InlineData("null")]
    [InlineData("[1,2,3]")]
    [InlineData("{\"Enabled\":\"maybe\"}")]
    public void A_damaged_file_means_off_with_the_defaults(string text)
    {
        Directory.CreateDirectory(_rig.LookDir);
        File.WriteAllText(Path.Combine(_rig.LookDir, "rotation.json"), text);
        var s = new RotationSettingsStore(_rig.LookDir, _ => false).Current;
        Assert.False(s.Enabled);
        Assert.Equal(RotationFrequency.EveryHour, s.Frequency);
        Assert.Equal(["Space", "Nature", "Mountains"], s.Themes);
    }

    [Fact]
    public void Changes_are_saved_and_read_back_by_a_new_store()
    {
        Assert.True(_rig.Settings.Update(s => s with { Enabled = true, Frequency = RotationFrequency.EachStart, Themes = ["Ocean", "Cities", "Bogus"], CustomWord = "  Aurora   borealis " }));
        var again = new RotationSettingsStore(_rig.LookDir, _ => false).Current;
        Assert.True(again.Enabled);
        Assert.Equal(RotationFrequency.EachStart, again.Frequency);
        Assert.Equal(["Ocean", "Cities"], again.Themes);
        Assert.Equal("Aurora borealis", again.CustomWord);
        Assert.Contains("\"EachStart\"", File.ReadAllText(Path.Combine(_rig.LookDir, "rotation.json")));
    }

    [Fact]
    public void The_settings_file_is_written_0600_in_a_0700_folder_without_leftovers()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        Assert.True(_rig.Settings.Update(s => s with { Enabled = true }));
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(Path.Combine(_rig.LookDir, "rotation.json")));
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, File.GetUnixFileMode(_rig.LookDir));
        Assert.Empty(Directory.GetFiles(_rig.LookDir).Where(f => f.EndsWith(".tmp")));
    }

    [Fact]
    public void An_unsafe_pictures_folder_path_is_forgotten()
    {
        Assert.True(_rig.Settings.Update(s => s with { FolderId = "nas", FolderName = "NAS", FolderPath = "../etc", FolderThemes = ["Beach"] }));
        var s = _rig.Settings.Current;
        Assert.False(s.HasFolder);
        Assert.Null(s.FolderId);
        Assert.Empty(s.FolderThemes);
        Assert.True(_rig.Settings.Update(x => x with { FolderId = "nas", FolderName = "NAS", FolderPath = "Pictures/Themes", FolderThemes = ["Beach", "../x", ".hidden", "a/b"] }));
        Assert.Equal(["Beach"], _rig.Settings.Current.FolderThemes);
        Assert.Equal("NAS / Pictures / Themes", PicturesFolderService.Describe(_rig.Settings.Current));
    }

    [Theory]
    [InlineData("Sunset", "Sunset")]
    [InlineData("  big   sky-2  ", "big sky-2")]
    [InlineData("", null)]
    [InlineData("   ", null)]
    public void A_good_custom_word_is_trimmed_and_an_empty_one_clears_it(string typed, string? saved)
    {
        var control = Control();
        Assert.Null(control.SetCustomWord(typed));
        Assert.Equal(saved, _rig.Settings.Current.CustomWord);
    }

    [Theory]
    [InlineData("a/b")]
    [InlineData("<script>")]
    [InlineData("name&x=1")]
    [InlineData("quote\"")]
    [InlineData("café")]
    [InlineData("tab\there")]
    public void A_bad_custom_word_is_refused_with_a_plain_message_and_nothing_changes(string typed)
    {
        var control = Control();
        Assert.Null(control.SetCustomWord("Kept"));
        Assert.Equal(RotationThemes.BadWordText, control.SetCustomWord(typed));
        Assert.Equal("Kept", _rig.Settings.Current.CustomWord);
    }

    [Fact]
    public void A_custom_word_of_40_is_fine_and_41_is_not()
    {
        var control = Control();
        Assert.Null(control.SetCustomWord(new string('a', 40)));
        Assert.Equal(RotationThemes.BadWordText, control.SetCustomWord(new string('a', 41)));
    }

    [Fact]
    public void Themes_and_frequency_and_sources_change_through_the_control()
    {
        var control = Control();
        Assert.True(control.SetTheme("Ocean", true));
        Assert.True(control.SetTheme("Space", false));
        Assert.False(control.SetTheme("Nonsense", true));
        Assert.Equal(["Nature", "Mountains", "Ocean"], _rig.Settings.Current.Themes);
        Assert.True(control.SetFrequency(RotationFrequency.Every6Hours));
        Assert.Equal(RotationFrequency.Every6Hours, _rig.Settings.Current.Frequency);
        Assert.True(control.SetSource(RotationSourceKind.Wikimedia, false));
        Assert.False(_rig.Settings.Current.Wikimedia);
        Assert.True(control.SetEnabled(true));
        Assert.True(_rig.Settings.Current.Enabled);
    }

    [Fact]
    public void A_keyed_source_can_only_be_switched_on_while_its_key_is_saved()
    {
        var control = Control();
        Assert.False(control.SetSource(RotationSourceKind.Unsplash, true));
        Assert.False(control.SetSource(RotationSourceKind.Pexels, true));
        Assert.False(_rig.Settings.Current.Unsplash);

        Assert.True(_rig.Keys.Save(RotationKeyKind.Unsplash, RotationFixtures.FakeUnsplashKey));
        Assert.True(control.SetSource(RotationSourceKind.Unsplash, true));
        Assert.True(_rig.Settings.Current.Unsplash);

        control.RemoveKey(RotationKeyKind.Unsplash);
        Assert.False(_rig.Keys.Has(RotationKeyKind.Unsplash));
        Assert.False(_rig.Settings.Current.Unsplash);
    }

    [Fact]
    public void A_hand_edited_file_cannot_switch_on_a_keyed_source_without_its_key()
    {
        Directory.CreateDirectory(_rig.LookDir);
        File.WriteAllText(Path.Combine(_rig.LookDir, "rotation.json"), "{\"Enabled\":true,\"Unsplash\":true,\"Pexels\":true}");
        var s = new RotationSettingsStore(_rig.LookDir, _ => false).Current;
        Assert.True(s.Enabled);
        Assert.False(s.Unsplash);
        Assert.False(s.Pexels);
    }

    [Fact]
    public void The_web_form_applies_everything_in_one_save_and_a_bad_word_saves_nothing()
    {
        var control = Control();
        Assert.Null(control.Apply(true, RotationFrequency.OnceADay, [RotationSourceKind.Nasa, RotationSourceKind.Unsplash], ["Cities", "Space"], "Dunes"));
        var s = _rig.Settings.Current;
        Assert.True(s.Enabled);
        Assert.Equal(RotationFrequency.OnceADay, s.Frequency);
        Assert.True(s.Nasa);
        Assert.False(s.Wikimedia);
        Assert.False(s.Unsplash); // no key
        Assert.Equal(["Space", "Cities"], s.Themes);
        Assert.Equal("Dunes", s.CustomWord);

        Assert.Equal(RotationThemes.BadWordText, control.Apply(false, RotationFrequency.EveryHour, [], [], "bad/word"));
        Assert.True(_rig.Settings.Current.Enabled);
    }

    [Fact]
    public void The_theme_list_and_frequency_names_are_the_documented_ones()
    {
        Assert.Equal(["Space", "Nature", "Cities", "Mountains", "Ocean", "Animals", "Forests", "Deserts"], RotationThemes.All);
        Assert.Equal(["Every 15 minutes", "Every hour", "Every 6 hours", "Once a day", "Each time Couchbox starts"], Enum.GetValues<RotationFrequency>().Select(RotationText.Every));
    }

    // ---- keys ---------------------------------------------------------------------------------

    [Fact]
    public void Keys_are_written_0600_in_a_0700_folder_and_read_back()
    {
        Assert.True(_rig.Keys.Save(RotationKeyKind.Unsplash, "  " + RotationFixtures.FakeUnsplashKey + "  "));
        Assert.Equal(RotationFixtures.FakeUnsplashKey, _rig.Keys.Get(RotationKeyKind.Unsplash));
        Assert.Null(_rig.Keys.Get(RotationKeyKind.Pexels));
        if (!OperatingSystem.IsWindows())
        {
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(Path.Combine(_rig.LookDir, "keys.json")));
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, File.GetUnixFileMode(_rig.LookDir));
        }

        Assert.Empty(Directory.GetFiles(_rig.LookDir).Where(f => f.EndsWith(".tmp")));
    }

    [Fact]
    public void A_key_is_never_part_of_ToString_or_the_mask()
    {
        Assert.True(_rig.Keys.Save(RotationKeyKind.Unsplash, RotationFixtures.FakeUnsplashKey));
        Assert.DoesNotContain(RotationFixtures.FakeUnsplashKey, _rig.Keys.ToString());
        Assert.DoesNotContain("fake", _rig.Keys.ToString());
        var mask = _rig.Keys.Mask(RotationKeyKind.Unsplash)!;
        Assert.Equal(new string('•', 8) + "abcd", mask);
        Assert.DoesNotContain(RotationFixtures.FakeUnsplashKey, mask);
        Assert.DoesNotContain("fake", mask);
        Assert.Null(_rig.Keys.Mask(RotationKeyKind.Pexels));
    }

    [Fact]
    public void A_short_key_shows_only_Saved()
    {
        Assert.True(_rig.Keys.Save(RotationKeyKind.Pexels, "short-key"));
        Assert.Equal("Saved", _rig.Keys.Mask(RotationKeyKind.Pexels));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("two words")]
    [InlineData("tab\tinside")]
    [InlineData("naïve-key")]
    public void Keys_with_spaces_inside_or_nothing_are_refused(string typed)
    {
        Assert.False(_rig.Keys.Save(RotationKeyKind.Unsplash, typed));
        Assert.False(_rig.Keys.Has(RotationKeyKind.Unsplash));
    }

    [Fact]
    public void A_key_of_200_is_kept_and_201_is_refused()
    {
        Assert.True(_rig.Keys.Save(RotationKeyKind.Pexels, new string('k', 200)));
        Assert.False(_rig.Keys.Save(RotationKeyKind.Unsplash, new string('k', 201)));
    }

    [Fact]
    public async Task A_key_that_works_is_saved_and_checked_with_the_right_header()
    {
        var net = new FakeNet { Handler = _ => FakeNet.Json("{\"total\":1}") };
        var control = Control(net);
        var result = await control.SaveKeyAsync(RotationKeyKind.Unsplash, " " + RotationFixtures.FakeUnsplashKey + " ", default);
        Assert.True(result.Saved);
        Assert.Equal("Key works.", result.Message);
        Assert.Equal(RotationFixtures.FakeUnsplashKey, _rig.Keys.Get(RotationKeyKind.Unsplash));
        var call = Assert.Single(net.Seen);
        Assert.StartsWith("https://api.unsplash.com/search/photos?query=nature&per_page=1", call.Url);
        Assert.Equal("Client-ID " + RotationFixtures.FakeUnsplashKey, call.Header("Authorization"));
        Assert.Equal("v1", call.Header("Accept-Version"));
        Assert.DoesNotContain(RotationFixtures.FakeUnsplashKey, call.Url);
    }

    [Fact]
    public async Task Pexels_gets_the_bare_key_in_the_Authorization_header()
    {
        var net = new FakeNet { Handler = _ => FakeNet.Json("{\"photos\":[]}") };
        var control = Control(net);
        Assert.True((await control.SaveKeyAsync(RotationKeyKind.Pexels, RotationFixtures.FakePexelsKey, default)).Saved);
        var call = Assert.Single(net.Seen);
        Assert.StartsWith("https://api.pexels.com/v1/search?query=nature&per_page=1", call.Url);
        Assert.Equal(RotationFixtures.FakePexelsKey, call.Header("Authorization"));
        Assert.DoesNotContain(RotationFixtures.FakePexelsKey, call.Url);
    }

    [Theory]
    [InlineData(401, RotationKeyKind.Unsplash, "Unsplash refused that key. Please check it and try again.")]
    [InlineData(401, RotationKeyKind.Pexels, "Pexels refused that key. Please check it and try again.")]
    [InlineData(403, RotationKeyKind.Pexels, "Pexels refused that key. Please check it and try again.")]
    public async Task A_refused_key_is_not_saved(int status, RotationKeyKind kind, string message)
    {
        var control = Control(new FakeNet { Handler = _ => FakeNet.Status(status) });
        var result = await control.SaveKeyAsync(kind, RotationFixtures.FakePexelsKey, default);
        Assert.False(result.Saved);
        Assert.Equal(message, result.Message);
        Assert.False(_rig.Keys.Has(kind));
        Assert.False(File.Exists(Path.Combine(_rig.LookDir, "keys.json")));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(429)]
    [InlineData(500)]
    public async Task When_the_service_cannot_be_reached_the_key_is_saved_with_a_plain_note(int status)
    {
        var net = new FakeNet
        {
            Handler = _ => status == 0 ? throw new HttpRequestException("no route") : FakeNet.Status(status),
        };
        var control = Control(net);
        var result = await control.SaveKeyAsync(RotationKeyKind.Unsplash, RotationFixtures.FakeUnsplashKey, default);
        Assert.True(result.Saved);
        Assert.Equal("Couldn't reach Unsplash right now. The key is saved; Couchbox will try again later.", result.Message);
        Assert.True(_rig.Keys.Has(RotationKeyKind.Unsplash));
    }

    [Fact]
    public async Task A_bad_looking_key_never_makes_a_call()
    {
        var net = new FakeNet();
        var control = Control(net);
        var result = await control.SaveKeyAsync(RotationKeyKind.Unsplash, "has space inside", default);
        Assert.False(result.Saved);
        Assert.Equal(RotationKeyStore.BadKeyText, result.Message);
        Assert.Equal(0, net.Calls);
    }

    [Fact]
    public void No_key_ships_in_the_code_and_nothing_logs_one()
    {
        var root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../.."));
        foreach (var file in Directory.GetFiles(Path.Combine(root, "src/Couchbox.Launcher/Look/Rotation"), "*.cs"))
        {
            var text = File.ReadAllText(file);
            Assert.DoesNotContain("DEMO_KEY", text);
            // Nothing in the rotation code writes to the log with a key, an address or a name.
            foreach (var line in text.Split('\n').Where(l => l.Contains("Console.")))
            {
                Assert.DoesNotContain("key", line.Replace("a rotating picture could not be fetched", ""), StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain("{", line);
                Assert.DoesNotContain("url", line, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain("path", line, StringComparison.OrdinalIgnoreCase);
            }
        }
    }
}
