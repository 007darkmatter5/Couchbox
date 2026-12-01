using Couchbox.Games;
using Xunit;

namespace Couchbox.Tests;

public class RetroArchPlanTests
{
    [Fact]
    public void A_ready_snes_game_gets_a_hidden_menu_and_vulkan_on_a_real_gpu()
    {
        var root = NewRoot();
        try
        {
            var rom = Path.Combine(root, "library", "snes", "quest.sfc");
            Directory.CreateDirectory(Path.GetDirectoryName(rom)!);
            File.WriteAllText(rom, "rom");
            var core = Path.Combine(root, "cores", "snes9x_libretro.so");
            Directory.CreateDirectory(Path.GetDirectoryName(core)!);
            File.WriteAllBytes(core, [1, 2, 3, 4]);
            var retroarch = Path.Combine(root, "retroarch");
            File.WriteAllText(retroarch, "bin");
            var game = Game("snes", "Quest", "snes/quest.sfc");
            var plan = RetroArchPlan.Create(
                game,
                new GameSystem("snes", "Super Nintendo", "Snes9x", "1", ["sfc"], [], [], false),
                Path.Combine(root, "library"),
                Path.Combine(root, "data"),
                lite: false,
                retroarch,
                [Path.Combine(root, "cores")],
                Path.Combine(root, "autoconfig"));

            Assert.True(plan.CanPlay);
            Assert.False(plan.ResumeAvailable);
            Assert.Equal("SAVE_STATE\nQUIT\n", plan.QuitCommands);
            Assert.Contains("-L", plan.Arguments);
            Assert.Contains(core, plan.Arguments);
            Assert.Contains(rom, plan.Arguments);
            var cfg = File.ReadAllText(Path.Combine(root, "data", "retroarch", "couchbox.cfg"));
            Assert.Contains("video_driver = \"vulkan\"", cfg);
            Assert.Contains("input_menu_toggle_btn = \"nul\"", cfg);
            Assert.Contains("input_menu_toggle_gamepad_combo = \"0\"", cfg);
            Assert.Contains("input_autodetect_enable = \"true\"", cfg);
            Assert.Contains("stdin_cmd_enable = \"true\"", cfg);
            Assert.Contains("network_cmd_enable = \"true\"", cfg);
            Assert.Contains("network_cmd_port = \"55355\"", cfg);
            Assert.Contains("quit_press_twice = \"false\"", cfg);
            Assert.Contains("core_info_savestate_bypass = \"true\"", cfg);
            var system = File.ReadAllText(Path.Combine(root, "data", "retroarch", "systems", "snes.cfg"));
            Assert.Contains("savestate_directory = \"" + plan.StateDirectory + "\"", system);
            Assert.Contains("savestate_auto_load = \"false\"", system);
            Assert.DoesNotContain("ResolutionScale", system);
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public void PlayStation_asks_for_twice_the_resolution_and_a_missing_bios_blocks_play()
    {
        var root = NewRoot();
        try
        {
            var blocked = RetroArchPlan.Create(
                Game("psx", "Saga", "psx/saga.cue", bios: true),
                new GameSystem("psx", "PlayStation", "SwanStation", "1", ["cue"], [], ["scph5501.bin"], false),
                root, root, false, "retroarch", [], root);
            Assert.False(blocked.CanPlay);
            Assert.Equal(RetroArchPlan.BiosSentence, blocked.Reason);

            var rom = Path.Combine(root, "library", "psx", "saga.cue");
            Directory.CreateDirectory(Path.GetDirectoryName(rom)!);
            File.WriteAllText(rom, "cue");
            var coreDir = Path.Combine(root, "cores");
            Directory.CreateDirectory(coreDir);
            File.WriteAllBytes(Path.Combine(coreDir, "swanstation_libretro.so"), [9]);
            File.WriteAllText(Path.Combine(root, "retroarch"), "bin");
            var plan = RetroArchPlan.Create(
                Game("psx", "Saga", "psx/saga.cue"),
                new GameSystem("psx", "PlayStation", "SwanStation", "1", ["cue"], [], [], false),
                Path.Combine(root, "library"),
                Path.Combine(root, "data"),
                lite: true,
                Path.Combine(root, "retroarch"),
                [coreDir],
                root);
            Assert.False(plan.CanPlay);
            Assert.Equal(RetroArchPlan.LiteSentence, plan.Reason);

            plan = RetroArchPlan.Create(
                Game("psx", "Saga", "psx/saga.cue"),
                new GameSystem("psx", "PlayStation", "SwanStation", "1", ["cue"], [], [], false),
                Path.Combine(root, "library"),
                Path.Combine(root, "data"),
                lite: false,
                Path.Combine(root, "retroarch"),
                [coreDir],
                root);
            Assert.True(plan.CanPlay);
            var system = File.ReadAllText(Path.Combine(root, "data", "retroarch", "systems", "psx.cfg"));
            Assert.Contains("swanstation_GPU_ResolutionScale = \"2\"", system);
            File.WriteAllText(Path.Combine(plan.StateDirectory, "saga.state"), "state");
            plan = RetroArchPlan.Create(
                Game("psx", "Saga", "psx/saga.cue"),
                new GameSystem("psx", "PlayStation", "SwanStation", "1", ["cue"], [], [], false),
                Path.Combine(root, "library"),
                Path.Combine(root, "data"),
                lite: false,
                Path.Combine(root, "retroarch"),
                [coreDir],
                root);
            Assert.True(plan.ResumeAvailable);
            Assert.Equal("LOAD_STATE\n", plan.LoadCommands);
            Assert.Contains("-S", plan.Arguments);
            Assert.Contains(RetroArchPlan.StateFile(plan.StateDirectory), plan.Arguments);
            Assert.DoesNotContain("-e", plan.Arguments);
            Assert.True(File.Exists(Path.Combine(plan.StateDirectory, "couchbox.state")));
            system = File.ReadAllText(Path.Combine(root, "data", "retroarch", "systems", "psx.cfg"));
            Assert.Contains("savestate_auto_load = \"false\"", system);
            Assert.Contains("savestate_auto_save = \"true\"", system);
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public async Task A_state_file_counts_once_its_size_stops_changing()
    {
        var dir = Path.Combine(Path.GetTempPath(), "couchbox-state-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var path = Path.Combine(dir, "spin.state");
            var wait = RetroArchPlan.WaitForSettledState(dir, RetroArchPlan.StateSnapshot.Missing, TimeSpan.FromSeconds(3), TimeSpan.FromMilliseconds(300));
            await Task.Delay(80);
            await File.WriteAllTextAsync(path, "aa");
            await Task.Delay(50);
            await File.WriteAllTextAsync(path, "aaaa");
            Assert.True(await wait);
            var written = File.GetLastWriteTimeUtc(path);
            var snap = new RetroArchPlan.StateSnapshot(path, 4, written);
            Assert.False(RetroArchPlan.StateSettled(snap, snap, RetroArchPlan.StateSnapshot.Missing, TimeSpan.FromMilliseconds(400), TimeSpan.FromMilliseconds(100)));
            Assert.True(RetroArchPlan.StateSettled(snap, snap, RetroArchPlan.StateSnapshot.Missing, TimeSpan.FromMilliseconds(400), TimeSpan.FromMilliseconds(400)));
            Assert.False(RetroArchPlan.StateSettled(snap, snap, snap, TimeSpan.FromMilliseconds(300), TimeSpan.FromSeconds(1)));

            var again = RetroArchPlan.WaitForSettledState(dir, RetroArchPlan.CaptureState(dir), TimeSpan.FromSeconds(2), TimeSpan.FromMilliseconds(200));
            await Task.Delay(500);
            Assert.False(again.IsCompleted);
            await File.WriteAllTextAsync(path, "rewritten state");
            Assert.True(await again);
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Theory]
    [InlineData("[INFO] [Environ]: SET_INPUT_DESCRIPTORS.", true)]
    [InlineData("[INFO] [Content]: Loading content file: \"nestest.nes\".", true)]
    [InlineData("[INFO] [State]: Loading state \"couchbox.state\", 12 bytes.", false)]
    [InlineData(null, false)]
    public void A_core_log_line_means_the_game_can_take_a_state(string? line, bool ready) =>
        Assert.Equal(ready, RetroArchPlan.CoreReadyLine(line));

    [Theory]
    [InlineData("[INFO] [State]: Loading state \"couchbox.state\", 12 bytes.", true)]
    [InlineData("Loaded state from slot #0.", true)]
    [InlineData("[INFO] [Content]: Loading content file.", false)]
    public void A_state_log_line_means_the_save_was_read(string line, bool loaded) =>
        Assert.Equal(loaded, RetroArchPlan.StateLoadedLine(line));

    [Fact]
    public void A_hash_named_state_is_copied_to_the_one_resume_loads()
    {
        var dir = Path.Combine(Path.GetTempPath(), "couchbox-unify-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            File.WriteAllText(Path.Combine(dir, "5b608f023b41399c34dfc6c847d8af084e0f7aeb.state"), "progress");
            var path = RetroArchPlan.UnifyState(dir);
            Assert.Equal(RetroArchPlan.StateFile(dir), path);
            Assert.Equal("progress", File.ReadAllText(path));
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    private static string NewRoot() => Path.Combine(Path.GetTempPath(), "couchbox-ra-" + Guid.NewGuid().ToString("N"));

    private static LibraryGame Game(string system, string title, string path, bool bios = false) =>
        new(system + "-id", system, title, title.ToLowerInvariant(), "USA", 1995, 1, null, "filename", bios,
            [new LibraryRom(path, "primary", 4, "stamp", null, null, null)]);
}
