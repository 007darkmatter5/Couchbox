using System.Buffers.Binary;
using Couchbox.Launcher.Apps;
using Couchbox.Launcher.Focus;
using Couchbox.Launcher.Pin;
using Xunit;

namespace Couchbox.Tests;

/// <summary>Bluetooth TV remote (NVIDIA Shield): key mapping, Home and Menu navigation, and the image files behind OK.</summary>
public class RemoteKeyTests
{
    private static string Read(string relative) =>
        File.ReadAllText(Path.Combine(CollectorHarness.RepoRoot(), relative));

    private const string HwdbPath = "image/mkosi.extra/usr/lib/udev/hwdb.d/61-couchbox-remote.hwdb";
    private const string JsPath = "src/Couchbox.Launcher/wwwroot/js/input.js";

    private static readonly string[] SwallowedKeys =
        ["BrowserSearch", "BrowserForward", "BrowserRefresh", "BrowserStop", "BrowserFavorites", "GoForward"];

    private static readonly string[] MappedKeys =
        ["ArrowUp", "ArrowDown", "ArrowLeft", "ArrowRight", "Enter", "NumpadEnter", "Escape",
         "BrowserBack", "GoBack", "BrowserHome", "GoHome", "ContextMenu",
         "PageUp", "PageDown", "ChannelUp", "ChannelDown"];

    private sealed class Swallower : INavPage
    {
        public bool Handle(NavCommand command) => true;

        public bool HandleText(string key) => false;
    }

    private static LauncherNavigation Make(bool withPin, out PinSession? session)
    {
        session = withPin ? new PinSession() : null;
        return new LauncherNavigation(session);
    }

    // ---- KeyMap ----

    [Theory]
    [InlineData("ArrowUp", NavCommand.Up)]
    [InlineData("ArrowDown", NavCommand.Down)]
    [InlineData("ArrowLeft", NavCommand.Left)]
    [InlineData("ArrowRight", NavCommand.Right)]
    [InlineData("Enter", NavCommand.Select)]
    [InlineData("NumpadEnter", NavCommand.Select)]
    [InlineData("Escape", NavCommand.Back)]
    [InlineData("BrowserBack", NavCommand.Back)]
    [InlineData("GoBack", NavCommand.Back)]
    [InlineData("BrowserHome", NavCommand.Home)]
    [InlineData("GoHome", NavCommand.Home)]
    [InlineData("ContextMenu", NavCommand.OpenSettings)]
    public void Keys_map_to_commands(string key, NavCommand expected)
    {
        Assert.Equal(expected, KeyMap.FromKey(key));
        Assert.False(KeyMap.IsSwallowed(key));
    }

    [Theory]
    [InlineData("BrowserSearch")]
    [InlineData("BrowserForward")]
    [InlineData("BrowserRefresh")]
    [InlineData("BrowserStop")]
    [InlineData("BrowserFavorites")]
    [InlineData("GoForward")]
    public void Swallowed_keys_have_no_command(string key)
    {
        Assert.True(KeyMap.IsSwallowed(key));
        Assert.Null(KeyMap.FromKey(key));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("a")]
    [InlineData("F5")]
    [InlineData("VolumeUp")]
    public void Unknown_keys_are_neither_mapped_nor_swallowed(string? key)
    {
        Assert.Null(KeyMap.FromKey(key));
        Assert.False(KeyMap.IsSwallowed(key));
    }

    [Theory]
    [InlineData(NavCommand.Select, true)]
    [InlineData(NavCommand.Back, true)]
    [InlineData(NavCommand.Home, true)]
    [InlineData(NavCommand.OpenSettings, true)]
    [InlineData(NavCommand.Up, false)]
    [InlineData(NavCommand.Down, false)]
    [InlineData(NavCommand.Left, false)]
    [InlineData(NavCommand.Right, false)]
    public void Only_the_arrows_repeat(NavCommand command, bool ignored) =>
        Assert.Equal(ignored, KeyMap.IgnoreRepeat(command));

    // ---- Home ----

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Home_from_every_screen_ends_on_the_tiles(bool withPin)
    {
        var paths = new[]
        {
            "/", "/status", "/status/can-run", "/store", "/store/games", "/games", "/settings",
            "/settings/updates", "/settings/network", "/settings/folders", "/settings/bluetooth",
            "/settings/help", "/settings/pin", "/settings/diagnostic", "/settings/web", "/settings/web/accounts",
            "/settings/tailscale", "/settings/install",
        };
        foreach (var path in paths)
        {
            var nav = Make(withPin, out var session);
            nav.SyncFromPath(path);
            session?.Unlock();
            nav.Apply(NavCommand.Home);
            Assert.True(nav.Screen == LauncherScreen.Home, path + " -> " + nav.Screen);
            if (session is not null && path != "/")
            {
                Assert.False(session.IsUnlocked, path);
            }
        }
    }

    [Fact]
    public void Home_with_the_pin_pad_showing_leaves_settings()
    {
        var nav = Make(true, out var session);
        nav.SyncFromPath("/settings/network");
        Assert.False(session!.IsUnlocked);
        nav.Apply(NavCommand.Home);
        Assert.Equal(LauncherScreen.Home, nav.Screen);
    }

    [Fact]
    public void Home_stops_where_a_page_keeps_Back_for_itself()
    {
        var nav = Make(false, out _);
        nav.SyncFromPath("/settings/network");
        nav.Page = new Swallower();
        nav.Apply(NavCommand.Home);
        Assert.Equal(LauncherScreen.Network, nav.Screen);
    }

    [Fact]
    public void Home_raises_Changed_once()
    {
        var nav = Make(false, out _);
        nav.SyncFromPath("/settings/updates");
        var count = 0;
        nav.Changed += () => count++;
        nav.Apply(NavCommand.Home);
        Assert.Equal(1, count);
    }

    // ---- OpenSettings (Menu) ----

    [Theory]
    [InlineData("/")]
    [InlineData("/store")]
    [InlineData("/games")]
    public void Menu_from_the_tiles_opens_settings_and_asks_for_the_pin(string path)
    {
        var nav = Make(true, out var session);
        nav.SyncFromPath(path);
        nav.Apply(NavCommand.OpenSettings);
        Assert.Equal(LauncherScreen.Settings, nav.Screen);
        Assert.Equal(0, nav.MenuIndex);
        Assert.True(nav.NeedsPin);
        Assert.False(session!.IsUnlocked);
    }

    [Fact]
    public void Menu_without_a_pin_opens_the_settings_list()
    {
        var nav = Make(false, out _);
        nav.Apply(NavCommand.OpenSettings);
        Assert.Equal(LauncherScreen.Settings, nav.Screen);
    }

    [Fact]
    public void Menu_in_settings_goes_to_the_list_without_asking_the_pin_again()
    {
        var nav = Make(true, out var session);
        nav.SyncFromPath("/settings");
        session!.Unlock();
        nav.SyncFromPath("/settings/updates");
        nav.Apply(NavCommand.OpenSettings);
        Assert.Equal(LauncherScreen.Settings, nav.Screen);
        Assert.True(session.IsUnlocked);

        nav.Apply(NavCommand.OpenSettings);
        Assert.Equal(LauncherScreen.Settings, nav.Screen);
        Assert.True(session.IsUnlocked);
    }

    [Fact]
    public void Menu_in_a_settings_sub_screen_stops_where_a_page_keeps_Back()
    {
        var nav = Make(false, out _);
        nav.SyncFromPath("/settings/network");
        nav.Page = new Swallower();
        nav.Apply(NavCommand.OpenSettings);
        Assert.Equal(LauncherScreen.Network, nav.Screen);
    }

    // ---- Game, hwdb, image, JS ----

    private static byte[] KeyEvent(ushort code)
    {
        var b = new byte[24];
        BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(16), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(18), code);
        BinaryPrimitives.WriteInt32LittleEndian(b.AsSpan(20), 1);
        return b;
    }

    [Theory]
    [InlineData(172)] // KEY_HOMEPAGE: the Shield remote's Home
    public void The_shield_remotes_home_ends_a_game(ushort code)
    {
        Assert.True(InputEvent.IsEndGameKey(code));
        var events = InputEvent.Parse(KeyEvent(code), out _);
        Assert.True(Assert.Single(events).EndsGame);
    }

    [Fact]
    public void The_shield_remotes_back_stays_inside_the_app()
    {
        Assert.False(InputEvent.IsEndGameKey(158));
        var events = InputEvent.Parse(KeyEvent(158), out _);
        Assert.False(Assert.Single(events).EndsGame);
        Assert.False(Assert.Single(events).LeavesPlex);
    }

    [Fact]
    public void The_hwdb_file_remaps_ok_and_menu_for_the_shield_remotes()
    {
        var text = Read(HwdbPath);
        Assert.StartsWith("#", text);
        Assert.Contains("KEY_SELECT", text);
        Assert.Contains("CoreELEC", text);

        var blocks = new Dictionary<string, List<string>>();
        string? current = null;
        foreach (var line in text.Split('\n').Select(l => l.TrimEnd('\r')))
        {
            if (line.StartsWith("evdev:", StringComparison.Ordinal))
            {
                current = line;
                blocks[current] = [];
            }
            else if (line.StartsWith(' '))
            {
                Assert.NotNull(current);
                blocks[current!].Add(line);
            }
            else
            {
                Assert.True(line.Length == 0 || line.StartsWith('#'), "stray line: " + line);
                if (line.Length == 0)
                {
                    current = null;
                }
            }
        }

        foreach (var product in new[] { "7212", "7213", "7217" })
        {
            var match = "evdev:input:b0005v0955p" + product + "*";
            Assert.True(blocks.ContainsKey(match), match);
            Assert.Equal([" KEYBOARD_KEY_c0041=enter", " KEYBOARD_KEY_c0040=compose"], blocks[match]);
        }

        Assert.Equal([" KEYBOARD_KEY_c0041=enter"], blocks["evdev:input:b0005*"]);
        Assert.Equal(4, blocks.Count);
    }

    [Fact]
    public void The_build_compiles_the_hwdb_and_checks_the_file()
    {
        var post = Read("image/mkosi.postinst.chroot");
        Assert.Contains("systemd-hwdb update", post);
        Assert.Contains("/usr/lib/udev/hwdb.d/61-couchbox-remote.hwdb", post);
        Assert.Contains("systemd-hwdb update ||", post);
        Assert.True(File.Exists(Path.Combine(CollectorHarness.RepoRoot(), HwdbPath)));
    }

    [Fact]
    public void The_page_script_lists_every_key_the_launcher_knows()
    {
        var js = Read(JsPath);
        foreach (var key in MappedKeys)
        {
            Assert.Contains("\"" + key + "\"", js);
        }

        foreach (var key in SwallowedKeys)
        {
            Assert.Contains("\"" + key + "\"", js);
            Assert.True(KeyMap.IsSwallowed(key));
        }

        // The lists agree both ways: every name in the swallow set is known to KeyMap, and every mapped name maps.
        foreach (var key in MappedKeys)
        {
            Assert.NotNull(KeyMap.FromKey(key));
        }

        var swallowSet = js[js.IndexOf("const swallowed", StringComparison.Ordinal)..];
        swallowSet = swallowSet[..swallowSet.IndexOf("]);", StringComparison.Ordinal)];
        var names = System.Text.RegularExpressions.Regex.Matches(swallowSet, "\"([A-Za-z]+)\"").Select(m => m.Groups[1].Value).ToArray();
        Assert.Equal(SwallowedKeys.OrderBy(x => x), names.OrderBy(x => x));

        // Since 0.6.49 the page has the fixed keys (arrows, OK) and the default remote keys, plus the saved map's keys pushed by .NET.
        var keyNames = new List<string>();
        foreach (var set in new[] { "const fixedKeys", "const defaultKeys" })
        {
            var keySet = js[js.IndexOf(set, StringComparison.Ordinal)..];
            keySet = keySet[..keySet.IndexOf("]);", StringComparison.Ordinal)];
            keyNames.AddRange(System.Text.RegularExpressions.Regex.Matches(keySet, "\"([A-Za-z]+)\"").Select(m => m.Groups[1].Value));
        }

        Assert.Equal(MappedKeys.OrderBy(x => x), keyNames.OrderBy(x => x));
        Assert.All(keyNames, k => Assert.NotNull(KeyMap.FromKey(k)));
    }

    [Fact]
    public void The_page_script_stops_swallowed_keys_and_falls_back_to_the_code()
    {
        var js = Read(JsPath);
        Assert.Contains("swallowed.has(key)", js);
        Assert.Contains("event.code", js);
        Assert.Contains("preventDefault", js);
    }
}
