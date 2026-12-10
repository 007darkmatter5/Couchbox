using Couchbox.Launcher.Apps;
using Xunit;

namespace Couchbox.Tests;

/// <summary>The emulator's log reaches the journal only while Diagnostic mode is on, filtered and with paths cut.</summary>
public class GameLogTests
{
    [Theory]
    [InlineData("[INFO] Loading /roms/Secret Title.nes")]
    [InlineData("some other line")]
    [InlineData("")]
    public void Lines_that_are_not_about_sound_video_warnings_or_errors_are_dropped(string line) => Assert.Null(GameLog.Keep(line));

    [Theory]
    [InlineData("[ALSA]")]
    [InlineData("[Audio]")]
    [InlineData("[GL]")]
    [InlineData("[EGL]")]
    [InlineData("[Video]")]
    [InlineData("[Wayland]")]
    [InlineData("[Vulkan]")]
    [InlineData("[udev]")]
    public void The_setup_tags_are_kept(string tag) => Assert.Equal($"[INFO] {tag} ok", GameLog.Keep($"[INFO] {tag} ok"));

    [Fact]
    public void Warnings_and_errors_are_kept_only_at_the_start_of_the_line()
    {
        Assert.NotNull(GameLog.Keep("[WARN] something"));
        Assert.NotNull(GameLog.Keep("[ERROR] something"));
        Assert.Null(GameLog.Keep("[INFO] [WARN] something"));
    }

    [Fact]
    public void Quoted_names_and_paths_are_cut_but_alsa_device_names_stay()
    {
        Assert.Equal("[ERROR] Could not open \"…\"", GameLog.Keep("[ERROR] Could not open \"Secret Title (USA).nes\""));
        Assert.Equal("[INFO] [Video] Loaded …", GameLog.Keep("[INFO] [Video] Loaded /roms/Secret/Title.nes"));
        Assert.Equal("[ALSA] Using device \"plughw:CARD=Intel,DEV=0\"", GameLog.Keep("[ALSA] Using device \"plughw:CARD=Intel,DEV=0\""));
        Assert.Equal("[ALSA] Using \"hw:0\" and \"sysdefault:1\"", GameLog.Keep("[ALSA] Using \"hw:0\" and \"sysdefault:1\""));
    }

    [Fact]
    public void A_line_is_cut_at_300_characters()
    {
        var kept = GameLog.Keep("[WARN] " + new string('x', 500));
        Assert.Equal(300, kept!.Length);
    }

    private static List<string> Run(FlatpakGameRunner runner, string[] args, string script)
    {
        var game = runner.Start("/bin/sh", ["-c", script, .. args], new Dictionary<string, string>());
        Assert.NotNull(game);
        Assert.True(game.Exited.Wait(5000));
        Thread.Sleep(500);
        return [];
    }

    private const string Script = "echo '[INFO] noise /roms/Secret.nes'; echo '[ALSA] Using \"plughw:0\" for \"Secret.nes\" at /dev/snd/x'; echo '[ERROR] bad' >&2; echo '[Audio] done'";

    [Fact]
    public void With_Diagnostic_mode_on_the_kept_lines_are_logged_with_the_prefix()
    {
        var lines = new List<string>();
        var runner = new FlatpakGameRunner(log: l => { lock (lines) { lines.Add(l); } });
        Run(runner, ["--verbose"], Script);
        lock (lines)
        {
            Assert.Equal(3, lines.Count);
            Assert.Contains("couchbox-games: retroarch: [ALSA] Using \"plughw:0\" for \"…\" at …", lines);
            Assert.Contains("couchbox-games: retroarch: [ERROR] bad", lines);
            Assert.Contains("couchbox-games: retroarch: [Audio] done", lines);
        }
    }

    [Fact]
    public void With_Diagnostic_mode_off_nothing_is_logged()
    {
        var lines = new List<string>();
        var runner = new FlatpakGameRunner(log: l => { lock (lines) { lines.Add(l); } });
        Run(runner, [], Script);
        lock (lines)
        {
            Assert.Empty(lines);
        }
    }

    [Fact]
    public void At_most_200_lines_are_logged_per_game()
    {
        var lines = new List<string>();
        var runner = new FlatpakGameRunner(log: l => { lock (lines) { lines.Add(l); } });
        Run(runner, ["--verbose"], "i=0; while [ $i -lt 400 ]; do echo \"[Audio] line $i\"; i=$((i+1)); done");
        lock (lines)
        {
            Assert.Equal(GameLog.MaxLines, lines.Count);
        }
    }

    [Fact]
    public void The_sound_test_runner_keeps_its_stderr()
    {
        var runner = new FlatpakGameRunner(keepErrors: true);
        var game = runner.Start("/bin/sh", ["-c", "echo '[ERROR] no card' >&2"], new Dictionary<string, string>());
        Assert.NotNull(game);
        Assert.True(game.Exited.Wait(5000));
        for (var i = 0; i < 100 && !game.ErrorText.Contains("no card", StringComparison.Ordinal); i++)
        {
            Thread.Sleep(10);
        }

        Assert.Contains("[ERROR] no card", game.ErrorText);
    }
}
