using System.Text.RegularExpressions;

namespace Couchbox.Launcher.Controls;

/// <summary>
/// Per-controller table: the Gamepad API button index the page sees -> logical pad button.
/// Only used for pads whose mapping is "standard" (input.js forwards only A, B and the d-pad for others,
/// because raw layouts are not guessed). The d-pad (12-15) and the left stick are not in the table: they
/// only move the highlight (GamepadMap).
///
/// Standard table (W3C): A 0, B 1, X 2, Y 3, LB 4, RB 5, Back/View 8, Start 9, Guide 16.
///
/// 8BitDo Pro 2 in X mode over Bluetooth is 045e:02e0. It declares KEY_MENU(139) and BTN 304..313; joydev raw
/// 0..9 are 304..313 in code order and raw 10 is KEY_MENU: raw 0 A, 1 B, 2 X, 3 Y, 4 LB, 5 RB, 6 Back/View,
/// 7 Start (BTN_TR), 8 and 9 stick clicks, 10 Guide. Chromium's MapperXboxOneS for 045e:02e0 turns that into
/// the standard indices (Start 9 = raw 7, RB 5 = raw 5, Guide 16 = raw 10, Back 8 = raw 6), so the page already
/// sees the standard numbers and its table is the standard table. (0.6.18 wrongly dropped 9 for it.)
/// </summary>
public static class PadTable
{
    public static readonly IReadOnlyDictionary<int, PadButton> Standard = new Dictionary<int, PadButton>
    {
        [0] = PadButton.A,
        [1] = PadButton.B,
        [2] = PadButton.X,
        [3] = PadButton.Y,
        [4] = PadButton.LB,
        [5] = PadButton.RB,
        [8] = PadButton.BackView,
        [9] = PadButton.Start,
        [16] = PadButton.Guide,
    };

    private static readonly Dictionary<string, IReadOnlyDictionary<int, PadButton>> PerController = new()
    {
        ["045e:02e0"] = Standard,
    };

    /// <summary>"045e:02e0" from an id like "... (STANDARD GAMEPAD Vendor: 045e Product: 02e0)", or null.</summary>
    public static string? ParseId(string? padId)
    {
        if (string.IsNullOrEmpty(padId))
        {
            return null;
        }

        var m = Regex.Match(padId, @"Vendor:\s*([0-9a-f]{4})\s+Product:\s*([0-9a-f]{4})", RegexOptions.IgnoreCase);
        return m.Success ? (m.Groups[1].Value + ":" + m.Groups[2].Value).ToLowerInvariant() : null;
    }

    public static PadButton? Lookup(string? padId, int index)
    {
        var table = ParseId(padId) is { } key && PerController.TryGetValue(key, out var t) ? t : Standard;
        return table.TryGetValue(index, out var button) ? button : null;
    }
}
