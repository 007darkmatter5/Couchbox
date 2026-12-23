using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Bunit;
using Bunit.TestDoubles;
using Couchbox.Launcher.Apps;
using Couchbox.Launcher.Components.Layout;
using Couchbox.Launcher.Components.Pages;
using Couchbox.Launcher.Focus;
using Couchbox.Launcher.Updates;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor.Services;
using Xunit;

namespace Couchbox.Tests;

/// <summary>0.6.23: the "What's new" notes in the update list, the offer, the status and the nav.</summary>
public sealed class WhatsNewTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "couchbox-whatsnew-" + Guid.NewGuid().ToString("N"));
    private readonly UpdatePaths _paths;

    private const string Host = "https://dl.test";

    public WhatsNewTests()
    {
        Directory.CreateDirectory(_dir);
        _paths = new UpdatePaths
        {
            VersionFile = Path.Combine(_dir, "version"),
            OsRelease = Path.Combine(_dir, "os-release"),
            StateDir = Path.Combine(_dir, "state"),
            StatusDir = Path.Combine(_dir, "status"),
            RunDir = Path.Combine(_dir, "run"),
            KeysDir = Path.Combine(_dir, "keys"),
        };
        File.WriteAllText(_paths.VersionFile, "0.2.0\n");
    }

    public void Dispose() => Directory.Delete(_dir, true);

    private static string Hex(char c) => new(c, 64);

    private static string Entry(string version, string? notesJson = null) => $$$"""
        {"version":"{{{version}}}","tag":"v{{{version}}}","prerelease":false,"channel":"stable","published":"2026-12-01T00:00:00Z",
         "sums":{"url":"{{{Host}}}/v{{{version}}}/SHA256SUMS.txt","sha256":"{{{Hex('a')}}}"},
         "targets":{
           "pc":{"name":"couchbox-{{{version}}}-pc-update.ext4.xz","url":"{{{Host}}}/v{{{version}}}/pc","size":1000,"sha256":"{{{Hex('b')}}}"},
           "pi4":{"name":"couchbox-{{{version}}}-pi4-update.ext4.xz","url":"{{{Host}}}/v{{{version}}}/pi4","size":1000,"sha256":"{{{Hex('c')}}}"}}
           {{{(notesJson is null ? "" : ",\"notes\":" + notesJson)}}} }
        """;

    private static string ListJson(params string[] entries) =>
        $$"""{"format":"couchbox-updates/1","serial":1,"generated":"2026-12-06T00:00:00Z","releases":[{{string.Join(",", entries)}}]}""";

    private static ParsedList Parse(string json)
    {
        var check = UpdateList.Read(Encoding.UTF8.GetBytes(json), TrustedKeys.None);
        Assert.True(check.Ok, check.Reason);
        return check.List!;
    }

    private static SemVer V(string text)
    {
        Assert.True(SemVer.TryParse(text, out var v));
        return v;
    }

    // ---- parsing ----

    [Fact]
    public void Notes_in_the_list_are_read_trimmed()
    {
        var list = Parse(ListJson(Entry("0.2.1", """["  First  ","Second"]""")));
        Assert.Equal(["First", "Second"], list.Releases[0].Notes);
        Assert.Equal(["First", "Second"], list.ToReleases()[0].Notes);
    }

    [Fact]
    public void A_list_without_notes_still_parses_and_offers_with_empty_notes()
    {
        var list = Parse(ListJson(Entry("0.2.1")));
        Assert.Empty(list.Releases[0].Notes);
        var offer = ReleaseFeed.Select(list.ToReleases(), V("0.2.0"), "pc");
        Assert.NotNull(offer);
        Assert.Equal("0.2.1", offer.Version.ToString());
        Assert.NotNull(offer.Notes);
        Assert.Empty(offer.Notes!);
    }

    public static TheoryData<string> BadNotes => new()
    {
        "\"just a string\"",
        "[1,2,3]",
        "{\"a\":\"b\"}",
        "null",
        "true",
        "[\"ok\",5,null,{\"x\":1},[\"nested\"],\"  \",\"fine\"]",
    };

    [Theory]
    [MemberData(nameof(BadNotes))]
    public void Bad_notes_never_drop_the_release(string notes)
    {
        var list = Parse(ListJson(Entry("0.2.1", notes)));
        var release = Assert.Single(list.Releases);
        Assert.Equal("0.2.1", release.Version.ToString());
        Assert.NotNull(ReleaseFeed.Select(list.ToReleases(), V("0.2.0"), "pc"));
        Assert.All(release.Notes, n => Assert.False(string.IsNullOrWhiteSpace(n)));
    }

    [Fact]
    public void Junk_entries_are_ignored_and_the_good_ones_kept()
    {
        var list = Parse(ListJson(Entry("0.2.1", "[\"ok\",5,null,\"  \",\"fine\"]")));
        Assert.Equal(["ok", "fine"], list.Releases[0].Notes);
    }

    [Fact]
    public void Too_many_notes_are_cut_to_twelve_and_overlong_ones_to_200_characters()
    {
        var many = "[" + string.Join(",", Enumerable.Range(0, 20).Select(i => $"\"n{i}\"")) + "]";
        Assert.Equal(12, Parse(ListJson(Entry("0.2.1", many))).Releases[0].Notes.Count);

        var long300 = new string('x', 300);
        var notes = Parse(ListJson(Entry("0.2.1", $"[\"{long300}\"]"))).Releases[0].Notes;
        Assert.Equal(200, Assert.Single(notes).Length);
    }

    [Fact]
    public void An_old_shaped_list_and_a_new_one_parse_the_same_apart_from_notes()
    {
        var old = Parse(ListJson(Entry("0.2.1"), Entry("0.2.2")));
        var current = Parse(ListJson(Entry("0.2.1", "[\"a\"]"), Entry("0.2.2", "[\"b\"]")));
        Assert.Equal(old.Serial, current.Serial);
        Assert.Equal(old.Releases.Count, current.Releases.Count);
        for (var i = 0; i < old.Releases.Count; i++)
        {
            var (a, b) = (old.Releases[i], current.Releases[i]);
            Assert.Equal((a.Version, a.Tag, a.Prerelease, a.Channel, a.Published, a.SumsUrl, a.SumsSha256),
                (b.Version, b.Tag, b.Prerelease, b.Channel, b.Published, b.SumsUrl, b.SumsSha256));
            Assert.Equal(a.Targets, b.Targets);
        }

        var offerOld = ReleaseFeed.Select(old.ToReleases(), V("0.2.0"), "pc")!;
        var offerNew = ReleaseFeed.Select(current.ToReleases(), V("0.2.0"), "pc")!;
        Assert.Equal(offerOld with { Notes = null }, offerNew with { Notes = null });
    }

    [Fact]
    public void A_signed_envelope_carrying_notes_verifies_and_parses()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        Directory.CreateDirectory(_paths.KeysDir);
        var spki = key.ExportSubjectPublicKeyInfo();
        File.WriteAllText(Path.Combine(_paths.KeysDir, TrustedKeys.KeyId(spki) + ".pub.pem"), key.ExportSubjectPublicKeyInfoPem());
        var keys = TrustedKeys.Load(_paths.KeysDir);

        var bytes = Encoding.UTF8.GetBytes(ListJson(Entry("0.2.1", "[\"Signed note\"]")));
        var signature = key.SignData(UpdateList.SignedMessage(bytes), HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence);
        var envelope = JsonSerializer.Serialize(new Dictionary<string, string>
        {
            ["format"] = UpdateList.SignedFormat,
            ["keyId"] = TrustedKeys.KeyId(spki),
            ["list"] = Convert.ToBase64String(bytes),
            ["signature"] = Convert.ToBase64String(signature),
        });

        var check = UpdateList.Read(Encoding.UTF8.GetBytes(envelope), keys);
        Assert.True(check.Ok, check.Reason);
        Assert.True(check.List!.Signed);
        Assert.Equal(["Signed note"], check.List.Releases[0].Notes);
    }

    // ---- Select ----

    private static Release Rel(string version, string[]? notes, bool usable = true)
    {
        var v = V(version);
        List<ReleaseAsset> assets = [new(ReleaseFeed.SumsName, $"{Host}/{version}/sums", Hex('a'))];
        if (usable)
        {
            assets.Add(new ReleaseAsset(ReleaseFeed.PayloadName(v, "pc"), $"{Host}/{version}/pc", Hex('b'), 10));
        }

        return new Release("v" + version, v, false, assets, notes);
    }

    [Fact]
    public void Select_merges_the_skipped_versions_newest_first_and_stops_at_the_offered_one()
    {
        var releases = new[]
        {
            Rel("0.2.0", ["current, not shown"]),
            Rel("0.2.1", ["one"]),
            Rel("0.2.2", ["two a", "two b"]),
            Rel("0.2.3", ["three"]),
            Rel("0.2.4", ["four"]),
        };
        var offer = ReleaseFeed.Select(releases, V("0.2.0"), "pc", skip: new HashSet<SemVer> { V("0.2.4") })!;
        Assert.Equal("0.2.3", offer.Version.ToString());
        Assert.Equal(["0.2.3", "0.2.2", "0.2.1"], offer.Notes!.Select(n => n.Version));
        Assert.Equal(["two a", "two b"], offer.Notes![1].Items);

        var all = ReleaseFeed.Select(releases, V("0.2.1"), "pc")!;
        Assert.Equal("0.2.4", all.Version.ToString());
        Assert.Equal(["0.2.4", "0.2.3", "0.2.2"], all.Notes!.Select(n => n.Version));
    }

    [Fact]
    public void Select_skips_versions_without_notes_or_without_this_targets_payload()
    {
        var releases = new[]
        {
            Rel("0.2.1", ["one"]),
            Rel("0.2.2", null),
            Rel("0.2.3", []),
            Rel("0.2.4", ["no payload"], usable: false),
            Rel("0.2.5", ["five"]),
        };
        var offer = ReleaseFeed.Select(releases, V("0.2.0"), "pc")!;
        Assert.Equal("0.2.5", offer.Version.ToString());
        Assert.Equal(["0.2.5", "0.2.1"], offer.Notes!.Select(n => n.Version));
    }

    [Fact]
    public void Select_keeps_at_most_five_versions()
    {
        var releases = Enumerable.Range(1, 8).Select(i => Rel($"0.2.{i}", [$"note {i}"])).ToArray();
        var offer = ReleaseFeed.Select(releases, V("0.2.0"), "pc")!;
        Assert.Equal(["0.2.8", "0.2.7", "0.2.6", "0.2.5", "0.2.4"], offer.Notes!.Select(n => n.Version));
    }

    [Fact]
    public void The_github_api_path_carries_no_notes()
    {
        const string json = """
            [{ "tag_name": "v0.2.1", "draft": false, "prerelease": false, "body": "## What's new\n- hi", "assets": [
              { "name": "couchbox-0.2.1-pc-update.ext4.xz", "browser_download_url": "https://example.test/a" },
              { "name": "SHA256SUMS.txt", "browser_download_url": "https://example.test/s" } ] }]
            """;
        Assert.Empty(ReleaseFeed.Select(json, V("0.2.0"), "pc")!.Notes!);
    }

    // ---- service ----

    private sealed class OfferChecker(UpdateOffer? offer) : IUpdateChecker
    {
        public Task<UpdateOffer?> CheckAsync(CancellationToken cancellation) => Task.FromResult(offer);
    }

    private static UpdateOffer OfferWith(params VersionNotes[] notes) =>
        new(V("0.2.1"), "p", "https://x.test/p", "https://x.test/s", Notes: notes);

    [Fact]
    public async Task An_available_status_carries_the_notes_and_up_to_date_has_none()
    {
        var notes = new VersionNotes("0.2.1", ["Hello"]);
        var service = new UpdateService(_paths, new OfferChecker(OfferWith(notes)), log: _ => { });
        await service.CheckAsync();
        Assert.Equal(UpdateState.Available, service.Status.State);
        Assert.Equal("Version 0.2.1 is ready", service.Message);
        Assert.Equal([notes], service.Status.Notes);

        var none = new UpdateService(_paths, new OfferChecker(null), log: _ => { });
        await none.CheckAsync();
        Assert.Equal(UpdateState.UpToDate, none.Status.State);
        Assert.Null(none.Status.Notes);
    }

    // ---- navigation ----

    private sealed class FakeNotes(int scrolls) : INavPage
    {
        public int Handled;
        public List<NavCommand> Commands { get; } = [];

        public bool Handle(NavCommand command)
        {
            Commands.Add(command);
            if (command is NavCommand.Down or NavCommand.Right)
            {
                return Handled++ < scrolls;
            }

            return true;
        }

        public bool HandleText(string key) => false;
    }

    private static LauncherNavigation OnUpdates(bool notes, INavPage? page = null)
    {
        var nav = new LauncherNavigation();
        nav.Apply(NavCommand.Right);
        nav.Apply(NavCommand.Select);
        nav.Apply(NavCommand.Right); // Status -> Updates
        nav.Apply(NavCommand.Select);
        Assert.Equal(LauncherScreen.Updates, nav.Screen);
        nav.UpdatesNotesShown = notes;
        nav.Page = page;
        return nav;
    }

    [Fact]
    public void Without_notes_the_buttons_behave_as_before()
    {
        var nav = OnUpdates(false);
        Assert.Equal(0, nav.SettingsIndex);
        nav.Apply(NavCommand.Up);
        Assert.Equal(0, nav.SettingsIndex);
        Assert.False(nav.NotesFocused);
        nav.Apply(NavCommand.Down);
        Assert.Equal(1, nav.SettingsIndex);
        // The "Include beta apps" switch is the third stop (0.6.66).
        nav.Apply(NavCommand.Down);
        Assert.Equal(2, nav.SettingsIndex);
        nav.Apply(NavCommand.Down);
        Assert.Equal(2, nav.SettingsIndex);
        nav.Apply(NavCommand.Left);
        nav.Apply(NavCommand.Left);
        Assert.Equal(0, nav.SettingsIndex);
    }

    [Fact]
    public void The_default_focus_is_the_check_button_even_with_notes()
    {
        var nav = OnUpdates(true);
        Assert.Equal(LauncherNavigation.CheckButtonId, nav.SettingsFocusId);
        Assert.False(nav.NotesFocused);
    }

    [Fact]
    public void Up_from_check_goes_to_the_panel_and_down_comes_back_when_nothing_scrolls()
    {
        var nav = OnUpdates(true);
        nav.Apply(NavCommand.Up);
        Assert.True(nav.NotesFocused);
        nav.Apply(NavCommand.Down);
        Assert.False(nav.NotesFocused);
        Assert.Equal(0, nav.SettingsIndex);

        nav.Apply(NavCommand.Left);
        Assert.True(nav.NotesFocused);
        nav.Apply(NavCommand.Right);
        Assert.False(nav.NotesFocused);
    }

    [Fact]
    public void Up_from_update_now_goes_to_check_first_and_only_then_the_panel()
    {
        var nav = OnUpdates(true);
        nav.Apply(NavCommand.Down);
        nav.Apply(NavCommand.Up);
        Assert.False(nav.NotesFocused);
        Assert.Equal(0, nav.SettingsIndex);
        nav.Apply(NavCommand.Up);
        Assert.True(nav.NotesFocused);
    }

    [Fact]
    public void A_panel_that_can_scroll_scrolls_first_and_only_then_leaves()
    {
        var page = new FakeNotes(2);
        var nav = OnUpdates(true, page);
        nav.Apply(NavCommand.Up);
        nav.Apply(NavCommand.Down);
        nav.Apply(NavCommand.Down);
        Assert.True(nav.NotesFocused);
        Assert.Equal(2, page.Handled);
        nav.Apply(NavCommand.Down);
        Assert.False(nav.NotesFocused);
        Assert.Equal(0, nav.SettingsIndex);
    }

    [Fact]
    public void Up_on_the_panel_never_leaves_it_and_select_does_nothing()
    {
        var page = new FakeNotes(0);
        var activated = new List<string>();
        var nav = OnUpdates(true, page);
        nav.SettingsActivated += activated.Add;
        nav.Apply(NavCommand.Up);
        nav.Apply(NavCommand.Up);
        nav.Apply(NavCommand.Left);
        nav.Apply(NavCommand.Select);
        Assert.True(nav.NotesFocused);
        Assert.Empty(activated);
        Assert.Equal(LauncherScreen.Updates, nav.Screen);
    }

    [Fact]
    public void Back_from_the_panel_goes_to_the_settings_menu()
    {
        var nav = OnUpdates(true);
        nav.Apply(NavCommand.Up);
        nav.Apply(NavCommand.Back);
        Assert.Equal(LauncherScreen.Settings, nav.Screen);
    }

    [Fact]
    public void Home_from_the_panel_works_as_today()
    {
        var nav = OnUpdates(true);
        nav.Apply(NavCommand.Up);
        nav.Apply(NavCommand.Home);
        Assert.Equal(LauncherScreen.Home, nav.Screen);
    }

    [Fact]
    public void When_the_notes_disappear_the_focus_returns_to_a_button()
    {
        var nav = OnUpdates(true);
        nav.Apply(NavCommand.Up);
        Assert.True(nav.NotesFocused);
        nav.UpdatesNotesShown = false;
        Assert.False(nav.NotesFocused);
        Assert.Equal(LauncherNavigation.CheckButtonId, nav.SettingsFocusId);
        nav.Apply(NavCommand.Select);

        // Coming back with notes does not resurrect the old highlight.
        nav.UpdatesNotesShown = true;
        Assert.False(nav.NotesFocused);
    }

    [Fact]
    public void Clicking_a_button_takes_the_highlight_off_the_panel()
    {
        var nav = OnUpdates(true);
        nav.Apply(NavCommand.Up);
        nav.FocusSettingsButton(1);
        Assert.False(nav.NotesFocused);
        Assert.Equal(LauncherNavigation.UpdateButtonId, nav.SettingsFocusId);
    }

    [Fact]
    public void The_model_scrolls_until_the_edges_the_page_reports()
    {
        var model = new UpdateNotesModel();
        var requests = new List<int>();
        model.ScrollRequested += requests.Add;

        Assert.False(model.Handle(NavCommand.Down));
        Assert.True(model.Handle(NavCommand.Up));
        Assert.Empty(requests);

        model.AtBottom = false;
        Assert.True(model.Handle(NavCommand.Down));
        Assert.True(model.Handle(NavCommand.Right));
        model.AtTop = false;
        Assert.True(model.Handle(NavCommand.Up));
        Assert.True(model.Handle(NavCommand.Select));
        Assert.False(model.Handle(NavCommand.Back));
        Assert.Equal([1, 1, -1], requests);
    }

    // ---- the TV page ----

    private sealed class Checker(UpdateOffer? offer) : IUpdateChecker
    {
        public UpdateOffer? Offer { get; set; } = offer;

        public Task<UpdateOffer?> CheckAsync(CancellationToken cancellation) => Task.FromResult(Offer);
    }

    private sealed class PageHost : TestContext
    {
        public UpdateService Service { get; }

        public Checker Checker { get; }

        public LauncherNavigation Nav { get; }

        public PageHost(UpdatePaths paths, UpdateOffer? offer)
        {
            JSInterop.Mode = JSRuntimeMode.Loose;
            Services.AddMudServices();
            Services.AddScoped<LauncherNavigation>();
            Checker = new Checker(offer);
            Service = new UpdateService(paths, Checker, log: _ => { });
            Services.AddSingleton(Service);
            Nav = Services.GetRequiredService<LauncherNavigation>();
            Nav.Apply(NavCommand.Right);
            Nav.Apply(NavCommand.Select);
            Nav.Apply(NavCommand.Select);
            Services.GetRequiredService<FakeNavigationManager>().NavigateTo("/settings/updates");
        }

        public IRenderedComponent<MainLayout> Render() => RenderComponent<MainLayout>(p => p.Add(
            l => l.Body,
            (RenderFragment)(b =>
            {
                b.OpenComponent<SettingsUpdates>(0);
                b.CloseComponent();
            })));
    }

    [Fact]
    public async Task The_tv_page_shows_the_panel_only_when_an_update_with_notes_is_ready()
    {
        using var host = new PageHost(_paths, OfferWith(new VersionNotes("0.2.1", ["Games <b>load</b> faster"])));
        var layout = host.Render();
        Assert.Empty(layout.FindAll(".update-notes"));

        await layout.InvokeAsync(host.Service.CheckAsync);
        layout.WaitForAssertion(() =>
        {
            var panel = layout.Find(".update-notes");
            Assert.Equal("What's new in 0.2.1", panel.QuerySelector("h3")!.TextContent);
            Assert.Equal("Games <b>load</b> faster", panel.QuerySelector("li")!.TextContent);
            Assert.Empty(panel.QuerySelectorAll("b"));
        });
        Assert.True(host.Nav.UpdatesNotesShown);
        Assert.Equal("Check for updates", layout.Find(".setting-button.focused").TextContent.Trim());

        host.Nav.Apply(NavCommand.Up);
        layout.WaitForAssertion(() => Assert.Contains("focused", layout.Find(".update-notes").ClassList));

        // The next check finds nothing: the panel goes and the highlight is back on a button.
        host.Checker.Offer = null;
        await layout.InvokeAsync(host.Service.CheckAsync);
        layout.WaitForAssertion(() =>
        {
            Assert.Empty(layout.FindAll(".update-notes"));
            Assert.False(host.Nav.NotesFocused);
        });
    }

    [Fact]
    public async Task The_tv_page_highlights_either_the_panel_or_a_button_never_both()
    {
        using var host = new PageHost(_paths, OfferWith(new VersionNotes("0.2.1", ["a"])));
        var layout = host.Render();
        await layout.InvokeAsync(host.Service.CheckAsync);
        layout.WaitForAssertion(() => Assert.NotEmpty(layout.FindAll(".update-notes")));

        host.Nav.Apply(NavCommand.Up);
        layout.WaitForAssertion(() =>
        {
            Assert.True(host.Nav.NotesFocused);
            Assert.Contains("focused", layout.Find(".update-notes").ClassList);
            Assert.Empty(layout.FindAll(".setting-button.focused"));
        });

        host.Nav.Apply(NavCommand.Down);
        layout.WaitForAssertion(() =>
        {
            Assert.False(host.Nav.NotesFocused);
            Assert.DoesNotContain("focused", layout.Find(".update-notes").ClassList);
            Assert.Equal("Check for updates", layout.Find(".setting-button.focused").TextContent.Trim());
        });
    }

    [Fact]
    public async Task The_tv_page_titles_each_version_when_several_were_skipped()
    {
        using var host = new PageHost(_paths, OfferWith(new VersionNotes("0.2.2", ["b"]), new VersionNotes("0.2.1", ["a1", "a2"])));
        var layout = host.Render();
        await layout.InvokeAsync(host.Service.CheckAsync);
        layout.WaitForAssertion(() =>
        {
            Assert.Equal(["Version 0.2.2", "Version 0.2.1"], layout.FindAll(".update-notes h3").Select(h => h.TextContent));
            Assert.Equal(3, layout.FindAll(".update-notes li").Count);
        });
    }

    [Fact]
    public async Task The_tv_page_shows_nothing_extra_when_the_update_has_no_notes()
    {
        using var host = new PageHost(_paths, OfferWith());
        var layout = host.Render();
        await layout.InvokeAsync(host.Service.CheckAsync);
        layout.WaitForAssertion(() => Assert.Contains("Version 0.2.1 is ready", layout.Find(".settings-status").TextContent));
        Assert.Empty(layout.FindAll(".update-notes"));
        Assert.False(host.Nav.UpdatesNotesShown);
    }
}
