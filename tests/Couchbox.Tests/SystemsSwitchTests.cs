using Couchbox.Launcher.Apps;
using Couchbox.Launcher.Hardware;
using Xunit;

namespace Couchbox.Tests;

/// <summary>A source that can be pointed at another machine, to see a hardware change.</summary>
public sealed class SwappableSource(string fixture) : IHardwareSource
{
    public string Fixture { get; set; } = fixture;

    private FixtureHardwareSource Now => new(HwFx.Dir(Fixture));

    public string? Board() => Now.Board();

    public string? ReadCpuInfo() => Now.ReadCpuInfo();

    public string? ReadLscpu() => Now.ReadLscpu();

    public string? ReadMeminfo() => Now.ReadMeminfo();

    public string? ReadLspci() => Now.ReadLspci();

    public Task<string?> VulkanSummaryAsync(CancellationToken ct) => Now.VulkanSummaryAsync(ct);

    public Task<string?> VulkanFullAsync(CancellationToken ct) => Now.VulkanFullAsync(ct);

    public Task<string?> DrawTestAsync(CancellationToken ct) => Now.DrawTestAsync(ct);

    public Task<int?> ScoreAsync(CancellationToken ct) => Now.ScoreAsync(ct);
}

public abstract class SwitchesBase : SoundComboBase
{
    protected static readonly GameSystem Nes = new("nes", "NES", [".nes"], "fceumm_libretro.so");
    protected static readonly GameSystem Snes = new("snes", "SNES", [".sfc", ".smc"], "snes9x_libretro.so");
    protected static readonly GameSystem Arcade = new("arcade", "Arcade", [], "mame2010_libretro.so");

    protected SwappableSource Source { get; } = new("geekom");

    protected HardwareStore HwStore => new(new HardwarePaths { StateDir = Path.Combine(Tmp.FullName, "hw") });

    protected HardwareService NewHardware() => new(HwStore, Source, log: _ => { });

    protected SystemSwitches NewSwitches(HardwareService? hw = null) =>
        new(() => [Nes, Snes, Arcade], hw ?? NewHardware(), HwFx.Needs, new SystemSwitchStore(Games));

    protected async Task<SystemSwitches> Detected(string fixture)
    {
        Source.Fixture = fixture;
        var hw = NewHardware();
        await hw.RunAsync();
        return NewSwitches(hw);
    }

    protected static string State(SystemSwitches s) => string.Join(" ", s.Rows().Select(r => $"{r.Id}:{r.Tag}:{(r.On ? "on" : "off")}"));
}

public class SystemSwitchTests : SwitchesBase
{
    [Fact]
    public async Task On_a_fresh_GEEKOM_like_box_every_system_starts_on()
    {
        var s = await Detected("geekom");
        Assert.Equal("nes:Works:on snes:Works:on arcade:Works:on", State(s));
    }

    [Fact]
    public async Task On_a_fresh_Pi_4_Works_starts_on_and_Cautioned_starts_off()
    {
        var s = await Detected("pi4");
        Assert.Equal("nes:Works:on snes:Cautioned:off arcade:Cautioned:off", State(s));
        Assert.All(s.Rows(), r => Assert.False(r.Manual));
    }

    [Fact]
    public async Task A_Wont_work_system_starts_off_too()
    {
        var needs = HwFx.Parse("""{"version":1,"systems":{"nes":{"works":{"minScore":99999}},"snes":{"works":{"minScore":99999}},"arcade":{"works":{"minScore":99999}}}}""");
        var hw = NewHardware();
        await hw.RunAsync();
        var s = new SystemSwitches(() => [Nes, Snes, Arcade], hw, () => needs, new SystemSwitchStore(Games));
        Assert.Equal("nes:WontWork:off snes:WontWork:off arcade:WontWork:off", State(s));
    }

    [Fact]
    public void Before_any_detection_the_rows_say_Checking_and_nothing_is_hidden()
    {
        var s = NewSwitches();
        Assert.All(s.Rows(), r => Assert.Equal((SystemTag.Checking, true), (r.Tag, r.On)));
        Assert.Equal("Checking this box…", s.Rows()[0].Rating.Reason);
        Assert.Empty(s.OffIds());
    }

    [Fact]
    public async Task A_switch_set_by_hand_wins_over_the_tag_and_survives_a_new_visit_and_a_restart()
    {
        var s = await Detected("pi4");
        Assert.True(s.Set("snes", true));
        Assert.True(s.Set("nes", false));
        Assert.Equal("nes:Works:off snes:Cautioned:on arcade:Cautioned:off", State(s));
        Assert.Equal([true, false], s.Rows().Where(r => r.Manual).Select(r => r.On).OrderDescending());

        // A restart: a new service reads the same saved files.
        var again = NewSwitches();
        Assert.Equal("nes:Works:off snes:Cautioned:on arcade:Cautioned:off", State(again));
        Assert.True(File.Exists(Games.SystemsFile));
        Assert.DoesNotContain("Cautioned", File.ReadAllText(Games.SystemsFile));
    }

    [Fact]
    public async Task Check_this_box_again_changes_only_the_tag_and_reason_never_a_manual_switch()
    {
        var s = await Detected("pi4");
        s.Set("snes", true);
        s.Set("nes", false);
        var reasonBefore = s.Rows().First(r => r.Id == "arcade").Rating.Reason;

        Source.Fixture = "pi4";
        await s.Hardware.RunAsync();
        Assert.Equal("nes:Works:off snes:Cautioned:on arcade:Cautioned:off", State(s));
        Assert.Equal(reasonBefore, s.Rows().First(r => r.Id == "arcade").Rating.Reason);
    }

    [Fact]
    public async Task A_hardware_change_keeps_every_manual_switch_and_moves_the_rest_to_the_default_for_the_new_tag()
    {
        var s = await Detected("pi4");
        s.Set("snes", true);   // Cautioned on the Pi 4, on by hand
        s.Set("nes", false);   // Works on the Pi 4, off by hand
        Assert.Equal("nes:Works:off snes:Cautioned:on arcade:Cautioned:off", State(s));

        // The box is swapped for a GEEKOM-like one: everything is Works now.
        Source.Fixture = "geekom";
        await s.Hardware.RunAsync();
        Assert.Equal("nes:Works:off snes:Works:on arcade:Works:on", State(s));
        Assert.Equal(["nes", "snes"], s.Rows().Where(r => r.Manual).Select(r => r.Id));

        // And back to the weaker one: arcade (no switch of its own) follows its new tag; the hand switches stay.
        Source.Fixture = "pi4";
        await s.Hardware.RunAsync();
        Assert.Equal("nes:Works:off snes:Cautioned:on arcade:Cautioned:off", State(s));
    }

    [Fact]
    public async Task A_switch_by_hand_to_the_same_value_as_the_default_is_still_a_choice_that_wins_later()
    {
        var s = await Detected("pi4");
        s.Set("nes", true);   // the same as the default today
        Source.Fixture = "pi4";
        var needs = HwFx.Parse("""{"version":1,"systems":{"nes":{"works":{"minScore":99999}},"snes":{"works":{"minScore":1}},"arcade":{"works":{"minScore":1}}}}""");
        var changed = new SystemSwitches(() => [Nes, Snes, Arcade], s.Hardware, () => needs, new SystemSwitchStore(Games));
        Assert.Equal("nes:WontWork:on snes:Works:on arcade:Works:on", State(changed));
    }

    [Fact]
    public async Task A_box_updated_from_0_6_44_has_no_switch_file_and_gets_the_defaults_for_its_tags()
    {
        // 0.6.44 left a Retro Games config folder with other settings, and no systems.json.
        Directory.CreateDirectory(Games.ConfigDir);
        File.WriteAllText(Games.LeaveFile, "{\"choice\":\"start-select\"}");
        File.WriteAllText(Games.ViewFile, "{\"view\":\"list\"}");
        Assert.False(File.Exists(Games.SystemsFile));

        // A GEEKOM-like box: everything it plays is Works, so nothing disappears.
        var geekom = await Detected("geekom");
        Assert.Equal("nes:Works:on snes:Works:on arcade:Works:on", State(geekom));

        // A Pi 4: Works systems on, Cautioned systems off (documented in the release notes).
        var pi = await Detected("pi4");
        Assert.Equal("nes:Works:on snes:Cautioned:off arcade:Cautioned:off", State(pi));
        Assert.False(File.Exists(Games.SystemsFile));
    }

    [Fact]
    public void A_broken_or_oversized_switch_file_means_no_switches()
    {
        Directory.CreateDirectory(Games.ConfigDir);
        var store = new SystemSwitchStore(Games);
        File.WriteAllText(Games.SystemsFile, "{ nope");
        Assert.Empty(store.Load());
        File.WriteAllText(Games.SystemsFile, new string(' ', 5000));
        Assert.Empty(store.Load());
        File.WriteAllText(Games.SystemsFile, "{\"switches\":{\"nes\":false,\"x y\":true,\"snes\":\"yes\"}}");
        Assert.Equal(new Dictionary<string, bool> { ["nes"] = false }, store.Load());
    }

    [Fact]
    public async Task A_switch_that_cannot_be_saved_is_not_changed()
    {
        var s = await Detected("pi4");
        Directory.CreateDirectory(Games.ConfigDir);
        Directory.CreateDirectory(Games.SystemsFile);   // a folder where the file should be
        Assert.False(s.Set("snes", true));
        Assert.False(s.Rows().First(r => r.Id == "snes").On);
    }

    [Fact]
    public async Task A_system_this_class_does_not_know_is_on_and_the_summary_counts_the_ones_on()
    {
        var s = await Detected("pi4");
        Assert.True(s.IsOn("n64"));
        Assert.Equal("1 of 3 on", s.Summary());
        s.Set("arcade", true);
        Assert.Equal("2 of 3 on", s.Summary());
    }
}
