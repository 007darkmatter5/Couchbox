using System.Net;
using System.Text;
using Couchbox.Launcher.Apps;
using Couchbox.Launcher.Controls;
using Couchbox.Launcher.Web;

namespace Couchbox.Launcher.Web;

/// <summary>
/// The "Leave a game" choice on the computer's Controllers page: the same setting the TV's Retro Games > Settings has, written to the same
/// store. Part of the Retro Games app (0.6.48). Every posted word is checked strictly: anything unknown refuses the form and changes nothing.
/// </summary>
public static class WebLeaveGame
{
    public const string RecordHint = "To record your own two buttons, use Retro Games > Settings on the TV with the controller in your hand.";

    /// <summary>The words the Leave a game select posts; these are the file's own words too.</summary>
    private static readonly (LeaveChoice Choice, string Word, string Label)[] LeaveOptions =
    [
        (LeaveChoice.StartSelect, "start-select", "Start + Select"),
        (LeaveChoice.LbRb, "lb-rb", "LB + RB"),
        (LeaveChoice.Custom, "custom", "Your own buttons"),
    ];

    private static string Enc(string text) => WebUtility.HtmlEncode(text);

    public static string Render(LeaveGameStore leave, string csrf)
    {
        var setting = leave.Load();
        var b = new StringBuilder();
        b.Append("<section><h2>").Append(Enc(ControlCommands.LeaveName)).Append("</h2><form method=\"post\" action=\"").Append(RetroGamesWebPart.LeavePath).Append("\">").Append(csrf)
            .Append("<label>Hold for 2 seconds<select name=\"choice\">");
        foreach (var (choice, word, label) in LeaveOptions)
        {
            if (choice == LeaveChoice.Custom && !setting.HasCustom)
            {
                continue;
            }

            b.Append("<option value=\"").Append(Enc(word)).Append('"').Append(setting.Choice == choice ? " selected" : "").Append('>').Append(Enc(label)).Append("</option>");
        }

        b.Append("</select></label><button type=\"submit\">Save</button></form><p class=\"hint\">").Append(Enc(RecordHint)).Append("</p></section>");
        return b.ToString();
    }

    /// <summary>Saves the Leave a game choice. Null when it worked, else the sentence to show (nothing was changed).</summary>
    public static string? Save(LeaveGameStore store, IFormCollection form)
    {
        if (!form.TryGetValue("choice", out var values) || values.Count != 1 || values[0] is not { } word)
        {
            return WebControllersPage.UnknownText;
        }

        var current = store.Load();
        foreach (var (choice, known, _) in LeaveOptions)
        {
            if (string.Equals(known, word, StringComparison.Ordinal))
            {
                // Your own buttons can only be picked once a pair was recorded on the TV.
                if (choice == LeaveChoice.Custom && !current.HasCustom)
                {
                    return WebControllersPage.UnknownText;
                }

                return store.Save(current with { Choice = choice }) ? null : "Couldn't save that. Nothing changed.";
            }
        }

        return WebControllersPage.UnknownText;
    }
}
