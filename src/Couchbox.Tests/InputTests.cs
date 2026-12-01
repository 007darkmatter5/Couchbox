using Couchbox.Input;
using Xunit;

namespace Couchbox.Tests;

public class InputTests
{
    [Fact]
    public void EvdevEvent_reads_the_linux_input_event_layout()
    {
        var buffer = new byte[EvdevEvent.Size];
        // type at offset 16, code at 18, value at 20
        buffer[16] = (byte)EvdevEvent.EvKey;
        buffer[18] = 103; // KEY_UP
        buffer[20] = 1;
        Assert.True(EvdevEvent.TryRead(buffer, out var ev));
        Assert.Equal(EvdevEvent.EvKey, ev.Type);
        Assert.Equal((ushort)103, ev.Code);
        Assert.Equal(1, ev.Value);
        Assert.False(EvdevEvent.TryRead(buffer.AsSpan(0, 10), out _));
    }

    [Fact]
    public void Keymaps_cover_the_launcher_actions()
    {
        var root = RepoRoot();
        var keys = Keymap.Load(Path.Combine(root, "config/input/keyboard-mouse.toml"));
        var pad = Keymap.Load(Path.Combine(root, "config/input/gamepad.toml"));
        Assert.Equal(NavAction.Up, keys[KeyCodes.Require("KEY_UP")]);
        Assert.Equal(NavAction.Select, keys[KeyCodes.Require("KEY_ENTER")]);
        Assert.False(keys.ContainsKey(KeyCodes.Require("KEY_SPACE")));
        Assert.Equal(NavAction.Back, keys[KeyCodes.Require("KEY_ESC")]);
        Assert.Equal(NavAction.Home, keys[KeyCodes.Require("KEY_F12")]);
        Assert.Equal(NavAction.Home, keys[KeyCodes.Require("BTN_MIDDLE")]);
        Assert.Equal(NavAction.Select, pad[KeyCodes.Require("BTN_SOUTH")]);
        Assert.Equal(NavAction.Back, pad[KeyCodes.Require("BTN_EAST")]);
        Assert.Equal(NavAction.Home, pad[KeyCodes.Require("BTN_MODE")]);
        Assert.Equal(NavAction.Favorite, pad[KeyCodes.Require("BTN_NORTH")]);
    }

    [Fact]
    public void Home_chord_fires_once_after_two_seconds()
    {
        var chord = new HomeChord();
        var start = DateTimeOffset.Parse("2026-11-28T00:00:00Z");
        Assert.False(chord.OnKey(KeyCodes.Require("BTN_EAST"), 1, start));
        Assert.False(chord.OnKey(KeyCodes.Require("BTN_START"), 1, start));
        Assert.False(chord.Poll(start.AddSeconds(1)));
        Assert.True(chord.Poll(start.AddSeconds(2)));
        Assert.False(chord.Poll(start.AddSeconds(3)));
        chord.OnKey(KeyCodes.Require("BTN_EAST"), 0, start.AddSeconds(4));
        Assert.False(chord.OnKey(KeyCodes.Require("BTN_START"), 1, start.AddSeconds(5)));
    }

    [Fact]
    public void Stick_and_hat_emit_a_direction_when_it_changes()
    {
        var axes = new AxisTracker();
        Assert.Null(axes.Apply(KeyCodes.Require("ABS_X"), 1000));
        Assert.Equal(NavAction.Right, axes.Apply(KeyCodes.Require("ABS_X"), 20000));
        Assert.Null(axes.Apply(KeyCodes.Require("ABS_X"), 22000));
        Assert.Null(axes.Apply(KeyCodes.Require("ABS_X"), 0));
        Assert.Equal(NavAction.Up, axes.Apply(KeyCodes.Require("ABS_HAT0Y"), -1));
        Assert.Null(axes.Apply(KeyCodes.Require("ABS_HAT0Y"), 0));
        var again = new AxisTracker();
        Assert.True(again.TryApply(KeyCodes.Require("ABS_X"), 20000, out var moved));
        Assert.Equal(NavAction.Right, moved);
        Assert.False(again.TryApply(KeyCodes.Require("ABS_X"), 22000, out _));
        Assert.True(again.TryApply(KeyCodes.Require("ABS_X"), 0, out var released));
        Assert.Null(released);
    }

    [Fact]
    public void A_held_direction_repeats_after_the_initial_delay()
    {
        var hold = new DirectionHold();
        var start = DateTimeOffset.UnixEpoch;
        hold.Set(NavAction.Right, start);
        Assert.Null(hold.Poll(start.AddMilliseconds(349)));
        Assert.Equal(NavAction.Right, hold.Poll(start.AddMilliseconds(350)));
        Assert.Null(hold.Poll(start.AddMilliseconds(489)));
        Assert.Equal(NavAction.Right, hold.Poll(start.AddMilliseconds(490)));
        hold.Set(null, start.AddSeconds(1));
        Assert.Null(hold.Poll(start.AddSeconds(2)));
    }

    [Fact]
    public void A_new_press_is_not_also_counted_as_a_repeat()
    {
        var hold = new DirectionHold();
        var now = DateTimeOffset.UnixEpoch.AddSeconds(5);
        hold.Set(NavAction.Right, now.AddSeconds(-2));
        Assert.Equal(NavAction.Right, hold.Poll(now));
        var tooSoon = 0;
        Parallel.For(0, 2000, _ =>
        {
            hold.Set(null, now);
            hold.Set(NavAction.Down, now);
            if (hold.Poll(now.AddMilliseconds(4)) is not null)
            {
                Interlocked.Increment(ref tooSoon);
            }
        });
        Assert.Equal(0, tooSoon);
        Assert.Equal(NavAction.Down, hold.Held);
        Assert.Null(hold.Poll(now.AddMilliseconds(4)));
    }

    [Fact]
    public void Gamepad_repeat_comes_from_the_hold_not_a_second_key_event()
    {
        var root = RepoRoot();
        var source = (EvdevNavSource)InputSourceFactory.Create("gamepad", Path.Combine(root, "config/input"));
        var actions = new List<NavAction>();
        source.Emitted += (action, _) => actions.Add(action);
        var node = new InputNode("/dev/input/event0", "Xbox Wireless Controller", true);
        var right = KeyCodes.Require("BTN_DPAD_RIGHT");
        source.Handle(new EvdevEvent(EvdevEvent.EvKey, right, 1), node);
        source.Handle(new EvdevEvent(EvdevEvent.EvKey, right, 2), node);
        source.Handle(new EvdevEvent(EvdevEvent.EvKey, right, 0), node);
        Assert.Equal([NavAction.Right], actions);
    }

    [Fact]
    public void Gamepad_source_emits_select_and_home()
    {
        var root = RepoRoot();
        var source = (EvdevNavSource)InputSourceFactory.Create("gamepad", Path.Combine(root, "config/input"));
        var actions = new List<NavAction>();
        source.Emitted += (action, _) => actions.Add(action);
        var node = new InputNode("/dev/input/event0", "Xbox Wireless Controller", true);
        source.Handle(new EvdevEvent(EvdevEvent.EvKey, KeyCodes.Require("BTN_SOUTH"), 1), node);
        source.Handle(new EvdevEvent(EvdevEvent.EvKey, KeyCodes.Require("BTN_MODE"), 1), node);
        source.Handle(new EvdevEvent(EvdevEvent.EvAbs, KeyCodes.Require("ABS_HAT0X"), -1), node);
        Assert.Equal([NavAction.Select, NavAction.Home, NavAction.Left], actions);
    }

    [Fact]
    public void Disabled_sources_are_the_later_plugins()
    {
        var root = RepoRoot();
        var sources = SourceConfig.Load(Path.Combine(root, "config/input/sources.toml"));
        Assert.Contains(("keyboard-mouse", true), sources);
        Assert.Contains(("gamepad", true), sources);
        Assert.Contains(("cec", false), sources);
        var cec = InputSourceFactory.Create("cec", Path.Combine(root, "config/input"));
        Assert.NotNull(cec.UnavailableReason);
        Assert.Throws<InvalidDataException>(() => InputSourceFactory.Create("nope", "/tmp"));
    }

    [Fact]
    public void Node_scan_classifies_a_joystick_sibling()
    {
        var root = Directory.CreateTempSubdirectory("couchbox-input");
        var sys = Path.Combine(root.FullName, "sys");
        var dev = Path.Combine(root.FullName, "dev");
        Directory.CreateDirectory(Path.Combine(sys, "event3", "device"));
        Directory.CreateDirectory(Path.Combine(sys, "event3", "device", "js0"));
        File.WriteAllText(Path.Combine(sys, "event3", "device", "name"), "Xbox Wireless Controller\n");
        Directory.CreateDirectory(Path.Combine(sys, "event1", "device"));
        File.WriteAllText(Path.Combine(sys, "event1", "device", "name"), "AT Translated Set 2 keyboard\n");
        var nodes = InputNodes.Scan(sys, dev);
        var pad = Assert.Single(nodes, node => node.Name.Contains("Xbox", StringComparison.Ordinal));
        Assert.True(pad.Joystick);
        Assert.True(InputNodes.IsGamepad(pad.Name, pad.Joystick));
        var keyboard = Assert.Single(nodes, node => node.Name.Contains("keyboard", StringComparison.Ordinal));
        Assert.False(InputNodes.IsGamepad(keyboard.Name, keyboard.Joystick));
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "image", "pins.env")))
            {
                return dir.FullName;
            }

            dir = dir.Parent;
        }

        throw new InvalidOperationException("Could not find the repository root.");
    }
}

public class RepoHygieneTests
{
    [Fact]
    public void Pins_match_the_mkosi_config_and_version_file()
    {
        var root = FindRoot();
        var pins = File.ReadAllLines(Path.Combine(root, "image/pins.env"))
            .Where(line => line.Contains('=') && !line.TrimStart().StartsWith('#'))
            .Select(line => line.Split('=', 2))
            .ToDictionary(parts => parts[0], parts => parts[1]);
        var mkosi = File.ReadAllText(Path.Combine(root, "image/mkosi.conf"));
        Assert.Contains($"Snapshot={pins["COUCHBOX_DEBIAN_SNAPSHOT"]}", mkosi);
        Assert.Contains($"SourceDateEpoch={pins["COUCHBOX_SOURCE_DATE_EPOCH"]}", mkosi);
        Assert.Equal(pins["COUCHBOX_VERSION"], File.ReadAllText(Path.Combine(root, "VERSION")).Trim());
        var xone = File.ReadAllText(Path.Combine(root, "image/mkosi.extra/usr/lib/couchbox/couchbox-xone-setup"));
        Assert.Contains(pins["COUCHBOX_XONE_COMMIT"], xone);
        var page = File.ReadAllText(Path.Combine(root, "src/Couchbox.Core/wwwroot/classic/index.html"));
        Assert.Contains("Plex", page);
        Assert.Contains("Games", page);
        Assert.Contains("Status", page);
        Assert.Contains("Settings", page);
        var settings = File.ReadAllText(Path.Combine(root, "src/Couchbox.Core/wwwroot/classic/settings.html"));
        Assert.Contains("Update now", settings);
        Assert.Contains("current-version", settings);
        var rootSlot = File.ReadAllText(Path.Combine(root, "image/mkosi.repart/10-root-a.conf"));
        Assert.Contains("Label=couchbox_" + pins["COUCHBOX_VERSION"], rootSlot);
        Assert.Contains("latest.txt", File.ReadAllText(Path.Combine(root, "src/Couchbox.Core/DiagnosticsReport.cs")));
        Assert.Contains("id=\"launcher-classic\"", settings);
        Assert.Contains("DNS:", File.ReadAllText(Path.Combine(root, "image/mkosi.extra/usr/lib/couchbox/couchbox-diag")));
        var shareHelper = File.ReadAllText(Path.Combine(root, "image/mkosi.extra/usr/lib/couchbox/couchbox-share"));
        Assert.Contains("srv-shares-games.mount", shareHelper);
        Assert.Contains(".status", shareHelper);
        Assert.DoesNotContain("password=", shareHelper);
        var synced = shareHelper.IndexOf("os.fsync", StringComparison.Ordinal);
        var renamed = shareHelper.IndexOf("mv -f", StringComparison.Ordinal);
        var syncedDir = shareHelper.IndexOf("os.fsync", synced + 1, StringComparison.Ordinal);
        var removed = shareHelper.IndexOf("rm -f \"$src\"", StringComparison.Ordinal);
        Assert.True(synced >= 0 && synced < renamed && renamed < syncedDir && syncedDir < removed);
        Assert.Contains("still delivers Start to the game", File.ReadAllText(Path.Combine(root, "docs/games.md")));
        var css = File.ReadAllText(Path.Combine(root, "src/Couchbox.Launcher/wwwroot/couchbox-launcher.css"));
        Assert.Contains(".cb-play.is-focused", css);
        Assert.Contains("color: var(--cb-focus-text)", css);
        Assert.Contains(",timeo=", shareHelper);
        Assert.Contains("RequiresMountsFor=/var/tmp", File.ReadAllText(Path.Combine(root, "image/mkosi.extra/etc/systemd/system/systemd-resolved.service.d/after-var.conf")));
        Assert.Contains("<span class=\"sub\">System</span>", page);
        Assert.Contains("ReadOnly=yes", rootSlot);
        var emptySlot = File.ReadAllText(Path.Combine(root, "image/mkosi.repart/20-root-b.conf"));
        Assert.Contains("Label=_empty", emptySlot);
        var data = File.ReadAllText(Path.Combine(root, "image/mkosi.repart/30-var.conf"));
        Assert.Contains("Label=var", data);
        var transfer = File.ReadAllText(Path.Combine(root, "image/mkosi.extra/usr/lib/sysupdate.d/60-root.transfer"));
        Assert.Contains("Verify=no", transfer);
        Assert.Contains("007darkmatter5/Couchbox", transfer);
        var manifest = File.ReadAllText(Path.Combine(root, "image/mkosi.extra/usr/lib/couchbox/home-button/manifest.json"));
        Assert.Contains("MIIBIjANBgkqhkiG9w0BAQEFAAOCAQ8AMIIBCgKCAQEA", manifest);
        var policy = File.ReadAllText(Path.Combine(root, "image/mkosi.extra/etc/chromium/policies/managed/couchbox.json"));
        Assert.DoesNotContain("ExtensionInstallBlocklist", policy);
        var note = File.ReadAllText(Path.Combine(root, "image/mkosi.extra/usr/lib/couchbox/home-button/README"));
        Assert.Contains("cdlfigadpmpeflpkjclknmapajjdkfja", note);
    }

    [Fact]
    public void Default_image_is_not_tied_to_one_machine()
    {
        var root = FindRoot();
        var mkosi = File.ReadAllText(Path.Combine(root, "image/mkosi.conf"));
        Assert.DoesNotContain("7d51", mkosi, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("force_probe", mkosi);
        var profile = File.ReadAllText(Path.Combine(root, "profiles/geekom-it15/modprobe.d/arc-i915.conf"));
        Assert.Contains("7d51", profile, StringComparison.OrdinalIgnoreCase);
        var extra = Path.Combine(root, "image/mkosi.extra");
        foreach (var path in Directory.EnumerateFiles(extra, "*", SearchOption.AllDirectories))
        {
            if (path.EndsWith(".png", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (new FileInfo(path).Length > 1_000_000)
            {
                continue;
            }

            var text = File.ReadAllText(path);
            Assert.DoesNotContain("force_probe", text);
        }
    }

    [Fact]
    public void Example_profile_uses_documentation_addresses_only()
    {
        var text = File.ReadAllText(Path.Combine(FindRoot(), "config/examples/windows-primary-nas.toml"));
        Assert.Contains("192.0.2.10", text);
        Assert.Contains("nas.example", text);
        Assert.DoesNotContain("192.168.", text);
        Assert.DoesNotContain("BEGIN OPENSSH PRIVATE KEY", text);
    }

    [Fact]
    public void Tracked_text_does_not_carry_a_private_key()
    {
        foreach (var path in Walk(FindRoot()))
        {
            if (path.EndsWith(".png", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (new FileInfo(path).Length > 1_000_000)
            {
                continue;
            }

            string text;
            try
            {
                text = File.ReadAllText(path);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                continue;
            }

            Assert.DoesNotContain("-----BEGIN OPENSSH PRIVATE KEY-----", text);
            Assert.DoesNotContain("-----BEGIN RSA PRIVATE KEY-----", text);
        }
    }

    private static IEnumerable<string> Walk(string root)
    {
        var pending = new Stack<string>();
        pending.Push(root);
        while (pending.Count > 0)
        {
            var dir = pending.Pop();
            var name = Path.GetFileName(dir);
            if (name is ".git" or "bin" or "obj" or "out" or ".cache" or "mkosi.pkgcache" or "mkosi.cache" or "Couchbox.Tests")
            {
                continue;
            }

            IEnumerable<string> entries;
            try
            {
                entries = Directory.EnumerateFileSystemEntries(dir);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                continue;
            }

            foreach (var entry in entries)
            {
                if (Directory.Exists(entry))
                {
                    pending.Push(entry);
                }
                else
                {
                    yield return entry;
                }
            }
        }
    }

    private static string FindRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "image", "pins.env")))
            {
                return dir.FullName;
            }

            dir = dir.Parent;
        }

        throw new InvalidOperationException("Could not find the repository root.");
    }
}
