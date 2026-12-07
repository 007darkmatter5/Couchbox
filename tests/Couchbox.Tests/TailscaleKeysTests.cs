using Bunit;
using Bunit.TestDoubles;
using Couchbox.Launcher.Apps;
using Couchbox.Launcher.Components.Layout;
using Couchbox.Launcher.Components.Pages;
using Couchbox.Launcher.Focus;
using Couchbox.Launcher.Pin;
using Couchbox.Launcher.Web;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor.Services;
using Xunit;

namespace Couchbox.Tests;

/// <summary>The Tailscale page driven the way real keys arrive: through the layout, behind the Settings PIN.</summary>
public class TailscaleKeysTests : TestContext
{
    private readonly DirectoryInfo _tmp = Directory.CreateTempSubdirectory("couchbox-tskeys-");
    private MockTailscaleClient _client = null!;

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        _tmp.Delete(true);
    }

    private IRenderedComponent<MainLayout> Render(TailscaleStatus status)
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddMudServices();
        Services.AddScoped<LauncherNavigation>();
        var pins = new PinStore(new PinPaths { Directory = Path.Combine(_tmp.FullName, "pin") });
        pins.Create("2580");
        _client = new MockTailscaleClient { Current = status };
        Services.AddSingleton(pins);
        Services.AddSingleton(new PinSession());
        Services.AddSingleton<ITailscaleClient>(_client);
        Services.AddSingleton(new WebSettingsService(new WebSettingsPaths { Directory = Path.Combine(_tmp.FullName, "web") }, pins, new FakeDoor()));
        Services.GetRequiredService<FakeNavigationManager>().NavigateTo("/settings/tailscale");
        var layout = RenderComponent<MainLayout>(p => p.Add(
            l => l.Body,
            (RenderFragment)(b =>
            {
                b.OpenComponent<SettingsTailscale>(0);
                b.CloseComponent();
            })));
        return layout;
    }

    private static Task Key(IRenderedComponent<MainLayout> l, string key) => l.InvokeAsync(() => l.Instance.OnKey(key, false));

    private static async Task Digits(IRenderedComponent<MainLayout> l, string digits)
    {
        foreach (var d in digits)
        {
            await l.InvokeAsync(() => l.Instance.OnText(d.ToString()));
        }
    }

    // Enter the PIN on the pad that is showing by moving to each key with the arrows and pressing Enter.
    private static async Task ArrowsEnter(IRenderedComponent<MainLayout> l, string digits)
    {
        foreach (var d in digits)
        {
            for (var guard = 0; guard < 12 && l.Find(".pin-key.focused").TextContent.Trim() != d.ToString(); guard++)
            {
                var focused = l.Find(".pin-key.focused").TextContent.Trim();
                await Key(l, Step(focused, d.ToString()));
            }

            await Key(l, "Enter");
        }
    }

    private static string Step(string from, string to)
    {
        string[][] rows = [["1", "2", "3"], ["4", "5", "6"], ["7", "8", "9"], ["0", "0", "⌫"]];
        (int r, int c) At(string s) => rows.SelectMany((row, r) => row.Select((k, c) => (k, r, c))).First(x => x.k == s).Let(x => (x.r, x.c));
        var (fr, fc) = At(from);
        var (tr, tc) = At(to);
        return fr != tr ? (tr > fr ? "ArrowDown" : "ArrowUp") : tc > fc ? "ArrowRight" : "ArrowLeft";
    }

    private async Task Unlock(IRenderedComponent<MainLayout> l)
    {
        await Digits(l, "2580");
        Assert.True(Services.GetRequiredService<PinSession>().IsUnlocked, "session locked");
        l.WaitForAssertion(() => Assert.Single(l.FindAll("section[aria-label=Tailscale]")), TimeSpan.FromSeconds(5));
    }

    private static string Filled(IRenderedComponent<MainLayout> l) => l.Find(".pin-dots").GetAttribute("aria-label")!;

    [Fact]
    public async Task Sign_in_takes_the_pin_by_digit_keys()
    {
        var l = Render(new TailscaleStatus(TailscaleStates.NotSignedIn));
        await Unlock(l);
        l.WaitForAssertion(() => Assert.Contains("Not signed in.", l.Markup), TimeSpan.FromSeconds(5));
        await Key(l, "Enter");
        Assert.Contains("Enter your PIN to sign in to Tailscale", l.Markup);
        await Digits(l, "25");
        Assert.Equal("2 of 4 digits entered", Filled(l));
        await Digits(l, "80");
        l.WaitForAssertion(() => Assert.Contains("sign-in", _client.Calls), TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task Sign_in_takes_the_pin_by_arrows_and_enter()
    {
        var l = Render(new TailscaleStatus(TailscaleStates.NotSignedIn));
        await Unlock(l);
        l.WaitForAssertion(() => Assert.Contains("Not signed in.", l.Markup), TimeSpan.FromSeconds(5));
        await Key(l, "Enter");
        await ArrowsEnter(l, "2580");
        l.WaitForAssertion(() => Assert.Contains("sign-in", _client.Calls), TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task A_poll_tick_while_the_pad_shows_keeps_the_digits_and_delete_and_esc_work()
    {
        var l = Render(new TailscaleStatus(TailscaleStates.NotSignedIn));
        await Unlock(l);
        l.WaitForAssertion(() => Assert.Contains("Not signed in.", l.Markup), TimeSpan.FromSeconds(5));
        await Key(l, "Enter");
        await Digits(l, "25");
        var before = _client.StatusCalls;
        await Task.Delay(TimeSpan.FromSeconds(4.5)); // at least two 2-second ticks
        Assert.Equal(before, _client.StatusCalls); // the poll waits while the pad is up
        Assert.Equal("2 of 4 digits entered", Filled(l));
        await l.InvokeAsync(() => l.Instance.OnText("Backspace"));
        Assert.Equal("1 of 4 digits entered", Filled(l));
        await Key(l, "Escape");
        Assert.Contains("Not signed in.", l.Markup);
        Assert.Empty(l.FindAll(".pin-key"));
        Assert.Empty(_client.Calls);
    }

    [Theory]
    [InlineData("toggle", "off")]
    [InlineData("web-door", "web-on")]
    public async Task The_other_pin_gated_buttons_take_the_pin_by_digit_keys(string button, string call)
    {
        var l = Render(new TailscaleStatus(TailscaleStates.SignedIn, Login: "a@b"));
        await Unlock(l);
        l.WaitForAssertion(() => Assert.Contains("Signed in as", l.Markup), TimeSpan.FromSeconds(5));
        if (button == "web-door")
        {
            await Key(l, "ArrowDown");
        }

        await Key(l, "Enter");
        await Digits(l, "2580");
        l.WaitForAssertion(() => Assert.Contains(call, _client.Calls), TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task Sign_out_confirm_and_cancel_work_by_keys_and_the_pad_signs_out()
    {
        var l = Render(new TailscaleStatus(TailscaleStates.SignedIn, Login: "a@b"));
        await Unlock(l);
        l.WaitForAssertion(() => Assert.Contains("Signed in as", l.Markup), TimeSpan.FromSeconds(5));
        await Key(l, "ArrowDown");
        await Key(l, "ArrowDown");
        await Key(l, "Enter");
        Assert.Equal(["Keep it", "Sign out"], l.FindAll(".setting-button").Select(b => b.TextContent.Trim()));
        await Key(l, "Enter"); // Keep it
        Assert.Contains("Reach this page over Tailscale", l.Markup);
        await Key(l, "ArrowDown");
        await Key(l, "ArrowDown");
        await Key(l, "Enter");
        await Key(l, "ArrowRight");
        await Key(l, "Enter"); // Sign out
        Assert.Contains("Enter your PIN to sign out of Tailscale", l.Markup);
        await Digits(l, "2580");
        l.WaitForAssertion(() => Assert.Contains("sign-out", _client.Calls), TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task The_sign_in_screen_buttons_take_keys_and_try_again_asks_for_the_pin()
    {
        var l = Render(new TailscaleStatus(TailscaleStates.Waiting, AuthUrl: "https://login.tailscale.com/a/x", Qr: "data:image/png;base64,AA=="));
        await Unlock(l);
        l.WaitForAssertion(() => Assert.Equal(["Cancel", "Done"], l.FindAll(".setting-button").Select(b => b.TextContent.Trim())), TimeSpan.FromSeconds(5));
        await Key(l, "ArrowRight");
        await Key(l, "Enter"); // Done: looks again
        await Key(l, "ArrowLeft");
        await Key(l, "Enter"); // Cancel
        l.WaitForAssertion(() => Assert.Contains("cancel", _client.Calls), TimeSpan.FromSeconds(5));
        l.WaitForAssertion(() => Assert.Equal(["Sign in"], l.FindAll(".setting-button").Select(b => b.TextContent.Trim())), TimeSpan.FromSeconds(5));
        await Key(l, "Enter");
        Assert.Contains("Enter your PIN to sign in to Tailscale", l.Markup);
    }
}

internal static class TupleExt
{
    public static TR Let<T, TR>(this T value, Func<T, TR> f) => f(value);
}
