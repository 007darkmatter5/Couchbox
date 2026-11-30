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
            var system = File.ReadAllText(Path.Combine(root, "data", "retroarch", "systems", "snes.cfg"));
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
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    private static string NewRoot() => Path.Combine(Path.GetTempPath(), "couchbox-ra-" + Guid.NewGuid().ToString("N"));

    private static LibraryGame Game(string system, string title, string path, bool bios = false) =>
        new(system + "-id", system, title, title.ToLowerInvariant(), "USA", 1995, 1, null, "filename", bios,
            [new LibraryRom(path, "primary", 4, "stamp", null, null, null)]);
}
