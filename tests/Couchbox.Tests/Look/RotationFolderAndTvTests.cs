using Bunit;
using Bunit.TestDoubles;
using Couchbox.Launcher.Components.Layout;
using Couchbox.Launcher.Components.Pages;
using Couchbox.Launcher.Focus;
using Couchbox.Launcher.Folders;
using Couchbox.Launcher.Look;
using Couchbox.Launcher.Pin;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor.Services;
using Xunit;

namespace Couchbox.Tests.Look;

/// <summary>A temp tree standing in for a network folder, a mock folder list, and the rotation parts on top.</summary>
internal sealed class RotationFolderRig : IDisposable
{
    public RotationFolderRig()
    {
        Rig = new RotationRig();
        Shares = Path.Combine(Rig.Root, "shares");
        Mount = Path.Combine(Shares, "nas");
        Directory.CreateDirectory(Path.Combine(Mount, "Pictures", "Beach"));
        Directory.CreateDirectory(Path.Combine(Mount, "Pictures", "Mountain"));
        Directory.CreateDirectory(Path.Combine(Mount, "Pictures", ".hidden"));
        Directory.CreateDirectory(Path.Combine(Mount, "Pictures", "Beach", "deeper"));
        Client = new MockFolderClient(Online("nas", "Family NAS"));
        Service = new PicturesFolderService(Client, new FolderPaths { SharesDir = Shares }, Rig.Settings) { Timeout = TimeSpan.FromSeconds(5) };
    }

    public RotationRig Rig { get; }

    public string Shares { get; }

    public string Mount { get; }

    public MockFolderClient Client { get; }

    public PicturesFolderService Service { get; }

    public string Pictures => Path.Combine(Mount, "Pictures");

    public static FolderItem Online(string id, string name, FolderState state = FolderState.Online) =>
        new(id, name, FolderTypes.Smb, FolderAccess.ReadOnly, "Pictures", state, null, false);

    public void Put(string relative, byte[] bytes) => File.WriteAllBytes(Path.Combine(Pictures, relative), bytes);

    public static byte[] Wide() => TestPictures.Jpeg(64, 36, TestPictures.Solid(10, 20, 30));

    public static byte[] Tall() => TestPictures.Jpeg(36, 64, TestPictures.Solid(10, 20, 30));

    public RotationControl Control(FakeNet? net = null)
    {
        var http = new RotationHttp(new HttpClient(net ?? Rig.Net), "0.6.27");
        var engine = Rig.Engine(new FolderSource(Service, () => Rig.Settings.Current));
        return new RotationControl(Rig.Settings, Rig.Keys, new RotationKeyChecker(http), engine, Service);
    }

    public void Dispose() => Rig.Dispose();
}

public sealed class RotationFolderTests : IDisposable
{
    private readonly RotationFolderRig _f = new();

    public void Dispose() => _f.Dispose();

    [Fact]
    public async Task The_pictures_folder_must_be_an_online_network_folder_and_a_real_safe_path()
    {
        Assert.False(await _f.Service.UseAsync("nas", "../Pictures"));
        Assert.False(await _f.Service.UseAsync("nas", "Missing"));
        Assert.False(await _f.Service.UseAsync("nope", "Pictures"));
        Assert.False(await _f.Service.UseAsync("nas", "Pictures/.hidden"));
        Assert.False(_f.Rig.Settings.Current.HasFolder);

        Assert.True(await _f.Service.UseAsync("nas", "Pictures"));
        var s = _f.Rig.Settings.Current;
        Assert.Equal("nas", s.FolderId);
        Assert.Equal("Family NAS", s.FolderName);
        Assert.Equal("Pictures", s.FolderPath);
        // Never a raw mount path in the saved settings.
        Assert.DoesNotContain(_f.Shares, File.ReadAllText(Path.Combine(_f.Rig.LookDir, "rotation.json")));
        Assert.True(await _f.Service.UseAsync("nas", ""), "the top of the network folder is allowed");
    }

    [Fact]
    public async Task An_offline_network_folder_cannot_be_picked_and_gives_no_themes_or_pictures()
    {
        Assert.True(await _f.Service.UseAsync("nas", "Pictures"));
        Assert.True(_f.Rig.Settings.Update(s => s with { FolderThemes = ["Beach"] }));
        var offline = new MockFolderClient(RotationFolderRig.Online("nas", "Family NAS", FolderState.Offline));
        var service = new PicturesFolderService(offline, new FolderPaths { SharesDir = _f.Shares }, _f.Rig.Settings);
        Assert.Null(await service.ThemeFoldersAsync());
        Assert.Null(await service.PicturesAsync(_f.Rig.Settings.Current, "Beach"));
        Assert.False(await service.UseAsync("nas", "Pictures"));
    }

    [Fact]
    public async Task Choosing_a_different_folder_clears_the_ticked_themes_and_the_same_one_keeps_them()
    {
        Assert.True(await _f.Service.UseAsync("nas", "Pictures"));
        Assert.True(_f.Rig.Settings.Update(s => s with { FolderThemes = ["Beach"] }));
        Assert.True(await _f.Service.UseAsync("nas", "Pictures"));
        Assert.Equal(["Beach"], _f.Rig.Settings.Current.FolderThemes);
        Assert.True(await _f.Service.UseAsync("nas", ""));
        Assert.Empty(_f.Rig.Settings.Current.FolderThemes);
    }

    [Fact]
    public async Task The_direct_subfolders_are_the_themes_without_hidden_ones()
    {
        Assert.True(await _f.Service.UseAsync("nas", "Pictures"));
        Assert.Equal(["Beach", "Mountain"], await _f.Service.ThemeFoldersAsync());
    }

    [Fact]
    public async Task Pictures_are_the_png_and_jpg_files_directly_inside_a_ticked_theme_folder_only()
    {
        _f.Put("Beach/a.jpg", RotationFolderRig.Wide());
        _f.Put("Beach/b.JPEG", RotationFolderRig.Wide());
        _f.Put("Beach/c.png", TestPictures.Png(64, 36, TestPictures.Solid(1, 2, 3)));
        _f.Put("Beach/notes.txt", [1]);
        _f.Put("Beach/.hidden.jpg", RotationFolderRig.Wide());
        _f.Put("Beach/deeper/d.jpg", RotationFolderRig.Wide());
        _f.Put("Mountain/m.jpg", RotationFolderRig.Wide());
        Assert.True(await _f.Service.UseAsync("nas", "Pictures"));
        Assert.True(_f.Rig.Settings.Update(s => s with { FolderThemes = ["Beach"] }));

        var files = await _f.Service.PicturesAsync(_f.Rig.Settings.Current, "Beach");
        Assert.Equal(["a.jpg", "b.JPEG", "c.png"], files!.Select(Path.GetFileName).Order());
        Assert.Null(await _f.Service.PicturesAsync(_f.Rig.Settings.Current, "Mountain")); // not ticked
        Assert.Null(await _f.Service.PicturesAsync(_f.Rig.Settings.Current, "../Mountain"));
    }

    [Fact]
    public async Task The_source_skips_portrait_pictures_has_no_minimum_size_and_credits_the_theme_folder()
    {
        _f.Put("Beach/wide.jpg", RotationFolderRig.Wide());
        _f.Put("Beach/tall.jpg", RotationFolderRig.Tall());
        _f.Put("Beach/broken.jpg", [1, 2, 3]);
        Assert.True(await _f.Service.UseAsync("nas", "Pictures"));
        Assert.True(_f.Rig.Settings.Update(s => s with { Folders = true, FolderThemes = ["Beach"] }));
        var source = new FolderSource(_f.Service, () => _f.Rig.Settings.Current);

        Assert.True(source.CanGive(_f.Rig.Settings.Current));
        Assert.Equal(["Beach"], source.ThemesFor(_f.Rig.Settings.Current));
        var found = await source.FindAsync(new RotationRequest("Beach", new HashSet<string>(), new Random(1)), default);
        var one = Assert.Single(found);
        Assert.Equal("Your pictures: Beach", one.Credit);
        Assert.Equal(64, one.Width);
        Assert.NotNull(await source.FetchAsync(one, default));
    }

    [Fact]
    public async Task The_source_is_idle_without_a_folder_or_ticked_themes()
    {
        var source = new FolderSource(_f.Service, () => _f.Rig.Settings.Current);
        Assert.False(source.CanGive(new RotationSettings { Folders = true }));
        Assert.True(await _f.Service.UseAsync("nas", "Pictures"));
        Assert.False(source.CanGive(_f.Rig.Settings.Current with { Folders = true }));
    }

    [Fact]
    public async Task Own_pictures_reach_the_stash_with_no_path_or_file_name_saved_anywhere()
    {
        _f.Put("Beach/sunset-secret-name.jpg", RotationFolderRig.Wide());
        Assert.True(await _f.Service.UseAsync("nas", "Pictures"));
        var engine = _f.Rig.Engine(new FolderSource(_f.Service, () => _f.Rig.Settings.Current));
        _f.Rig.TurnOn(s => s with { Nasa = false, Wikimedia = false, Folders = true, FolderThemes = ["Beach"] });
        await RotationRig.Ticks(engine, 3);

        var entry = Assert.Single(_f.Rig.Cache.Items);
        Assert.Equal(RotationSourceKind.Folders, entry.Source);
        Assert.Equal("Your pictures: Beach", entry.Credit);
        Assert.Equal("Showing: Your pictures: Beach", engine.StatusLine);
        var index = File.ReadAllText(Path.Combine(_f.Rig.CacheDir, "index.json"));
        Assert.DoesNotContain("sunset-secret-name", index);
        Assert.DoesNotContain(_f.Shares, index);
        Assert.Equal(0, _f.Rig.Net.Calls);
        // The share's own file is not touched.
        Assert.True(File.Exists(Path.Combine(_f.Pictures, "Beach", "sunset-secret-name.jpg")));
    }

    [Fact]
    public async Task An_offline_share_adds_nothing_and_never_blocks_the_other_sources()
    {
        _f.Put("Beach/a.jpg", RotationFolderRig.Wide());
        Assert.True(await _f.Service.UseAsync("nas", "Pictures"));
        var offline = new MockFolderClient(RotationFolderRig.Online("nas", "Family NAS", FolderState.Offline));
        var service = new PicturesFolderService(offline, new FolderPaths { SharesDir = _f.Shares }, _f.Rig.Settings);
        var stub = new StubSource(RotationSourceKind.Nasa);
        var engine = _f.Rig.Engine(new FolderSource(service, () => _f.Rig.Settings.Current), stub);
        _f.Rig.TurnOn(s => s with { Folders = true, FolderThemes = ["Beach"] });
        var started = DateTime.UtcNow;
        await RotationRig.Ticks(engine, 4);
        Assert.True(DateTime.UtcNow - started < TimeSpan.FromSeconds(5));
        Assert.All(_f.Rig.Cache.Items, i => Assert.Equal(RotationSourceKind.Nasa, i.Source));
    }
}

/// <summary>Settings > Background on the TV: the new lines, the sub-lists, Back levels and the folder picker.</summary>
public sealed class RotationTvTests : IDisposable
{
    private readonly RotationFolderRig _f = new();
    private readonly LookStore _store;

    public RotationTvTests()
    {
        _store = new LookStore(new LookPaths { Directory = _f.Rig.LookDir });
    }

    public void Dispose() => _f.Dispose();

    private BackgroundViewModel Make(bool rotation = true) => new(
        _store,
        _ => Task.FromResult<IReadOnlyList<BackgroundRoot>>([new BackgroundRoot("Family NAS", _f.Mount, "nas")]),
        null,
        null,
        rotation ? _f.Control() : null);

    private static async Task Press(BackgroundViewModel vm, NavCommand command)
    {
        Assert.True(vm.Handle(command));
        await Settled(vm);
    }

    private static async Task Settled(BackgroundViewModel vm)
    {
        for (var i = 0; i < 400 && vm.Busy is not null; i++)
        {
            await Task.Delay(10);
        }

        Assert.Null(vm.Busy);
    }

    private static async Task Down(BackgroundViewModel vm, int times)
    {
        for (var i = 0; i < times; i++)
        {
            await Press(vm, NavCommand.Down);
        }
    }

    [Fact]
    public void Without_the_rotation_parts_the_page_is_exactly_as_before()
    {
        var vm = Make(rotation: false);
        Assert.Equal([BackgroundViewModel.ChooseId], vm.MainItems);
        Assert.False(vm.HasRotation);
        Assert.Null(vm.RotationStatus);
    }

    [Fact]
    public async Task Rotation_is_one_toggle_line_and_the_other_lines_appear_only_when_it_is_on()
    {
        var vm = Make();
        Assert.Equal(["choose", "rotation"], vm.MainItems);
        Assert.Equal("Rotating backgrounds: Off", vm.MainLabel("rotation"));
        Assert.Null(vm.RotationStatus);

        await Press(vm, NavCommand.Down);
        Assert.Equal("rotation", vm.MainFocusId);
        await Press(vm, NavCommand.Select);
        Assert.Equal(["choose", "rotation", "frequency", "sources", "themes", "folders"], vm.MainItems);
        Assert.Equal("Rotating backgrounds: On", vm.MainLabel("rotation"));
        Assert.Equal("rotation", vm.MainFocusId);
        Assert.Equal(RotationText.Waiting, vm.RotationStatus);
        Assert.True(_f.Rig.Settings.Current.Enabled);

        await Press(vm, NavCommand.Select);
        Assert.Equal(["choose", "rotation"], vm.MainItems);
        Assert.False(_f.Rig.Settings.Current.Enabled);
    }

    [Fact]
    public async Task The_reset_line_stays_where_it_was_and_rotation_comes_after_it()
    {
        Assert.Equal(LookFailure.None, await _store.SaveAsync(TestPictures.Png(8, 8, TestPictures.Solid(1, 2, 3))));
        var vm = Make();
        Assert.Equal(["choose", "reset", "rotation"], vm.MainItems);
    }

    [Fact]
    public async Task Select_on_How_often_cycles_through_the_five_choices_and_wraps()
    {
        _f.Rig.TurnOn();
        var vm = Make();
        await Down(vm, 2);
        Assert.Equal("frequency", vm.MainFocusId);
        var seen = new List<string> { vm.MainLabel("frequency") };
        for (var i = 0; i < 5; i++)
        {
            await Press(vm, NavCommand.Select);
            seen.Add(vm.MainLabel("frequency"));
        }

        Assert.Equal(
            ["How often: Every hour", "How often: Every 6 hours", "How often: Once a day", "How often: Each time Couchbox starts", "How often: Every 15 minutes", "How often: Every hour"],
            seen);
    }

    [Fact]
    public async Task Sources_is_a_sub_list_of_toggles_and_keyed_ones_are_locked_without_a_key()
    {
        _f.Rig.TurnOn();
        var vm = Make();
        await Down(vm, 3);
        await Press(vm, NavCommand.Select);
        Assert.Equal(BackgroundView.Sources, vm.View);
        Assert.Equal(
            ["NASA space pictures", "Wikimedia Commons", "Unsplash", "Pexels", "Your own folders"],
            vm.Choices.Select(c => c.Label));
        Assert.Equal(["On", "On", "Add a key on the web page", "Add a key on the web page", "Off"], vm.Choices.Select(c => c.Detail));
        Assert.Contains(RotationText.KeyHelp, vm.SubNotes);

        await Press(vm, NavCommand.Select); // Nasa off
        Assert.False(_f.Rig.Settings.Current.Nasa);
        Assert.Equal("Off", vm.Choices[0].Detail);
        await Down(vm, 2);
        await Press(vm, NavCommand.Select); // Unsplash without a key
        Assert.False(_f.Rig.Settings.Current.Unsplash);
        Assert.Equal("Add a key on the web page.", vm.Status);

        Assert.True(_f.Rig.Keys.Save(RotationKeyKind.Unsplash, RotationFixtures.FakeUnsplashKey));
        Assert.Equal("Key saved, Off", vm.Choices[2].Detail);
        await Press(vm, NavCommand.Select);
        Assert.True(_f.Rig.Settings.Current.Unsplash);
        Assert.Equal("Key saved, On", vm.Choices[2].Detail);
        Assert.DoesNotContain(RotationFixtures.FakeUnsplashKey, string.Join("|", vm.Choices.Select(c => c.Label + c.Detail)));

        // Up and Down stop at the ends.
        await Down(vm, 10);
        Assert.Equal("src:Folders", vm.SubFocusId);
    }

    [Fact]
    public async Task Back_goes_up_one_level_and_lands_on_the_line_that_opened_it()
    {
        _f.Rig.TurnOn();
        var vm = Make();
        await Down(vm, 4);
        Assert.Equal("themes", vm.MainFocusId);
        await Press(vm, NavCommand.Select);
        Assert.Equal(BackgroundView.Themes, vm.View);
        await Press(vm, NavCommand.Back);
        Assert.Equal(BackgroundView.Main, vm.View);
        Assert.Equal("themes", vm.MainFocusId);
        // Back on the main view is the page's to pass on (to the Settings grid).
        Assert.False(vm.Handle(NavCommand.Back));
    }

    [Fact]
    public async Task Themes_are_toggles_and_the_custom_word_is_a_read_only_line()
    {
        _f.Rig.TurnOn(s => s with { CustomWord = "dunes" });
        var vm = Make();
        await Down(vm, 4);
        await Press(vm, NavCommand.Select);
        Assert.Equal(RotationThemes.All, vm.Choices.Select(c => c.Label));
        Assert.Equal(["On", "On", "Off", "On", "Off", "Off", "Off", "Off"], vm.Choices.Select(c => c.Detail));
        Assert.Equal(["Your word: dunes (change it on the web page)"], vm.SubNotes);
        await Press(vm, NavCommand.Select); // Space off
        await Down(vm, 4);
        await Press(vm, NavCommand.Select); // Ocean on
        Assert.Equal(["Nature", "Mountains", "Ocean"], _f.Rig.Settings.Current.Themes);
        Assert.DoesNotContain(vm.Choices, c => c.Label.Contains("dunes"));
    }

    [Fact]
    public async Task Your_folders_says_so_when_none_is_chosen_and_the_picker_saves_the_pick_and_lists_the_subfolders()
    {
        _f.Rig.TurnOn();
        var vm = Make();
        await Down(vm, 5);
        Assert.Equal("folders", vm.MainFocusId);
        await Press(vm, NavCommand.Select);
        Assert.Equal(BackgroundView.Folders, vm.View);
        Assert.Equal([RotationText.NoFolder], vm.SubNotes);
        Assert.Equal(["pick"], vm.Choices.Select(c => c.Id));

        await Press(vm, NavCommand.Select); // Choose the pictures folder
        Assert.Equal(BackgroundView.Browse, vm.View);
        Assert.True(vm.PickingFolder);
        Assert.Equal(["Family NAS"], vm.Rows.Select(r => r.Name));

        await Press(vm, NavCommand.Select); // the network folder
        Assert.Equal("Family NAS", vm.Title);
        Assert.Equal(["Use this folder", "Pictures"], vm.Rows.Select(r => r.Name)); // folders only, "Use this folder" first
        await Press(vm, NavCommand.Down);
        await Press(vm, NavCommand.Select); // into Pictures
        Assert.Equal(["Use this folder", "Beach", "Mountain"], vm.Rows.Select(r => r.Name));

        await Press(vm, NavCommand.Select); // Use this folder
        Assert.Equal(BackgroundView.Folders, vm.View);
        Assert.Equal(PicturesFolderService.SavedText, vm.Status);
        var s = _f.Rig.Settings.Current;
        Assert.Equal(("nas", "Family NAS", "Pictures"), (s.FolderId, s.FolderName, s.FolderPath));
        Assert.Equal(["pick", "fold:Beach", "fold:Mountain"], vm.Choices.Select(c => c.Id));

        await Down(vm, 1);
        await Press(vm, NavCommand.Select);
        Assert.Equal(["Beach"], _f.Rig.Settings.Current.FolderThemes);
        Assert.Equal("On", vm.Choices[1].Detail);
        Assert.Equal("Off", vm.Choices[2].Detail);
    }

    [Fact]
    public async Task Back_in_the_folder_picker_goes_up_a_level_then_back_to_Your_folders()
    {
        _f.Rig.TurnOn();
        var vm = Make();
        await Down(vm, 5);
        await Press(vm, NavCommand.Select);
        await Press(vm, NavCommand.Select);
        await Press(vm, NavCommand.Select); // in the network folder
        Assert.Equal("Family NAS", vm.Title);
        await Press(vm, NavCommand.Back);
        Assert.Equal(BackgroundViewModel.PicturesFolderTitle, vm.Title);
        await Press(vm, NavCommand.Back);
        Assert.Equal(BackgroundView.Folders, vm.View);
        Assert.False(vm.PickingFolder);
        await Press(vm, NavCommand.Back);
        Assert.Equal(BackgroundView.Main, vm.View);
        Assert.Equal("folders", vm.MainFocusId);
        Assert.False(_f.Rig.Settings.Current.HasFolder);
    }

    [Fact]
    public async Task Choosing_a_single_picture_still_works_and_is_not_the_folder_picker()
    {
        File.WriteAllBytes(Path.Combine(_f.Mount, "one.png"), TestPictures.Png(8, 8, TestPictures.Solid(5, 6, 7)));
        var vm = Make();
        await Press(vm, NavCommand.Select);
        Assert.False(vm.PickingFolder);
        await Press(vm, NavCommand.Select);
        Assert.Contains("one.png", vm.Rows.Select(r => r.Name));
        Assert.DoesNotContain("Use this folder", vm.Rows.Select(r => r.Name));
        Assert.True(vm.Rows.Count > 0);
    }

    [Fact]
    public async Task Mouse_clicks_work_like_Select_on_every_new_view()
    {
        var vm = Make();
        vm.ActivateMain("rotation");
        Assert.True(_f.Rig.Settings.Current.Enabled);
        vm.ActivateMain("frequency");
        Assert.Equal(RotationFrequency.Every6Hours, _f.Rig.Settings.Current.Frequency);
        vm.ActivateMain("themes");
        Assert.Equal(BackgroundView.Themes, vm.View);
        vm.ActivateChoice("theme:Ocean");
        Assert.Contains("Ocean", _f.Rig.Settings.Current.Themes);
        Assert.Equal("theme:Ocean", vm.SubFocusId);
        await Press(vm, NavCommand.Back);
        vm.ActivateMain("sources");
        vm.ActivateChoice("src:Pexels");
        Assert.False(_f.Rig.Settings.Current.Pexels);
        vm.ActivateChoice("src:Wikimedia");
        Assert.False(_f.Rig.Settings.Current.Wikimedia);
    }

    [Fact]
    public async Task The_status_line_shows_what_is_on_screen_or_that_it_is_waiting()
    {
        var control = _f.Control();
        var vm = new BackgroundViewModel(_store, _ => Task.FromResult<IReadOnlyList<BackgroundRoot>>([]), null, null, control);
        _f.Rig.TurnOn();
        Assert.Equal("Waiting for pictures: Couchbox will try again soon.", vm.RotationStatus);

        _f.Rig.Cache.Add("x1", RotationSourceKind.Unsplash, "Cities", "Photo by Ada on Unsplash", null, TestPictures.Jpeg(64, 36, TestPictures.Solid(1, 1, 1)), ".jpg");
        _f.Rig.Cache.SetCurrent(_f.Rig.Cache.Items[0].Key);
        // The control's engine was made on the same cache folder before the picture: a new engine reads the same files.
        var engine = _f.Rig.Restart();
        var again = new RotationControl(_f.Rig.Settings, _f.Rig.Keys, new RotationKeyChecker(_f.Rig.Http), engine, _f.Service);
        Assert.Equal("Showing: Photo by Ada on Unsplash", again.StatusLine);
        await Task.CompletedTask;
    }
}

/// <summary>The real pages: the Background lines on screen and the credit on Home.</summary>
public sealed class RotationScreensTests : TestContext
{
    private readonly RotationFolderRig _f = new();
    private LookStore _store = null!;
    private LauncherNavigation _nav = null!;
    private PinSession _session = null!;

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        _f.Dispose();
    }

    private IRenderedComponent<MainLayout> Render<T>(string path, RotationControl? rotation = null)
        where T : IComponent
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddMudServices();
        Services.AddScoped<LauncherNavigation>();
        _store = HomeTestServices.Add(Services, Path.Combine(_f.Rig.Root, "home"));
        var pins = new PinStore(new PinPaths { Directory = Path.Combine(_f.Rig.Root, "pin") });
        pins.Create("1234");
        _session = new PinSession();
        Services.AddSingleton(pins);
        Services.AddSingleton(_session);
        Services.AddSingleton<IFolderClient>(new MockFolderClient());
        Services.AddSingleton(new BackgroundRootsProvider(_ => Task.FromResult<IReadOnlyList<BackgroundRoot>>([new BackgroundRoot("Family NAS", _f.Mount, "nas")])));
        if (rotation is not null)
        {
            Services.AddSingleton(rotation);
        }

        _nav = Services.GetRequiredService<LauncherNavigation>();
        Services.GetRequiredService<FakeNavigationManager>().NavigateTo(path);
        var layout = RenderComponent<MainLayout>(p => p.Add(
            l => l.Body,
            (RenderFragment)(b =>
            {
                b.OpenComponent<T>(0);
                b.CloseComponent();
            })));
        _nav.SyncFromPath(path);
        _session.Unlock();
        layout.Render();
        return layout;
    }

    private static Task Key(IRenderedComponent<MainLayout> layout, string key) =>
        layout.InvokeAsync(() => layout.Instance.OnKey(key, false));

    [Fact]
    public async Task Home_shows_the_credit_bottom_left_only_while_a_rotated_picture_is_current()
    {
        var engine = _f.Rig.Engine(new StubSource(RotationSourceKind.Nasa));
        var layout = Render<Home>("/");
        _store.Rotation = engine;
        engine.Changed += _store.RaiseChanged;

        // Off: the plain look, no credit.
        Assert.Empty(layout.FindAll(".home-credit"));
        Assert.Equal("Couchbox 0.6.21", layout.Find(".home-mark").TextContent.Trim());

        _f.Rig.TurnOn();
        await engine.TickAsync(default);
        layout.WaitForAssertion(() =>
        {
            Assert.Equal("Photo by Tester 1 on Nasa", layout.Find(".home-credit").TextContent.Trim());
            Assert.Contains("/look/background?v=", layout.Find("img.look-bg").GetAttribute("src"));
        });
        Assert.Equal("Couchbox 0.6.21", layout.Find(".home-mark").TextContent.Trim());

        // Back off: Home goes straight back to the plain look.
        Assert.True(_f.Rig.Settings.Update(s => s with { Enabled = false }));
        _store.RaiseChanged();
        layout.WaitForAssertion(() =>
        {
            Assert.Empty(layout.FindAll(".home-credit"));
            Assert.Empty(layout.FindAll("img.look-bg"));
        });
    }

    [Fact]
    public void The_credit_is_styled_like_the_version_mark_in_the_bottom_left()
    {
        var css = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "../../../../../src/Couchbox.Launcher/wwwroot/app.css"));
        var rule = css[css.IndexOf(".home-credit {", StringComparison.Ordinal)..];
        rule = rule[..rule.IndexOf('}')];
        Assert.Contains("left: 3vw;", rule);
        Assert.Contains("bottom: 3vh;", rule);
        Assert.Contains("clamp(0.7rem, 1.1vw, 1.2rem)", rule);
        Assert.Contains("text-shadow", rule);
        Assert.Contains("pointer-events: none", rule);
    }

    [Fact]
    public async Task The_Background_page_lists_the_new_lines_and_never_asks_for_a_key_on_the_TV()
    {
        _f.Rig.TurnOn();
        var layout = Render<SettingsBackground>("/settings/background", _f.Control());
        string[] Buttons() => [.. layout.FindAll(".setting-button").Select(b => b.TextContent.Trim())];
        Assert.Equal(["Choose a picture", "Rotating backgrounds: On", "How often: Every hour", "Sources", "Themes", "Your folders"], Buttons());
        Assert.Contains(RotationText.KeyHelp, layout.Markup);
        Assert.DoesNotContain("<input", layout.Markup);
        Assert.Contains("Waiting for pictures: Couchbox will try again soon.", layout.Markup);

        await Key(layout, "ArrowDown");
        await Key(layout, "ArrowDown");
        await Key(layout, "ArrowDown");
        Assert.Equal("Sources", layout.Find(".setting-button.focused").TextContent.Trim());
        await Key(layout, "Enter");
        Assert.Equal("Sources", layout.Find(".settings-title").TextContent.Trim());
        Assert.Contains("NASA space pictures", layout.Markup);
        Assert.Contains("Add a key on the web page", layout.Markup);
        Assert.Contains(RotationText.KeyHelp, layout.Markup);

        // Mouse works on a line, too.
        layout.FindAll(".setting-button")[0].Click();
        Assert.False(_f.Rig.Settings.Current.Nasa);

        await Key(layout, "Escape");
        Assert.Equal("Background", layout.Find(".settings-title").TextContent.Trim());
        Assert.Equal("Sources", layout.Find(".setting-button.focused").TextContent.Trim());
    }
}
