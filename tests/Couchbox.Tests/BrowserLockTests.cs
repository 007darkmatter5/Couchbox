using System.Text.Json;
using Couchbox.Launcher.Share;
using Xunit;

namespace Couchbox.Tests;

/// <summary>The browser lock (0.6.2): a Chromium managed policy that allows only the launcher and the splash
/// (browser Home goes to the launcher Home), and a single-window guard in the launcher page.</summary>
public class BrowserLockTests
{
    private const string PolicyPath = "image/mkosi.extra/etc/chromium/policies/managed/couchbox.json";
    private const string Root = "http://127.0.0.1:8080/";

    private static string Read(string relative) =>
        File.ReadAllText(Path.Combine(CollectorHarness.RepoRoot(), relative));

    private static JsonElement Policy() => JsonDocument.Parse(Read(PolicyPath)).RootElement;

    private static string[] Strings(JsonElement e) => e.EnumerateArray().Select(x => x.GetString()!).ToArray();

    [Fact]
    public void The_policy_file_exists_parses_and_is_a_plain_readable_file()
    {
        var full = Path.Combine(CollectorHarness.RepoRoot(), PolicyPath);
        Assert.True(File.Exists(full));
        Assert.Equal(JsonValueKind.Object, Policy().ValueKind);
        if (!OperatingSystem.IsWindows())
        {
            Assert.Equal(
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.OtherRead,
                File.GetUnixFileMode(full));
        }
    }

    [Fact]
    public void Everything_is_blocked_except_the_launcher_origins_and_the_splash()
    {
        var p = Policy();
        var block = Strings(p.GetProperty("URLBlocklist"));
        Assert.Contains("*", block);
        // Chromium 147+: a bare "*" no longer covers internal pages, so they must be listed.
        foreach (var scheme in new[] { "chrome://*", "chrome-untrusted://*", "chrome-extension://*", "devtools://*", "about://*", "javascript://*" })
            Assert.Contains(scheme, block);
        var allow = Strings(p.GetProperty("URLAllowlist"));
        Assert.Equal(
            new[]
            {
                "http://127.0.0.1:8080/", "http://localhost:8080/",
                "ws://127.0.0.1:8080/", "ws://localhost:8080/",
                "file:///usr/lib/couchbox/splash/",
            }.Order(),
            allow.Order());
        foreach (var entry in allow)
        {
            Assert.DoesNotContain("chrome", entry);
            var uri = new Uri(entry);
            Assert.True(
                uri.Scheme == "file" || (uri.Scheme is "http" or "ws" && uri.Port == 8080 && uri.Host is "127.0.0.1" or "localhost"),
                entry);
        }
    }

    [Fact]
    public void Home_and_new_tab_go_to_the_launcher_and_the_home_button_is_off()
    {
        var p = Policy();
        Assert.Equal(Root, p.GetProperty("HomepageLocation").GetString());
        Assert.Equal(Root, p.GetProperty("NewTabPageLocation").GetString());
        Assert.False(p.GetProperty("HomepageIsNewTabPage").GetBoolean());
        Assert.False(p.GetProperty("ShowHomeButton").GetBoolean());
        Assert.False(p.TryGetProperty("RestoreOnStartup", out _));
    }

    [Fact]
    public void Developer_tools_incognito_and_guest_mode_are_off()
    {
        var p = Policy();
        Assert.Equal(2, p.GetProperty("DeveloperToolsAvailability").GetInt32());
        Assert.Equal(1, p.GetProperty("IncognitoModeAvailability").GetInt32());
        Assert.False(p.GetProperty("BrowserGuestModeEnabled").GetBoolean());
        Assert.False(p.GetProperty("DefaultSearchProviderEnabled").GetBoolean());
        Assert.Equal(0, p.GetProperty("BrowserSignin").GetInt32());
        Assert.Equal(3, p.GetProperty("DownloadRestrictions").GetInt32());
        Assert.False(p.GetProperty("PrintingEnabled").GetBoolean());
        Assert.False(p.GetProperty("AllowFileSelectionDialogs").GetBoolean());
        Assert.False(p.GetProperty("BookmarkBarEnabled").GetBoolean());
        Assert.True(p.GetProperty("SavingBrowserHistoryDisabled").GetBoolean());
        Assert.False(p.GetProperty("AllowDeletingBrowserHistory").GetBoolean());
    }

    [Fact]
    public void The_policy_blocks_nothing_the_launcher_needs()
    {
        // The launcher is the Gamepad API and SignalR websockets: no policy here may turn those off.
        var text = Read(PolicyPath);
        Assert.DoesNotContain("Gamepad", text);
        Assert.DoesNotContain("WebSocket", text);
        Assert.DoesNotContain("DefaultJavaScriptSetting", text);
    }

    [Fact]
    public void The_launcher_listens_on_the_allowlisted_origin()
    {
        var unit = Read("image/mkosi.extra/etc/systemd/system/couchbox-launcher.service");
        Assert.Contains("ASPNETCORE_URLS=http://127.0.0.1:8080", unit);
        Assert.Contains("http://127.0.0.1:8080/", Strings(Policy().GetProperty("URLAllowlist")));
        var splash = Read("image/mkosi.extra/usr/lib/couchbox/splash/index.html");
        Assert.Contains("http://127.0.0.1:8080/", splash);
        var session = Read("image/mkosi.extra/usr/lib/couchbox/kiosk-session");
        Assert.Contains("splash_url=file:///usr/lib/couchbox/splash/index.html", session);
        Assert.Contains("--kiosk", session);
    }

    [Fact]
    public void The_policy_is_copied_by_mkosi_extra_and_the_build_checks_it_and_never_strips_it()
    {
        // mkosi copies the whole mkosi.extra tree; nothing may remove /etc/chromium afterwards.
        foreach (var file in new[] { "image/mkosi.postinst.chroot", "image/mkosi.conf", "image/mkosi.conf.d/10-pc.conf", "image/mkosi.conf.d/10-pi.conf" })
        {
            var text = Read(file);
            Assert.DoesNotContain("/etc/chromium", text.Replace("test -f /etc/chromium/policies/managed/couchbox.json", string.Empty));
        }
        Assert.Contains("test -f /etc/chromium/policies/managed/couchbox.json", Read("image/mkosi.postinst.chroot"));
    }

    [Fact]
    public void The_single_window_guard_holds_a_lock_and_closes_an_extra_window()
    {
        var js = Read("src/Couchbox.Launcher/wwwroot/js/lock.js");
        Assert.Contains("\"couchbox-main\"", js);
        Assert.Contains("ifAvailable: true", js);
        Assert.Contains("window.close()", js);
        Assert.Contains("navigator.locks", js);
        Assert.Contains("new Promise(function () {})", js);
        var app = Read("src/Couchbox.Launcher/Components/App.razor");
        Assert.Contains("js/lock.js", app);
        Assert.Contains("js/input.js", app);
    }

    [Fact]
    public void The_launcher_pages_load_nothing_from_outside()
    {
        var src = Path.Combine(CollectorHarness.RepoRoot(), "src/Couchbox.Launcher");
        var files = Directory.EnumerateFiles(src, "*.*", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}")
                        && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"))
            .Where(f => f.EndsWith(".razor") || f.EndsWith(".css") || f.EndsWith(".js"));
        foreach (var f in files)
        {
            foreach (var line in File.ReadAllLines(f))
            {
                Assert.DoesNotContain("<script src=\"http", line);
                Assert.DoesNotContain("href=\"http", line);
                Assert.DoesNotContain("@import url(http", line);
            }
        }
    }

    [Fact]
    public void The_readme_describes_the_lock()
    {
        var readme = Read("README.md");
        Assert.Contains("## Browser lock (0.6.2)", readme);
        Assert.Contains("goes to the launcher Home", readme);
        Assert.Contains("Internal `chrome://` pages are blocked too", readme);
    }
}
