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

    public const string PadPath = "/controllers/controller";
    public const string MousePath = "/controllers/mouse";

    /// <summary>The page body. <paramref name="csrf"/> is the hidden antiforgery field, put in every form.</summary>
    public static string Render(ControlsStore controls, bool gamesInstalled, string csrf, IReadOnlyList<string?>? partSections = null)
    {
        var map = controls.Current;
        var b = new StringBuilder();
        b.Append("<section><h2>").Append(Enc(ControlCommands.HeadingText)).Append("</h2><dl>");
        foreach (var command in ControlCommands.All(gamesInstalled))
        {
            b.Append("<dt>").Append(Enc(command.Name)).Append("</dt><dd>").Append(Enc(command.Description)).Append("</dd>");
        }

        b.Append("</dl><p class=\"hint\">").Append(Enc(ControlCommands.FixedText)).Append("</p></section>");

        foreach (var section in partSections ?? [])
        {
            b.Append(section);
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
