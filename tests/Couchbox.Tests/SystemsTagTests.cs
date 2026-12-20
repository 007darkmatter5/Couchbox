using Couchbox.Launcher.Apps;
using Couchbox.Launcher.Hardware;
using Xunit;

namespace Couchbox.Tests;

public class SystemTagRuleTests
{
    private static readonly string[] Ids = ["nes", "snes", "arcade"];

    private static async Task<Dictionary<string, SystemRating>> Rate(string fixture, SystemNeeds? needs = null)
    {
        var p = await HwFx.Detect(fixture);
        needs ??= HwFx.Needs();
        return Ids.ToDictionary(id => id, id => needs.Rate(id, id.ToUpperInvariant(), p));
    }

    [Fact]
    public async Task The_GEEKOM_like_profile_tags_every_system_Works_with_no_resolution_because_it_does_not_apply()
    {
        var r = await Rate("geekom");
        Assert.All(r.Values, x => Assert.Equal((SystemTag.Works, "Works", (string?)null), (x.Tag, x.TagText, x.Resolution)));
        Assert.Equal("Runs well on this box.", r["snes"].Reason);
    }

    [Fact]
    public async Task The_ASRock_profile_without_the_NVIDIA_driver_is_tagged_by_the_Intel_UHD_730()
    {
        var p = await HwFx.Detect("asrock");
        Assert.Equal("basic", HwFx.Needs().TierFor(p.Gpu));
        var r = await Rate("asrock");
        Assert.All(r.Values, x => Assert.Equal(SystemTag.Works, x.Tag));
    }

    [Fact]
    public async Task The_Pi_5_runs_NES_and_SNES_but_arcade_is_Cautioned()
    {
        var r = await Rate("pi5");
        Assert.Equal([SystemTag.Works, SystemTag.Works, SystemTag.Cautioned], Ids.Select(i => r[i].Tag));
        Assert.Equal("Some games may slow down: the processor is below the recommended speed.", r["arcade"].Reason);
    }

    [Fact]
    public async Task The_Pi_4_runs_NES_and_is_Cautioned_for_SNES_and_arcade()
    {
        var r = await Rate("pi4");
        Assert.Equal([SystemTag.Works, SystemTag.Cautioned, SystemTag.Cautioned], Ids.Select(i => r[i].Tag));
        Assert.Equal("basic", HwFx.Needs().TierFor((await HwFx.Detect("pi4")).Gpu));
    }

    [Fact]
    public async Task The_graphics_tiers_come_from_the_data_file_rules()
    {
        var needs = HwFx.Needs();
        Assert.Equal("good", needs.TierFor((await HwFx.Detect("geekom")).Gpu));
        Assert.Equal("basic", needs.TierFor((await HwFx.Detect("asrock")).Gpu));
        Assert.Equal("basic", needs.TierFor((await HwFx.Detect("pi5")).Gpu));
        // No working Vulkan is the lowest tier, whatever the PCI list says.
        Assert.Equal("none", needs.TierFor((await HwFx.Detect("no-vulkan")).Gpu));
        Assert.Equal("none", needs.TierFor((await HwFx.Detect("software-only")).Gpu));
        var discrete = (await HwFx.Detect("geekom")).Gpu with { VulkanDeviceType = "PHYSICAL_DEVICE_TYPE_DISCRETE_GPU", DeviceId = "2503", VendorId = "10de" };
        Assert.Equal("strong", needs.TierFor(discrete));
    }

    [Fact]
    public async Task Systems_that_need_no_graphics_still_work_on_a_box_without_Vulkan()
    {
        var r = await Rate("no-vulkan");
        Assert.All(r.Values, x => Assert.Equal(SystemTag.Works, x.Tag));
    }

    [Fact]
    public async Task A_speed_test_that_gave_no_number_is_Cautioned_with_a_plain_reason()
    {
        var r = await Rate("no-tools");
        Assert.All(r.Values, x => Assert.Equal((SystemTag.Cautioned, "Couldn't measure the processor, so some games may slow down."), (x.Tag, x.Reason)));
    }

    [Fact]
    public void With_no_detection_result_the_tag_is_Checking_and_an_unlisted_system_is_Not_rated()
    {
        var needs = HwFx.Needs();
        Assert.Equal(SystemTag.Checking, needs.Rate("nes", "NES", null).Tag);
        Assert.Equal("Checking…", needs.Rate("nes", "NES", null).TagText);
        var p = HwFx.Detect("geekom").GetAwaiter().GetResult();
        Assert.Equal(SystemTag.NotRated, needs.Rate("someday", "Someday", p).Tag);
    }

    [Fact]
    public void Works_systems_start_on_Cautioned_and_Wont_work_start_off_and_unknown_states_start_on()
    {
        Assert.True(SystemTag.Works.DefaultOn());
        Assert.False(SystemTag.Cautioned.DefaultOn());
        Assert.False(SystemTag.WontWork.DefaultOn());
        Assert.True(SystemTag.Checking.DefaultOn());
        Assert.True(SystemTag.NotRated.DefaultOn());
    }

    // The format has to hold the later rows (Nintendo 64 and GameCube): Vulkan, resolution per graphics tier, per-system reasons.
    private const string LaterRows = """
        {
          "version": 1,
          "graphics": [
            { "tier": "strong", "deviceTypeContains": "DISCRETE" },
            { "tier": "good", "deviceIds": ["8086:7d51"] }
          ],
          "reasons": {
            "cautionedScore": "Some games may slow down: the processor is below the recommended speed.",
            "cautionedGraphics": "Some games may slow down: the graphics are below the recommended level.",
            "wontScore": "Processor and graphics are too slow.",
            "wontVulkan": "Needs Vulkan graphics, which this box doesn't have."
          },
          "systems": {
            "n64": {
              "needsVulkan": true,
              "works": { "minScore": 2000, "minGraphics": "basic" },
              "cautioned": { "minScore": 700, "minGraphics": "basic" },
              "resolution": { "basic": "1x", "good": "2x", "strong": "4x" }
            },
            "gamecube": {
              "needsVulkan": true,
              "works": { "minScore": 3000, "minGraphics": "good" },
              "cautioned": { "minScore": 1500, "minGraphics": "basic" },
              "resolution": { "good": "2x", "strong": "4x" },
              "reasons": { "cautionedGraphics": "Built-in graphics only, so use 1x to 2x." }
            }
          }
        }
        """;

    [Fact]
    public async Task The_data_file_format_holds_the_later_N64_and_GameCube_rows_with_resolutions_and_Vulkan()
    {
        var needs = HwFx.Parse(LaterRows);
        async Task<(string, string)> Row(string fixture, string id)
        {
            var r = needs.Rate(id, id, await HwFx.Detect(fixture));
            return (r.TagText, r.Reason);
        }

        Assert.Equal(("Works, 2x", "Runs well on this box."), await Row("geekom", "n64"));
        Assert.Equal("Works, 2x", (await Row("geekom", "gamecube")).Item1);
        Assert.Equal("Works, 1x", (await Row("asrock", "n64")).Item1);
        Assert.Equal(("Cautioned", "Built-in graphics only, so use 1x to 2x."), await Row("asrock", "gamecube"));
        Assert.Equal("Cautioned", (await Row("pi5", "n64")).Item1);
        Assert.Equal(("Won't work", "Processor and graphics are too slow."), await Row("pi5", "gamecube"));
        Assert.Equal(("Won't work", "Needs Vulkan graphics, which this box doesn't have."), await Row("no-vulkan", "n64"));
        Assert.Equal(("Won't work", "Needs Vulkan graphics, which this box doesn't have."), await Row("software-only", "gamecube"));
        // A strong card gets the biggest suggestion.
        var strong = (await HwFx.Detect("geekom")) with { Gpu = (await HwFx.Detect("geekom")).Gpu with { VulkanDeviceType = "PHYSICAL_DEVICE_TYPE_DISCRETE_GPU" } };
        Assert.Equal("Works, 4x", needs.Rate("n64", "N64", strong).TagText);
    }

    [Fact]
    public void A_resolution_only_shows_on_Works_rows_and_a_missing_or_broken_data_file_is_just_not_there()
    {
        Assert.Equal("Cautioned", new SystemRating(SystemTag.Cautioned, "x", "4x").TagText);
        var dir = Directory.CreateTempSubdirectory("couchbox-needs-");
        try
        {
            Assert.Null(SystemNeeds.Load(Path.Combine(dir.FullName, "missing.json")));
            File.WriteAllText(Path.Combine(dir.FullName, "bad.json"), "{ nope");
            Assert.Null(SystemNeeds.Load(Path.Combine(dir.FullName, "bad.json")));
            File.WriteAllText(Path.Combine(dir.FullName, "v2.json"), "{\"version\":2,\"systems\":{}}");
            Assert.Null(SystemNeeds.Load(Path.Combine(dir.FullName, "v2.json")));
        }
        finally
        {
            dir.Delete(true);
        }
    }

    [Fact]
    public void The_data_has_one_row_for_each_system_Retro_Games_has_today_GameCube_included()
    {
        var needs = HwFx.Needs();
        var catalog = TestCatalog.BuildWithArcade().Find("games")!;
        var ids = catalog.GameSystems.Select(s => s.Id).Append(catalog.ArcadeSystem!.Id).ToList();
        Assert.Equal(["nes", "snes", "arcade"], ids);
        // The image catalog still lists the four systems of the RetroArch install; the piece's rows add Nintendo 64 and GameCube.
        // 0.6.58: the image file also carries estimate rows for systems not built yet (for "What this box can run"), so the Retro Games ones are a subset.
        Assert.All(ids.Append("n64").Append("gc"), id => Assert.Contains(id, needs.Systems.Keys));
        var real = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(CollectorHarness.RepoRoot(), "store/catalog.json")));
        var app = real.RootElement.GetProperty("apps").EnumerateArray().First(a => a.GetProperty("id").GetString() == "games");
        var shipped = app.GetProperty("systems").EnumerateArray().Select(s => s.GetProperty("id").GetString()!).Append(app.GetProperty("arcade").GetProperty("id").GetString()!).Order();
        Assert.All(shipped.Append("gc"), id => Assert.Contains(id, needs.Systems.Keys));
        Assert.Contains("n64", needs.Systems.Keys);
        Assert.Contains("gc", needs.Systems.Keys);
        Assert.DoesNotContain("gamecube", needs.Systems.Keys);
    }

    [Fact]
    public void Every_text_in_the_data_file_is_plain_words()
    {
        var text = File.ReadAllText(HwFx.NeedsPath);
        var needs = HwFx.Needs();
        foreach (var reason in needs.Reasons.Values.Concat(needs.Systems.Values.SelectMany(s => (IEnumerable<string>?)s.Reasons?.Values ?? [])))
        {
            Assert.DoesNotMatch("(?i)lspci|vulkaninfo|/proc|cpuinfo|sudo|linux|systemd|llvmpipe|kernel|driver", reason);
            Assert.True(reason.Length <= 120, reason);
        }

        Assert.DoesNotMatch(@"\d+\.\d+\.\d+\.\d+|\.ts\.net", text.ToLowerInvariant());
    }
}
