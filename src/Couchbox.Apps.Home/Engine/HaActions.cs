using System.Text.Json.Nodes;

namespace Couchbox.Apps.Home;

/// <summary>One call to Home Assistant, ready to send.</summary>
public sealed record HaServiceCall(string Domain, string Service, string EntityId, JsonObject? Data = null);

/// <summary>What each tile does when it is pressed, and the words for it. Pure: nothing here talks to Home Assistant.</summary>
public static class HaActions
{
    public const int DimStep = 10;

    /// <summary>Locks, garage doors and the alarm: any change asks for the parental PIN first.</summary>
    public static bool NeedsPin(HaKind kind) => kind is HaKind.Lock or HaKind.Garage or HaKind.Alarm;

    /// <summary>The tile is drawn "lit": a light or switch that is on, a lock that is unlocked, a garage door that is open.</summary>
    public static bool IsLit(HaItem item, HaState? state) => state is not null && item.Kind switch
    {
        HaKind.Lock => state.State == "unlocked",
        HaKind.Garage => state.State is "open" or "opening",
        HaKind.Alarm => state.State != "disarmed" && !state.Unavailable,
        _ => state.State == "on",
    };

    public static bool Pressable(HaState? state) => state is { Unavailable: false };

    /// <summary>OK on a light or room switch: on becomes off, anything else becomes on.</summary>
    public static HaServiceCall? Toggle(HaItem item, HaState? state)
    {
        if (!Pressable(state) || item.Kind is not (HaKind.Light or HaKind.Switch))
        {
            return null;
        }

        var domain = item.Kind == HaKind.Light ? "light" : "switch";
        return new HaServiceCall(domain, state!.State == "on" ? "turn_off" : "turn_on", item.EntityId);
    }

    public static HaServiceCall? RunScene(HaItem item, HaState? state)
    {
        if (!Pressable(state))
        {
            return null;
        }

        return item.Kind switch
        {
            HaKind.Scene => new HaServiceCall("scene", "turn_on", item.EntityId),
            HaKind.Script => new HaServiceCall("script", "turn_on", item.EntityId),
            _ => null,
        };
    }

    /// <summary>True when the light can be dimmed (anything but a plain on/off light).</summary>
    public static bool Dimmable(HaItem item, HaState? state)
    {
        if (item.Kind != HaKind.Light || state is null || state.Unavailable)
        {
            return false;
        }

        var modes = state.List("supported_color_modes");
        return modes.Count > 0 ? modes.Any(m => m is not ("onoff" or "unknown")) : state.Number("brightness") is not null;
    }

    /// <summary>The light's brightness, 0 to 100 (0 when it is off).</summary>
    public static int Percent(HaState state) => state.State != "on" ? 0 : (int)Math.Round((state.Number("brightness") ?? 255) / 255.0 * 100);

    /// <summary>Left / Right on a light's card: a step down or up, never to zero (OK turns it off).</summary>
    public static HaServiceCall? Dim(HaItem item, HaState? state, int direction)
    {
        if (!Dimmable(item, state))
        {
            return null;
        }

        var now = state!.State == "on" ? Percent(state) : 0;
        var next = Math.Clamp((direction < 0 ? now - DimStep : now + DimStep), 1, 100);
        return new HaServiceCall("light", "turn_on", item.EntityId, new JsonObject { ["brightness_pct"] = next });
    }

    public static double? Target(HaState state) => state.Number("temperature");

    /// <summary>Up / Down on a thermostat's card: one degree. Null when it has no single target (a heat/cool range) or is unavailable.</summary>
    public static HaServiceCall? Warmer(HaItem item, HaState? state, int degrees)
    {
        if (!Pressable(state) || item.Kind != HaKind.Climate || Target(state!) is not { } target)
        {
            return null;
        }

        var next = target + degrees;
        var min = state!.Number("min_temp");
        var max = state.Number("max_temp");
        if ((min is not null && next < min) || (max is not null && next > max))
        {
            return null;
        }

        return new HaServiceCall("climate", "set_temperature", item.EntityId, new JsonObject { ["temperature"] = next });
    }

    /// <summary>"70°F", or "66–72°F" for a heat/cool range, or "–" when there is no target. <paramref name="single"/> is the value to show for a single target (what was just asked for, else the real one).</summary>
    public static string TargetText(HaState state, string unit, double? single)
    {
        if (single is not null)
        {
            return Temp(single, unit);
        }

        return state.Number("target_temp_low") is { } low && state.Number("target_temp_high") is { } high
            ? Temp(low, "") + "–" + Temp(high, unit)
            : "–";
    }

    public static string Mode(HaState state) => state.State switch
    {
        "heat" => "Heat",
        "cool" => "Cool",
        "heat_cool" => "Heat / Cool",
        "auto" => "Auto",
        "off" => "Off",
        "dry" => "Dry",
        "fan_only" => "Fan only",
        "unavailable" or "unknown" => "Unavailable",
        var other => char.ToUpperInvariant(other[0]) + other[1..].Replace('_', ' '),
    };

    public static string? Action(HaState state) => state.Text("hvac_action") switch
    {
        "heating" => "Heating now",
        "cooling" => "Cooling now",
        "idle" => "Idle",
        "fan" => "Fan running",
        "drying" => "Drying",
        _ => null,
    };

    public static string Temp(double? value, string unit) => value is null ? "–" : value.Value.ToString(value == Math.Floor(value.Value) ? "0" : "0.#", System.Globalization.CultureInfo.InvariantCulture) + unit;

    /// <summary>What pressing a lock, garage door or alarm does: the call and a verb for the PIN prompt ("unlock", "open", "disarm").</summary>
    public static (HaServiceCall Call, string Verb)? Secure(HaItem item, HaState? state)
    {
        if (state is null || state.State == "unavailable")
        {
            return null;
        }

        return item.Kind switch
        {
            HaKind.Lock => state.State == "locked"
                ? (new HaServiceCall("lock", "unlock", item.EntityId), "unlock")
                : (new HaServiceCall("lock", "lock", item.EntityId), "lock"),
            HaKind.Garage => state.State switch
            {
                "closed" => (new HaServiceCall("cover", "open_cover", item.EntityId), "open"),
                "opening" or "closing" => (new HaServiceCall("cover", "stop_cover", item.EntityId), "stop"),
                "unknown" => null,
                _ => (new HaServiceCall("cover", "close_cover", item.EntityId), "close"),
            },
            HaKind.Alarm => state.State == "disarmed"
                ? (new HaServiceCall("alarm_control_panel", "alarm_arm_home", item.EntityId), "arm")
                : (new HaServiceCall("alarm_control_panel", "alarm_disarm", item.EntityId), "disarm"),
            _ => null,
        };
    }

    /// <summary>The small line under a tile's name.</summary>
    public static string StateText(HaItem item, HaState? state)
    {
        if (state is null || state.State == "unavailable")
        {
            return "Unavailable";
        }

        return item.Kind switch
        {
            HaKind.Light => state.State == "on" ? (Dimmable(item, state) ? $"On · {Percent(state)}%" : "On") : state.State == "off" ? "Off" : Title(state.State),
            HaKind.Switch => Title(state.State),
            HaKind.Climate => Mode(state),
            HaKind.Lock => Title(state.State),
            HaKind.Garage => Title(state.State),
            HaKind.Alarm => state.State.Replace('_', ' ') switch
            {
                "disarmed" => "Disarmed",
                var s when s.StartsWith("armed ", StringComparison.Ordinal) => "Armed " + s[6..],
                var s => Title(s),
            },
            HaKind.Scene => "Scene",
            HaKind.Script => "Script",
            _ => "",
        };
    }

    private static string Title(string s) => s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s[1..].Replace('_', ' ');
}
