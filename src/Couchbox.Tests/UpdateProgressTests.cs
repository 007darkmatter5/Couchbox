using Couchbox.Launcher.Focus;
using Couchbox.Launcher.Settings;
using Xunit;

namespace Couchbox.Tests;

public class UpdateProgressTests
{
    [Fact]
    public void Download_fills_most_of_the_bar_and_never_moves_backwards()
    {
        var (first, stage) = UpdateProgress.Measure("Got 78% of the file, 17s left at 33.6M/s", "running", 0);
        Assert.Equal("Downloading", stage);
        Assert.Equal(66, first);
        var (earlier, _) = UpdateProgress.Measure("Got 40% of the file", "running", first);
        Assert.Equal(first, earlier);
        var (installing, installStage) = UpdateProgress.Measure(
            "Got 100% of the file\nWriting the partition",
            "running",
            earlier);
        Assert.Equal("Installing", installStage);
        Assert.True(installing >= 88);
        var (done, doneStage) = UpdateProgress.Measure("installed", "done", installing);
        Assert.Equal(100, done);
        Assert.Equal("Ready to restart", doneStage);
    }

    [Fact]
    public void Errors_are_one_plain_sentence()
    {
        Assert.Equal("The update did not finish.", UpdateProgress.FriendlyError("Got 12% of http://example"));
        Assert.Equal("The updater did not start.", UpdateProgress.FriendlyError("The updater did not start."));
    }

    [Fact]
    public void A_second_copy_of_the_same_press_is_ignored_and_a_repeat_is_not()
    {
        var gate = new NavDeduper();
        Assert.True(gate.Accept("Right", fromHost: false, nowMs: 0));
        Assert.False(gate.Accept("Right", fromHost: true, nowMs: 40));
        Assert.True(gate.Accept("Right", fromHost: false, nowMs: 200));
        Assert.True(gate.Accept("Left", fromHost: true, nowMs: 210));
    }
}
