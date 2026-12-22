using System.Globalization;
using System.Net;
using System.Text;
using Couchbox.Launcher.Toast;
using Microsoft.AspNetCore.Http;

namespace Couchbox.Launcher.Web;

/// <summary>The computer page for Notifications (/notifications): the same settings as the TV, the two addresses with copy buttons, the token, ready-to-paste examples and the last 20 things that arrived.</summary>
public static class WebNotifications
{
    private static string Enc(string? text) => WebUtility.HtmlEncode(text ?? string.Empty);

    /// <summary>"couchbox.local" or "192.168.1.5" or "[fe80::1]": the name the browser used to reach this page.</summary>
    public static string HostOf(HttpContext ctx)
    {
        var host = ctx.Request.Host.Host;
        return host.Contains(':') && !host.StartsWith('[') ? "[" + host + "]" : host;
    }

    public static string ToastUrl(string host, int port) => $"http://{host}:{port.ToString(CultureInfo.InvariantCulture)}/api/v1/toast";

    public static string ArrUrl(string host, int port, string token) => $"http://{host}:{port.ToString(CultureInfo.InvariantCulture)}/api/v1/webhook/arr?token={token}";

    public static string CurlExample(string toastUrl, string token) =>
        $"curl -X POST '{toastUrl}' \\\n  -H 'Authorization: Bearer {token}' \\\n  -H 'Content-Type: application/json' \\\n  -d '{{\"title\":\"Front door\",\"message\":\"Someone is at the door\",\"source\":\"homeassistant\"}}'";

    public static string HomeAssistantExample(string toastUrl, string token) =>
        "# configuration.yaml\nrest_command:\n  couchbox_toast:\n"
        + $"    url: \"{toastUrl}\"\n"
        + "    method: post\n"
        + $"    headers:\n      Authorization: \"Bearer {token}\"\n"
        + "    content_type: \"application/json\"\n"
        + "    payload: '{\"title\":\"{{ title }}\",\"message\":\"{{ message }}\",\"source\":\"homeassistant\"}'\n\n"
        + "# then, in an automation:\n#   action: rest_command.couchbox_toast\n#   data: { title: \"Front door\", message: \"Someone is at the door\" }";

    /// <summary>The page body. <paramref name="csrf"/> is the hidden anti-forgery input.</summary>
    public static string Render(ToastController toasts, string host, string csrf, string? flash = null)
    {
        var s = toasts.Settings;
        var b = new StringBuilder();
        if (flash is not null)
        {
            b.Append("<p class=\"note\" role=\"status\">").Append(Enc(flash)).Append("</p>");
        }

        if (toasts.Error is { } error)
        {
            b.Append("<p class=\"note bad\" role=\"status\">").Append(Enc(error)).Append("</p>");
        }

        b.Append("<section><h2>Show notifications on the TV</h2>")
            .Append("<p>A small card appears over everything on the TV, including Plex and games. Radarr, Sonarr, Lidarr and Home Assistant send to the addresses below. Only computers on your home network can send, and only with the token.</p>")
            .Append("<form method=\"post\" action=\"/notifications/save\">").Append(csrf)
            .Append(Check("enabled", "Notifications are on", s.Enabled))
            .Append("<label>Where on the screen<select name=\"corner\">")
            .Append(Opt("TopRight", "Top right", s.Corner == ToastCorner.TopRight))
            .Append(Opt("TopLeft", "Top left", s.Corner == ToastCorner.TopLeft))
            .Append(Opt("BottomRight", "Bottom right", s.Corner == ToastCorner.BottomRight))
            .Append(Opt("BottomLeft", "Bottom left", s.Corner == ToastCorner.BottomLeft))
            .Append("</select></label>")
            .Append("<label>How long<select name=\"duration\">");
        foreach (var d in ToastSettings.Durations)
        {
            b.Append(Opt(d.ToString(CultureInfo.InvariantCulture), d + " seconds", s.DurationSeconds == d));
        }

        b.Append("</select></label>")
            .Append(Check("chime", "Soft chime", s.Chime))
            .Append("<fieldset><legend>Quiet hours</legend>")
            .Append(Check("quiet", "No notifications during these hours", s.QuietHours))
            .Append("<label>From<input type=\"text\" name=\"quietfrom\" value=\"").Append(ToastSettings.Clock(s.QuietFromMinutes)).Append("\" maxlength=\"5\"></label>")
            .Append("<label>To<input type=\"text\" name=\"quietto\" value=\"").Append(ToastSettings.Clock(s.QuietToMinutes)).Append("\" maxlength=\"5\"></label>")
            .Append("<p class=\"hint\">Times are on this box's clock (Central time). Notifications that arrive during quiet hours are not shown later.</p></fieldset>")
            .Append("<fieldset><legend>Hide while</legend>")
            .Append(Check("plex", "Plex is playing a video (menus do not count)", s.HideWhilePlexPlaying))
            .Append(Check("game", "a game is running", s.HideWhileGame))
            .Append("<p class=\"hint\">What arrives meanwhile is held, and one quick \"While you were watching\" card shows afterwards.</p></fieldset>")
            .Append("<fieldset><legend>Show notifications from</legend>")
            .Append(Check("radarr", "Radarr (movies)", s.Radarr))
            .Append(Check("sonarr", "Sonarr (TV shows)", s.Sonarr))
            .Append(Check("lidarr", "Lidarr (music)", s.Lidarr))
            .Append(Check("homeassistant", "Home Assistant", s.HomeAssistant))
            .Append(Check("apps", "Couchbox apps", s.Apps))
            .Append(Check("other", "Anything else that sends one", s.Other))
            .Append(Check("upgrades", "\"Upgraded\" notices from Radarr, Sonarr and Lidarr", s.Upgrades))
            .Append("</fieldset>")
            .Append("<button type=\"submit\">Save</button></form>")
            .Append("<form method=\"post\" action=\"/notifications/test\" class=\"row\">").Append(csrf)
            .Append("<button type=\"submit\" class=\"plain\">Send a test notification</button></form></section>");

        var token = toasts.Tokens.Peek();
        if (!s.Enabled || token is null)
        {
            b.Append("<section><h2>Addresses</h2><p>Turn notifications on and save to get the addresses and the token.</p></section>");
        }
        else
        {
            var toastUrl = ToastUrl(host, toasts.Port);
            var arrUrl = ArrUrl(host, toasts.Port, token);
            var masked = Mask(token);
            b.Append("<section><h2>Addresses</h2>")
                .Append("<p>For Home Assistant, curl and other tools (send the token as <code>Authorization: Bearer</code>, <code>X-Couchbox-Token</code>, or as the password of HTTP Basic):</p>")
                .Append(CopyRow("toast", toastUrl, toastUrl))
                .Append("<p>For Radarr, Sonarr and Lidarr: Settings, Connect, add a Webhook, method POST, and paste this as the URL (it carries the token). Tick \"On Import\" and \"On Upgrade\":</p>")
                .Append(CopyRow("arr", ArrUrl(host, toasts.Port, masked), arrUrl))
                .Append("<p>Token: <span class=\"mask\">").Append(Enc(masked)).Append("</span></p>")
                .Append(CopyButton("token", "Copy token", token))
                .Append("<form method=\"post\" action=\"/notifications/regenerate\" class=\"row\">").Append(csrf)
                .Append("<button type=\"submit\" class=\"danger\">Regenerate token</button> <span class=\"hint\">The old token stops working at once; update Radarr, Sonarr, Lidarr and Home Assistant.</span></form></section>");
            b.Append("<section><h2>Home Assistant</h2><p>Paste into <code>configuration.yaml</code>:</p>")
                .Append("<pre>").Append(Enc(HomeAssistantExample(toastUrl, masked))).Append("</pre>")
                .Append(CopyButton("ha", "Copy example", HomeAssistantExample(toastUrl, token))).Append("</section>");
            b.Append("<section><h2>curl</h2><pre>").Append(Enc(CurlExample(toastUrl, masked))).Append("</pre>")
                .Append(CopyButton("curl", "Copy example", CurlExample(toastUrl, token))).Append("</section>");
        }

        b.Append("<section><h2>Last 20 notifications</h2>");
        var history = toasts.Service.History;
        if (history.Count == 0)
        {
            b.Append("<p>Nothing has arrived yet.</p>");
        }
        else
        {
            var zone = Apps.OvernightWindow.ResolveZone();
            b.Append("<table><thead><tr><th>Time</th><th>From</th><th>Notification</th><th>What happened</th></tr></thead><tbody>");
            foreach (var h in history)
            {
                var when = TimeZoneInfo.ConvertTime(h.At, zone).ToString("MMM d, h:mm:ss tt", CultureInfo.InvariantCulture);
                var text = h.Title.Length > 0 && h.Message.Length > 0 ? h.Title + ": " + h.Message : h.Message.Length > 0 ? h.Message : h.Title;
                b.Append("<tr><td>").Append(Enc(when)).Append("</td><td>").Append(Enc(SourceName(h.Source))).Append("</td><td>").Append(Enc(text))
                    .Append("</td><td>").Append(Enc(StatusName(h.Status))).Append(" (").Append(Enc(ToastService.Describe(new ToastResult(h.Status, h.Reason)))).Append(")</td></tr>");
            }

            b.Append("</tbody></table>");
        }

        b.Append("</section><script src=\"/couchbox.js\" defer></script>");
        return b.ToString();
    }

    public static string SourceName(ToastSource s) => s switch
    {
        ToastSource.HomeAssistant => "Home Assistant",
        ToastSource.App => "Couchbox app",
        ToastSource.Other => "Other",
        _ => s.ToString(),
    };

    public static string StatusName(ToastStatus s) => s switch
    {
        ToastStatus.Shown => "Shown",
        ToastStatus.Held => "Held",
        _ => "Suppressed",
    };

    /// <summary>The token with its middle hidden: the first 4 and last 4 characters.</summary>
    public static string Mask(string token) => token.Length <= 8 ? new string('•', token.Length) : token[..4] + "…" + token[^4..];

    /// <summary>The settings after a form post. A checkbox that is not in the form is off. Anything out of range keeps the old value.</summary>
    public static ToastSettings FromForm(IFormCollection form, ToastSettings old)
    {
        bool On(string name) => form.ContainsKey(name);
        var corner = Enum.TryParse<ToastCorner>(form["corner"].ToString(), out var c) && Enum.IsDefined(c) ? c : old.Corner;
        var duration = int.TryParse(form["duration"].ToString(), NumberStyles.None, CultureInfo.InvariantCulture, out var d) && ToastSettings.Durations.Contains(d) ? d : old.DurationSeconds;
        return old with
        {
            Enabled = On("enabled"),
            Corner = corner,
            DurationSeconds = duration,
            Chime = On("chime"),
            QuietHours = On("quiet"),
            QuietFromMinutes = ParseClock(form["quietfrom"].ToString()) ?? old.QuietFromMinutes,
            QuietToMinutes = ParseClock(form["quietto"].ToString()) ?? old.QuietToMinutes,
            HideWhilePlexPlaying = On("plex"),
            HideWhileGame = On("game"),
            Radarr = On("radarr"),
            Sonarr = On("sonarr"),
            Lidarr = On("lidarr"),
            HomeAssistant = On("homeassistant"),
            Apps = On("apps"),
            Other = On("other"),
            Upgrades = On("upgrades"),
        };
    }

    /// <summary>"22:30" as minutes after midnight; null for anything else.</summary>
    public static int? ParseClock(string? text)
    {
        if (text is null || text.Length is < 4 or > 5)
        {
            return null;
        }

        var parts = text.Split(':');
        return parts.Length == 2
            && parts[0].Length == 2 && int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var h) && h is >= 0 and <= 23
            && int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var m) && m is >= 0 and <= 59 && parts[1].Length == 2
            ? (h * 60) + m
            : null;
    }

    private static string Check(string name, string label, bool on) =>
        $"<label class=\"check\"><input type=\"checkbox\" name=\"{name}\" value=\"1\"{(on ? " checked" : "")}> {Enc(label)}</label>";

    private static string Opt(string value, string label, bool selected) =>
        $"<option value=\"{Enc(value)}\"{(selected ? " selected" : "")}>{Enc(label)}</option>";

    private static string CopyButton(string id, string label, string value) =>
        $"<button type=\"button\" class=\"plain\" data-copy=\"{Enc(value)}\" id=\"copy-{id}\">{Enc(label)}</button> ";

    private static string CopyRow(string id, string shown, string value) =>
        $"<p><code class=\"mask\">{Enc(shown)}</code></p>" + CopyButton(id, "Copy address", value);
}
