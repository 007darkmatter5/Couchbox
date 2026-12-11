using System.Diagnostics;
using System.Text.RegularExpressions;
using Xunit;

namespace Couchbox.Tests;

/// <summary>
/// Bluetooth pairings across A/B updates (0.6.35): the unit files and enable lines, and the real
/// couchbox-bt-state script run against temp directories with COUCHBOX_BT_* overrides.
/// </summary>
public sealed class BtStateTests : IDisposable
{
    private const string Adapter = "AA:BB:CC:11:22:33";
    private const string Device = "DD:EE:FF:44:55:66";
    private static readonly Regex Address = new("[0-9A-Fa-f]{2}(:[0-9A-Fa-f]{2}){5}");

    private readonly DirectoryInfo _dir = Directory.CreateTempSubdirectory("couchbox-btstate-");
    private string Data => Path.Combine(_dir.FullName, "data");
    private string Target => Path.Combine(_dir.FullName, "root/var/lib/bluetooth");
    private string Other => Path.Combine(_dir.FullName, "other");
    private string State => Path.Combine(Data, "bluetooth");

    public BtStateTests()
    {
        Directory.CreateDirectory(Data);
        Directory.CreateDirectory(Target);
    }

    public void Dispose()
    {
        try
        {
            _dir.Delete(true);
        }
        catch (IOException)
        {
        }
    }

    private static string Repo(string relative) => File.ReadAllText(Path.Combine(CollectorHarness.RepoRoot(), relative));

    private static string ScriptPath => Path.Combine(CollectorHarness.RepoRoot(), "image/mkosi.extra/usr/lib/couchbox/couchbox-bt-state");

    private static string Code(string text) =>
        string.Join('\n', text.Split('\n').Where(l => !l.TrimStart().StartsWith('#')));

    private static void Pair(string stateDir, string info = "[LinkKey]\nKey=SECRET\n")
    {
        var device = Path.Combine(stateDir, Adapter, Device);
        Directory.CreateDirectory(device);
        File.WriteAllText(Path.Combine(device, "info"), info);
        File.WriteAllText(Path.Combine(stateDir, Adapter, "settings"), "[General]\n");
    }

    private (int Exit, string Output) Run(Dictionary<string, string>? extra = null, bool noMountCheck = true)
    {
        var info = new ProcessStartInfo("/bin/bash") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        info.ArgumentList.Add(ScriptPath);
        info.Environment["COUCHBOX_BT_DATA"] = Data;
        info.Environment["COUCHBOX_BT_TARGET"] = Target;
        info.Environment["COUCHBOX_BT_RUN"] = Path.Combine(_dir.FullName, "run");
        info.Environment["COUCHBOX_BT_NO_BIND"] = "1";
        if (noMountCheck)
        {
            info.Environment["COUCHBOX_BT_NO_MOUNTCHECK"] = "1";
        }

        foreach (var (key, value) in extra ?? new())
        {
            info.Environment[key] = value;
        }

        using var process = Process.Start(info)!;
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(60_000))
        {
            process.Kill(true);
            throw new TimeoutException("couchbox-bt-state did not finish");
        }

        return (process.ExitCode, stdout.Result + stderr.Result);
    }

    private Dictionary<string, string> OtherRoot() => new() { ["COUCHBOX_BT_OTHER_ROOT"] = Other };

    private string FakeSlot(string body)
    {
        var path = Path.Combine(_dir.FullName, "slot");
        File.WriteAllText(path, "#!/bin/bash\n" + body + "\n");
        File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        return path;
    }

    private static void NoAddresses(string output) => Assert.DoesNotMatch(Address, output);

    // ---- image files ----

    [Fact]
    public void The_unit_runs_before_bluetooth_and_the_helper_and_needs_the_data_mount()
    {
        var unit = Repo("image/mkosi.extra/etc/systemd/system/couchbox-bt-state.service");
        var code = Code(unit);
        Assert.Matches(new Regex(@"^Before=.*\bbluetooth\.service\b", RegexOptions.Multiline), code);
        Assert.Matches(new Regex(@"^Before=.*\bcouchbox-btd\.service\b", RegexOptions.Multiline), code);
        Assert.Contains("RequiresMountsFor=/var/lib/couchbox", code);
        Assert.Contains("Type=oneshot", code);
        Assert.Contains("RemainAfterExit=yes", code);
        Assert.Contains("ExecStart=/usr/lib/couchbox/couchbox-bt-state", code);
        Assert.Contains("WantedBy=bluetooth.service", code);
        Assert.DoesNotContain("network", code);
    }

    [Fact]
    public void The_unit_is_enabled_by_one_postinst_line_and_by_preset_and_the_script_is_executable_and_checked()
    {
        var postinst = Repo("image/mkosi.postinst.chroot");
        Assert.Contains("systemctl enable couchbox-bt-state.service", postinst);
        Assert.Contains("chmod 755 /usr/lib/couchbox/couchbox-bt-state", postinst);
        Assert.Contains("bash -n /usr/lib/couchbox/couchbox-bt-state", postinst);
        Assert.Contains("enable couchbox-bt-state.service", Repo("image/mkosi.extra/usr/lib/systemd/system-preset/80-couchbox.preset"));
    }

    [Fact]
    public void Install_to_this_PC_carries_the_pairings_over()
    {
        Assert.Contains("for dir in keys share pin chromium network mounts bluetooth; do", Repo("image/mkosi.extra/usr/lib/couchbox/install-disk"));
    }

    [Fact]
    public void The_launcher_reports_and_logs_never_read_the_pairing_keys()
    {
        foreach (var script in new[] { "couchbox-diag", "couchbox-bootlog" })
        {
            var code = Code(Repo("image/mkosi.extra/usr/lib/couchbox/" + script));
            Assert.DoesNotContain("/var/lib/bluetooth", code);
            Assert.DoesNotContain("couchbox/bluetooth", code);
        }

        // The launcher itself (C#) never touches either path.
        var src = Path.Combine(CollectorHarness.RepoRoot(), "src");
        foreach (var file in Directory.EnumerateFiles(src, "*.cs", SearchOption.AllDirectories))
        {
            var text = File.ReadAllText(file);
            Assert.DoesNotContain("/var/lib/bluetooth", text);
            Assert.DoesNotContain("couchbox/bluetooth", text);
        }
    }

    [Fact]
    public void The_state_directory_is_not_created_by_tmpfiles_because_its_absence_is_the_migration_marker()
    {
        Assert.DoesNotContain("couchbox/bluetooth", Code(Repo("image/mkosi.extra/etc/tmpfiles.d/couchbox.conf")));
    }

    // ---- script ----

    [Fact]
    public void A_fresh_image_gets_an_empty_0700_directory()
    {
        var (exit, output) = Run();
        Assert.Equal(0, exit);
        Assert.True(Directory.Exists(State));
        Assert.Empty(Directory.GetFileSystemEntries(State));
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, File.GetUnixFileMode(State));
        Assert.Contains("created an empty state directory", output);
        Assert.False(Directory.Exists(State + ".new"));
    }

    [Fact]
    public void The_first_boot_copies_from_the_running_root_when_it_has_adapters()
    {
        Pair(Target);
        var (exit, output) = Run();
        Assert.Equal(0, exit);
        Assert.True(File.Exists(Path.Combine(State, Adapter, Device, "info")), output);
        Assert.Equal("[LinkKey]\nKey=SECRET\n", File.ReadAllText(Path.Combine(State, Adapter, Device, "info")));
        Assert.Contains("copied 1 device(s) on 1 adapter(s) from the running system", output);
        NoAddresses(output);
    }

    [Fact]
    public void The_first_boot_copies_from_the_other_slot_and_never_writes_to_it()
    {
        var source = Path.Combine(Other, "var/lib/bluetooth");
        Pair(source);
        var before = Snapshot(Other);
        var (exit, output) = Run(OtherRoot());
        Assert.Equal(0, exit);
        Assert.Equal("[LinkKey]\nKey=SECRET\n", File.ReadAllText(Path.Combine(State, Adapter, Device, "info")));
        Assert.Contains("from the other slot", output);
        Assert.Equal(before, Snapshot(Other));
        NoAddresses(output);
    }

    [Fact]
    public void An_already_migrated_directory_is_left_alone()
    {
        Pair(State, "[LinkKey]\nKey=MINE\n");
        Pair(Path.Combine(Other, "var/lib/bluetooth"), "[LinkKey]\nKey=OLD\n");
        Pair(Target, "[LinkKey]\nKey=ROOT\n");
        var (exit, output) = Run(OtherRoot());
        Assert.Equal(0, exit);
        Assert.Equal("[LinkKey]\nKey=MINE\n", File.ReadAllText(Path.Combine(State, Adapter, Device, "info")));
        Assert.DoesNotContain("copied", output);
    }

    [Fact]
    public void An_empty_existing_directory_counts_as_migrated()
    {
        Directory.CreateDirectory(State);
        Pair(Path.Combine(Other, "var/lib/bluetooth"));
        Run(OtherRoot());
        Assert.Empty(Directory.GetFileSystemEntries(State));
    }

    [Fact]
    public void An_other_slot_with_no_pairings_gives_an_empty_directory()
    {
        Directory.CreateDirectory(Path.Combine(Other, "var/lib/bluetooth"));
        var (exit, output) = Run(OtherRoot());
        Assert.Equal(0, exit);
        Assert.Empty(Directory.GetFileSystemEntries(State));
        Assert.Contains("no earlier pairings", output);
    }

    [Fact]
    public void An_other_slot_without_a_bluetooth_directory_gives_an_empty_directory()
    {
        Directory.CreateDirectory(Other);
        var (exit, _) = Run(OtherRoot());
        Assert.Equal(0, exit);
        Assert.Empty(Directory.GetFileSystemEntries(State));
    }

    [Fact]
    public void A_slot_helper_that_fails_gives_an_empty_directory_and_exit_0()
    {
        var (exit, output) = Run(new() { ["COUCHBOX_BT_SLOT"] = FakeSlot("exit 1") });
        Assert.Equal(0, exit);
        Assert.True(Directory.Exists(State));
        Assert.Empty(Directory.GetFileSystemEntries(State));
        Assert.Contains("cannot tell the other slot", output);
    }

    [Fact]
    public void A_mount_that_fails_gives_an_empty_directory_exit_0_and_leaves_nothing_behind()
    {
        var slot = FakeSlot("case $1 in inactive) echo b ;; device) echo /dev/couchbox-test-does-not-exist ;; esac");
        var (exit, output) = Run(new() { ["COUCHBOX_BT_SLOT"] = slot });
        Assert.Equal(0, exit);
        Assert.Empty(Directory.GetFileSystemEntries(State));
        Assert.Contains("could not be read", output);
        var run = Path.Combine(_dir.FullName, "run");
        Assert.Empty(Directory.GetFileSystemEntries(run));
    }

    [Fact]
    public void Modes_are_fixed_and_symlinks_are_not_followed()
    {
        var source = Path.Combine(Other, "var/lib/bluetooth");
        Pair(source);
        var outside = Path.Combine(_dir.FullName, "outside");
        Directory.CreateDirectory(outside);
        File.WriteAllText(Path.Combine(outside, "stolen"), "x");
        File.CreateSymbolicLink(Path.Combine(source, Adapter, "link-to-dir"), outside);
        File.CreateSymbolicLink(Path.Combine(source, Adapter, Device, "link-to-file"), Path.Combine(outside, "stolen"));
        File.CreateSymbolicLink(Path.Combine(source, "top-link"), outside);
        File.SetUnixFileMode(Path.Combine(source, Adapter, Device, "info"), (UnixFileMode)0x1FF);
        File.SetUnixFileMode(Path.Combine(source, Adapter, Device), (UnixFileMode)0x1FF);

        var (exit, _) = Run(OtherRoot());
        Assert.Equal(0, exit);
        Assert.False(File.Exists(Path.Combine(State, Adapter, "link-to-dir", "stolen")));
        Assert.Empty(Directory.EnumerateFileSystemEntries(State, "*", SearchOption.AllDirectories).Where(p => new FileInfo(p).LinkTarget is not null));
        Assert.False(Directory.Exists(Path.Combine(State, Adapter, "link-to-dir")));
        Assert.False(File.Exists(Path.Combine(State, Adapter, Device, "link-to-file")));
        Assert.False(Directory.Exists(Path.Combine(State, "top-link")));
        Assert.Equal((UnixFileMode)0x180, File.GetUnixFileMode(Path.Combine(State, Adapter, Device, "info")));
        Assert.Equal((UnixFileMode)0x1C0, File.GetUnixFileMode(Path.Combine(State, Adapter, Device)));
        Assert.Equal((UnixFileMode)0x1C0, File.GetUnixFileMode(Path.Combine(State, Adapter)));
    }

    [Fact]
    public void A_wrong_mode_on_an_existing_directory_is_fixed()
    {
        Directory.CreateDirectory(State);
        File.SetUnixFileMode(State, (UnixFileMode)0x1ED);
        Run();
        Assert.Equal((UnixFileMode)0x1C0, File.GetUnixFileMode(State));
    }

    [Fact]
    public void Too_big_a_source_is_not_copied()
    {
        var source = Path.Combine(Other, "var/lib/bluetooth");
        Pair(source);
        File.WriteAllBytes(Path.Combine(source, Adapter, Device, "big"), new byte[11 * 1024 * 1024]);
        var (exit, output) = Run(OtherRoot());
        Assert.Equal(0, exit);
        Assert.Empty(Directory.GetFileSystemEntries(State));
        Assert.Contains("not copied", output);
    }

    [Fact]
    public void A_data_directory_that_is_not_mounted_leaves_bluetooth_as_it_is()
    {
        Pair(Target);
        var (exit, output) = Run(noMountCheck: false);
        Assert.Equal(0, exit);
        Assert.False(Directory.Exists(State));
        Assert.Contains("not mounted", output);
        Assert.True(File.Exists(Path.Combine(Target, Adapter, Device, "info")));
    }

    [Fact]
    public void A_state_path_that_is_a_file_does_not_stop_the_boot()
    {
        File.WriteAllText(State, "x");
        var (exit, output) = Run();
        Assert.Equal(0, exit);
        Assert.Contains("leaving", output);
    }

    [Fact]
    public void A_second_run_changes_nothing()
    {
        Pair(Path.Combine(Other, "var/lib/bluetooth"));
        Run(OtherRoot());
        var first = Snapshot(State);
        var (exit, output) = Run(OtherRoot());
        Assert.Equal(0, exit);
        Assert.Equal(first, Snapshot(State));
        Assert.DoesNotContain("copied", output);
    }

    private static string Snapshot(string dir) =>
        string.Join('\n', Directory.EnumerateFileSystemEntries(dir, "*", SearchOption.AllDirectories).Order()
            .Select(p => p + "|" + (File.Exists(p) ? File.ReadAllText(p) : "dir") + "|" + File.GetUnixFileMode(p)));
}
