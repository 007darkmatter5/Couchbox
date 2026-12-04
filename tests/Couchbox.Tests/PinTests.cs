using Bunit;
using Bunit.TestDoubles;
using Couchbox.Launcher.Components;
using Couchbox.Launcher.Components.Layout;
using Couchbox.Launcher.Focus;
using Couchbox.Launcher.Pin;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor.Services;
using Xunit;

namespace Couchbox.Tests;

public sealed class PinClock(DateTimeOffset start) : TimeProvider
{
    public DateTimeOffset Now { get; set; } = start;

    public override DateTimeOffset GetUtcNow() => Now;

    public void Advance(TimeSpan by) => Now += by;
}

public class PinStoreTests : IDisposable
{
    private readonly DirectoryInfo _tmp = Directory.CreateTempSubdirectory("couchbox-pin-");
    private readonly PinClock _clock = new(new DateTimeOffset(2026, 12, 1, 12, 0, 0, TimeSpan.Zero));

    public void Dispose() => _tmp.Delete(true);

    private PinPaths Paths => new() { Directory = Path.Combine(_tmp.FullName, "pin") };

    private PinStore Store() => new(Paths, _clock);

    private void Wrong(PinStore store, int times)
    {
        for (var i = 0; i < times; i++)
        {
            store.Verify("0000");
        }
    }

    [Fact]
    public void No_file_means_not_set_and_create_then_verify_works()
    {
        var store = Store();
        Assert.Equal(PinState.NotSet, store.Status().State);

        Assert.True(store.Create("1234"));
        Assert.Equal(PinState.Ready, store.Status().State);
        Assert.Equal(PinResult.Correct, store.Verify("1234"));
        Assert.Equal(PinResult.Wrong, store.Verify("4321"));
        Assert.False(store.Create("5555"), "a second Create must not replace the PIN");
        Assert.Equal(PinResult.Correct, store.Verify("1234"));
    }

    [Theory]
    [InlineData("123")]
    [InlineData("12345")]
    [InlineData("12a4")]
    [InlineData("")]
    public void Only_four_digits_are_accepted(string pin)
    {
        Assert.False(Store().Create(pin));
        Assert.Equal(PinState.NotSet, Store().Status().State);
    }

    [Fact]
    public void The_file_holds_a_salted_hash_and_never_the_pin()
    {
        Assert.True(Store().Create("2468"));
        var text = File.ReadAllText(Paths.PinFile);

        Assert.DoesNotContain("2468", text);
        Assert.Contains("\"iterations\": " + PinStore.Iterations, text);
        Assert.True(PinStore.Iterations >= 100_000);

        // Same PIN, new store: a different salt gives a different hash.
        var other = Directory.CreateTempSubdirectory("couchbox-pin2-");
        try
        {
            var second = new PinPaths { Directory = other.FullName };
            Assert.True(new PinStore(second, _clock).Create("2468"));
            Assert.NotEqual(text, File.ReadAllText(second.PinFile));
        }
        finally
        {
            other.Delete(true);
        }
    }

    [Fact]
    public void Five_wrong_tries_lock_for_a_minute_then_each_lockout_doubles()
    {
        var store = Store();
        store.Create("1234");

        Wrong(store, 4);
        Assert.Equal(PinState.Ready, store.Status().State);
        Assert.Equal(PinResult.Locked, store.Verify("0000"));
        var status = store.Status();
        Assert.Equal(PinState.Locked, status.State);
        Assert.Equal(TimeSpan.FromMinutes(1), status.Remaining);

        // Even the right PIN is refused while locked, and does not count.
        Assert.Equal(PinResult.Locked, store.Verify("1234"));

        _clock.Advance(TimeSpan.FromSeconds(61));
        Assert.Equal(PinState.Ready, store.Status().State);
        Wrong(store, 5);
        Assert.Equal(TimeSpan.FromMinutes(2), store.Status().Remaining);

        _clock.Advance(TimeSpan.FromMinutes(3));
        Wrong(store, 5);
        Assert.Equal(TimeSpan.FromMinutes(4), store.Status().Remaining);

        for (var i = 0; i < 10; i++)
        {
            _clock.Advance(TimeSpan.FromHours(2));
            Wrong(store, 5);
        }

        Assert.Equal(TimeSpan.FromMinutes(60), store.Status().Remaining);
    }

    [Fact]
    public void A_correct_pin_resets_the_count_and_the_doubling()
    {
        var store = Store();
        store.Create("1234");
        Wrong(store, 5);
        _clock.Advance(TimeSpan.FromMinutes(2));

        Wrong(store, 3);
        Assert.Equal(PinResult.Correct, store.Verify("1234"));
        // The count started over: four more wrong tries do not lock.
        Wrong(store, 4);
        Assert.Equal(PinState.Ready, store.Status().State);
        // And the next lockout is back to one minute.
        Wrong(store, 1);
        Assert.Equal(TimeSpan.FromMinutes(1), store.Status().Remaining);
    }

    [Fact]
    public void Wrong_tries_and_lockout_survive_a_new_store_instance()
    {
        var store = Store();
        store.Create("1234");
        Wrong(store, 3);

        var again = Store();
        Wrong(again, 1);
        Assert.Equal(PinState.Ready, again.Status().State);
        Assert.Equal(PinResult.Locked, again.Verify("0000"));

        var rebooted = Store();
        Assert.Equal(PinState.Locked, rebooted.Status().State);
        Assert.Equal(PinResult.Locked, rebooted.Verify("1234"));
        _clock.Advance(TimeSpan.FromSeconds(30));
        Assert.Equal(TimeSpan.FromSeconds(30), Store().Status().Remaining);

        // The next lockout after a restart still doubles.
        _clock.Advance(TimeSpan.FromSeconds(31));
        Wrong(Store(), 5);
        Assert.Equal(TimeSpan.FromMinutes(2), Store().Status().Remaining);
    }

    [Theory]
    [InlineData("not json at all")]
    [InlineData("")]
    [InlineData("{}")]
    [InlineData("{\"version\":1,\"iterations\":120000,\"salt\":\"AAAA\",\"hash\":\"AAAA\",\"failed\":0,\"lockouts\":0}")]
    [InlineData("{\"version\":1,\"iterations\":1,\"salt\":\"AAAAAAAAAAAAAAAAAAAAAA==\",\"hash\":\"AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA=\",\"failed\":0,\"lockouts\":0}")]
    public void A_broken_file_is_locked_never_no_pin(string content)
    {
        Directory.CreateDirectory(Paths.Directory);
        File.WriteAllText(Paths.PinFile, content);
        var store = Store();

        Assert.Equal(PinState.Unreadable, store.Status().State);
        Assert.Equal(PinResult.Unreadable, store.Verify("1234"));
        Assert.Equal(PinResult.Unreadable, store.Verify("0000"));
        Assert.False(store.Create("1234"), "a broken file must not be replaced by choosing a new PIN");
        Assert.Equal(content, File.ReadAllText(Paths.PinFile));
    }

    [Fact]
    public void An_unreadable_file_logs_only_a_plain_line_without_content()
    {
        Directory.CreateDirectory(Paths.Directory);
        File.WriteAllText(Paths.PinFile, "garbage 1234 secret");
        var old = Console.Out;
        var writer = new StringWriter();
        Console.SetOut(writer);
        try
        {
            var store = Store();
            store.Status();
            store.Verify("1234");
            store.Create("1234");
        }
        finally
        {
            Console.SetOut(old);
        }

        var output = writer.ToString();
        Assert.Contains("pin file unreadable", output);
        Assert.DoesNotContain("garbage", output);
        Assert.DoesNotContain("1234", output);
    }

    [Fact]
    public void Normal_use_never_prints_the_pin()
    {
        var old = Console.Out;
        var writer = new StringWriter();
        Console.SetOut(writer);
        try
        {
            var store = Store();
            store.Create("7351");
            store.Verify("7351");
            Wrong(store, 5);
            store.Change("7351", "9902");
        }
        finally
        {
            Console.SetOut(old);
        }

        var output = writer.ToString();
        Assert.DoesNotContain("7351", output);
        Assert.DoesNotContain("9902", output);
    }

    [Fact]
    public void Saving_leaves_no_temp_file_and_a_private_file_and_folder()
    {
        var store = Store();
        store.Create("1234");
        store.Verify("0000");

        Assert.Equal(["pin.json"], Directory.GetFiles(Paths.Directory).Select(Path.GetFileName).ToArray());
        if (!OperatingSystem.IsWindows())
        {
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(Paths.PinFile));
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, File.GetUnixFileMode(Paths.Directory));
        }
    }

    [Fact]
    public void A_leftover_temp_file_does_not_hurt_and_the_real_file_is_replaced_whole()
    {
        var store = Store();
        store.Create("1234");
        File.WriteAllText(Paths.PinFile + ".tmp", "half written");
        Assert.Equal(PinResult.Correct, store.Verify("1234"));
        Assert.Equal(PinResult.Correct, Store().Change("1234", "5678"));
        Assert.Equal(PinResult.Correct, Store().Verify("5678"));
        Assert.Equal(PinResult.Wrong, Store().Verify("1234"));
    }

    [Fact]
    public void Change_needs_the_current_pin_and_counts_a_wrong_one()
    {
        var store = Store();
        store.Create("1234");
        Assert.Equal(PinResult.Wrong, store.Change("0000", "5678"));
        Assert.Equal(PinResult.Correct, store.Verify("1234"));
        Assert.Equal(PinResult.Correct, store.Change("1234", "5678"));
        Assert.Equal(PinResult.Correct, store.Verify("5678"));
    }

    [Fact]
    public void Tmpfiles_and_install_disk_carry_the_pin_folder()
    {
        var root = CollectorHarness.RepoRoot();
        var tmpfiles = File.ReadAllText(Path.Combine(root, "image/mkosi.extra/etc/tmpfiles.d/couchbox.conf"));
        Assert.Contains("d /var/lib/couchbox/pin 0700 couch couch -", tmpfiles);

        var script = File.ReadAllText(Path.Combine(root, "image/mkosi.extra/usr/lib/couchbox/install-disk"));
        var line = script.Split('\n').Single(l => l.StartsWith("for dir in ", StringComparison.Ordinal) && l.Contains("keys"));
        var dirs = line["for dir in ".Length..].Replace("; do", "").Split(' ', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(["keys", "share", "pin", "chromium", "network"], dirs);
    }
}

public class PinSessionTests
{
    [Fact]
    public void Unlock_lock_and_ten_minutes_of_no_input()
    {
        var clock = new PinClock(DateTimeOffset.UnixEpoch);
        var session = new PinSession(clock);
        Assert.False(session.IsUnlocked);

        session.Unlock();
        Assert.True(session.IsUnlocked);

        clock.Advance(TimeSpan.FromMinutes(9));
        session.Touch();
        clock.Advance(TimeSpan.FromMinutes(9));
        Assert.True(session.IsUnlocked, "input kept it alive");

        clock.Advance(TimeSpan.FromMinutes(10));
        Assert.False(session.IsUnlocked);

        session.Unlock();
        clock.Advance(TimeSpan.FromMinutes(11));
        session.Touch();
        Assert.False(session.IsUnlocked, "a press after a long gap does not revive it");

        session.Unlock();
        session.Lock();
        Assert.False(session.IsUnlocked);
    }
}

public class PinFlowTests : IDisposable
{
    private readonly DirectoryInfo _tmp = Directory.CreateTempSubdirectory("couchbox-pinflow-");
    private readonly PinClock _clock = new(new DateTimeOffset(2026, 12, 1, 12, 0, 0, TimeSpan.Zero));

    public void Dispose() => _tmp.Delete(true);

    private PinStore Store() => new(new PinPaths { Directory = Path.Combine(_tmp.FullName, "pin") }, _clock);

    private static void Type(PinFlowModel model, string digits)
    {
        foreach (var digit in digits)
        {
            Assert.True(model.HandleText(digit.ToString()));
        }
    }

    [Fact]
    public void First_use_chooses_then_confirms_and_unlocks()
    {
        var store = Store();
        var session = new PinSession(_clock);
        var model = new PinFlowModel(store, session, PinFlowMode.Unlock);
        Assert.Equal("Choose a 4-digit PIN", model.Prompt);

        Type(model, "1234");
        Assert.Equal("Enter it again", model.Prompt);
        Assert.False(session.IsUnlocked);
        Type(model, "1234");

        Assert.True(session.IsUnlocked);
        Assert.Equal(PinResult.Correct, store.Verify("1234"));
    }

    [Fact]
    public void A_mismatch_says_so_and_starts_the_choice_again_without_saving()
    {
        var store = Store();
        var session = new PinSession(_clock);
        var model = new PinFlowModel(store, session, PinFlowMode.Unlock);

        Type(model, "1234");
        Type(model, "1235");

        Assert.Equal("Those didn't match. Try again.", model.Message);
        Assert.Equal("Choose a 4-digit PIN", model.Prompt);
        Assert.Equal(PinState.NotSet, store.Status().State);
        Assert.False(session.IsUnlocked);
    }

    [Fact]
    public void Entering_the_pin_unlocks_and_a_wrong_one_does_not()
    {
        var store = Store();
        store.Create("1234");
        var session = new PinSession(_clock);
        var model = new PinFlowModel(store, session, PinFlowMode.Unlock);
        Assert.Equal("Enter your PIN", model.Prompt);

        Type(model, "9999");
        Assert.False(session.IsUnlocked);
        Assert.Equal(0, model.Filled);
        Assert.Contains("not the right PIN", model.Message);

        Type(model, "1234");
        Assert.True(session.IsUnlocked);
    }

    [Fact]
    public void Five_wrong_tries_show_a_countdown_and_the_pad_ignores_digits_until_it_ends()
    {
        var store = Store();
        store.Create("1234");
        var session = new PinSession(_clock);
        var model = new PinFlowModel(store, session, PinFlowMode.Unlock);

        for (var i = 0; i < 5; i++)
        {
            Type(model, "0000");
        }

        Assert.Equal("Too many tries. Try again in 1:00.", model.Message);
        Type(model, "1234");
        Assert.False(session.IsUnlocked, "the right PIN is not taken while locked");
        Assert.Equal(0, model.Filled);

        _clock.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal("Too many tries. Try again in 0:59.", model.Message);

        _clock.Advance(TimeSpan.FromMinutes(1));
        Type(model, "1234");
        Assert.True(session.IsUnlocked);
    }

    [Fact]
    public void A_broken_file_shows_a_plain_message_and_never_unlocks()
    {
        var dir = Path.Combine(_tmp.FullName, "pin");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "pin.json"), "junk");
        var session = new PinSession(_clock);
        var model = new PinFlowModel(Store(), session, PinFlowMode.Unlock);

        Type(model, "1234");
        Type(model, "1234");

        Assert.False(session.IsUnlocked);
        Assert.Contains("stays locked", model.Message);
        Assert.False(model.Usable);
    }

    [Fact]
    public void The_dots_count_digits_and_delete_takes_one_back()
    {
        var store = Store();
        store.Create("1234");
        var model = new PinFlowModel(store, new PinSession(_clock), PinFlowMode.Unlock);

        Type(model, "12");
        Assert.Equal(2, model.Filled);
        Assert.True(model.HandleText("Backspace"));
        Assert.Equal(1, model.Filled);
        Assert.False(model.HandleText("a"));
        Assert.False(model.HandleText("12"));
    }

    [Fact]
    public void Arrows_move_around_the_pad_and_select_presses_the_highlighted_key()
    {
        var store = Store();
        store.Create("1234");
        var model = new PinFlowModel(store, new PinSession(_clock), PinFlowMode.Unlock);
        Assert.Equal("5", model.FocusLabel);

        model.Handle(NavCommand.Up);
        model.Handle(NavCommand.Left);
        Assert.Equal("1", model.FocusLabel);
        model.Handle(NavCommand.Select);
        Assert.Equal(1, model.Filled);

        model.Handle(NavCommand.Down);
        model.Handle(NavCommand.Down);
        model.Handle(NavCommand.Down);
        Assert.Equal("0", model.FocusLabel);
        model.Handle(NavCommand.Right);
        Assert.Equal("Delete", model.FocusLabel);
        model.Handle(NavCommand.Select);
        Assert.Equal(0, model.Filled);

        model.Handle(NavCommand.Up);
        Assert.Equal("9", model.FocusLabel);
        model.Handle(NavCommand.Left);
        model.Handle(NavCommand.Down);
        Assert.Equal("0", model.FocusLabel);
    }

    [Fact]
    public void Back_is_never_used_by_the_pad_so_the_launcher_goes_back()
    {
        var model = new PinFlowModel(Store(), new PinSession(_clock), PinFlowMode.Unlock);
        Assert.False(model.Handle(NavCommand.Back));
    }

    [Fact]
    public void Changing_the_pin_asks_current_then_new_twice()
    {
        var store = Store();
        store.Create("1234");
        var model = new PinFlowModel(store, new PinSession(_clock), PinFlowMode.Change);
        var finished = false;
        model.Finished += () => finished = true;
        Assert.Equal("Enter your current PIN", model.Prompt);

        Type(model, "0000");
        Assert.Equal("Enter your current PIN", model.Prompt);
        Type(model, "1234");
        Assert.Equal("Choose a 4-digit PIN", model.Prompt);
        Type(model, "5678");
        Assert.Equal("Enter it again", model.Prompt);
        Type(model, "5678");

        Assert.True(finished);
        Assert.Equal(PinResult.Correct, store.Verify("5678"));
        Assert.Equal(PinResult.Wrong, store.Verify("1234"));
    }
}

public class PinUiTests : TestContext
{
    private readonly DirectoryInfo _tmp = Directory.CreateTempSubdirectory("couchbox-pinui-");

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        _tmp.Delete(true);
    }

    private static RenderFragment Secret() => b => b.AddMarkupContent(0, "<p class=\"secret\">inside</p>");

    private IRenderedComponent<MainLayout> Render(string? existingPin, out PinSession session, out PinStore store)
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddMudServices();
        Services.AddScoped<LauncherNavigation>();
        store = new PinStore(new PinPaths { Directory = Path.Combine(_tmp.FullName, "pin") });
        if (existingPin is not null)
        {
            store.Create(existingPin);
        }

        session = new PinSession();
        Services.AddSingleton(store);
        Services.AddSingleton(session);
        Services.GetRequiredService<FakeNavigationManager>().NavigateTo("/settings/network");
        var content = Secret();
        return RenderComponent<MainLayout>(p => p.Add(
            l => l.Body,
            (RenderFragment)(b =>
            {
                b.OpenComponent<RequirePin>(0);
                b.AddAttribute(1, "ChildContent", content);
                b.CloseComponent();
            })));
    }

    private static Task Key(IRenderedComponent<MainLayout> layout, string key) =>
        layout.InvokeAsync(() => layout.Instance.OnKey(key, false));

    private static Task Text(IRenderedComponent<MainLayout> layout, string key) =>
        layout.InvokeAsync(() => layout.Instance.OnText(key));

    [Fact]
    public async Task The_pad_hides_the_content_until_the_right_pin_is_typed()
    {
        var layout = Render("1234", out var session, out _);

        Assert.Empty(layout.FindAll(".secret"));
        Assert.Equal("Enter your PIN", layout.Find(".pin-prompt").TextContent.Trim());
        Assert.Equal(11, layout.FindAll(".pin-key").Count);

        await Text(layout, "1");
        await Text(layout, "2");
        Assert.Equal(2, layout.FindAll(".pin-dot.filled").Count);
        await Text(layout, "3");
        await Text(layout, "4");

        Assert.True(session.IsUnlocked);
        Assert.Single(layout.FindAll(".secret"));
        Assert.Empty(layout.FindAll(".pin-key"));
    }

    [Fact]
    public async Task Controller_keys_drive_the_pad_and_back_leaves_to_settings()
    {
        var layout = Render("1234", out var session, out _);
        Assert.Contains("focused", layout.Find(".pin-key.focused").ClassList);
        Assert.Equal("5", layout.Find(".pin-key.focused").TextContent.Trim());

        await Key(layout, "ArrowUp");
        await Key(layout, "ArrowLeft");
        Assert.Equal("1", layout.Find(".pin-key.focused").TextContent.Trim());
        await Key(layout, "Enter");
        Assert.Single(layout.FindAll(".pin-dot.filled"));

        await Key(layout, "Escape");
        Assert.False(session.IsUnlocked);
        Assert.Equal("/settings", new Uri(Services.GetRequiredService<FakeNavigationManager>().Uri).AbsolutePath);
        Assert.Empty(layout.FindAll(".secret"));
    }

    [Fact]
    public async Task First_use_shows_the_set_up_prompts()
    {
        var layout = Render(null, out var session, out var store);
        Assert.Equal("Choose a 4-digit PIN", layout.Find(".pin-prompt").TextContent.Trim());

        foreach (var digit in "4321")
        {
            await Text(layout, digit.ToString());
        }

        Assert.Equal("Enter it again", layout.Find(".pin-prompt").TextContent.Trim());
        foreach (var digit in "4321")
        {
            await Text(layout, digit.ToString());
        }

        Assert.True(session.IsUnlocked);
        Assert.Equal(PinResult.Correct, store.Verify("4321"));
    }

    [Fact]
    public async Task Going_home_clears_the_unlocked_flag()
    {
        var layout = Render("1234", out var session, out _);
        session.Unlock();
        Assert.True(session.IsUnlocked);

        // Esc from the Network page goes to the Settings menu: still the same visit.
        await Key(layout, "Escape");
        Assert.True(session.IsUnlocked);
        // Esc again goes to Home.
        await Key(layout, "Escape");
        Assert.False(session.IsUnlocked);
    }
}
