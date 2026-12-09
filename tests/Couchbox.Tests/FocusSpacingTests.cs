using System.Text.RegularExpressions;
using Xunit;

namespace Couchbox.Tests;

/// <summary>0.6.18: the focused item never grows (background + ring only), rings are never clipped at a scroll
/// edge, and every gap between items comes from the shared spacing tokens in app.css.</summary>
public class FocusSpacingTests
{
    private static readonly string Css =
        File.ReadAllText(Path.Combine(CollectorHarness.RepoRoot(), "src/Couchbox.Launcher/wwwroot/app.css"));

    /// <summary>The declarations of the (first) rule whose selector list contains exactly this selector.</summary>
    private static string Rule(string selector)
    {
        var m = Regex.Match(Css, @"(?:^|[},/])\s*(?:[^{}]*,\s*)?" + Regex.Escape(selector) + @"\s*(?:,[^{}]*)?\{([^}]*)\}",
            RegexOptions.Multiline);
        Assert.True(m.Success, $"no rule for {selector}");
        return m.Groups[1].Value;
    }

    private static string Token(string name)
    {
        var m = Regex.Match(Css, @"--" + Regex.Escape(name) + @":\s*([^;]+);");
        Assert.True(m.Success, $"no token --{name}");
        return m.Groups[1].Value.Trim();
    }

    [Fact]
    public void No_focused_rule_scales_the_item()
    {
        var focused = Regex.Matches(Css, @"([^{}]*\.focused[^{}]*)\{([^}]*)\}").ToList();
        Assert.NotEmpty(focused);
        foreach (Match rule in focused)
        {
            foreach (Match t in Regex.Matches(rule.Groups[2].Value, @"transform:\s*([^;]+);"))
            {
                var v = t.Groups[1].Value.Trim();
                Assert.True(v == "none" || v == "scale(var(--focus-scale))",
                    $"{rule.Groups[1].Value.Trim()} has transform: {v}");
            }
        }
        Assert.DoesNotMatch(@"scale\(\s*1\.\d", Css);
    }

    [Fact]
    public void The_focus_scale_is_one_and_rings_come_from_tokens()
    {
        Assert.Equal("1", Token("focus-scale"));
        Assert.Equal("6px", Token("focus-ring"));
        Assert.Equal("8px", Token("focus-ring-tile"));
        Assert.Equal("4px", Token("focus-ring-key"));
        Assert.Equal("5px", Token("focus-ring-pin"));
        Assert.Equal("calc(var(--focus-ring) + 4px)", Token("focus-pad"));
        Assert.Contains("var(--focus-ring-tile)", Rule(".tile.focused"));
        Assert.Contains("var(--focus-ring)", Rule(".setting-button.focused"));
        Assert.Contains("var(--focus-ring)", Rule(".app-tile.focused"));
        Assert.Contains("var(--focus-ring-key)", Rule(".osk-key.focused"));
        Assert.Contains("var(--focus-ring-pin)", Rule(".pin-key.focused"));
    }

    [Fact]
    public void Gaps_are_half_of_before_and_never_smaller_than_the_ring()
    {
        Assert.Equal("max(1.5vh, calc(var(--focus-ring) + 4px))", Token("space-stack"));
        Assert.Equal("max(0.75vw, calc(var(--focus-ring) + 4px))", Token("space-inline"));
        Assert.Equal("max(1.5vw, calc(var(--focus-ring-tile) + 6px))", Token("space-tiles"));
    }

    [Fact]
    public void The_home_tiles_use_the_tiles_gap()
    {
        Assert.Matches(@"gap:\s*var\(--space-tiles\)", Rule(".tiles"));
    }

    [Fact]
    public void Every_button_column_and_row_uses_the_shared_gap_tokens()
    {
        foreach (var sel in new[] { ".settings-buttons", ".net-fields", ".consent-panel .settings-buttons" })
            Assert.Contains("gap: var(--space-stack)", Rule(sel));
        Assert.Contains("gap: var(--space-stack) var(--space-inline)", Rule(".net-buttons"));
        Assert.Contains("gap: var(--space-stack)", Rule(".net-list:has(.bt-row)"));
        Assert.Contains("max(1.25vh, calc(var(--focus-ring) + 4px)) max(1vw, calc(var(--focus-ring) + 4px))",
            Rule(".app-grid"));
        Assert.Contains("var(--focus-pad)", Rule(".app-grid"));
    }

    [Fact]
    public void Scroll_boxes_keep_the_whole_ring_on_screen()
    {
        Assert.Contains("scroll-padding: var(--focus-pad)", Rule(".net-scroll"));
        Assert.Contains("scroll-padding: var(--focus-pad)", Rule(".net-card.bt-add-card > .bt-found-list"));
        Assert.Contains("scroll-padding: var(--focus-pad)", Rule(".report-scroll"));
    }

    [Fact]
    public void Games_tiles_center_the_title_and_pin_the_system_line_to_the_bottom()
    {
        Assert.Contains("text-align: center", Rule(".games-tile"));
        Assert.Contains("text-align: center", Rule(".games-title"));
        var line = Rule(".games-tile .app-tile-line");
        Assert.Contains("margin-top: auto", line);
        Assert.Contains("text-align: center", line);
        Assert.DoesNotContain("games-card-system", Css);
    }
}
