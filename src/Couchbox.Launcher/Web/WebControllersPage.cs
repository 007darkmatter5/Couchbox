using System.Net;
using System.Text;
using Couchbox.Launcher.Apps;
using Couchbox.Launcher.Controls;
using Microsoft.AspNetCore.Http;

namespace Couchbox.Launcher.Web;

/// <summary>
/// The computer page "Controllers": what each button choice does, and the same three things the TV lets you change (the Leave
/// a game combo, the controller buttons, the mouse buttons). It writes the very stores the TV uses, so the TV has the change at
/// once, and it keeps the TV's way-out rule. Every posted word is checked strictly: anything unknown refuses the whole form and
/// changes nothing. There are no scripts or inline styles (the page's CSP forbids them).
/// </summary>
public static class WebControllersPage
{
    public const string SavedText = "Saved.";
    public const string UnknownText = "That choice isn't one of the options. Nothing changed.";
    public const string RecordHint = "To record your own two buttons, use Settings > Retro Games on the TV with the controller in your hand.";

    public const string LeavePath = "/controllers/leave";
    public const string PadPath = "/controllers/controller";
    public const string MousePath = "/controllers/mouse";

    /// <summary>The words the Leave a game select posts; these are the file's own words too.</summary>
    private static readonly (LeaveChoice Choice, string Word, string Label)[] LeaveOptions =
    [
        (LeaveChoice.StartSelect, "start-select", "Start + Select"),
        (LeaveChoice.LbRb, "lb-rb", "LB + RB"),
        (LeaveChoice.Custom, "custom", "Your own buttons"),
    ];

    /// <summary>The page body. <paramref name="csrf"/> is the hidden antiforgery field, put in every form.</summary>
    public static string Render(ControlsStore controls, LeaveGameStore? leave, bool gamesInstalled, string csrf)
    {
        var map = controls.Current;
        var b = new StringBuilder();
        b.Append("<section><h2>").Append(Enc(ControlCommands.HeadingText)).Append("</h2><dl>");
        foreach (var command in ControlCommands.All(gamesInstalled))
        {
            b.Append("<dt>").Append(Enc(command.Name)).Append("</dt><dd>").Append(Enc(command.Description)).Append("</dd>");
        }

        b.Append("</dl><p class=\"hint\">").Append(Enc(ControlCommands.FixedText)).Append("</p></section>");

        if (gamesInstalled && leave is not null)
        {
            var setting = leave.Load();
            b.Append("<section><h2>").Append(Enc(ControlCommands.LeaveName)).Append("</h2><form method=\"post\" action=\"").Append(LeavePath).Append("\">").Append(csrf)
                .Append("<label>Hold for 2 seconds<select name=\"choice\">");
            foreach (var (choice, word, label) in LeaveOptions)
            {
                if (choice == LeaveChoice.Custom && !setting.HasCustom)
                {
                    continue;
                }

                b.Append(Option(word, label, setting.Choice == choice));
            }

            b.Append("</select></label><button type=\"submit\">Save</button></form><p class=\"hint\">").Append(Enc(RecordHint)).Append("</p></section>");
        }

        b.Append("<section><h2>").Append(Enc(ControlsPageModel.ControllerTitle)).Append("</h2><form method=\"post\" action=\"").Append(PadPath).Append("\">").Append(csrf);
        foreach (var (button, label) in ControlsPageModel.PadRows)
        {
            b.Append("<label>").Append(Enc(label)).Append(ActionSelect(PadField(button), map.Get(button))).Append("</label>");
        }

        b.Append(Buttons()).Append("</form></section>");

        b.Append("<section><h2>").Append(Enc(ControlsPageModel.MouseTitle)).Append("</h2><form method=\"post\" action=\"").Append(MousePath).Append("\">").Append(csrf);
        foreach (var (button, label) in ControlsPageModel.MouseRows)
        {
            b.Append("<label>").Append(Enc(label)).Append(ActionSelect(MouseField(button), map.Get(button))).Append("</label>");
        }

        b.Append(Buttons()).Append("</form></section>");
        return b.ToString();
    }

    /// <summary>Saves the Leave a game choice. Null when it worked, else the sentence to show (nothing was changed).</summary>
    public static string? SaveLeave(LeaveGameStore store, IFormCollection form)
    {
        if (!Single(form, "choice", out var word))
        {
            return UnknownText;
        }

        var current = store.Load();
        foreach (var (choice, known, _) in LeaveOptions)
        {
            if (string.Equals(known, word, StringComparison.Ordinal))
            {
                // Your own buttons can only be picked once a pair was recorded on the TV.
                if (choice == LeaveChoice.Custom && !current.HasCustom)
                {
                    return UnknownText;
                }

                return store.Save(current with { Choice = choice }) ? null : GameSettingsPageModel.NotSavedText;
            }
        }

        return UnknownText;
    }

    /// <summary>Saves (or resets) one device's buttons. Null when it worked, else the sentence to show (nothing was changed).</summary>
    public static string? SaveButtons(ControlsStore store, bool pad, IFormCollection form)
    {
        var copy = store.Current.Clone();
        var hasAction = form.ContainsKey("action");
        if (hasAction && (!Single(form, "action", out var action) || action is not ("save" or "reset")))
        {
            return UnknownText;
        }

        if (hasAction && form["action"].ToString() == "reset")
        {
            if (pad)
            {
                copy.ResetController();
            }
            else
            {
                copy.ResetMouse();
            }

            store.Save(copy);
            return null;
        }

        if (pad)
        {
            var next = new Dictionary<PadButton, ControlAction>();
            foreach (var (button, _) in ControlsPageModel.PadRows)
            {
                if (!Single(form, PadField(button), out var word) || ControlCommands.Parse(word) is not { } chosen)
                {
                    return UnknownText;
                }

                next[button] = chosen;
            }

            if (!ControlsMap.HasWayOut(next))
            {
                return ControlsPageModel.RefusedText;
            }

            copy.Replace(next);
        }
        else
        {
            var next = new Dictionary<MouseButton, ControlAction>();
            foreach (var (button, _) in ControlsPageModel.MouseRows)
            {
                if (!Single(form, MouseField(button), out var word) || ControlCommands.Parse(word) is not { } chosen)
                {
                    return UnknownText;
                }

                next[button] = chosen;
            }

            if (!ControlsMap.HasWayOut(next))
            {
                return ControlsPageModel.RefusedText;
            }

            copy.Replace(next);
        }

        store.Save(copy);
        return null;
    }

    private static string PadField(PadButton button) => "pad-" + button;

    private static string MouseField(MouseButton button) => "mouse-" + button;

    // Exactly one value for the name; a repeated or missing one is not a form this page made.
    private static bool Single(IFormCollection form, string name, out string value)
    {
        value = string.Empty;
        if (!form.TryGetValue(name, out var values) || values.Count != 1 || values[0] is not { } word)
        {
            return false;
        }

        value = word;
        return true;
    }

    private static string ActionSelect(string name, ControlAction current)
    {
        var b = new StringBuilder("<select name=\"").Append(name).Append("\">");
        foreach (var action in ControlCommands.Actions)
        {
            b.Append(Option(action.ToString(), action.ToString(), action == current));
        }

        return b.Append("</select>").ToString();
    }

    private static string Buttons() =>
        "<button type=\"submit\" name=\"action\" value=\"save\">Save</button> "
        + "<button type=\"submit\" name=\"action\" value=\"reset\" class=\"plain\">Reset to defaults</button>";

    private static string Option(string value, string label, bool selected) =>
        $"<option value=\"{Enc(value)}\"{(selected ? " selected" : "")}>{Enc(label)}</option>";

    private static string Enc(string text) => WebUtility.HtmlEncode(text);
}
