using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using Bunit;
using Bunit.TestDoubles;
using Couchbox.Launcher.Components.Layout;
using Couchbox.Launcher.Components.Pages;
using Couchbox.Launcher.Focus;
using Couchbox.Launcher.Install;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor.Services;
using Xunit;

namespace Couchbox.Tests;

/// <summary>A temp tree with /run/couchbox, /run/couchbox-install, the update lock and /dev/disk/by-id.</summary>
public sealed class InstallFixture : IDisposable
{
    private readonly DirectoryInfo _dir = Directory.CreateTempSubdirectory("couchbox-install-");

    public InstallFixture()
    {
        Paths = new InstallPaths
        {
            RunDir = Path.Combine(Root, "run/couchbox"),
            StatusDir = Path.Combine(Root, "run/couchbox-install"),
            UpdateLockFile = Path.Combine(Root, "run/couchbox-update/lock"),
            ByIdDir = Path.Combine(Root, "dev/disk/by-id"),
        };
        Directory.CreateDirectory(Paths.RunDir);
        Directory.CreateDirectory(Paths.ByIdDir);
    }

    public string Root => _dir.FullName;

    public InstallPaths Paths { get; }

    public string Lsblk { get; set; } = LsblkFixture.All(LsblkFixture.Stick(), LsblkFixture.Nvme());

    /// <summary>by-id name -> a device node called kname.</summary>
    public void Link(string id, string kname)
    {
        var node = Path.Combine(Root, "dev", kname);
        Directory.CreateDirectory(Path.GetDirectoryName(node)!);
        if (!File.Exists(node))
        {
            File.WriteAllText(node, string.Empty);
        }

        File.CreateSymbolicLink(Path.Combine(Paths.ByIdDir, id), node);
    }

    public InstallService Service(Architecture? arch = null, TimeProvider? time = null, bool detect = true)
    {
        var service = new InstallService(Paths, () => Lsblk, arch ?? Architecture.X64, time);
        if (detect)
        {
            service.Detect();
        }

        return service;
    }

    public void WriteStatus(string state, int percent = 0, bool erased = false, string? reason = null, long? at = null, string? bootEntry = null) =>
        Couchbox.Launcher.Updates.AtomicFile.Write(
            Paths.StatusFile,
            JsonSerializer.Serialize(new InstallStatusFile
            {
                State = state,
                Percent = percent,
                Erased = erased,
                Reason = reason,
                BootEntry = bootEntry,
                UpdatedAt = at ?? DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
            }));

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
}

public sealed class InstallClock(DateTimeOffset start) : TimeProvider
{
    private DateTimeOffset _now = start;

    public void Advance(TimeSpan by) => _now += by;

    public override DateTimeOffset GetUtcNow() => _now;
}

public class InstallRequestTests
{
    [Fact]
    public void A_request_is_exactly_two_lines()
    {
        var request = new InstallRequest("wwn-0x5002538e40a7b2c1", 1_000_204_886_016);

        Assert.Equal("disk=wwn-0x5002538e40a7b2c1\nsize=1000204886016\n", request.Text);
        Assert.True(InstallRequest.TryParse(request.Text, out var parsed));
        Assert.Equal(request, parsed);
        Assert.True(InstallRequest.TryParse("disk=a\nsize=9", out _));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("disk=a\n")]
    [InlineData("size=9\ndisk=a\n")]
    [InlineData("disk=a\nsize=9\nextra=1\n")]
    [InlineData("disk=a\nsize=9\n\n")]
    [InlineData("disk=/dev/sda\nsize=9\n")]
    [InlineData("disk=../sda\nsize=9\n")]
    [InlineData("disk=a b\nsize=9\n")]
    [InlineData("disk=a;reboot\nsize=9\n")]
    [InlineData("disk=\nsize=9\n")]
    [InlineData("disk=a\nsize=\n")]
    [InlineData("disk=a\nsize=-5\n")]
    [InlineData("disk=a\nsize=0\n")]
    [InlineData("disk=a\nsize=12x\n")]
    [InlineData("disk=a\nsize=99999999999999999999\n")]
    [InlineData("disk=a\r\nsize=9\r\n")]
    public void Anything_else_is_not_a_request(string? text) => Assert.False(InstallRequest.TryParse(text, out _));

    [Fact]
    public void An_id_of_201_characters_is_too_long()
    {
        Assert.True(InstallDetector.ValidId(new string('a', 200)));
        Assert.False(InstallDetector.ValidId(new string('a', 201)));
    }

    [Fact]
    public void Start_writes_the_request_for_the_chosen_disk_and_nothing_for_a_disk_without_an_id()
    {
        using var f = new InstallFixture();
        f.Link("wwn-0x1", "nvme0n1");
        var service = f.Service();
        var disk = Assert.Single(service.Plan.Disks);

        Assert.True(service.Start(disk));
        Assert.Equal($"disk=wwn-0x1\nsize={LsblkFixture.Gib16}\n", File.ReadAllText(f.Paths.RequestFile));
        Assert.Empty(Directory.GetFiles(f.Paths.RunDir, ".*"));

        File.Delete(f.Paths.RequestFile);
        Assert.False(service.Start(disk with { ById = null }));
        Assert.False(service.Start(disk with { ById = "../sda" }));
        Assert.False(File.Exists(f.Paths.RequestFile));
    }
}

public class InstallStatusTextTests
{
    [Theory]
    [InlineData("preparing", 0, "Preparing the disk…")]
    [InlineData("copying", 42, "Copying Couchbox… 42%")]
    [InlineData("copying", 250, "Copying Couchbox… 100%")]
    [InlineData("bootsetup", 0, "Setting it up to start from this computer…")]
    [InlineData("finishing", 0, "Almost done…")]
    [InlineData("", 0, "Preparing the disk…")]
    public void Each_stage_has_its_words(string state, int percent, string text) =>
        Assert.Equal(text, InstallText.Progress(new InstallStatusFile { State = state, Percent = percent }));

    [Fact]
    public void No_status_yet_reads_as_preparing() => Assert.Equal("Preparing the disk…", InstallText.Progress(null));

    [Fact]
    public void Failures_say_whether_the_computers_disk_was_touched()
    {
        Assert.Equal(
            "Couldn't install onto this disk. This USB stick still works, and you can try again.",
            InstallText.Failure(new InstallStatusFile { State = "failed" }));
        Assert.Equal(
            "The computer's disk was left unfinished. This USB stick still works, and you can try again.",
            InstallText.Failure(new InstallStatusFile { State = "failed", Erased = true }));
        Assert.Equal(
            "Couldn't install right now. Try again later.",
            InstallText.Failure(new InstallStatusFile { State = "failed", Reason = "busy" }));
        Assert.Equal(InstallText.FailedNotErased, InstallText.Failure(null));
    }

    [Fact]
    public void The_contents_sentences_are_the_designs()
    {
        Assert.Equal("Everything on this disk will be erased. This cannot be undone.", InstallText.Contents(DiskContents.Empty));
        Assert.Equal(
            "This disk already has Windows on it. Installing Couchbox will erase Windows and everything else on this disk.",
            InstallText.Contents(DiskContents.Windows));
        Assert.Equal(
            "This disk already has Couchbox on it. Installing again will erase it, including any saved settings on that disk.",
            InstallText.Contents(DiskContents.Couchbox));
        Assert.Equal(
            "This disk already has files on it. Installing Couchbox will erase everything on this disk.",
            InstallText.Contents(DiskContents.OtherFiles));
    }

    [Fact]
    public void Status_files_round_trip_through_the_writer()
    {
        using var f = new InstallFixture();
        var writer = new InstallStatusWriter(f.Paths.StatusFile, "QEMU NVMe Ctrl, 17 GB SSD");

        writer.Set(InstallStatusFile.Preparing);
        Assert.False(InstallStatusFile.Read(f.Paths.StatusFile)!.Erased);
        InstallCli.ApplyLine(writer, "ERASED");
        InstallCli.ApplyLine(writer, "PROGRESS copying 42");

        var file = InstallStatusFile.Read(f.Paths.StatusFile)!;
        Assert.Equal("copying", file.State);
        Assert.Equal(42, file.Percent);
        Assert.True(file.Erased);
        Assert.Equal("QEMU NVMe Ctrl, 17 GB SSD", file.DiskText);
        Assert.True(file.UpdatedAt > 0);

        InstallCli.ApplyLine(writer, "PROGRESS bootsetup");
        Assert.Equal("bootsetup", InstallStatusFile.Read(f.Paths.StatusFile)!.State);
        InstallCli.ApplyLine(writer, "PROGRESS finishing");
        Assert.Equal("finishing", InstallStatusFile.Read(f.Paths.StatusFile)!.State);
        // "done" is only believed when the helper exits 0.
        InstallCli.ApplyLine(writer, "PROGRESS done");
        Assert.Equal("finishing", InstallStatusFile.Read(f.Paths.StatusFile)!.State);
        InstallCli.ApplyLine(writer, "something else");
        InstallCli.ApplyLine(writer, "PROGRESS copying 900");
        Assert.Equal(100, InstallStatusFile.Read(f.Paths.StatusFile)!.Percent);
    }

    [Fact]
    public void BOOTENTRY_lines_land_in_status_json_and_older_files_without_it_read_as_unknown()
    {
        using var f = new InstallFixture();
        var writer = new InstallStatusWriter(f.Paths.StatusFile);
        writer.Set(InstallStatusFile.Preparing);
        Assert.DoesNotContain("bootEntry", File.ReadAllText(f.Paths.StatusFile));
        Assert.Null(InstallStatusFile.Read(f.Paths.StatusFile)!.BootEntry);
        Assert.False(InstallStatusFile.Read(f.Paths.StatusFile)!.BootEntryFailed);

        InstallCli.ApplyLine(writer, "BOOTENTRY ok");
        var ok = InstallStatusFile.Read(f.Paths.StatusFile)!;
        Assert.Equal("ok", ok.BootEntry);
        Assert.Equal("preparing", ok.State);
        Assert.False(ok.BootEntryFailed);

        InstallCli.ApplyLine(writer, "BOOTENTRY failed createfailed");
        var failed = InstallStatusFile.Read(f.Paths.StatusFile)!;
        Assert.Equal("failed", failed.BootEntry);
        Assert.True(failed.BootEntryFailed);
        // The reason goes to the log only, never into the file.
        Assert.DoesNotContain("createfailed", File.ReadAllText(f.Paths.StatusFile));

        // The state moves on and the verdict stays.
        InstallCli.ApplyLine(writer, "PROGRESS finishing");
        Assert.Equal("failed", InstallStatusFile.Read(f.Paths.StatusFile)!.BootEntry);

        var old = JsonSerializer.Deserialize<InstallStatusFile>("""{"state":"done","percent":100,"erased":true,"updatedAt":5}""")!;
        Assert.Null(old.BootEntry);
        Assert.False(old.BootEntryFailed);
    }

    [Fact]
    public void The_done_texts_for_a_failed_boot_entry_are_plain_words()
    {
        Assert.Equal("Couchbox is on this computer.", InstallText.DoneTitle);
        Assert.Equal("Remove the USB stick and press OK to restart.", InstallText.DoneHint);
        Assert.Equal("Couchbox is on this computer, but it may not start by itself.", InstallText.DoneTitleNoEntry);
        Assert.Equal(
            "Remove the USB stick and restart. If the old system starts, turn the computer off, turn it on again and press F7 (or F12, or Esc) as it starts, then choose the disk you picked for Couchbox.",
            InstallText.DoneHintNoEntry);
    }
}

public class InstallCliTests
{
    private static async Task<(int Exit, List<string> Calls)> Run(InstallFixture f, string? request, int helperExit = 0, string[]? lines = null, Architecture arch = Architecture.X64)
    {
        if (request is not null)
        {
            File.WriteAllText(f.Paths.RequestFile, request);
        }

        var calls = new List<string>();
        var exit = await InstallCli.RunInstallAsync(
            f.Paths,
            () => f.Lsblk,
            arch,
            (kname, onLine) =>
            {
                calls.Add(kname);
                foreach (var line in lines ?? Array.Empty<string>())
                {
                    onLine(line);
                }

                return Task.FromResult(helperExit);
            });
        return (exit, calls);
    }

    private static InstallStatusFile Status(InstallFixture f) => InstallStatusFile.Read(f.Paths.StatusFile)!;

    private static InstallFixture Ready()
    {
        var f = new InstallFixture();
        f.Link("wwn-0xnvme", "nvme0n1");
        f.Link("wwn-0xstick", "sda");
        return f;
    }

    private static string Request(string id, long size = LsblkFixture.Gib16) => new InstallRequest(id, size).Text;

    [Fact]
    public async Task A_good_request_runs_the_helper_on_that_disk_and_ends_done()
    {
        using var f = Ready();

        var (exit, calls) = await Run(f, Request("wwn-0xnvme"), lines: new[] { "PROGRESS preparing", "ERASED", "PROGRESS copying 10", "PROGRESS done" });

        Assert.Equal(0, exit);
        Assert.Equal(new[] { "nvme0n1" }, calls);
        Assert.False(File.Exists(f.Paths.RequestFile));
        var status = Status(f);
        Assert.Equal("done", status.State);
        Assert.True(status.Erased);
        Assert.Equal("QEMU NVMe Ctrl, 17 GB SSD", status.DiskText);
    }

    [Fact]
    public async Task A_helper_that_fails_after_the_erase_says_the_disk_was_touched()
    {
        using var f = Ready();

        var (exit, _) = await Run(f, Request("wwn-0xnvme"), helperExit: 1, lines: new[] { "PROGRESS preparing", "ERASED" });

        Assert.Equal(1, exit);
        var status = Status(f);
        Assert.Equal("failed", status.State);
        Assert.True(status.Erased);
    }

    [Fact]
    public async Task A_helper_that_refuses_before_the_erase_leaves_it_untouched()
    {
        using var f = Ready();

        var (exit, _) = await Run(f, Request("wwn-0xnvme"), helperExit: 2);

        Assert.Equal(1, exit);
        Assert.False(Status(f).Erased);
        Assert.Equal("failed", Status(f).State);
    }

    [Fact]
    public async Task A_crafted_request_naming_the_boot_disk_is_refused_and_nothing_runs()
    {
        using var f = Ready();

        var (exit, calls) = await Run(f, Request("wwn-0xstick"));

        Assert.Equal(1, exit);
        Assert.Empty(calls);
        Assert.False(File.Exists(f.Paths.RequestFile));
        Assert.Equal("failed", Status(f).State);
        Assert.False(Status(f).Erased);
    }

    [Fact]
    public async Task A_request_with_the_wrong_size_is_refused()
    {
        using var f = Ready();

        var (exit, calls) = await Run(f, Request("wwn-0xnvme", LsblkFixture.Gib16 + 512));

        Assert.Equal(1, exit);
        Assert.Empty(calls);
        Assert.Equal("failed", Status(f).State);
    }

    [Theory]
    [InlineData("disk=/dev/nvme0n1\nsize=17179869184\n")]
    [InlineData("disk=wwn-0xnvme\n")]
    [InlineData("disk=wwn-0xmissing\nsize=17179869184\n")]
    [InlineData("garbage")]
    public async Task A_malformed_or_unknown_request_is_refused(string request)
    {
        using var f = Ready();

        var (exit, calls) = await Run(f, request);

        Assert.Equal(1, exit);
        Assert.Empty(calls);
        Assert.False(File.Exists(f.Paths.RequestFile));
    }

    [Fact]
    public async Task No_request_file_is_a_refusal_not_a_crash()
    {
        using var f = Ready();
        var (exit, calls) = await Run(f, null);
        Assert.Equal(1, exit);
        Assert.Empty(calls);
    }

    [Fact]
    public async Task A_disk_that_is_not_eligible_now_is_refused_even_with_a_matching_id()
    {
        using var f = Ready();
        f.Link("wwn-0xusb", "sdb");
        f.Lsblk = LsblkFixture.All(LsblkFixture.Stick(), LsblkFixture.Stick("sdb", tran: "usb"), LsblkFixture.Nvme());

        var (exit, calls) = await Run(f, Request("wwn-0xusb"));

        Assert.Equal(1, exit);
        Assert.Empty(calls);
    }

    [Fact]
    public async Task Booted_from_the_internal_disk_nothing_is_ever_installed()
    {
        using var f = Ready();
        f.Lsblk = LsblkFixture.All(LsblkFixture.Stick("nvme0n1", "p", tran: "nvme"), LsblkFixture.Nvme("nvme1n1"));
        f.Link("wwn-0xother", "nvme1n1");

        var (exit, calls) = await Run(f, Request("wwn-0xother"));

        Assert.Equal(1, exit);
        Assert.Empty(calls);
    }

    [Fact]
    public async Task A_pi_never_installs()
    {
        using var f = Ready();
        var (exit, calls) = await Run(f, Request("wwn-0xnvme"), arch: Architecture.Arm64);
        Assert.Equal(1, exit);
        Assert.Empty(calls);
    }

    [Fact]
    public async Task While_an_update_holds_the_lock_it_fails_quietly_and_touches_nothing()
    {
        using var f = Ready();
        Directory.CreateDirectory(Path.GetDirectoryName(f.Paths.UpdateLockFile)!);
        using var held = new FileStream(f.Paths.UpdateLockFile, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);

        var (exit, calls) = await Run(f, Request("wwn-0xnvme"));

        Assert.Equal(1, exit);
        Assert.Empty(calls);
        var status = Status(f);
        Assert.Equal("busy", status.Reason);
        Assert.False(status.Erased);
        Assert.Equal("Couldn't install right now. Try again later.", InstallText.Failure(status));
    }

    [Fact]
    public async Task The_lock_is_released_when_the_install_ends()
    {
        using var f = Ready();
        await Run(f, Request("wwn-0xnvme"));

        using var again = new FileStream(f.Paths.UpdateLockFile, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        Assert.True(again.CanRead);
    }

    [Fact]
    public async Task An_unknown_mode_is_refused_and_reboot_is_no_longer_a_mode()
    {
        using var f = Ready();
        Assert.Equal(2, await InstallCli.RunAsync(["bogus"], f.Paths));
        Assert.Equal(2, await InstallCli.RunAsync(["reboot"], f.Paths));
    }

    [Fact]
    public void The_overnight_updater_skips_quietly_while_the_lock_is_held()
    {
        var text = File.ReadAllText(Path.Combine(CollectorHarness.RepoRoot(), "src/Couchbox.Launcher/Updates/UpdaterCli.cs"));
        Assert.Contains("FileShare.None", text);
        Assert.Contains("another update is running", text);
    }
}

public class InstallModelTests
{
    private static (InstallFixture F, InstallService S) Setup(Func<InstallFixture, string>? lsblk = null, TimeProvider? time = null)
    {
        var f = new InstallFixture();
        f.Link("wwn-0xnvme", "nvme0n1");
        f.Link("wwn-0xnvme2", "nvme1n1");
        if (lsblk is not null)
        {
            f.Lsblk = lsblk(f);
        }

        return (f, f.Service(time: time));
    }

    private static string TwoDisks(InstallFixture _) =>
        LsblkFixture.All(LsblkFixture.Stick(), LsblkFixture.Nvme("nvme0n1", model: "First"), LsblkFixture.Nvme("nvme1n1", model: "Second"));

    [Fact]
    public void One_disk_skips_the_picker_and_starts_on_cancel()
    {
        var (f, s) = Setup();
        using var guard = f;
        var model = new InstallModel(s);

        Assert.Equal(InstallScreen.Confirm1, model.Screen);
        Assert.Equal("QEMU NVMe Ctrl, 17 GB SSD", model.Description);
        Assert.Equal(new[] { "Cancel", "Continue" }, model.Buttons);
        Assert.Equal("Cancel", model.Buttons[model.Focus]);
    }

    [Fact]
    public void Several_disks_show_a_picker_with_one_button_per_disk()
    {
        var (f, s) = Setup(TwoDisks);
        using var guard = f;
        var model = new InstallModel(s);

        Assert.Equal(InstallScreen.Picker, model.Screen);
        Assert.Equal(new[] { "First, 17 GB SSD", "Second, 17 GB SSD" }, model.Buttons);
        model.Handle(NavCommand.Down);
        Assert.Equal(1, model.Focus);
        model.Handle(NavCommand.Down);
        Assert.Equal(1, model.Focus);
        model.Handle(NavCommand.Left);
        Assert.Equal(0, model.Focus);
        model.Handle(NavCommand.Right);
        model.Handle(NavCommand.Select);

        Assert.Equal(InstallScreen.Confirm1, model.Screen);
        Assert.Equal("Second, 17 GB SSD", model.Description);
        Assert.Equal(0, model.Focus);
    }

    [Fact]
    public void Back_cancels_from_the_picker_and_from_both_confirms_and_never_writes_a_request()
    {
        var (f, s) = Setup(TwoDisks);
        using var guard = f;

        var picker = new InstallModel(s);
        picker.Handle(NavCommand.Back);
        Assert.True(picker.LeaveRequested);

        var one = new InstallModel(s);
        one.Handle(NavCommand.Select);
        one.Handle(NavCommand.Back);
        Assert.True(one.LeaveRequested);

        var two = new InstallModel(s);
        two.Handle(NavCommand.Select);
        two.Handle(NavCommand.Down);
        two.Handle(NavCommand.Select);
        Assert.Equal(InstallScreen.Confirm2, two.Screen);
        Assert.Equal("Don't install", two.Buttons[two.Focus]);
        two.Handle(NavCommand.Back);
        Assert.True(two.LeaveRequested);

        Assert.False(File.Exists(f.Paths.RequestFile));
    }

    [Fact]
    public void The_highlighted_defaults_cancel_and_the_destructive_button_is_never_the_default()
    {
        var (f, s) = Setup();
        using var guard = f;
        var model = new InstallModel(s);

        // Enter on the first screen's default is Cancel.
        model.Handle(NavCommand.Select);
        Assert.True(model.LeaveRequested);

        model = new InstallModel(s);
        model.Handle(NavCommand.Right);
        Assert.Equal("Continue", model.Buttons[model.Focus]);
        model.Handle(NavCommand.Select);
        Assert.Equal(InstallScreen.Confirm2, model.Screen);
        Assert.Equal("Don't install", model.Buttons[model.Focus]);
        model.Handle(NavCommand.Select);
        Assert.True(model.LeaveRequested);
        Assert.False(File.Exists(f.Paths.RequestFile));
    }

    [Fact]
    public void Erase_and_install_writes_the_request_and_goes_to_progress_which_ignores_every_key()
    {
        var (f, s) = Setup();
        using var guard = f;
        var model = new InstallModel(s);
        model.Handle(NavCommand.Right);
        model.Handle(NavCommand.Select);
        model.Handle(NavCommand.Right);
        Assert.Equal("Erase and install", model.Buttons[model.Focus]);
        model.Handle(NavCommand.Select);

        Assert.Equal(InstallScreen.Progress, model.Screen);
        Assert.Equal($"disk=wwn-0xnvme\nsize={LsblkFixture.Gib16}\n", File.ReadAllText(f.Paths.RequestFile));
        Assert.Equal("Preparing the disk…", model.StatusLine);
        foreach (var key in new[] { NavCommand.Back, NavCommand.Select, NavCommand.Up, NavCommand.Down, NavCommand.Left, NavCommand.Right })
        {
            Assert.True(model.Handle(key));
            Assert.Equal(InstallScreen.Progress, model.Screen);
            Assert.False(model.LeaveRequested);
        }
    }

    [Fact]
    public void A_disk_without_a_stable_id_fails_without_touching_anything()
    {
        var (f, s) = Setup(_ => LsblkFixture.All(LsblkFixture.Stick(), LsblkFixture.Nvme("nvme5n1")));
        using var guard = f;
        var model = new InstallModel(s);
        model.Handle(NavCommand.Right);
        model.Handle(NavCommand.Select);
        model.Handle(NavCommand.Right);
        model.Handle(NavCommand.Select);

        Assert.Equal(InstallScreen.Failed, model.Screen);
        Assert.Equal(InstallText.FailedNotErased, model.FailureLine);
        Assert.False(File.Exists(f.Paths.RequestFile));
    }

    [Fact]
    public void Progress_follows_status_json_to_done_and_ok_asks_for_the_restart_once()
    {
        var (f, s) = Setup();
        using var guard = f;
        var model = StartInstall(s);

        f.WriteStatus("copying", 42, erased: true);
        model.Refresh();
        Assert.Equal("Copying Couchbox… 42%", model.StatusLine);
        f.WriteStatus("bootsetup", erased: true);
        model.Refresh();
        Assert.Equal("Setting it up to start from this computer…", model.StatusLine);

        f.WriteStatus("done", 100, erased: true);
        model.Refresh();
        Assert.Equal(InstallScreen.Done, model.Screen);
        Assert.Equal(new[] { "OK" }, model.Buttons);
        Assert.Equal("OK", model.Buttons[model.Focus]);

        // Back does nothing on the success screen.
        model.Handle(NavCommand.Back);
        Assert.Equal(InstallScreen.Done, model.Screen);
        Assert.False(model.LeaveRequested);
        Assert.False(File.Exists(f.Paths.RebootRequestFile));

        model.Handle(NavCommand.Select);
        Assert.True(model.Restarting);
        Assert.Equal("reboot\n", File.ReadAllText(f.Paths.RebootRequestFile));
        Assert.Empty(model.Buttons);
    }

    [Theory]
    [InlineData(false, "Couldn't install onto this disk. This USB stick still works, and you can try again.")]
    [InlineData(true, "The computer's disk was left unfinished. This USB stick still works, and you can try again.")]
    public void A_failure_says_what_happened_and_ok_or_back_leaves(bool erased, string text)
    {
        var (f, s) = Setup();
        using var guard = f;
        var model = StartInstall(s);
        f.WriteStatus("failed", erased: erased);
        model.Refresh();

        Assert.Equal(InstallScreen.Failed, model.Screen);
        Assert.Equal(text, model.FailureLine);
        Assert.Equal(new[] { "OK" }, model.Buttons);
        model.Handle(NavCommand.Select);
        Assert.True(model.LeaveRequested);

        var again = StartInstall(s);
        f.WriteStatus("failed", erased: erased);
        again.Refresh();
        again.Handle(NavCommand.Back);
        Assert.True(again.LeaveRequested);
    }

    [Fact]
    public void The_busy_failure_says_to_try_later()
    {
        var (f, s) = Setup();
        using var guard = f;
        var model = StartInstall(s);
        f.WriteStatus("failed", reason: "busy");
        model.Refresh();
        Assert.Equal("Couldn't install right now. Try again later.", model.FailureLine);
    }

    [Fact]
    public void A_status_from_before_the_request_is_not_this_install_and_silence_for_30_seconds_fails_unerased()
    {
        var time = new InstallClock(DateTimeOffset.UtcNow);
        var (f, s) = Setup(time: time);
        using var guard = f;
        f.WriteStatus("failed", erased: true, at: time.GetUtcNow().AddMinutes(-5).ToUnixTimeSeconds());
        var model = StartInstall(s);

        model.Refresh();
        Assert.Equal(InstallScreen.Progress, model.Screen);

        time.Advance(TimeSpan.FromSeconds(29));
        model.Refresh();
        Assert.Equal(InstallScreen.Progress, model.Screen);

        time.Advance(TimeSpan.FromSeconds(2));
        model.Refresh();
        Assert.Equal(InstallScreen.Failed, model.Screen);
        Assert.Equal(InstallText.FailedNotErased, model.FailureLine);
    }

    [Fact]
    public void A_page_opened_during_an_install_resumes_its_progress_or_its_success_screen()
    {
        var (f, s) = Setup();
        using var guard = f;
        f.WriteStatus("copying", 7, erased: true);
        var running = new InstallModel(s);
        Assert.Equal(InstallScreen.Progress, running.Screen);
        Assert.Equal("Copying Couchbox… 7%", running.StatusLine);

        f.WriteStatus("done", 100, erased: true);
        Assert.Equal(InstallScreen.Done, new InstallModel(s).Screen);

        f.WriteStatus("copying", 7, erased: true, at: DateTimeOffset.UtcNow.AddMinutes(-10).ToUnixTimeSeconds());
        Assert.Equal(InstallScreen.Confirm1, new InstallModel(s).Screen);
        f.WriteStatus("failed", erased: true);
        Assert.Equal(InstallScreen.Confirm1, new InstallModel(s).Screen);
    }

    [Fact]
    public void The_confirm_screens_use_the_contents_of_the_chosen_disk()
    {
        var windows = LsblkFixture.Nvme(children: new[] { LsblkFixture.Part("nvme0n1p1", null, "ntfs") });
        var (f, s) = Setup(_ => LsblkFixture.All(LsblkFixture.Stick(), windows));
        using var guard = f;
        var model = new InstallModel(s);

        Assert.Equal(DiskContents.Windows, model.Chosen!.Contents);
    }

    private static InstallModel StartInstall(InstallService s)
    {
        var model = new InstallModel(s);
        model.Handle(NavCommand.Right);
        model.Handle(NavCommand.Select);
        model.Handle(NavCommand.Right);
        model.Handle(NavCommand.Select);
        Assert.Equal(InstallScreen.Progress, model.Screen);
        return model;
    }
}

public class InstallNavigationTests
{
    [Fact]
    public void Without_the_install_the_menu_is_the_four_entries()
    {
        var nav = new LauncherNavigation();

        Assert.Equal(new[] { "status", "updates", "network", "folders", "bluetooth", "sound", "controls", "background", "help", "pin", "diagnostic", "web", "notifications", "restart" }, nav.Menu);
        nav.SetInstallOffered(false);
        nav.SyncFromPath("/settings");
        // Right walks the first row, turns to page 2 and walks its row to the last tile (0.6.26 grid).
        for (var i = 0; i < 10; i++)
        {
            nav.Apply(NavCommand.Right);
        }

        Assert.Equal(LauncherNavigation.WebMenuIndex, nav.MenuIndex);
        Assert.Equal(LauncherNavigation.WebMenuId, nav.MenuFocusId);
    }

    [Fact]
    public void With_the_install_the_menu_has_a_fourth_entry_that_opens_the_page()
    {
        var nav = new LauncherNavigation();
        nav.SetInstallOffered(true);
        nav.SyncFromPath("/settings");
        for (var i = 0; i < 10; i++)
        {
            nav.Apply(NavCommand.Right);
        }

        // Install to this PC sits under Web settings on page 2.
        nav.Apply(NavCommand.Down);
        Assert.Equal(new[] { "status", "updates", "network", "folders", "bluetooth", "sound", "controls", "background", "help", "pin", "diagnostic", "web", "notifications", "restart", "install" }, nav.Menu);
        Assert.Equal(LauncherNavigation.InstallMenuId, nav.MenuFocusId);
        nav.Apply(NavCommand.Select);
        Assert.Equal(LauncherScreen.Install, nav.Screen);
        Assert.Equal("/settings/install", nav.Path);
    }

    [Fact]
    public void Back_from_the_install_returns_to_the_menu_with_the_entry_highlighted()
    {
        var nav = new LauncherNavigation();
        nav.SyncFromPath("/settings/install");

        // No page yet: Back still goes to the menu.
        nav.Apply(NavCommand.Back);

        Assert.Equal(LauncherScreen.Settings, nav.Screen);
        Assert.Equal(LauncherNavigation.InstallMenuId, nav.MenuFocusId);
    }

    [Fact]
    public void A_page_that_asks_to_leave_returns_to_the_menu_and_a_progress_page_does_not()
    {
        using var f = new InstallFixture();
        f.Link("wwn-0x1", "nvme0n1");
        var service = f.Service();
        var nav = new LauncherNavigation { Page = null };
        nav.SyncFromPath("/settings/install");
        var model = new InstallModel(service);
        nav.Page = model;

        nav.Apply(NavCommand.Back);
        Assert.Equal(LauncherScreen.Settings, nav.Screen);

        nav.SyncFromPath("/settings/install");
        nav.Page = StartedModel(service);
        nav.Apply(NavCommand.Back);
        nav.Apply(NavCommand.Select);
        Assert.Equal(LauncherScreen.Install, nav.Screen);
    }

    private static InstallModel StartedModel(InstallService s)
    {
        var model = new InstallModel(s);
        model.Handle(NavCommand.Right);
        model.Handle(NavCommand.Select);
        model.Handle(NavCommand.Right);
        model.Handle(NavCommand.Select);
        return model;
    }

    [Fact]
    public void The_nav_commands_on_the_other_screens_are_unchanged_by_the_new_entry()
    {
        var nav = new LauncherNavigation();
        nav.SyncFromPath("/settings");
        nav.Apply(NavCommand.Select);
        Assert.Equal(LauncherScreen.Status, nav.Screen);
        nav.Apply(NavCommand.Back);
        Assert.Equal(LauncherScreen.Settings, nav.Screen);
        Assert.Equal(0, nav.MenuIndex);
    }
}

public class InstallUiTests : TestContext
{
    private readonly InstallFixture _f = new();
    private LauncherNavigation _nav = null!;
    private FakeNavigationManager _fake = null!;
    private InstallService _service = null!;

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        _f.Dispose();
    }

    private IRenderedComponent<MainLayout> Render<T>(string path, string? lsblk = null, bool register = true)
        where T : IComponent
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddMudServices();
        Services.AddScoped<LauncherNavigation>();
        _f.Link("wwn-0xnvme", "nvme0n1");
        _f.Link("wwn-0xnvme2", "nvme1n1");
        if (lsblk is not null)
        {
            _f.Lsblk = lsblk;
        }

        _service = _f.Service();
        if (register)
        {
            Services.AddSingleton(_service);
        }

        _nav = Services.GetRequiredService<LauncherNavigation>();
        _fake = Services.GetRequiredService<FakeNavigationManager>();
        _fake.NavigateTo(path);
        return RenderComponent<MainLayout>(p => p.Add(
            l => l.Body,
            (RenderFragment)(b =>
            {
                b.OpenComponent<T>(0);
                b.CloseComponent();
            })));
    }

    private static Task Key(IRenderedComponent<MainLayout> layout, string key) =>
        layout.InvokeAsync(() => layout.Instance.OnKey(key, false));

    private static string[] Buttons(IRenderedComponent<MainLayout> layout) =>
        layout.FindAll(".setting-button").Select(b => b.TextContent.Trim()).ToArray();

    private static string Focused(IRenderedComponent<MainLayout> layout) =>
        layout.Find(".setting-button.focused").TextContent.Trim();

    private static string[] SettingsTiles(IRenderedComponent<MainLayout> layout) =>
        layout.FindAll(".settings-tile").Select(b => b.TextContent.Trim()).ToArray();

    private static Task Refresh(IRenderedComponent<MainLayout> layout, InstallModel model) =>
        layout.InvokeAsync(() =>
        {
            model.Refresh();
            return Task.CompletedTask;
        });

    private static string Text(IRenderedComponent<MainLayout> layout) =>
        string.Join(" ", layout.FindAll(".consent-text, .settings-status").Select(p => p.TextContent.Trim()));

    [Fact]
    public async Task Settings_shows_the_fourth_entry_only_when_offered()
    {
        var layout = Render<Settings>("/settings");
        Assert.Equal(new[] { "Status", "Updates", "Network", "Network folders", "Bluetooth", "Sound output", "Controls", "Background" }, SettingsTiles(layout));
        await Key(layout, "PageDown");
        Assert.Equal(new[] { "Help improve Couchbox", "Parental PIN", "Diagnostic mode", "Web settings", "Notifications", "Restart", "Install to this PC" }, SettingsTiles(layout));
    }

    [Fact]
    public async Task Settings_is_the_usual_three_when_not_offered_or_without_the_service()
    {
        var booted = LsblkFixture.All(LsblkFixture.Stick("nvme0n1", "p", tran: "nvme"));
        var layout = Render<Settings>("/settings", booted);
        Assert.Equal(new[] { "Status", "Updates", "Network", "Network folders", "Bluetooth", "Sound output", "Controls", "Background" }, SettingsTiles(layout));
        await Key(layout, "PageDown");
        Assert.Equal(new[] { "Help improve Couchbox", "Parental PIN", "Diagnostic mode", "Web settings", "Notifications", "Restart" }, SettingsTiles(layout));
    }

    [Fact]
    public async Task Settings_opens_install_from_the_fourth_entry_and_back_keeps_it_highlighted()
    {
        var layout = Render<Settings>("/settings");
        for (var i = 0; i < 10; i++)
        {
            await Key(layout, "ArrowRight");
        }

        await Key(layout, "ArrowDown");
        Assert.Equal("Install to this PC", layout.Find(".settings-tile.focused").TextContent.Trim());
        await Key(layout, "Enter");
        Assert.EndsWith("/settings/install", _fake.Uri);

        await Key(layout, "Escape");
        Assert.EndsWith("/settings", _fake.Uri);
        Assert.Equal(LauncherNavigation.InstallMenuId, _nav.MenuFocusId);
        Assert.Equal("Install to this PC", layout.Find(".settings-tile.focused").TextContent.Trim());
    }

    [Fact]
    public void One_disk_shows_the_first_warning_with_cancel_highlighted()
    {
        var layout = Render<SettingsInstall>("/settings/install");

        Assert.Equal("Install to this PC", layout.Find("h2").TextContent.Trim());
        Assert.Equal(
            "Couchbox will be copied onto this disk: QEMU NVMe Ctrl, 17 GB SSD. Everything on this disk will be erased. This cannot be undone.",
            Text(layout));
        Assert.Equal("QEMU NVMe Ctrl, 17 GB SSD", layout.Find(".consent-text b").TextContent);
        Assert.Equal(new[] { "Cancel", "Continue" }, Buttons(layout));
        Assert.Equal("Cancel", Focused(layout));
        Assert.DoesNotContain("/dev", layout.Markup);
        Assert.DoesNotContain("SECRET", layout.Markup);
    }

    [Theory]
    [InlineData("ntfs", "This disk already has Windows on it. Installing Couchbox will erase Windows and everything else on this disk.")]
    [InlineData("ext4", "This disk already has files on it. Installing Couchbox will erase everything on this disk.")]
    public void The_first_warning_names_what_is_on_the_disk(string fstype, string sentence)
    {
        var disk = LsblkFixture.Nvme(children: new[] { LsblkFixture.Part("nvme0n1p1", null, fstype) });
        var layout = Render<SettingsInstall>("/settings/install", LsblkFixture.All(LsblkFixture.Stick(), disk));

        Assert.EndsWith(sentence, Text(layout));
    }

    [Fact]
    public void An_existing_couchbox_disk_gets_its_own_sentence()
    {
        var disk = LsblkFixture.Nvme(children: new[]
        {
            LsblkFixture.Part("nvme0n1p1", null, "vfat", "ESP"),
            LsblkFixture.Part("nvme0n1p2", null, "ext4", "root-a"),
            LsblkFixture.Part("nvme0n1p4", null, "ext4", "data"),
        });
        var layout = Render<SettingsInstall>("/settings/install", LsblkFixture.All(LsblkFixture.Stick(), disk));

        Assert.EndsWith("This disk already has Couchbox on it. Installing again will erase it, including any saved settings on that disk.", Text(layout));
    }

    [Fact]
    public void Several_disks_show_the_picker()
    {
        var layout = Render<SettingsInstall>("/settings/install", LsblkFixture.All(
            LsblkFixture.Stick(), LsblkFixture.Nvme("nvme0n1", model: "First"), LsblkFixture.Nvme("nvme1n1", model: "Second")));

        Assert.Equal("Which disk should Couchbox use?", layout.Find("h2").TextContent.Trim());
        Assert.Equal(new[] { "First, 17 GB SSD", "Second, 17 GB SSD" }, Buttons(layout));
        Assert.Equal("First, 17 GB SSD", Focused(layout));
    }

    [Fact]
    public async Task The_second_confirm_defaults_to_dont_install_and_erase_goes_to_progress()
    {
        var layout = Render<SettingsInstall>("/settings/install");
        await Key(layout, "ArrowRight");
        await Key(layout, "Enter");

        Assert.Equal(
            "This will permanently erase everything on QEMU NVMe Ctrl, 17 GB SSD. This cannot be undone.",
            Text(layout));
        Assert.Equal(new[] { "Don't install", "Erase and install" }, Buttons(layout));
        Assert.Equal("Don't install", Focused(layout));

        await Key(layout, "ArrowRight");
        await Key(layout, "Enter");
        Assert.Equal("Preparing the disk…", Text(layout));
        Assert.Empty(Buttons(layout));
        Assert.True(File.Exists(_f.Paths.RequestFile));

        // No key leaves the progress screen.
        await Key(layout, "Escape");
        await Key(layout, "Enter");
        await Key(layout, "ArrowDown");
        Assert.EndsWith("/settings/install", _fake.Uri);
        Assert.Equal("Preparing the disk…", Text(layout));
    }

    [Fact]
    public async Task Progress_text_the_success_screen_and_failure_copy_render()
    {
        var layout = Render<SettingsInstall>("/settings/install");
        await Key(layout, "ArrowRight");
        await Key(layout, "Enter");
        await Key(layout, "ArrowRight");
        await Key(layout, "Enter");
        var model = (InstallModel)_nav.Page!;

        _f.WriteStatus("copying", 42, erased: true);
        await Refresh(layout, model);
        layout.WaitForAssertion(() => Assert.Equal("Copying Couchbox… 42%", Text(layout)));

        _f.WriteStatus("done", 100, erased: true);
        await Refresh(layout, model);
        layout.WaitForAssertion(() => Assert.Equal("Couchbox is on this computer. Remove the USB stick and press OK to restart.", Text(layout)));
        Assert.Equal(new[] { "OK" }, Buttons(layout));
        Assert.Equal("OK", Focused(layout));

        await Key(layout, "Escape");
        Assert.EndsWith("/settings/install", _fake.Uri);
        await Key(layout, "Enter");
        layout.WaitForAssertion(() => Assert.Equal("Couchbox is on this computer. Restarting…", Text(layout)));
        Assert.True(File.Exists(_f.Paths.RebootRequestFile));
    }

    [Theory]
    [InlineData("ok")]
    [InlineData(null)]
    public async Task The_success_screen_keeps_the_normal_text_when_the_entry_is_ok_or_unknown(string? bootEntry)
    {
        var layout = Render<SettingsInstall>("/settings/install");
        await Key(layout, "ArrowRight");
        await Key(layout, "Enter");
        await Key(layout, "ArrowRight");
        await Key(layout, "Enter");
        var model = (InstallModel)_nav.Page!;

        _f.WriteStatus("done", 100, erased: true, bootEntry: bootEntry);
        await Refresh(layout, model);
        layout.WaitForAssertion(() => Assert.Equal("Couchbox is on this computer. Remove the USB stick and press OK to restart.", Text(layout)));
        Assert.Equal(new[] { "OK" }, Buttons(layout));
    }

    [Fact]
    public async Task The_success_screen_says_so_plainly_when_the_boot_entry_failed_and_ok_still_restarts()
    {
        var layout = Render<SettingsInstall>("/settings/install");
        await Key(layout, "ArrowRight");
        await Key(layout, "Enter");
        await Key(layout, "ArrowRight");
        await Key(layout, "Enter");
        var model = (InstallModel)_nav.Page!;

        _f.WriteStatus("done", 100, erased: true, bootEntry: "failed");
        await Refresh(layout, model);
        layout.WaitForAssertion(() => Assert.Equal(
            InstallText.DoneTitleNoEntry + " " + InstallText.DoneHintNoEntry, Text(layout)));
        Assert.Equal(new[] { "OK" }, Buttons(layout));
        Assert.Equal("OK", Focused(layout));
        Assert.False(File.Exists(_f.Paths.RebootRequestFile));

        await Key(layout, "Enter");
        layout.WaitForAssertion(() => Assert.Equal(InstallText.DoneTitleNoEntry + " Restarting…", Text(layout)));
        Assert.Equal("reboot\n", File.ReadAllText(_f.Paths.RebootRequestFile));
    }

    [Fact]
    public async Task A_failure_screen_ok_returns_to_settings_with_install_highlighted()
    {
        var layout = Render<SettingsInstall>("/settings/install");
        await Key(layout, "ArrowRight");
        await Key(layout, "Enter");
        await Key(layout, "ArrowRight");
        await Key(layout, "Enter");
        var model = (InstallModel)_nav.Page!;

        _f.WriteStatus("failed", erased: true);
        await Refresh(layout, model);
        layout.WaitForAssertion(() => Assert.Equal(
            "The computer's disk was left unfinished. This USB stick still works, and you can try again.",
            Text(layout)));
        Assert.Equal(new[] { "OK" }, Buttons(layout));

        await Key(layout, "Enter");
        Assert.EndsWith("/settings", _fake.Uri);
        Assert.Equal(LauncherNavigation.InstallMenuId, _nav.MenuFocusId);
    }

    [Fact]
    public async Task Cancel_on_the_first_screen_returns_to_settings()
    {
        var layout = Render<SettingsInstall>("/settings/install");
        await Key(layout, "Enter");

        Assert.EndsWith("/settings", _fake.Uri);
        Assert.Equal(LauncherNavigation.InstallMenuId, _nav.MenuFocusId);
        Assert.False(File.Exists(_f.Paths.RequestFile));
    }

    [Fact]
    public void The_page_has_no_scroll_container_and_reuses_the_existing_panel_classes()
    {
        var layout = Render<SettingsInstall>("/settings/install");
        Assert.DoesNotContain("net-scroll", layout.Markup);
        Assert.Contains("settings-panel", layout.Markup);
    }
}

public class InstallRestartTests
{
    private sealed class Probe
    {
        public int Polls;
        public int RequestAfter = 0;
        public bool BootDiskThere = true;
        public bool SystemctlThrows;
        public bool SystemctlFails;
        public int Systemctl;
        public int Direct;
        public int Deleted;
        public int Sleeps;
        public List<string> Log = [];

        public InstallRestart Make(string? disk = "sda") => new(
            disk,
            () => ++Polls > RequestAfter,
            () => Deleted++,
            _ => Sleeps++,
            _ => BootDiskThere,
            () =>
            {
                Systemctl++;
                if (SystemctlThrows)
                {
                    throw new IOException("no systemctl");
                }

                return !SystemctlFails;
            },
            () => Direct++,
            Log.Add);
    }

    [Fact]
    public void With_the_boot_disk_present_systemctl_is_used_and_the_direct_reboot_is_not()
    {
        var p = new Probe();
        Assert.True(p.Make().WaitAndRestart(5));
        Assert.Equal(1, p.Systemctl);
        Assert.Equal(0, p.Direct);
        Assert.Equal(new[] { "couchbox-install: restarting" }, p.Log);
    }

    [Fact]
    public void With_the_stick_gone_the_direct_reboot_is_used_and_systemctl_is_not()
    {
        var p = new Probe { BootDiskThere = false };
        Assert.True(p.Make().WaitAndRestart(5));
        Assert.Equal(0, p.Systemctl);
        Assert.Equal(1, p.Direct);
        Assert.Equal(new[] { "couchbox-install: the USB stick is gone, restarting directly" }, p.Log);
    }

    [Fact]
    public void A_systemctl_that_throws_or_fails_falls_through_to_the_direct_reboot()
    {
        var thrown = new Probe { SystemctlThrows = true };
        Assert.True(thrown.Make().WaitAndRestart(5));
        Assert.Equal(1, thrown.Systemctl);
        Assert.Equal(1, thrown.Direct);

        var failed = new Probe { SystemctlFails = true };
        Assert.True(failed.Make().WaitAndRestart(5));
        Assert.Equal(1, failed.Direct);
    }

    [Fact]
    public void The_request_is_deleted_and_never_read()
    {
        var p = new Probe();
        p.Make().WaitAndRestart(5);
        Assert.Equal(1, p.Deleted);

        using var f = new InstallFixture();
        Directory.CreateDirectory(f.Paths.RunDir);
        File.WriteAllText(f.Paths.RebootRequestFile, "anything at all\n");
        var path = f.Paths.RebootRequestFile;
        var restart = new InstallRestart("sda", () => File.Exists(path), () => File.Delete(path), _ => { }, _ => true, () => true, () => { }, _ => { });
        Assert.True(restart.WaitAndRestart(3));
        Assert.False(File.Exists(path));
    }

    [Fact]
    public void Nothing_happens_while_there_is_no_request()
    {
        var p = new Probe { RequestAfter = int.MaxValue };
        Assert.False(p.Make().WaitAndRestart(10));
        Assert.Equal(10, p.Sleeps);
        Assert.Equal(0, p.Systemctl);
        Assert.Equal(0, p.Direct);
        Assert.Equal(0, p.Deleted);
        Assert.Empty(p.Log);
    }

    [Fact]
    public void The_stick_vanishing_with_no_request_restarts_directly()
    {
        var p = new Probe { RequestAfter = int.MaxValue, BootDiskThere = false };
        Assert.True(p.Make().WaitAndRestart(10));
        Assert.Equal(0, p.Systemctl);
        Assert.Equal(1, p.Direct);
        Assert.Equal(0, p.Deleted);
        Assert.Equal(new[] { "couchbox-install: the USB stick is gone, restarting directly" }, p.Log);
    }

    [Fact]
    public void The_stick_present_with_no_request_does_nothing()
    {
        var p = new Probe { RequestAfter = int.MaxValue };
        Assert.False(p.Make().WaitAndRestart(5));
        Assert.Equal(0, p.Systemctl);
        Assert.Equal(0, p.Direct);
    }

    [Fact]
    public void It_waits_through_the_polls_until_the_request_appears()
    {
        var p = new Probe { RequestAfter = 3 };
        Assert.True(p.Make().WaitAndRestart(10));
        Assert.Equal(3, p.Sleeps);
        Assert.Equal(1, p.Systemctl);
    }

    [Fact]
    public void A_failing_log_never_blocks_the_restart()
    {
        var direct = 0;
        var restart = new InstallRestart("sda", () => true, () => { }, _ => { }, _ => false, () => true, () => direct++, _ => throw new IOException("log"));
        Assert.True(restart.WaitAndRestart(1));
        Assert.Equal(1, direct);
    }

    [Fact]
    public void The_install_uses_the_restart_command_constant()
    {
        Assert.Equal(0x01234567, InstallRestart.LinuxRebootCmdRestart);
    }
}

public class InstallImageTests
{
    private static string Read(string relative) => File.ReadAllText(Path.Combine(CollectorHarness.RepoRoot(), relative));

    [Fact]
    public void The_units_follow_the_update_pattern()
    {
        var path = Read("image/mkosi.extra/etc/systemd/system/couchbox-install.path");
        Assert.Contains("PathExists=/run/couchbox/install-request", path);
        Assert.Contains("Unit=couchbox-install.service", path);

        var service = Read("image/mkosi.extra/etc/systemd/system/couchbox-install.service");
        Assert.Contains("Type=exec", service);
        Assert.DoesNotContain("Type=oneshot", service);
        Assert.Contains("After=var-lib-couchbox.mount", service);
        Assert.Contains("WantsMountsFor=/var/lib/couchbox /boot", service);
        Assert.DoesNotContain("RequiresMountsFor", service);
        Assert.Contains("LimitMEMLOCK=infinity", service);
        Assert.DoesNotContain("TimeoutStartSec", service);
        Assert.Contains("StandardOutput=journal+console", service);
        Assert.Contains("ExecStart=/usr/lib/couchbox/launcher/Couchbox.Launcher --installer run", service);
        Assert.DoesNotContain("ExecStartPre", service);
        Assert.DoesNotContain("User=", service);

        var root = CollectorHarness.RepoRoot();
        Assert.False(File.Exists(Path.Combine(root, "image/mkosi.extra/etc/systemd/system/couchbox-install-reboot.service")));
        Assert.False(File.Exists(Path.Combine(root, "image/mkosi.extra/etc/systemd/system/couchbox-install-reboot.path")));
    }

    [Fact]
    public void Everything_is_enabled_and_the_directory_is_made_at_boot()
    {
        var preset = Read("image/mkosi.extra/usr/lib/systemd/system-preset/80-couchbox.preset");
        Assert.Contains("enable couchbox-install.path", preset);
        Assert.DoesNotContain("couchbox-install-reboot", preset);
        var postinst = Read("image/mkosi.postinst.chroot");
        Assert.Contains("systemctl enable couchbox-install.path", postinst);
        Assert.DoesNotContain("couchbox-install-reboot", postinst);
        Assert.Contains("/usr/lib/couchbox/install-disk", postinst);
        Assert.Contains("bash -n /usr/lib/couchbox/install-disk", postinst);
        // Made executable by the same chmod 755 line as install-disk.
        Assert.Contains("/usr/lib/couchbox/install-disk \\\n  /usr/lib/couchbox/install-bootentry\n", postinst);
        Assert.Contains("bash -n /usr/lib/couchbox/install-bootentry", postinst);
        Assert.Contains("d /run/couchbox-install 0755 root root -", Read("image/mkosi.extra/etc/tmpfiles.d/couchbox.conf"));
    }

    [Fact]
    public void The_helper_is_wired_the_way_the_design_says()
    {
        var script = Read("image/mkosi.extra/usr/lib/couchbox/install-disk");
        Assert.StartsWith("#!/bin/bash", script);
        Assert.Contains("set -euo pipefail", script);
        Assert.Contains("trap cleanup EXIT", script);
        Assert.Contains("bootctl install --esp-path=\"$ESP\" --no-variables", script);
        // The firmware boot entry lives in its own script now.
        Assert.DoesNotContain("efibootmgr", script);
        Assert.Contains("install-bootentry", script);
        Assert.Contains("\"$BOOTENTRY\" \"$dev\" 1", script);
        Assert.Contains("echo \"BOOTENTRY ok\"", script);
        Assert.Contains("mount -o remount,bind,ro", script);
        Assert.Contains("PROGRESS bootsetup", script);
        Assert.Contains("tune2fs -U random -L root-b", script);
        Assert.Contains("/var/log/couchbox-install.log", script);
        Assert.Contains("diagnostics/install.log", script);
        foreach (var step in new[]
        {
            "checks", "partitioning", "formatting", "copy to root-a", "copy to root-b", "boot files", "boot entry",
            "data copy", "finishing",
        })
        {
            Assert.Contains($"log \"step {step}: ok\"", script);
        }

        Assert.Contains("step $STEP: FAILED (rc=", script);
        Assert.Contains("LOG_CAP=60000", script);
        Assert.DoesNotContain("by-id", script);
        Assert.DoesNotContain("SERIAL", script);
        // The data copy still leaves the stick's diagnostics behind.
        Assert.Contains("diagnostics/ is left behind", script);
        // The service only Wants the mounts, so the helper checks them before the erase.
        var erased = script.IndexOf("echo \"ERASED\"", StringComparison.Ordinal);
        Assert.True(erased > 0);
        var dataCheck = script.IndexOf("mountpoint -q /var/lib/couchbox", StringComparison.Ordinal);
        var bootCheck = script.IndexOf("mountpoint -q /boot", StringComparison.Ordinal);
        Assert.True(dataCheck > 0 && dataCheck < erased);
        Assert.True(bootCheck > 0 && bootCheck < erased);
        // Never named by label to pick a device: partitions are found by their sysfs number.
        Assert.DoesNotContain("/dev/disk/by-label", script);
    }
}

/// <summary>The helper's refusals, with every destructive command replaced by a stub that records the call.</summary>
public class InstallDiskRefusalTests
{
    // sda is the stick holding / (its sda2); nvme0n1 is the other disk.
    private static (int Exit, string Output, string Log) Run(
        string target, Action<DiskFixture, Dictionary<string, string>>? arrange = null)
    {
        using var d = new DiskFixture();
        var rootSysfs = d.Disk("sda", string.Empty, 2, "8");
        d.Disk("nvme0n1", "p", 2, "259");
        var bin = Path.Combine(d.Root, "bin");
        Directory.CreateDirectory(bin);
        var log = Path.Combine(d.Root, "calls.log");
        File.WriteAllText(log, string.Empty);
        foreach (var name in new[]
        {
            "wipefs", "sfdisk", "partx", "mkfs.vfat", "mkfs.ext4", "mount", "umount", "dd", "e2fsck", "tune2fs",
            "bootctl", "efibootmgr", "udevadm", "blkid", "cp", "sync",
        })
        {
            File.WriteAllText(Path.Combine(bin, name), $"#!/bin/bash\necho \"{name} $*\" >>\"{log}\"\n");
            File.SetUnixFileMode(Path.Combine(bin, name), UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        // lsblk answers by the column asked for; the test picks the values.
        File.WriteAllText(Path.Combine(bin, "lsblk"), """
            #!/bin/bash
            case "$*" in
              *MOUNTPOINT*) echo "${FAKE_MOUNTS:-}" ;;
              *SIZE*) echo "${FAKE_SIZE:-512110190592}" ;;
              *TYPE*) echo disk ;;
              *TRAN*) echo "${FAKE_TRAN:-nvme}" ;;
              *RM*) echo "${FAKE_RM:-0}" ;;
            esac
            """);
        File.SetUnixFileMode(Path.Combine(bin, "lsblk"), UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);

        var env = new Dictionary<string, string>
        {
            ["PATH"] = bin + ":" + Environment.GetEnvironmentVariable("PATH"),
            ["COUCHBOX_SYS_BLOCK"] = Path.Combine(d.Sysfs, "class/block"),
            ["COUCHBOX_INSTALL_MNT"] = Path.Combine(d.Root, "mnt"),
            ["COUCHBOX_INSTALL_NO_BLOCK_CHECK"] = "1",
        };
        arrange?.Invoke(d, env);
        env["COUCHBOX_ROOT_SYSFS"] = rootSysfs;
        var script = Path.Combine(CollectorHarness.RepoRoot(), "image/mkosi.extra/usr/lib/couchbox/install-disk");
        var (exit, output) = d.Bash(script, string.Empty, env, target);
        return (exit, output, File.ReadAllText(log));
    }

    private static void AssertRefused((int Exit, string Output, string Log) result, string why)
    {
        Assert.Equal(2, result.Exit);
        Assert.Contains("refused", result.Output);
        Assert.Contains(why, result.Output);
        // Nothing destructive, and nothing else either, was run.
        Assert.Equal(string.Empty, result.Log);
    }

    [Fact]
    public void It_refuses_the_disk_that_holds_root()
    {
        AssertRefused(Run("/dev/sda"), "running from");
    }

    [Fact]
    public void It_refuses_a_usb_disk()
    {
        var result = Run("/dev/nvme0n1", (d, env) => env["FAKE_TRAN"] = "usb");
        AssertRefused(result, "USB");
        // A refusal is a line of the install log too, in the same plain format.
        Assert.Contains("step checks: FAILED (rc=2) refused: a USB disk", result.Output);
        Assert.DoesNotContain("BOOTENTRY", result.Output);
    }

    [Fact]
    public void It_refuses_a_removable_disk() =>
        AssertRefused(Run("/dev/nvme0n1", (d, env) => env["FAKE_RM"] = "1"), "removable");

    [Fact]
    public void It_refuses_a_disk_the_kernel_says_is_removable_in_sysfs() =>
        AssertRefused(
            Run("/dev/nvme0n1", (d, env) => File.WriteAllText(Path.Combine(d.Sysfs, "devices/nvme0n1/removable"), "1\n")),
            "removable");

    [Fact]
    public void It_refuses_a_disk_with_something_mounted()
    {
        AssertRefused(Run("/dev/nvme0n1", (d, env) => env["FAKE_MOUNTS"] = "/mnt/data"), "in use");
    }

    [Fact]
    public void It_refuses_a_disk_that_is_too_small()
    {
        AssertRefused(Run("/dev/nvme0n1", (d, env) => env["FAKE_SIZE"] = "4000000000"), "too small");
    }

    [Fact]
    public void It_refuses_a_partition_a_missing_disk_and_an_odd_name()
    {
        AssertRefused(Run("/dev/nvme0n1p2"), "no such disk");
        AssertRefused(Run("/dev/nvme9n1"), "no such disk");
        AssertRefused(Run("nvme0n1"), "device name");
        AssertRefused(Run("/dev/../etc/passwd"), "device name");
    }
}
