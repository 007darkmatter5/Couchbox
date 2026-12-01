using Couchbox.Launcher.Focus;
using Couchbox.Launcher.Settings;
using Xunit;

namespace Couchbox.Tests;

public class UpdateProgressTests
{
    [Fact]
    public void The_bar_follows_bytes_written_and_never_moves_backwards()
    {
        var total = 6_442_450_944L;
        var (early, earlyStage) = UpdateProgress.Measure("download", total / 10, total, "running", 0);
        Assert.Equal("Downloading", earlyStage);
        Assert.InRange(early, 1, 30);

        var (stuckDownload, _) = UpdateProgress.Measure("download", total / 20, total, "running", early);
        Assert.Equal(early, stuckDownload);

        var (installing, installStage) = UpdateProgress.Measure("install", total / 2, total, "running", early);
        Assert.Equal("Installing", installStage);
        Assert.Equal(48, installing);

        var (later, _) = UpdateProgress.Measure("install", total * 9 / 10, total, "running", installing);
        Assert.True(later > installing);
        Assert.True(later < 100);

        var (finishing, finishStage) = UpdateProgress.Measure("finish", total, total, "running", later);
        Assert.Equal("Finishing up", finishStage);
        Assert.InRange(finishing, 97, 99);

        var (still, _) = UpdateProgress.Measure("finish", total, total, "running", finishing);
        Assert.True(still >= finishing);
        Assert.True(still < 100);

        var (done, doneStage) = UpdateProgress.Measure("finish", total, total, "done", still);
        Assert.Equal(100, done);
        Assert.Equal("Ready to restart", doneStage);
    }

    [Fact]
    public void Errors_are_one_plain_sentence()
    {
        Assert.Equal("The update did not finish.", UpdateProgress.FriendlyError("Got 12% of http://example"));
        Assert.Equal("The updater did not start.", UpdateProgress.FriendlyError("The updater did not start."));
        Assert.Equal("The update check did not finish. Try again.", UpdateProgress.FriendlyError("<urlopen error timed out>"));
        Assert.Equal("The update check did not finish. Try again.", UpdateProgress.FriendlyError("The check failed. <urlopen error timed out>"));
    }

    [Fact]
    public void A_second_copy_of_the_same_press_is_ignored_and_a_repeat_is_not()
    {
        var gate = new NavDeduper();
        Assert.True(gate.Accept("Right", fromHost: false, nowMs: 0));
        Assert.False(gate.Accept("Right", fromHost: true, nowMs: 40));
        Assert.True(gate.Accept("Right", fromHost: false, nowMs: 200));
        Assert.True(gate.Accept("Left", fromHost: true, nowMs: 210));
        Assert.True(gate.Accept("Down", fromHost: false, nowMs: 1000));
        Assert.False(gate.Accept("Down", fromHost: true, nowMs: 2000));
        Assert.True(gate.Accept("Down", fromHost: false, nowMs: 3600));
        Assert.True(gate.Accept("Select", fromHost: false, nowMs: 4000));
        Assert.False(gate.Accept("Select", fromHost: true, nowMs: 6000, "keyboard-mouse"));
        Assert.True(gate.Accept("Select", fromHost: true, nowMs: 6100, "gamepad"));
    }
}
