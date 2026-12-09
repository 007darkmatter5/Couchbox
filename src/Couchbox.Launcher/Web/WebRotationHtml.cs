using System.Net;
using System.Text;
using Couchbox.Launcher.Look;

namespace Couchbox.Launcher.Web;

/// <summary>
/// The "Rotating backgrounds" sections of the /background page, as plain HTML (no scripts, no inline styles; the look is
/// in <see cref="WebStyle"/>). A key is never put on a page: only its mask, and the input is a password box that is
/// never filled in.
/// </summary>
public static class WebRotationHtml
{
    public const string UnsplashSteps = "<ol><li>Go to unsplash.com/developers and sign up (free).</li>"
        + "<li>Click \"Your apps\", then \"New Application\", accept the terms and give it any name, like \"Couchbox at home\".</li>"
        + "<li>On the app's page, copy the \"Access Key\" (not the Secret key) and paste it here.</li></ol>"
        + "<p class=\"hint\">Free keys allow 50 picture searches an hour, which is plenty.</p>";

    public const string PexelsSteps = "<ol><li>Go to pexels.com/api and sign up (free).</li>"
        + "<li>Click \"Your API Key\" and fill in the short form (what it's for: a home TV background).</li>"
        + "<li>Copy the key it shows and paste it here.</li></ol>";

    private static string Enc(string? text) => WebUtility.HtmlEncode(text ?? string.Empty);

    private static string Check(string name, string value, bool on, string label, bool disabled = false, string? why = null) =>
        "<label class=\"check\"><input type=\"checkbox\" name=\"" + name + "\" value=\"" + Enc(value) + "\"" + (on ? " checked" : "") + (disabled ? " disabled" : "") + "> "
        + Enc(label) + (why is null ? "" : " <span class=\"hint\">(" + Enc(why) + ")</span>") + "</label>";

    /// <summary>The on/off, frequency, sources and themes form with its one Save button.</summary>
    public static string Settings(RotationSettings s, RotationKeyStore keys, string? status, string csrf)
    {
        var html = new StringBuilder("<section><h2>Rotating backgrounds</h2>");
        html.Append("<p>Couchbox can change the Home picture by itself, with a small credit in the corner. It is off until you turn it on.</p>");
        if (status is not null)
        {
            html.Append("<p><strong>").Append(Enc(status)).Append("</strong></p>");
        }

        html.Append("<form method=\"post\" action=\"/background/rotation\">").Append(csrf);
        html.Append(Check("enabled", "1", s.Enabled, "Change the Home picture by itself"));
        html.Append("<label>How often<select name=\"freq\">");
        foreach (var f in Enum.GetValues<RotationFrequency>())
        {
            html.Append("<option value=\"").Append(f).Append('"').Append(f == s.Frequency ? " selected" : "").Append('>').Append(Enc(RotationText.Every(f))).Append("</option>");
        }

        html.Append("</select></label><fieldset><legend>Where the pictures come from</legend>");
        foreach (var kind in Enum.GetValues<RotationSourceKind>())
        {
            var keyed = kind is RotationSourceKind.Unsplash or RotationSourceKind.Pexels;
            var locked = keyed && !keys.Has(kind == RotationSourceKind.Unsplash ? RotationKeyKind.Unsplash : RotationKeyKind.Pexels);
            html.Append(Check("src", kind.ToString(), s.IsOn(kind), RotationText.SourceName(kind), locked, locked ? "Add a key below first" : null));
        }

        html.Append("</fieldset><fieldset><legend>Themes</legend>");
        foreach (var theme in RotationThemes.All)
        {
            html.Append(Check("theme", theme, s.Themes.Contains(theme), theme));
        }

        html.Append("<label>Your own word (optional)<input type=\"text\" name=\"word\" maxlength=\"").Append(RotationThemes.MaxWord)
            .Append("\" autocomplete=\"off\" value=\"").Append(Enc(s.CustomWord)).Append("\"></label>")
            .Append("<p class=\"hint\">Letters, numbers, spaces and hyphens, up to 40 characters.</p></fieldset>")
            .Append("<button type=\"submit\">Save</button></form></section>");
        return html.ToString();
    }

    /// <summary>The pictures folder pick and the ticked theme subfolders. <paramref name="names"/> is null when the folder can't be looked at.</summary>
    public static string Folders(RotationSettings s, IReadOnlyList<string>? names, string csrf)
    {
        var html = new StringBuilder("<section><h2>Your own folders</h2>");
        html.Append("<p>Use your own pictures from a network folder. Make one folder per theme inside it, then tick the ones to use.</p>");
        html.Append("<p><strong>").Append(Enc(s.HasFolder ? PicturesFolderService.Describe(s) : RotationText.NoFolder)).Append("</strong></p>");
        html.Append("<p><a class=\"button\" href=\"/background/folder\">Choose the pictures folder</a></p>");
        if (s.HasFolder)
        {
            if (names is null)
            {
                html.Append("<p class=\"note bad\" role=\"status\">").Append(Enc(PicturesFolderService.CouldNotOpenText)).Append("</p>");
            }
            else if (names.Count == 0)
            {
                html.Append("<p>").Append(Enc("No folders in the pictures folder yet.")).Append("</p>");
            }
            else
            {
                html.Append("<form method=\"post\" action=\"/background/folders\">").Append(csrf).Append("<fieldset><legend>Theme folders to use</legend>");
                foreach (var name in names)
                {
                    html.Append(Check("fold", name, s.FolderThemes.Contains(name), name));
                }

                html.Append("</fieldset><button type=\"submit\">Save</button></form>");
            }
        }

        html.Append("</section>");
        return html.ToString();
    }

    /// <summary>One key box: the steps, the mask (or "No key saved"), the password input and Save / Remove.</summary>
    public static string KeyBox(RotationKeyKind kind, RotationKeyStore keys, string csrf)
    {
        var name = kind.ToString();
        var lower = name.ToLowerInvariant();
        var mask = keys.Mask(kind);
        var html = new StringBuilder("<section><h2>").Append(name).Append(" key</h2>");
        html.Append(kind == RotationKeyKind.Unsplash ? UnsplashSteps : PexelsSteps);
        html.Append("<p>").Append(mask is null ? "No key saved." : "Saved key: <span class=\"mask\">" + Enc(mask) + "</span>").Append("</p>");
        html.Append("<form method=\"post\" action=\"/background/key\" autocomplete=\"off\">").Append(csrf)
            .Append("<input type=\"hidden\" name=\"kind\" value=\"").Append(lower).Append("\">")
            .Append("<label>").Append(kind == RotationKeyKind.Unsplash ? "Access Key" : "API key")
            .Append("<input type=\"password\" name=\"key\" maxlength=\"").Append(RotationKeyStore.MaxKey).Append("\" autocomplete=\"off\" spellcheck=\"false\" required></label>")
            .Append("<button type=\"submit\">Save</button></form>");
        if (mask is not null)
        {
            html.Append("<form method=\"post\" action=\"/background/key/remove\">").Append(csrf)
                .Append("<input type=\"hidden\" name=\"kind\" value=\"").Append(lower).Append("\">")
                .Append("<button type=\"submit\" class=\"plain\">Remove</button></form>");
        }

        html.Append("</section>");
        return html.ToString();
    }

    /// <summary>"unsplash" or "pexels" to the kind; null for anything else.</summary>
    public static RotationKeyKind? KindFrom(string? value) => value switch
    {
        "unsplash" => RotationKeyKind.Unsplash,
        "pexels" => RotationKeyKind.Pexels,
        _ => null,
    };

    public static string FolderLink(string folderId, string path) =>
        "/background/folder?f=" + Uri.EscapeDataString(folderId) + (path.Length > 0 ? "&p=" + Uri.EscapeDataString(path) : "");
}
