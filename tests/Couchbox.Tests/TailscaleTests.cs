using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;
using Bunit;
using Couchbox.Launcher.Apps;
using Couchbox.Launcher.Components.Pages;
using Couchbox.Launcher.Focus;
using Couchbox.Launcher.Folders;
using Couchbox.Launcher.Network;
using Couchbox.Launcher.Pin;
using Couchbox.Launcher.Remote;
using Couchbox.Launcher.Updates;
using Couchbox.Launcher.Web;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Couchbox.Tests;

internal static class TsRepo
{
    public static string Path_(string relative) => Path.Combine(CollectorHarness.RepoRoot(), relative);

    public static string Read(string relative) => File.ReadAllText(Path_(relative));

    public const string Builtin = "image/mkosi.extra/usr/lib/couchbox/store/catalog.json";

    public static CatalogApp TailscaleEntry() => Catalog.Parse(Read("store/catalog.json")).Find("tailscale")!;

    public static string[] Code(string relative) =>
        Read(relative).Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0 && !l.StartsWith('#')).ToArray();
}

/// <summary>A tailscale status as the CLI prints it (with fields we do not know about, which must be ignored).</summary>
internal static class TsJson
{
    public const string Qr = "data:image/png;base64,iVBORw0KGgoAAAANSUhEUg==";
    public const string Url = "https://login.tailscale.com/a/abc123XYZ";

    public static string Running(string extraSelf = "", string health = "", string backend = "Running", string keyExpiry = "2027-06-01T00:00:00Z", string ips = "\"100.101.102.103\",\"fd7a:115c:a1e0::1\"") =>
        "{\"Version\":\"1.106.4\",\"BackendState\":\"" + backend + "\",\"AuthURL\":\"\",\"TailscaleIPs\":[" + ips + "]," +
        "\"Self\":{\"ID\":\"n1\",\"HostName\":\"couchbox\",\"DNSName\":\"couchbox.tail1234.ts.net.\",\"UserID\":42,\"TailscaleIPs\":[" + ips + "],\"Online\":true,\"KeyExpiry\":\"" + keyExpiry + "\"" + extraSelf + ",\"Brand\":{\"new\":[1,2]}}," +
        "\"Health\":[" + health + "],\"MagicDNSSuffix\":\"tail1234.ts.net\",\"CurrentTailnet\":{\"Name\":\"mark@example.com\"}," +
        "\"User\":{\"42\":{\"ID\":42,\"LoginName\":\"mark@example.com\",\"DisplayName\":\"Mark\"}},\"SomethingNew\":{\"x\":1}}";

    public const string FreshNeedsLogin = "{\"Version\":\"1.106.4\",\"BackendState\":\"NeedsLogin\",\"AuthURL\":\"\",\"TailscaleIPs\":null,\"Self\":{\"ID\":\"\",\"HostName\":\"couchbox\",\"DNSName\":\"\",\"Online\":false},\"Health\":[\"Tailscale is stopped.\"],\"User\":{}}";

    public static string SignInOutput(string url = Url, string qr = Qr) => "{\n  \"AuthURL\": \"" + url + "\",\n  \"QR\": \"" + qr + "\",\n  \"BackendState\": \"NeedsLogin\"\n}\n";
}

// ============================================================================================
// the catalog entry
// ============================================================================================

public class TailscaleCatalogTests
{
    [Fact]
    public void The_built_in_and_the_feed_source_catalogs_are_identical_and_keep_serial_12()
    {
        Assert.Equal(TsRepo.Read("store/catalog.json"), TsRepo.Read(TsRepo.Builtin));
        Assert.Equal(12, Catalog.Parse(TsRepo.Read("store/catalog.json")).Serial);
        Assert.Equal(12, Catalog.Parse(TsRepo.Read(TsRepo.Builtin)).Serial);
    }

    [Fact]
    public void The_entry_is_valid_for_both_cpus_and_says_what_the_owner_asked()
    {
        var app = TsRepo.TailscaleEntry();
        Assert.Equal(("Tailscale", "Reach this box from your own devices, away from home", "system"), (app.Name, app.Short, app.Kind));
        Assert.Equal(["x86_64", "aarch64"], app.Architectures);
        Assert.Equal(("80 MB", "40 MB", 250000000L), (app.Size, app.Download, app.NeedBytes));
        Assert.Equal("Off until you sign in on the TV. Only you choose what it opens.", app.Note);
        Assert.True(app.SupportsArch("x86_64"));
        Assert.True(app.SupportsArch("aarch64"));
        Assert.False(app.SupportsArch("riscv64"));
        Assert.Equal("1.106.4", app.System!.Version);
    }

    [Fact]
    public void Each_cpu_gets_its_own_pinned_official_tarball()
    {
        var sys = TsRepo.TailscaleEntry().System!;
        var x = sys.PayloadFor("x86_64")!;
        Assert.Equal("https://pkgs.tailscale.com/stable/tailscale_1.106.4_amd64.tgz", x.Url);
        Assert.Equal((41759804L, "b2ed0c7b6109669d690ceef57e9112a0fc24f45c5cafacdc2ae999a91d1050f1", "tailscale_1.106.4_amd64/"), (x.Size, x.Sha256, x.Prefix));
        Assert.Equal(["tailscale", "tailscaled"], x.Files!.Select(f => f.Name).ToArray());
        Assert.All(x.Files!, f => Assert.True(f.Executable));
        Assert.Equal("b96607410afcb8e8d24d03ae98ab34202879955e5b6742f08db590d73d0a6f88", x.Files![0].Sha256);
        Assert.Equal("cd3b87de81ef21bc312c0ea16339264593e1f6671df45ddd0e31b82d6c54d6b0", x.Files[1].Sha256);
        var a = sys.PayloadFor("aarch64")!;
        Assert.Equal("https://pkgs.tailscale.com/stable/tailscale_1.106.4_arm64.tgz", a.Url);
        Assert.Equal((38399642L, "60f9338104b1fef6cb1a9bfc2343ada46af245f31ec725851df267b8fa4d987d", "tailscale_1.106.4_arm64/"), (a.Size, a.Sha256, a.Prefix));
        Assert.Equal("701dfbd9be1a5170423bd5b01a6e8d21d27cfc692915b5bc28d0557dc8320629", a.Files![0].Sha256);
        Assert.Equal("809ee38942ec903502357dc664d34c62258c5589456cbb939aa715b0a08203c3", a.Files[1].Sha256);
    }

    [Fact]
    public void The_service_is_tailscaled_with_state_on_the_data_partition_and_no_exit_node_or_update_words()
    {
        var service = TsRepo.TailscaleEntry().System!.Service!;
        Assert.Equal("tailscaled", service.Exec);
        Assert.Equal(
            ["--state={state}/tailscaled.state", "--statedir={state}", "--socket={run}/tailscaled.sock", "--tun=tailscale0", "--port=41641"],
            service.Args);
        Assert.All(service.Args!, a => Assert.True(Catalog.ValidArg(a)));
        var paths = new AppsPaths();
        Assert.StartsWith("/var/lib/couchbox/", SystemUnit.StateDir(paths, "tailscale"));
        Assert.StartsWith("/var/lib/couchbox/", SystemUnit.AppDir(paths, "tailscale"));
        var unit = SystemUnit.Build(paths, "tailscale", "Tailscale", "tailscaled", service.Args!);
        Assert.Contains("--socket=/run/couchbox-app-tailscale/tailscaled.sock", unit);
        Assert.Contains("--state=/var/lib/couchbox/apps/system/tailscale/state/tailscaled.state", unit);
        Assert.DoesNotContain("network-online", unit);
        // Nothing in the unit stops tailscaled making tailscale0 (no private devices, no kernel protection, no device policy).
        foreach (var word in new[] { "PrivateDevices", "ProtectKernel", "DevicePolicy", "DeviceAllow", "NoNewPrivileges", "CapabilityBoundingSet", "ProtectSystem", "RestrictAddressFamilies", "PrivateNetwork" })
        {
            Assert.DoesNotContain(word, unit);
        }

        Assert.DoesNotContain("update", string.Join(' ', service.Args!), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void The_python_tool_rules_are_not_stricter_than_the_box_for_this_entry()
    {
        // scripts/store-feed.py check is run by CI; here the box's own reader must accept the very same file.
        Assert.NotNull(Catalog.Parse(TsRepo.Read("store/catalog.json")).Find("tailscale"));
    }
}

// ============================================================================================
// flags and parsing
// ============================================================================================

public class TailscaleFlagTests
{
    private const string Sock = "/run/couchbox-app-tailscale/tailscaled.sock";

    [Fact]
    public void Sign_in_uses_exactly_these_arguments()
    {
        Assert.Equal(
            [
                "--socket=" + Sock, "up", "--json", "--qr", "--reset", "--hostname=mybox",
                "--accept-dns=false", "--accept-routes=false", "--advertise-exit-node=false", "--advertise-routes=",
                "--exit-node=", "--ssh=false", "--netfilter-mode=off", "--shields-up=false",
            ],
            TailscaleFlags.SignIn(Sock, "mybox"));
    }

    [Fact]
    public void Turning_on_is_the_same_settings_without_json_qr_or_reset()
    {
        var on = TailscaleFlags.On(Sock, "mybox");
        Assert.Equal(TailscaleFlags.SignIn(Sock, "mybox").Where(a => a is not ("--json" or "--qr" or "--reset")), on);
        Assert.DoesNotContain("--reset", on);
        Assert.Equal(["--socket=" + Sock, "up", "--reset", .. on.Skip(2)], TailscaleFlags.OnWithReset(Sock, "mybox"));
    }

    [Fact]
    public void No_flag_ever_turns_on_an_exit_node_routes_ssh_dns_or_the_firewall()
    {
        foreach (var args in new[] { TailscaleFlags.SignIn(Sock, "x"), TailscaleFlags.On(Sock, "x"), TailscaleFlags.OnWithReset(Sock, "x") })
        {
            Assert.Contains("--advertise-exit-node=false", args);
            Assert.Contains("--advertise-routes=", args);
            Assert.Contains("--exit-node=", args);
            Assert.Contains("--ssh=false", args);
            Assert.Contains("--accept-dns=false", args);
            Assert.Contains("--accept-routes=false", args);
            Assert.Contains("--netfilter-mode=off", args);
            Assert.Contains("--shields-up=false", args);
            Assert.DoesNotContain(args, a => a.Contains("=true", StringComparison.Ordinal));
            Assert.DoesNotContain(args, a => a is "--ssh" or "--advertise-exit-node" or "--accept-dns" or "--accept-routes" or "--auth-key" || a.StartsWith("--authkey", StringComparison.Ordinal));
            Assert.DoesNotContain("update", args);
        }
    }

    [Fact]
    public void Auto_update_is_switched_off_with_set_because_up_has_no_such_flag_and_update_is_never_run()
    {
        Assert.Equal(["--socket=" + Sock, "set", "--auto-update=false", "--update-check=false"], TailscaleFlags.NoAutoUpdate(Sock));
        Assert.DoesNotContain("--auto-update=false", TailscaleFlags.SignIn(Sock, "x"));
        foreach (var args in new[] { TailscaleFlags.Down(Sock), TailscaleFlags.Logout(Sock), TailscaleFlags.Status(Sock), TailscaleFlags.NoAutoUpdate(Sock) })
        {
            Assert.DoesNotContain("update", args);
        }
    }

    [Theory]
    [InlineData("couchbox", "couchbox")]
    [InlineData("My Box_1", "mybox1")]
    [InlineData("--bad;rm -rf /", "badrm-rf")]
    [InlineData("", "couchbox")]
    [InlineData(null, "couchbox")]
    [InlineData("---", "couchbox")]
    [InlineData("ÄÖ", "couchbox")]
    public void The_box_name_is_letters_digits_and_hyphens_only(string? input, string expected) =>
        Assert.Equal(expected, TailscaleFlags.Hostname(input));
}

public class TailscaleParserTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 6, 12, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan Grace = TimeSpan.FromSeconds(30);

    private static TailscaleStatus Map(string? json, bool signIn = false, TimeSpan? unreachable = null)
    {
        var reading = TailscaleParser.Read(json, Now);
        return TailscaleParser.Map(reading, signIn, unreachable ?? TimeSpan.Zero, Grace);
    }

    [Fact]
    public void Running_is_signed_in_with_our_own_fields_and_unknown_fields_ignored()
    {
        var s = Map(TsJson.Running());
        Assert.Equal(TailscaleStates.SignedIn, s.State);
        Assert.Equal("mark@example.com", s.Login);
        Assert.Equal("couchbox", s.Device);
        Assert.Equal("couchbox.tail1234.ts.net", s.DnsName);
        Assert.Equal("100.101.102.103", s.Ip4);
        Assert.Equal("fd7a:115c:a1e0::1", s.Ip6);
    }

    [Fact]
    public void The_first_100_x_address_is_chosen_even_when_another_comes_first()
    {
        var s = Map(TsJson.Running(ips: "\"192.168.1.5\",\"100.64.9.9\",\"100.90.0.1\""));
        Assert.Equal("100.64.9.9", s.Ip4);
        Assert.Null(s.Ip6);
    }

    [Fact]
    public void Stopped_is_off_and_keeps_the_login()
    {
        var s = Map(TsJson.Running(backend: "Stopped"));
        Assert.Equal(TailscaleStates.Off, s.State);
        Assert.Equal("mark@example.com", s.Login);
    }

    [Fact]
    public void Needs_login_with_nothing_before_is_not_signed_in_and_with_a_running_sign_in_is_waiting()
    {
        Assert.Equal(TailscaleStates.NotSignedIn, Map(TsJson.FreshNeedsLogin).State);
        Assert.Equal(TailscaleStates.Waiting, Map(TsJson.FreshNeedsLogin, signIn: true).State);
    }

    [Fact]
    public void Needs_login_after_having_had_a_key_means_sign_in_again()
    {
        Assert.Equal(TailscaleStates.NeedsSignInAgain, Map(TsJson.Running(backend: "NeedsLogin")).State);
        // Not while a new sign-in is already running: that is waiting.
        Assert.Equal(TailscaleStates.Waiting, Map(TsJson.Running(backend: "NeedsLogin"), signIn: true).State);
    }

    [Fact]
    public void An_expired_key_while_running_means_sign_in_again()
    {
        Assert.Equal(TailscaleStates.NeedsSignInAgain, Map(TsJson.Running(keyExpiry: "2026-12-01T00:00:00Z")).State);
        Assert.Equal(TailscaleStates.NeedsSignInAgain, Map(TsJson.Running(extraSelf: ",\"Expired\":true")).State);
        // "no expiry" is the zero time, never "expired".
        Assert.Equal(TailscaleStates.SignedIn, Map(TsJson.Running(keyExpiry: "0001-01-01T00:00:00Z")).State);
    }

    [Fact]
    public void Running_but_unable_to_reach_the_servers_is_cant_reach_only_after_a_while()
    {
        var offline = TsJson.Running(extraSelf: ",\"Online\":false").Replace("\"Online\":true,", string.Empty);
        Assert.Equal(TailscaleStates.SignedIn, Map(offline, unreachable: TimeSpan.FromSeconds(5)).State);
        Assert.Equal(TailscaleStates.CantReach, Map(offline, unreachable: TimeSpan.FromSeconds(31)).State);
        var health = TsJson.Running(health: "\"Unable to connect to the Tailscale coordination server\"");
        Assert.Equal(TailscaleStates.CantReach, Map(health, unreachable: TimeSpan.FromMinutes(2)).State);
        Assert.Equal(TailscaleStates.SignedIn, Map(TsJson.Running(health: "\"Some harmless note\""), unreachable: TimeSpan.FromMinutes(2)).State);
    }

    [Theory]
    [InlineData("Starting")]
    [InlineData("NoState")]
    [InlineData("NeedsMachineAuth")]
    [InlineData("SomethingFromTheFuture")]
    public void Anything_not_ready_is_starting(string backend) =>
        Assert.Equal(TailscaleStates.Starting, Map(TsJson.Running(backend: backend)).State);

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("not json at all")]
    [InlineData("[]")]
    [InlineData("{}")]
    [InlineData("{\"BackendState\":5}")]
    [InlineData("{\"BackendState\":\"Running\"")]
    public void Garbage_is_an_error_and_never_throws(string? json) =>
        Assert.Equal(TailscaleStates.Error, Map(json).State);

    [Fact]
    public void Odd_fields_leave_the_card_empty_instead_of_failing()
    {
        var odd = "{\"BackendState\":\"Running\",\"Self\":{\"DNSName\":\"bad name!.ts.net.\",\"UserID\":\"x\",\"TailscaleIPs\":[\"nope\",5],\"HostName\":\"\\u0007ok\"},\"Health\":\"text\",\"User\":[]}";
        var s = Map(odd);
        Assert.Equal(TailscaleStates.SignedIn, s.State);
        Assert.Null(s.DnsName);
        Assert.Null(s.Ip4);
        Assert.Null(s.Login);
        Assert.Equal("ok", s.Device);
    }
}

public class TailscaleSignInValidationTests
{
    [Theory]
    [InlineData("https://login.tailscale.com/a/abc123XYZ", true)]
    [InlineData("https://login.tailscale.com/a/0", true)]
    [InlineData("http://login.tailscale.com/a/abc", false)]
    [InlineData("https://login.tailscale.com.evil.example/a/abc", false)]
    [InlineData("https://evil.example/a/abc", false)]
    [InlineData("https://login.tailscale.com@evil.example/a/abc", false)]
    [InlineData("https://login.tailscale.com/a/abc/", false)]
    [InlineData("https://login.tailscale.com/a/abc?x=1", false)]
    [InlineData("https://login.tailscale.com/a/ab c", false)]
    [InlineData("https://login.tailscale.com/a/", false)]
    [InlineData("https://login.tailscale.com/x/abc", false)]
    [InlineData("javascript:alert(1)", false)]
    [InlineData("https://login.tailscale.com/a/abc\n", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void Only_a_tailscale_login_address_is_accepted(string? url, bool ok) => Assert.Equal(ok, TailscaleSignIn.ValidAuthUrl(url));

    [Fact]
    public void Only_a_small_png_data_url_is_accepted()
    {
        Assert.True(TailscaleSignIn.ValidQr(TsJson.Qr));
        Assert.False(TailscaleSignIn.ValidQr("data:image/svg+xml;base64,PHN2Zz4="));
        Assert.False(TailscaleSignIn.ValidQr("data:text/html;base64,PGI+"));
        Assert.False(TailscaleSignIn.ValidQr("https://evil.example/qr.png"));
        Assert.False(TailscaleSignIn.ValidQr("javascript:alert(1)"));
        Assert.False(TailscaleSignIn.ValidQr(TailscaleSignIn.QrPrefix));
        Assert.False(TailscaleSignIn.ValidQr(TailscaleSignIn.QrPrefix + "abc\"onerror=\"x"));
        Assert.False(TailscaleSignIn.ValidQr(TailscaleSignIn.QrPrefix + new string('A', 200 * 1024)));
        Assert.True(TailscaleSignIn.ValidQr(TailscaleSignIn.QrPrefix + new string('A', 150 * 1024)));
        Assert.False(TailscaleSignIn.ValidQr(null));
    }

    [Fact]
    public void The_output_file_is_read_as_it_grows_and_a_cut_off_object_is_ignored()
    {
        Assert.Null(TailscaleSignIn.Parse(null).AuthUrl);
        Assert.Null(TailscaleSignIn.Parse("{\"AuthURL\":\"https://login.tailscale.com/a/ab").AuthUrl);
        var both = TailscaleSignIn.Parse(TsJson.SignInOutput() + "{\"BackendState\":\"Running\"}\n{\"Auth");
        Assert.Equal(TsJson.Url, both.AuthUrl);
        Assert.Equal(TsJson.Qr, both.Qr);
        Assert.Equal("Running", both.Backend);
        // A bad address in a later object does not replace a good one; braces inside strings do not confuse it.
        var tricky = TailscaleSignIn.Parse("{\"x\":\"}{\",\"AuthURL\":\"" + TsJson.Url + "\"}{\"AuthURL\":\"https://evil.example/a/x\"}");
        Assert.Equal(TsJson.Url, tricky.AuthUrl);
    }
}

// ============================================================================================
// the root helper
// ============================================================================================

/// <summary>Stands in for tailscale, systemctl and systemd-run: records every command and answers from a script.</summary>
public sealed class TsSystem : IAppsSystem
{
    public string Arch => "x86_64";

    public List<string> Calls { get; } = [];

    public string StatusJson { get; set; } = TsJson.FreshNeedsLogin;

    public bool StatusFails { get; set; }

    public bool DaemonActive { get; set; } = true;

    public bool SignInActive { get; set; }

    /// <summary>What the sign-in unit writes. Null: it writes nothing.</summary>
    public string? SignInOutput { get; set; } = TsJson.SignInOutput();

    public bool SystemdRunFails { get; set; }

    /// <summary>Starting the daemon's unit makes it answer.</summary>
    public bool StartFixesDaemon { get; set; }

    public HashSet<string> FailVerbs { get; } = [];

    public Task<CommandResult> RunAsync(string file, IReadOnlyList<string> args, TimeSpan timeout, CancellationToken ct)
    {
        lock (Calls)
        {
            Calls.Add(file + " " + string.Join(' ', args));
        }

        if (file.EndsWith("systemd-run", StringComparison.Ordinal))
        {
            if (SystemdRunFails)
            {
                return Task.FromResult(new CommandResult(1, "", ""));
            }

            var target = args.First(a => a.StartsWith("--property=StandardOutput=truncate:", StringComparison.Ordinal))["--property=StandardOutput=truncate:".Length..];
            if (SignInOutput is not null)
            {
                File.WriteAllText(target, SignInOutput);
            }

            SignInActive = true;
            return Task.FromResult(new CommandResult(0, "", ""));
        }

        if (file.EndsWith("systemctl", StringComparison.Ordinal))
        {
            var unit = args[^1];
            if (args[0] == "is-active")
            {
                var active = unit.Contains("signin", StringComparison.Ordinal) ? SignInActive : DaemonActive;
                return Task.FromResult(new CommandResult(active ? 0 : 3, "", ""));
            }

            if (args[0] == "start" && StartFixesDaemon)
            {
                DaemonActive = true;
                StatusFails = false;
            }

            if (args[0] == "stop" && unit.Contains("signin", StringComparison.Ordinal))
            {
                SignInActive = false;
            }

            return Task.FromResult(new CommandResult(0, "", ""));
        }

        if (file.EndsWith("/tailscale", StringComparison.Ordinal))
        {
            var verb = args[1];
            if (verb == "status")
            {
                return Task.FromResult(StatusFails ? new CommandResult(1, "", "no daemon") : new CommandResult(0, StatusJson, ""));
            }

            return Task.FromResult(new CommandResult(FailVerbs.Contains(verb) ? 1 : 0, "", ""));
        }

        return Task.FromResult(new CommandResult(0, "", ""));
    }

    public (long Free, long Total) DiskSpace(string path) => (100L << 30, 200L << 30);

    public Task<bool> IsOnlineAsync(IReadOnlyList<(string Host, int Port)> endpoints, CancellationToken ct) => Task.FromResult(true);

    public Task DownloadAsync(string url, string destination, long expectedSize, Action<long> progress, CancellationToken ct) => Task.CompletedTask;

    public Task<string> Sha256Async(string path, CancellationToken ct) => Task.FromResult(string.Empty);

    public void TouchLastInput()
    {
    }
}

public class TailscaleHelperTests : AppsTestBase
{
    private readonly TsSystem _ts = new();
    private readonly WebTestClock _clock = new(new DateTimeOffset(2026, 12, 6, 12, 0, 0, TimeSpan.Zero));

    private TailscaleHelper Helper(bool installed = true, string? host = "My Box_1")
    {
        if (installed)
        {
            InstalledStore.Write(Paths, [new InstalledApp("tailscale", "1.106.4", "system", "", "", [], DateTimeOffset.UtcNow, "x86_64", [], "Tailscale", "tailscaled", [])]);
            Directory.CreateDirectory(SystemUnit.AppDir(Paths, "tailscale"));
            File.WriteAllText(Path.Combine(SystemUnit.AppDir(Paths, "tailscale"), "tailscale"), "x");
        }

        return new TailscaleHelper(
            _ts, Paths, _ => { }, _clock, () => host,
            new TailscaleTimings { AddressWait = TimeSpan.FromMilliseconds(250), Poll = TimeSpan.FromMilliseconds(10), DaemonWait = TimeSpan.FromMilliseconds(100) });
    }

    private string Sock => Path.Combine(Paths.SystemRunRoot, "couchbox-app-tailscale", "tailscaled.sock");

    private string Cli => Path.Combine(SystemUnit.AppDir(Paths, "tailscale"), "tailscale");

    private string FlagFile => Path.Combine(Paths.AppsDir, "system", "tailscale", "web-door");

    private int Index(string contains) => _ts.Calls.FindIndex(c => c.Contains(contains, StringComparison.Ordinal));

    [Fact]
    public void The_default_socket_and_firewall_paths_are_the_real_ones()
    {
        var real = new AppsPaths();
        Assert.Equal("/run", real.SystemRunRoot);
        Assert.Equal("/usr/lib/couchbox/couchbox-tailnet-firewall", real.TailnetFirewallScript);
        Assert.Equal("/dev/net/tun", real.TunDevice);
        Assert.Equal("/run/couchbox-app-tailscale", SystemUnit.RunDir("tailscale"));
    }

    [Fact]
    public async Task Status_before_install_is_not_installed_and_runs_nothing()
    {
        var status = await Helper(installed: false).StatusAsync();
        Assert.Equal(TailscaleStates.NotInstalled, status.State);
        Assert.Empty(_ts.Calls);
    }

    [Fact]
    public async Task Status_asks_the_cli_as_root_with_the_socket_in_the_run_folder()
    {
        _ts.StatusJson = TsJson.Running();
        var status = await Helper().StatusAsync();
        Assert.Equal(TailscaleStates.SignedIn, status.State);
        Assert.Equal($"{Cli} --socket={Sock} status --json", Assert.Single(_ts.Calls));
        Assert.False(status.WebDoor);
        Directory.CreateDirectory(Path.GetDirectoryName(FlagFile)!);
        File.WriteAllText(FlagFile, "on\n");
        Assert.True((await Helper().StatusAsync()).WebDoor);
    }

    [Fact]
    public async Task A_daemon_that_does_not_answer_is_starting_if_the_unit_runs_and_an_error_if_it_does_not()
    {
        _ts.StatusFails = true;
        Assert.Equal(TailscaleStates.Starting, (await Helper().StatusAsync()).State);
        _ts.DaemonActive = false;
        Assert.Equal(TailscaleStates.Error, (await Helper().StatusAsync()).State);
        _ts.StatusFails = false;
        _ts.StatusJson = "garbage";
        Assert.Equal(TailscaleStates.Error, (await Helper().StatusAsync()).State);
    }

    [Fact]
    public async Task Unreachable_only_becomes_cant_reach_after_the_grace_time()
    {
        _ts.StatusJson = TsJson.Running(health: "\"Unable to connect to the Tailscale coordination server\"");
        var helper = Helper();
        Assert.Equal(TailscaleStates.SignedIn, (await helper.StatusAsync()).State);
        _clock.Advance(TimeSpan.FromSeconds(31));
        Assert.Equal(TailscaleStates.CantReach, (await helper.StatusAsync()).State);
        _ts.StatusJson = TsJson.Running();
        Assert.Equal(TailscaleStates.SignedIn, (await helper.StatusAsync()).State);
    }

    [Fact]
    public async Task Sign_in_runs_a_transient_unit_with_the_exact_flags_and_returns_the_address_and_qr()
    {
        var helper = Helper();
        var result = await helper.SignInAsync();
        Assert.True(result.Ok, result.Message);
        var status = result.Tailscale!;
        Assert.Equal(TailscaleStates.Waiting, status.State);
        Assert.Equal(TsJson.Url, status.AuthUrl);
        Assert.Equal(TsJson.Qr, status.Qr);
        var run = _ts.Calls.Single(c => c.StartsWith("/usr/bin/systemd-run ", StringComparison.Ordinal));
        var expected = "/usr/bin/systemd-run --quiet --unit=couchbox-tailscale-signin --collect --property=RuntimeMaxSec=600 --property=UMask=0077 "
            + $"--property=StandardOutput=truncate:{Path.Combine(Paths.SystemRunRoot, "couchbox-app-tailscale", "signin.json")} --property=StandardError=null -- "
            + $"{Cli} --socket={Sock} up --json --qr --reset --hostname=mybox1 --accept-dns=false --accept-routes=false --advertise-exit-node=false "
            + "--advertise-routes= --exit-node= --ssh=false --netfilter-mode=off --shields-up=false";
        Assert.Equal(expected, run);
        // Auto-update is switched off once the sign-in has begun; a previous sign-in was stopped first.
        Assert.Contains($"{Cli} --socket={Sock} set --auto-update=false --update-check=false", _ts.Calls);
        Assert.True(Index("systemctl stop couchbox-tailscale-signin.service") < Index("systemd-run"));
    }

    [Fact]
    public async Task Sign_in_is_refused_politely_when_not_installed_not_ready_or_already_signed_in()
    {
        var none = await Helper(installed: false).SignInAsync();
        Assert.False(none.Ok);
        Assert.Equal(TailscaleSentences.NotInstalled, none.Message);

        _ts.StatusFails = true;
        var notReady = await Helper().SignInAsync();
        Assert.Equal(TailscaleSentences.NotReady, notReady.Message);
        Assert.DoesNotContain(_ts.Calls, c => c.Contains("systemd-run"));

        _ts.StatusFails = false;
        _ts.StatusJson = TsJson.Running();
        var already = await Helper().SignInAsync();
        Assert.True(already.Ok);
        Assert.Equal(TailscaleStates.SignedIn, already.Tailscale!.State);
        Assert.DoesNotContain(_ts.Calls, c => c.Contains("systemd-run"));
    }

    [Fact]
    public async Task Sign_in_with_the_daemon_stopped_starts_its_unit_first()
    {
        _ts.StatusFails = true;
        _ts.DaemonActive = false;
        _ts.StartFixesDaemon = true;
        var result = await Helper().SignInAsync();
        Assert.True(result.Ok, result.Message);
        Assert.Equal(TailscaleStates.Waiting, result.Tailscale!.State);
        Assert.True(Index("systemctl start couchbox-app-tailscale.service") >= 0);
        Assert.True(Index("systemctl start couchbox-app-tailscale.service") < Index("systemd-run"));
    }

    [Fact]
    public async Task Sign_in_fails_plainly_when_the_daemon_cannot_be_started()
    {
        _ts.StatusFails = true;
        _ts.DaemonActive = false;
        var result = await Helper().SignInAsync();
        Assert.False(result.Ok);
        Assert.Equal(TailscaleSentences.NotReady, result.Message);
        Assert.True(Index("systemctl start couchbox-app-tailscale.service") >= 0);
        Assert.DoesNotContain(_ts.Calls, c => c.Contains("systemd-run"));
    }

    [Theory]
    [InlineData("https://evil.example/a/abc123")]
    [InlineData("javascript:alert(1)")]
    [InlineData("https://login.tailscale.com.evil.example/a/abc")]
    [InlineData("http://login.tailscale.com/a/abc")]
    public async Task A_sign_in_address_that_does_not_look_right_says_it_did_not_work_and_stops_the_unit(string url)
    {
        _ts.SignInOutput = TsJson.SignInOutput(url: url);
        var result = await Helper().SignInAsync();
        Assert.False(result.Ok);
        Assert.Equal(TailscaleSentences.DidNotWork, result.Message);
        Assert.False(_ts.SignInActive);
    }

    [Theory]
    [InlineData("data:text/html;base64,PGI+")]
    [InlineData("https://evil.example/qr.png")]
    public async Task A_qr_that_does_not_look_right_says_it_did_not_work(string qr)
    {
        _ts.SignInOutput = TsJson.SignInOutput(qr: qr);
        var result = await Helper().SignInAsync();
        Assert.Equal(TailscaleSentences.DidNotWork, result.Message);
        Assert.False(_ts.SignInActive);
    }

    [Fact]
    public async Task A_huge_qr_is_refused()
    {
        _ts.SignInOutput = TsJson.SignInOutput(qr: TailscaleSignIn.QrPrefix + new string('A', 300 * 1024));
        var result = await Helper().SignInAsync();
        Assert.False(result.Ok);
        Assert.False(_ts.SignInActive);
    }

    [Fact]
    public async Task A_sign_in_that_prints_nothing_times_out_stops_the_unit_and_says_it_did_not_work()
    {
        _ts.SignInOutput = null;
        var result = await Helper().SignInAsync();
        Assert.False(result.Ok);
        Assert.Equal(TailscaleSentences.DidNotWork, result.Message);
        Assert.False(_ts.SignInActive);
        Assert.False(File.Exists(Path.Combine(Paths.SystemRunRoot, "couchbox-app-tailscale", "signin.json")));
    }

    [Fact]
    public async Task A_unit_that_cannot_start_says_it_did_not_work()
    {
        _ts.SystemdRunFails = true;
        Assert.Equal(TailscaleSentences.DidNotWork, (await Helper().SignInAsync()).Message);
    }

    [Fact]
    public async Task Cancel_stops_the_unit_and_deletes_its_file()
    {
        var helper = Helper();
        await helper.SignInAsync();
        Assert.True(_ts.SignInActive);
        var result = await helper.CancelSignInAsync();
        Assert.True(result.Ok);
        Assert.False(_ts.SignInActive);
        Assert.Equal(TailscaleStates.NotSignedIn, result.Tailscale!.State);
        Assert.False(File.Exists(helper.SignInFile));
    }

    [Fact]
    public async Task A_waiting_status_with_a_bad_file_has_no_address_and_a_finished_sign_in_is_not_waiting()
    {
        var helper = Helper();
        await helper.SignInAsync();
        File.WriteAllText(helper.SignInFile, TsJson.SignInOutput(url: "https://evil.example/a/x"));
        var bad = await helper.StatusAsync();
        Assert.Equal(TailscaleStates.Waiting, bad.State);
        Assert.Null(bad.AuthUrl);
        Assert.Null(bad.Qr);
        _ts.SignInActive = false;
        Assert.Equal(TailscaleStates.NotSignedIn, (await helper.StatusAsync()).State);
    }

    [Fact]
    public async Task Turning_on_runs_up_with_the_same_flags_and_no_json_qr_or_reset()
    {
        _ts.StatusJson = TsJson.Running(backend: "Stopped");
        var result = await Helper().SetOnAsync(true);
        Assert.True(result.Ok);
        var up = _ts.Calls.Single(c => c.Contains(" up ", StringComparison.Ordinal));
        Assert.Equal(
            $"{Cli} --socket={Sock} up --hostname=mybox1 --accept-dns=false --accept-routes=false --advertise-exit-node=false --advertise-routes= --exit-node= --ssh=false --netfilter-mode=off --shields-up=false",
            up);
        Assert.Contains("set --auto-update=false --update-check=false", string.Join('\n', _ts.Calls));
    }

    [Fact]
    public async Task If_up_is_refused_it_is_tried_once_more_with_reset_and_then_gives_up_plainly()
    {
        var helper = Helper();
        _ts.FailVerbs.Add("up");
        var result = await helper.SetOnAsync(true);
        Assert.False(result.Ok);
        Assert.Equal(TailscaleSentences.DidNotWork, result.Message);
        Assert.Equal(2, _ts.Calls.Count(c => c.Contains(" up ", StringComparison.Ordinal)));
        Assert.Contains(_ts.Calls, c => c.Contains(" up --reset ", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Turning_off_is_tailscale_down_and_failure_is_a_plain_sentence()
    {
        var helper = Helper();
        Assert.True((await helper.SetOnAsync(false)).Ok);
        Assert.Contains($"{Cli} --socket={Sock} down", _ts.Calls);
        _ts.FailVerbs.Add("down");
        Assert.Equal(TailscaleSentences.DidNotWork, (await helper.SetOnAsync(false)).Message);
    }

    [Fact]
    public async Task Sign_out_closes_the_web_door_first_then_stops_the_sign_in_and_logs_out()
    {
        var helper = Helper();
        Directory.CreateDirectory(Path.GetDirectoryName(FlagFile)!);
        File.WriteAllText(FlagFile, "on\n");
        _ts.SignInActive = true;
        _ts.StatusJson = TsJson.Running();
        var result = await helper.SignOutAsync();
        Assert.True(result.Ok);
        Assert.False(File.Exists(FlagFile));
        Assert.False(_ts.SignInActive);
        Assert.True(Index("/test/couchbox-tailnet-firewall") >= 0);
        Assert.True(Index("/test/couchbox-tailnet-firewall") < Index(" logout"));
        Assert.Contains($"{Cli} --socket={Sock} logout", _ts.Calls);
    }

    [Fact]
    public async Task A_failed_logout_is_a_plain_sentence_but_the_door_stays_closed()
    {
        var helper = Helper();
        Directory.CreateDirectory(Path.GetDirectoryName(FlagFile)!);
        File.WriteAllText(FlagFile, "on\n");
        _ts.FailVerbs.Add("logout");
        var result = await helper.SignOutAsync();
        Assert.False(result.Ok);
        Assert.False(File.Exists(FlagFile));
    }

    [Fact]
    public async Task The_web_door_switch_writes_or_deletes_the_flag_and_refreshes_the_firewall()
    {
        var helper = Helper();
        var on = await helper.SetWebDoorAsync(true);
        Assert.True(on.Ok);
        Assert.True(File.Exists(FlagFile));
        Assert.True(on.Tailscale!.WebDoor);
        Assert.Equal(1, _ts.Calls.Count(c => c == "/test/couchbox-tailnet-firewall "));
        var off = await helper.SetWebDoorAsync(false);
        Assert.False(File.Exists(FlagFile));
        Assert.False(off.Tailscale!.WebDoor);
        Assert.Equal(2, _ts.Calls.Count(c => c == "/test/couchbox-tailnet-firewall "));
        // Not installed: nothing is written.
        _ts.Calls.Clear();
        var none = Path.Combine(Tmp.FullName, "other");
        Assert.False((await new TailscaleHelper(_ts, Paths with { AppsDir = none }, _ => { }, _clock).SetWebDoorAsync(true)).Ok);
    }

    [Fact]
    public async Task Before_remove_signs_out_and_closes_the_door_and_never_throws_even_when_logout_fails()
    {
        var helper = Helper();
        Directory.CreateDirectory(Path.GetDirectoryName(FlagFile)!);
        File.WriteAllText(FlagFile, "on\n");
        _ts.FailVerbs.Add("logout");
        await helper.BeforeRemoveAsync();
        Assert.False(File.Exists(FlagFile));
        Assert.Contains(_ts.Calls, c => c.EndsWith(" logout", StringComparison.Ordinal));
    }

    [Fact]
    public async Task The_tun_device_is_loaded_only_when_it_is_missing()
    {
        var helper = Helper();
        await helper.EnsureTunAsync();
        Assert.Contains("/usr/sbin/modprobe tun", _ts.Calls);
        _ts.Calls.Clear();
        File.WriteAllText(Paths.TunDevice, "");
        await helper.EnsureTunAsync();
        Assert.Empty(_ts.Calls);
    }

    [Fact]
    public async Task The_dispatcher_knows_the_tailscale_ops_and_only_those_with_no_arguments()
    {
        InstalledStore.Write(Paths, []);
        var core = NewCore();
        var dispatcher = new AppsDispatcher(core, _ => { });
        foreach (var op in new[] { "ts-status", "ts-signin", "ts-cancel", "ts-on", "ts-off", "ts-signout", "ts-webdoor-on", "ts-webdoor-off" })
        {
            var reply = await dispatcher.HandleAsync($"{{\"op\":\"{op}\",\"id\":\"../../etc\"}}", CancellationToken.None);
            Assert.DoesNotContain("Unknown request", reply);
        }

        Assert.Contains("Unknown request", await dispatcher.HandleAsync("{\"op\":\"ts-exec\"}", CancellationToken.None));
        Assert.Contains("\"state\":\"not-installed\"", await dispatcher.HandleAsync("{\"op\":\"ts-status\"}", CancellationToken.None));
    }
}

// ============================================================================================
// install and remove through the normal system path
// ============================================================================================

public class TailscaleInstallTests : AppsTestBase
{
    private const string Id = "tailscale";

    private static readonly Dictionary<string, byte[]> Files = new()
    {
        ["tailscale"] = Encoding.UTF8.GetBytes("#!/bin/sh\nexit 0\n"),
        ["tailscaled"] = Encoding.UTF8.GetBytes("#!/bin/sh\nexit 0\n# daemon\n"),
    };

    private string AppDir => Path.Combine(Paths.AppsDir, "system", Id, "app");

    private string Root => Path.Combine(Paths.AppsDir, "system", Id);

    private string FlagFile => Path.Combine(Root, "web-door");

    // The real catalog entry, with the x86_64 payload replaced by a tiny tarball made here.
    private (AppsCore Core, byte[] Tgz) Setup()
    {
        var tgz = SystemKit.Tgz(Files, "tailscale_1.106.4_amd64/");
        var node = JsonNode.Parse(TsRepo.Read("store/catalog.json"))!.AsObject();
        var app = node["apps"]!.AsArray().Single(a => a!["id"]!.GetValue<string>() == Id)!.AsObject();
        var payload = app["system"]!["payloads"]!.AsArray().Single(p => p!["arch"]!.GetValue<string>() == "x86_64")!.AsObject();
        payload["size"] = tgz.Length;
        payload["sha256"] = TestCatalog.Sha(tgz);
        foreach (var f in payload["files"]!.AsArray())
        {
            f!["sha256"] = TestCatalog.Sha(Files[f["name"]!.GetValue<string>()]);
        }

        System.DownloadFor = _ => tgz;
        System.Download = tgz;
        return (NewCore(Catalog.Parse(node.ToJsonString())), tgz);
    }

    private async Task<AppsJobStatus> RunInstall(AppsCore core)
    {
        var started = await core.StartInstallAsync(Id);
        Assert.True(started.Ok, started.Message);
        await core.Work;
        return core.Status;
    }

    [Fact]
    public async Task Install_puts_the_files_on_the_data_partition_writes_the_exact_unit_and_opens_the_firewall_script()
    {
        var (core, _) = Setup();
        Assert.Equal(AppsJobStates.Done, (await RunInstall(core)).State);
        Assert.True(File.Exists(Path.Combine(AppDir, "tailscale")));
        Assert.True(File.Exists(Path.Combine(AppDir, "tailscaled")));
        Assert.True(File.GetUnixFileMode(Path.Combine(AppDir, "tailscaled")).HasFlag(UnixFileMode.UserExecute));
        // A/B: payload and state sit on the data partition (/var/lib/couchbox/apps in the real paths), not the OS slot.
        Assert.StartsWith(Paths.AppsDir, AppDir);
        Assert.Equal(Path.Combine(Root, "state"), SystemUnit.StateDir(Paths, Id));
        var unit = File.ReadAllText(Path.Combine(Paths.UnitDir, "couchbox-app-tailscale.service"));
        var stateDir = Path.Combine(Root, "state");
        Assert.Contains(
            $"ExecStart={AppDir}/tailscaled \"--state={stateDir}/tailscaled.state\" \"--statedir={stateDir}\" \"--socket=/run/couchbox-app-tailscale/tailscaled.sock\" \"--tun=tailscale0\" \"--port=41641\"",
            unit);
        Assert.Contains("RuntimeDirectory=couchbox-app-tailscale", unit);
        Assert.DoesNotContain("network-online", unit);
        Assert.DoesNotContain("PrivateDevices", unit);
        Assert.Contains("/usr/sbin/modprobe tun", System.Calls);
        Assert.Contains("/test/couchbox-tailnet-firewall ", System.Calls);
        Assert.Equal("tailscale", Assert.Single(InstalledStore.Read(Paths)).Id);
        Assert.False(File.Exists(FlagFile));
    }

    [Fact]
    public async Task A_download_that_does_not_match_leaves_the_box_as_it_was()
    {
        var (core, _) = Setup();
        System.DownloadFor = _ => [1, 2, 3];
        var status = await RunInstall(core);
        Assert.Equal(AppsJobStates.Failed, status.State);
        Assert.Equal("Couldn't finish installing Tailscale. Nothing on your box changed. Try again.", status.Message);
        Assert.False(File.Exists(Path.Combine(Paths.UnitDir, "couchbox-app-tailscale.service")));
        Assert.False(Directory.Exists(Root));
        Assert.False(File.Exists(Paths.InstalledFile));
        Assert.DoesNotContain("/test/couchbox-tailnet-firewall ", System.Calls);
    }

    [Fact]
    public async Task A_unit_that_will_not_start_leaves_the_box_as_it_was()
    {
        var (core, _) = Setup();
        System.UnitActive = false;
        Assert.Equal(AppsJobStates.Failed, (await RunInstall(core)).State);
        Assert.False(Directory.Exists(Root));
        Assert.False(File.Exists(Paths.InstalledFile));
    }

    [Fact]
    public async Task It_is_not_offered_for_a_cpu_with_no_payload()
    {
        var (core, _) = Setup();
        System.Arch = "riscv64";
        var result = await core.StartInstallAsync(Id);
        Assert.False(result.Ok);
        Assert.Equal(AppsCodes.Arch, result.Code);
    }

    [Fact]
    public async Task Remove_signs_out_first_deletes_the_flag_the_files_and_the_state_then_refreshes_the_firewall()
    {
        var (core, _) = Setup();
        await RunInstall(core);
        File.WriteAllText(FlagFile, "on\n");
        File.WriteAllText(Path.Combine(Root, "state", "tailscaled.state"), "secret");
        System.ClearCalls();
        var started = core.StartRemove(Id);
        Assert.True(started.Ok);
        await core.Work;
        Assert.Equal(AppsJobStates.Done, core.Status.State);
        var calls = System.Calls;
        var logout = calls.ToList().FindIndex(c => c.EndsWith(" logout", StringComparison.Ordinal));
        var stop = calls.ToList().FindIndex(c => c.EndsWith("systemctl stop couchbox-app-tailscale.service", StringComparison.Ordinal));
        var firewalls = calls.Select((c, i) => (c, i)).Where(t => t.c == "/test/couchbox-tailnet-firewall ").Select(t => t.i).ToList();
        Assert.True(logout >= 0 && logout < stop, "sign out comes before the daemon is stopped");
        Assert.Equal(2, firewalls.Count);
        Assert.True(firewalls[^1] > stop, "the last firewall refresh is after the removal");
        Assert.False(Directory.Exists(Root));
        Assert.False(File.Exists(FlagFile));
        Assert.False(File.Exists(Path.Combine(Paths.UnitDir, "couchbox-app-tailscale.service")));
        Assert.Empty(InstalledStore.Read(Paths));
    }
}

// ============================================================================================
// the TV page
// ============================================================================================

public class TailscalePageTests : IDisposable
{
    private readonly DirectoryInfo _tmp = Directory.CreateTempSubdirectory("couchbox-tspage-");
    private readonly MockTailscaleClient _client = new();
    private readonly PinStore _pins;
    private int _webDoorTold;

    public TailscalePageTests()
    {
        _pins = new PinStore(new PinPaths { Directory = Path.Combine(_tmp.FullName, "pin") });
        Assert.True(_pins.Create("1234"));
    }

    public void Dispose() => _tmp.Delete(true);

    private TailscalePageModel Page() => new(_client, _pins, () =>
    {
        _webDoorTold++;
        return Task.CompletedTask;
    });

    private static TailscaleStatus SignedIn(bool webDoor = false, string state = TailscaleStates.SignedIn) =>
        new(state, "mark@example.com", "couchbox", "couchbox.tail1234.ts.net", "100.101.102.103", "fd7a:115c:a1e0::1", WebDoor: webDoor);

    private static void Digits(TailscalePageModel vm, string digits)
    {
        foreach (var c in digits)
        {
            Assert.True(vm.HandleText(c.ToString()));
        }
    }

    private async Task Load(TailscalePageModel vm, TailscaleStatus? status)
    {
        _client.Current = status;
        await vm.RefreshAsync();
    }

    private static string[] Labels(TailscalePageModel vm) => vm.Buttons.Select(b => b.Label).ToArray();

    /// <summary>Presses a button, types the right PIN and waits for the helper call.</summary>
    private async Task Do(TailscalePageModel vm, string id)
    {
        vm.Activate(id);
        Assert.Equal(TailscaleView.Pin, vm.View);
        Digits(vm, "1234");
        await vm.Work;
    }

    [Fact]
    public async Task Before_the_helper_answers_there_is_nothing_to_press()
    {
        var vm = Page();
        Assert.Equal(TailscalePageModel.StartingText, vm.StatusLine);
        Assert.Empty(vm.Buttons);
        await Load(vm, null);
        Assert.Equal(TailscalePageModel.UnavailableText, vm.StatusLine);
        Assert.Empty(vm.Buttons);
        Assert.False(vm.Handle(NavCommand.Back));
    }

    [Fact]
    public async Task Not_signed_in_says_so_and_offers_sign_in_behind_the_pin()
    {
        var vm = Page();
        await Load(vm, new TailscaleStatus(TailscaleStates.NotSignedIn));
        Assert.Equal("Not signed in.", vm.StatusLine);
        Assert.Equal(["Sign in"], Labels(vm));
        vm.Handle(NavCommand.Select);
        Assert.Equal(TailscaleView.Pin, vm.View);
        Assert.Equal("Enter your PIN to sign in to Tailscale", vm.Pin!.Prompt);
        Assert.Empty(_client.Calls);
        // Wrong PIN: still on the pad, nothing happened.
        Digits(vm, "0000");
        Assert.Equal(TailscaleView.Pin, vm.View);
        Assert.Empty(_client.Calls);
        // Esc on the pad is back on the page.
        Assert.True(vm.Handle(NavCommand.Back));
        Assert.Equal(TailscaleView.Main, vm.View);
        Assert.Null(vm.Pin);
    }

    [Fact]
    public async Task Sign_in_shows_the_qr_the_address_without_https_and_the_waiting_line()
    {
        var vm = Page();
        await Load(vm, new TailscaleStatus(TailscaleStates.NotSignedIn));
        await Do(vm, TailscalePageModel.SignInId);
        Assert.Equal(["sign-in"], _client.Calls);
        Assert.Equal(TailscaleView.SignIn, vm.View);
        Assert.Equal("Sign in to Tailscale", vm.Heading);
        Assert.StartsWith("data:image/png;base64,", vm.Qr);
        Assert.Equal("login.tailscale.com/a/abc123", vm.LoginAddress);
        Assert.Equal("Waiting for you to finish signing in on your phone.", vm.StatusLine);
        Assert.Equal("Scan this with your phone, or type the address. Then sign in to Tailscale.", TailscalePageModel.ScanText);
        Assert.Equal(["Cancel", "Done"], Labels(vm));
    }

    [Theory]
    [InlineData(TailscaleStates.Error)]
    [InlineData(TailscaleStates.NotSignedIn)]
    [InlineData(null)]
    public async Task The_sign_in_screen_says_it_did_not_work_when_tailscale_stops_or_the_sign_in_ends(string? state)
    {
        var vm = Page();
        await Load(vm, new TailscaleStatus(TailscaleStates.NotSignedIn));
        await Do(vm, TailscalePageModel.SignInId);
        Assert.False(vm.Failed);
        await Load(vm, state is null ? null : new TailscaleStatus(state));
        Assert.Equal(TailscaleView.SignIn, vm.View);
        Assert.True(vm.Failed);
        Assert.Equal(TailscalePageModel.DidNotWorkText, vm.StatusLine);
        Assert.Equal(["Try again", "Cancel"], Labels(vm));
    }

    [Fact]
    public async Task A_daemon_that_is_not_running_says_so_on_the_card_and_try_again_asks_for_the_pin()
    {
        var vm = Page();
        await Load(vm, new TailscaleStatus(TailscaleStates.Error));
        Assert.Equal(TailscalePageModel.NotRunningText, vm.StatusLine);
        Assert.Equal(["Try again"], Labels(vm));
        await Do(vm, TailscalePageModel.TryAgainId);
        Assert.Equal(["sign-in"], _client.Calls);
    }

    [Fact]
    public async Task It_moves_on_by_itself_when_signed_in_and_done_looks_again()
    {
        var vm = Page();
        await Load(vm, new TailscaleStatus(TailscaleStates.NotSignedIn));
        await Do(vm, TailscalePageModel.SignInId);
        var before = _client.StatusCalls;
        vm.Activate(TailscalePageModel.DoneId);
        await vm.Work;
        Assert.Equal(before + 1, _client.StatusCalls);
        Assert.Equal(TailscaleView.SignIn, vm.View);
        await Load(vm, SignedIn());
        Assert.Equal(TailscaleView.Main, vm.View);
        Assert.Equal("Signed in as mark@example.com", vm.StatusLine);
    }

    [Fact]
    public async Task Cancel_and_back_both_stop_the_sign_in_and_return_to_the_card()
    {
        var vm = Page();
        await Load(vm, new TailscaleStatus(TailscaleStates.NotSignedIn));
        await Do(vm, TailscalePageModel.SignInId);
        vm.Activate(TailscalePageModel.CancelId);
        await vm.Work;
        Assert.Equal("cancel", _client.Calls[^1]);
        Assert.Equal(TailscaleView.Main, vm.View);
        Assert.Equal("Not signed in.", vm.StatusLine);

        await Do(vm, TailscalePageModel.SignInId);
        Assert.True(vm.Handle(NavCommand.Back));
        await vm.Work;
        Assert.Equal("cancel", _client.Calls[^1]);
        Assert.Equal(TailscaleView.Main, vm.View);
        Assert.False(vm.Handle(NavCommand.Back));
    }

    [Fact]
    public async Task A_sign_in_that_did_not_work_says_so_and_try_again_asks_for_the_pin_again()
    {
        var vm = Page();
        await Load(vm, new TailscaleStatus(TailscaleStates.NotSignedIn));
        _client.Refuse = TailscaleSentences.DidNotWork;
        await Do(vm, TailscalePageModel.SignInId);
        Assert.Equal(TailscaleView.SignIn, vm.View);
        Assert.Equal("That didn't work. Try again.", vm.StatusLine);
        Assert.Null(vm.Qr);
        Assert.Equal(["Try again", "Cancel"], Labels(vm));
        vm.Activate(TailscalePageModel.TryAgainId);
        Assert.Equal(TailscaleView.Pin, vm.View);
    }

    [Fact]
    public async Task A_sign_in_that_ends_without_anyone_signing_in_shows_that_it_did_not_work()
    {
        var vm = Page();
        await Load(vm, new TailscaleStatus(TailscaleStates.NotSignedIn));
        await Do(vm, TailscalePageModel.SignInId);
        await Load(vm, new TailscaleStatus(TailscaleStates.NotSignedIn));
        Assert.Equal(TailscalePageModel.DidNotWorkText, vm.StatusLine);
        Assert.Equal(["Try again", "Cancel"], Labels(vm));
    }

    [Fact]
    public async Task Offline_and_not_reachable_have_their_own_words()
    {
        var vm = Page();
        await Load(vm, new TailscaleStatus(TailscaleStates.NotSignedIn));
        await Do(vm, TailscalePageModel.SignInId);
        await Load(vm, SignedIn(state: TailscaleStates.CantReach));
        Assert.Equal(TailscaleView.Main, vm.View);
        var card = Page();
        await Load(card, SignedIn(state: TailscaleStates.CantReach));
        Assert.Equal("Can't reach your Tailscale network right now.", card.StatusLine);
    }

    [Fact]
    public async Task Opening_the_page_while_a_sign_in_is_running_shows_it()
    {
        var vm = Page();
        await Load(vm, new TailscaleStatus(TailscaleStates.Waiting, AuthUrl: "https://login.tailscale.com/a/zzz", Qr: TsJson.Qr));
        Assert.Equal(TailscaleView.SignIn, vm.View);
        Assert.Equal("login.tailscale.com/a/zzz", vm.LoginAddress);
    }

    [Fact]
    public async Task Needs_sign_in_again_says_so_and_offers_sign_in()
    {
        var vm = Page();
        await Load(vm, new TailscaleStatus(TailscaleStates.NeedsSignInAgain, "mark@example.com"));
        Assert.Equal("Needs you to sign in again.", vm.StatusLine);
        Assert.Equal(["Sign in"], Labels(vm));
    }

    [Fact]
    public async Task The_signed_in_card_shows_the_name_first_the_backup_number_and_the_three_buttons()
    {
        var vm = Page();
        await Load(vm, SignedIn());
        Assert.Equal("Signed in as mark@example.com", vm.StatusLine);
        Assert.Equal("This box is called couchbox", vm.DeviceLine);
        Assert.Equal("couchbox.tail1234.ts.net", vm.NameAddress);
        Assert.Equal("100.101.102.103", vm.BackupAddress);
        Assert.Equal(["Turn off", "Reach this page over Tailscale: Off", "Sign out"], Labels(vm));
        await Load(vm, SignedIn(webDoor: true));
        Assert.Equal("http://couchbox.tail1234.ts.net/", vm.NameAddress);
        Assert.Equal("http://100.101.102.103/", vm.BackupAddress);
        Assert.Equal("Reach this page over Tailscale: On", vm.WebDoorLabel);
        Assert.Contains("only switch", TailscalePageModel.WebDoorHelp);
        Assert.Contains("web username and password", TailscalePageModel.WebDoorHelp);
    }

    [Fact]
    public async Task Off_shows_turn_on_and_sign_out_only()
    {
        var vm = Page();
        await Load(vm, SignedIn(state: TailscaleStates.Off));
        Assert.Equal("Tailscale is off.", vm.StatusLine);
        Assert.Equal(["Turn on", "Sign out"], Labels(vm));
    }

    [Fact]
    public async Task Turning_it_off_and_on_each_ask_for_the_pin()
    {
        var vm = Page();
        await Load(vm, SignedIn());
        vm.Activate(TailscalePageModel.ToggleId);
        Assert.Equal("Enter your PIN to turn Tailscale off", vm.Pin!.Prompt);
        Assert.Empty(_client.Calls);
        Digits(vm, "1234");
        await vm.Work;
        Assert.Equal(["off"], _client.Calls);
        Assert.Equal(TailscaleStates.Off, vm.Status!.State);
        vm.Activate(TailscalePageModel.ToggleId);
        Assert.Equal("Enter your PIN to turn Tailscale on", vm.Pin!.Prompt);
        Digits(vm, "1234");
        await vm.Work;
        Assert.Equal(["off", "on"], _client.Calls);
    }

    [Fact]
    public async Task The_web_switch_asks_for_the_pin_changes_the_helper_and_tells_the_door_at_once()
    {
        var vm = Page();
        await Load(vm, SignedIn());
        vm.Activate(TailscalePageModel.WebDoorId);
        Assert.Equal("Enter your PIN to open this page over Tailscale", vm.Pin!.Prompt);
        Assert.Empty(_client.Calls);
        Digits(vm, "1234");
        await vm.Work;
        Assert.Equal(["web-on"], _client.Calls);
        Assert.True(vm.WebDoorOn);
        Assert.Equal(1, _webDoorTold);
        vm.Activate(TailscalePageModel.WebDoorId);
        Assert.Equal("Enter your PIN to close this page to Tailscale", vm.Pin!.Prompt);
        Digits(vm, "1234");
        await vm.Work;
        Assert.Equal(["web-on", "web-off"], _client.Calls);
        Assert.Equal(2, _webDoorTold);
    }

    [Fact]
    public async Task Sign_out_asks_first_with_keep_it_highlighted_then_the_pin()
    {
        var vm = Page();
        await Load(vm, SignedIn(webDoor: true));
        vm.Activate(TailscalePageModel.SignOutId);
        Assert.Equal(TailscaleView.ConfirmSignOut, vm.View);
        Assert.Equal(["Keep it", "Sign out"], Labels(vm));
        Assert.Equal(TailscalePageModel.KeepId, vm.FocusId);
        // Back and Keep it do nothing.
        Assert.True(vm.Handle(NavCommand.Back));
        Assert.Equal(TailscaleView.Main, vm.View);
        vm.Activate(TailscalePageModel.SignOutId);
        vm.Handle(NavCommand.Select);
        Assert.Equal(TailscaleView.Main, vm.View);
        Assert.Empty(_client.Calls);

        vm.Activate(TailscalePageModel.SignOutId);
        vm.Activate(TailscalePageModel.ConfirmSignOutId);
        Assert.Equal("Enter your PIN to sign out of Tailscale", vm.Pin!.Prompt);
        Assert.Empty(_client.Calls);
        Digits(vm, "1234");
        await vm.Work;
        Assert.Equal(["sign-out"], _client.Calls);
        Assert.Equal("Not signed in.", vm.StatusLine);
        Assert.Equal(1, _webDoorTold);
    }

    [Fact]
    public async Task A_change_that_did_not_work_says_so_in_a_plain_sentence()
    {
        var vm = Page();
        await Load(vm, SignedIn());
        _client.Refuse = "That didn't work. Try again.";
        await Do(vm, TailscalePageModel.ToggleId);
        Assert.Equal("That didn't work. Try again.", vm.Notice);
        Assert.Equal(TailscaleView.Main, vm.View);
    }

    [Fact]
    public async Task The_arrows_move_between_the_buttons_and_select_presses_the_one_with_the_highlight()
    {
        var vm = Page();
        await Load(vm, SignedIn());
        Assert.Equal(TailscalePageModel.ToggleId, vm.FocusId);
        vm.Handle(NavCommand.Down);
        Assert.Equal(TailscalePageModel.WebDoorId, vm.FocusId);
        vm.Handle(NavCommand.Right);
        vm.Handle(NavCommand.Down);
        Assert.Equal(TailscalePageModel.SignOutId, vm.FocusId);
        vm.Handle(NavCommand.Up);
        Assert.Equal(TailscalePageModel.WebDoorId, vm.FocusId);
        vm.Handle(NavCommand.Select);
        Assert.Equal(TailscaleView.Pin, vm.View);
        // A controller works the same: the pad moves with the arrows.
        Assert.True(vm.Handle(NavCommand.Right));
    }

    [Fact]
    public async Task Polling_asks_the_helper_each_time_it_is_called_and_stops_when_the_caller_stops()
    {
        var vm = Page();
        using var stop = new CancellationTokenSource();
        var polled = PagePoll.RunAsync(ct => vm.RefreshAsync(ct), TimeSpan.FromMilliseconds(20), stop.Token, _ => { });
        await Task.Delay(150);
        var during = _client.StatusCalls;
        Assert.True(during >= 2, $"polled {during} times");
        await stop.CancelAsync();
        await polled;
        var after = _client.StatusCalls;
        await Task.Delay(100);
        Assert.Equal(after, _client.StatusCalls);
    }
}

public class TailscaleNavigationTests
{
    [Fact]
    public void The_menu_is_the_usual_one_unless_tailscale_is_installed()
    {
        var nav = new LauncherNavigation();
        Assert.Equal(LauncherNavigation.MenuEntries, nav.Menu);
        Assert.DoesNotContain(LauncherNavigation.TailscaleMenuId, nav.Menu);
        nav.SetTailscaleInstalled(true);
        Assert.Equal([.. LauncherNavigation.MenuEntries, "tailscale"], nav.Menu);
        nav.SetInstallOffered(true);
        Assert.Equal([.. LauncherNavigation.MenuEntries, "tailscale", "install"], nav.Menu);
        nav.SetTailscaleInstalled(false);
        Assert.Equal([.. LauncherNavigation.MenuEntries, "install"], nav.Menu);
    }

    [Fact]
    public void Every_other_item_keeps_its_index_and_still_opens_with_tailscale_in_the_menu()
    {
        var nav = new LauncherNavigation();
        nav.SetTailscaleInstalled(true);
        nav.SetInstallOffered(true);
        nav.SyncFromPath("/settings");
        var expected = new[]
        {
            (LauncherNavigation.StatusMenuId, LauncherScreen.Status),
            (LauncherNavigation.UpdatesMenuId, LauncherScreen.Updates), (LauncherNavigation.NetworkMenuId, LauncherScreen.Network),
            (LauncherNavigation.FoldersMenuId, LauncherScreen.Folders), (LauncherNavigation.BluetoothMenuId, LauncherScreen.Bluetooth),
            (LauncherNavigation.SoundMenuId, LauncherScreen.Sound), (LauncherNavigation.ControlsMenuId, LauncherScreen.Controls),
            (LauncherNavigation.BackgroundMenuId, LauncherScreen.Background),
            (LauncherNavigation.HelpMenuId, LauncherScreen.Help),
            (LauncherNavigation.PinMenuId, LauncherScreen.Pin), (LauncherNavigation.DiagnosticMenuId, LauncherScreen.Diagnostic),
            (LauncherNavigation.WebMenuId, LauncherScreen.WebSettings), (LauncherNavigation.NotificationsMenuId, LauncherScreen.Notifications), (LauncherNavigation.RestartMenuId, LauncherScreen.Restart), (LauncherNavigation.TailscaleMenuId, LauncherScreen.Tailscale),
            (LauncherNavigation.InstallMenuId, LauncherScreen.Install),
        };
        for (var i = 0; i < expected.Length; i++)
        {
            nav.SyncFromPath("/settings");
            nav.FocusMenu(i);
            Assert.Equal(expected[i].Item1, nav.MenuFocusId);
            nav.Apply(NavCommand.Select);
            Assert.Equal(expected[i].Item2, nav.Screen);
            nav.Apply(NavCommand.Back);
        }

        Assert.Equal(LauncherNavigation.WebMenuIndex, nav.MenuIndexOf("web"));
        Assert.Equal(LauncherNavigation.TailscaleMenuIndex, nav.MenuIndexOf("tailscale"));
        Assert.Equal(LauncherNavigation.RestartMenuIndex, nav.MenuIndexOf("restart"));
        Assert.Equal(15, nav.MenuIndexOf("install"));
    }

    [Fact]
    public void Right_walks_the_whole_menu_with_the_remote_and_back_goes_home()
    {
        var nav = new LauncherNavigation();
        nav.SetTailscaleInstalled(true);
        nav.SyncFromPath("/settings");
        for (var i = 0; i < 20; i++)
        {
            nav.Apply(NavCommand.Right);
        }

        // Right ends at the last tile of the first row of page 2 (Web settings); Tailscale follows it on the row below, with nothing under it.
        Assert.Equal(LauncherNavigation.WebMenuId, nav.MenuFocusId);
        nav.Apply(NavCommand.Down);
        Assert.Equal("tailscale", nav.MenuFocusId);
        nav.Apply(NavCommand.Down);
        Assert.Equal("tailscale", nav.MenuFocusId);
        nav.Apply(NavCommand.Back);
        Assert.Equal(LauncherScreen.Home, nav.Screen);
    }

    [Fact]
    public void Back_from_the_page_returns_to_the_menu_with_tailscale_highlighted_and_a_page_gets_the_keys_first()
    {
        var nav = new LauncherNavigation();
        nav.SetTailscaleInstalled(true);
        nav.SyncFromPath("/settings/tailscale");
        Assert.Equal(LauncherScreen.Tailscale, nav.Screen);
        Assert.Equal("/settings/tailscale", nav.Path);
        Assert.Equal("tailscale", nav.MenuFocusId);
        var page = new FakePage();
        nav.Page = page;
        nav.Apply(NavCommand.Back);
        Assert.Equal(LauncherScreen.Tailscale, nav.Screen);
        Assert.Equal(1, page.Backs);
        page.UseBack = false;
        nav.Apply(NavCommand.Back);
        Assert.Equal(LauncherScreen.Settings, nav.Screen);
        Assert.Equal("tailscale", nav.MenuFocusId);
        nav.Apply(NavCommand.Back);
        Assert.Equal(LauncherScreen.Home, nav.Screen);
    }

    private sealed class FakePage : INavPage
    {
        public bool UseBack { get; set; } = true;

        public int Backs { get; private set; }

        public bool Handle(NavCommand command)
        {
            if (command == NavCommand.Back)
            {
                Backs++;
                return UseBack;
            }

            return true;
        }

        public bool HandleText(string key) => false;
    }

    [Fact]
    public void The_tailscale_page_is_behind_the_pin_like_the_rest_of_settings()
    {
        var pins = new PinSession();
        var nav = new LauncherNavigation(pins);
        nav.SyncFromPath("/settings/tailscale");
        Assert.True(nav.NeedsPin);
        // Reached from the Store (Open) the PIN is asked: the Store locks it.
        nav.SyncFromPath("/store/tailscale");
        Assert.False(nav.NeedsPin);
        nav.Go(LauncherScreen.Tailscale);
        Assert.True(nav.NeedsPin);
    }

    [Fact]
    public void The_store_page_of_tailscale_gets_open_and_remove_and_open_asks_the_tv_to_go_to_its_page()
    {
        using var tmp = new TempDir();
        var paths = new AppsPaths { AppsDir = Path.Combine(tmp.Path, "apps"), DataDir = tmp.Path, RunDir = Path.Combine(tmp.Path, "run") };
        Directory.CreateDirectory(paths.AppsDir);
        var pins = new PinStore(new PinPaths { Directory = Path.Combine(tmp.Path, "pin") });
        pins.Create("1234");
        var app = TsRepo.TailscaleEntry();
        var vm = new AppPageViewModel(app, new MockAppsClient(), pins, paths, "x86_64");
        Assert.Equal(["Install"], vm.Buttons.Select(b => b.Label));
        InstalledStore.Write(paths, [new InstalledApp("tailscale", "1.106.4", "system", "", "", [], DateTimeOffset.UtcNow)]);
        Assert.Equal(["Open", "Remove"], vm.Buttons.Select(b => b.Label));
        var opened = 0;
        vm.OpenRequested += () => opened++;
        vm.Handle(NavCommand.Select);
        Assert.Equal(1, opened);
        Assert.True(vm.HasPage);
        // Any other system app is unchanged: Remove only.
        var (_, json) = SystemKit.Build();
        var other = new AppPageViewModel(Catalog.Parse(json).Find("tailnet")!, new MockAppsClient(), pins, paths, "x86_64");
        InstalledStore.Write(paths, [new InstalledApp("tailnet", "1", "system", "", "", [], DateTimeOffset.UtcNow)]);
        Assert.Equal(["Remove"], other.Buttons.Select(b => b.Label));
    }

    private sealed class TempDir : IDisposable
    {
        private readonly DirectoryInfo _dir = Directory.CreateTempSubdirectory("couchbox-tsnav-");

        public string Path => _dir.FullName;

        public void Dispose() => _dir.Delete(true);
    }
}

public class TailscaleMarkupTests : TestContext
{
    [Fact]
    public async Task The_sign_in_screen_draws_the_qr_as_a_pixelated_image_the_address_big_and_the_buttons()
    {
        var tmp = Directory.CreateTempSubdirectory("couchbox-tsmarkup-");
        try
        {
            var pins = new PinStore(new PinPaths { Directory = Path.Combine(tmp.FullName, "pin") });
            pins.Create("1234");
            var client = new MockTailscaleClient { Current = new TailscaleStatus(TailscaleStates.Waiting, AuthUrl: "https://login.tailscale.com/a/abc123", Qr: TsJson.Qr) };
            JSInterop.Mode = JSRuntimeMode.Loose;
            Services.AddScoped<LauncherNavigation>();
            Services.AddSingleton<ITailscaleClient>(client);
            Services.AddSingleton(pins);
            Services.AddSingleton(new WebSettingsService(new WebSettingsPaths { Directory = Path.Combine(tmp.FullName, "web") }, pins, new FakeDoor()));
            var page = RenderComponent<SettingsTailscale>();
            page.WaitForAssertion(() => Assert.NotNull(page.Find("img.ts-qr")), TimeSpan.FromSeconds(5));
            Assert.StartsWith("data:image/png;base64,", page.Find("img.ts-qr").GetAttribute("src"));
            Assert.Contains("login.tailscale.com/a/abc123", page.Find(".ts-address").TextContent);
            Assert.DoesNotContain("https://", page.Find(".ts-address").TextContent);
            Assert.Contains("Scan this with your phone, or type the address. Then sign in to Tailscale.", page.Markup);
            Assert.Equal(["Cancel", "Done"], page.FindAll(".setting-button").Select(b => b.TextContent.Trim()));
            var css = File.ReadAllText(TsRepo.Path_("src/Couchbox.Launcher/wwwroot/app.css"));
            Assert.Contains("image-rendering: pixelated", css);
            Assert.Contains("width: min(360px, 45vh)", css);
            Assert.Contains("background: #fff", css);
            await Task.CompletedTask;
        }
        finally
        {
            tmp.Delete(true);
        }
    }

    [Fact]
    public void The_tv_page_has_no_content_security_policy_that_would_block_a_data_image_and_the_lan_door_keeps_its_own()
    {
        // The TV host sets no CSP at all (only the LAN door does, and it never shows the QR), so data: images load.
        var program = TsRepo.Read("src/Couchbox.Launcher/Program.cs");
        Assert.DoesNotContain("Content-Security-Policy", program);
        // The door only lets images come from itself (the Background preview), never data: or other sites.
        Assert.Contains("img-src 'self';", TsRepo.Read("src/Couchbox.Launcher/Web/WebPages.cs"));
        Assert.DoesNotContain("data:", TsRepo.Read("src/Couchbox.Launcher/Web/WebPages.cs").Split('\n').First(l => l.Contains("Content-Security-Policy")));
        var policy = TsRepo.Read("image/mkosi.extra/etc/chromium/policies/managed/couchbox.json");
        Assert.DoesNotContain("data:", policy);
    }
}

// ============================================================================================
// the web door: who is admitted, and when the listener runs
// ============================================================================================

public class TailnetWebTests : IDisposable
{
    private readonly DirectoryInfo _dir = Directory.CreateTempSubdirectory("couchbox-tsweb-");
    private readonly WebTestClock _clock = new(new DateTimeOffset(2026, 12, 6, 12, 0, 0, TimeSpan.Zero));
    private bool _flag;

    public void Dispose() => _dir.Delete(true);

    private (WebSettingsService Web, FakeDoor Door, PinStore Pin) Make()
    {
        var pin = new PinStore(new PinPaths { Directory = Path.Combine(_dir.FullName, "pin") });
        Assert.True(pin.Create("1234"));
        var door = new FakeDoor();
        var paths = new WebSettingsPaths { Directory = Path.Combine(_dir.FullName, "web") };
        var web = new WebSettingsService(paths, pin, door, _clock, 8099, () => "192.168.1.50", new FixedHostName("couchbox"), new WebAccounts(paths, _clock, 100_000), () => _flag);
        return (web, door, pin);
    }

    [Theory]
    [InlineData("100.64.0.1", true)]
    [InlineData("100.100.1.1", true)]
    [InlineData("100.127.255.255", true)]
    [InlineData("100.63.255.255", false)]
    [InlineData("100.128.0.0", false)]
    [InlineData("fd7a:115c:a1e0::1", true)]
    [InlineData("fd7a:115c:a1e0:ab12::1", true)]
    [InlineData("::ffff:100.100.1.1", true)]
    [InlineData("fd7a:115c:a1e1::1", false)]
    [InlineData("fd7a:115d:a1e0::1", false)]
    [InlineData("fd00::1", false)]
    [InlineData("192.168.1.5", false)]
    [InlineData("8.8.8.8", false)]
    public void Tailnet_addresses_are_100_64_10_and_fd7a_115c_a1e0_48_also_mapped(string address, bool expected) =>
        Assert.Equal(expected, TailnetAddress.IsTailnet(IPAddress.Parse(address)));

    [Fact]
    public void A_missing_address_is_not_a_tailnet_address() => Assert.False(TailnetAddress.IsTailnet(null));

    [Theory]
    [InlineData("fd7a:115c:a1e0::1")]
    [InlineData("fd7a:115c:a1e0:1:2:3:4:5")]
    [InlineData("::ffff:100.100.1.1")]
    [InlineData("100.64.0.1")]
    public void The_home_rule_never_matches_a_tailnet_address(string address) =>
        Assert.False(PrivateAddress.IsPrivate(IPAddress.Parse(address)));

    [Theory]
    [InlineData("fc00::1")]
    [InlineData("fd7a:115c:a1e1::1")]
    [InlineData("fd12:3456::1")]
    [InlineData("fe80::1")]
    [InlineData("::1")]
    [InlineData("::ffff:192.168.1.5")]
    public void The_home_rule_still_matches_the_home_addresses_it_always_did(string address) =>
        Assert.True(PrivateAddress.IsPrivate(IPAddress.Parse(address)));

    // home switch x tailnet switch x who is asking
    [Theory]
    [InlineData("192.168.1.5", false, false, false)]
    [InlineData("192.168.1.5", true, false, true)]
    [InlineData("192.168.1.5", false, true, false)]
    [InlineData("192.168.1.5", true, true, true)]
    [InlineData("127.0.0.1", false, true, false)]
    [InlineData("127.0.0.1", true, false, true)]
    [InlineData("::ffff:10.0.0.9", true, false, true)]
    [InlineData("::ffff:10.0.0.9", false, true, false)]
    [InlineData("fe80::2", true, false, true)]
    [InlineData("100.100.1.1", false, false, false)]
    [InlineData("100.100.1.1", true, false, false)]
    [InlineData("100.100.1.1", false, true, true)]
    [InlineData("100.100.1.1", true, true, true)]
    [InlineData("::ffff:100.100.1.1", true, false, false)]
    [InlineData("::ffff:100.100.1.1", false, true, true)]
    [InlineData("fd7a:115c:a1e0::9", true, false, false)]
    [InlineData("fd7a:115c:a1e0::9", false, true, true)]
    [InlineData("fd7a:115c:a1e0::9", true, true, true)]
    [InlineData("fd7a:115c:a1e0::9", false, false, false)]
    [InlineData("8.8.8.8", true, true, false)]
    [InlineData("2001:4860:4860::8888", true, true, false)]
    [InlineData("100.200.1.1", true, true, false)]
    public async Task The_admission_matrix(string remote, bool homeOn, bool tailnetOn, bool admitted)
    {
        var (web, _, _) = Make();
        _flag = tailnetOn;
        await web.StartupAsync();
        if (homeOn)
        {
            await web.TurnOnAsync();
        }

        Assert.Equal(admitted, web.Admits(IPAddress.Parse(remote)));
        Assert.False(web.Admits(null));
    }

    [Fact]
    public async Task The_home_switch_alone_never_admits_a_tailnet_address_and_the_tailnet_switch_alone_never_admits_home()
    {
        var (web, _, _) = Make();
        await web.TurnOnAsync();
        Assert.False(web.Admits(IPAddress.Parse("100.64.0.9")));
        Assert.False(web.Admits(IPAddress.Parse("fd7a:115c:a1e0::9")));
        Assert.True(web.Admits(IPAddress.Parse("192.168.1.9")));
        await web.TurnOffAsync();
        _flag = true;
        await web.RefreshTailnetAsync();
        Assert.True(web.Admits(IPAddress.Parse("100.64.0.9")));
        Assert.False(web.Admits(IPAddress.Parse("192.168.1.9")));
        Assert.False(web.Admits(IPAddress.Loopback));
    }

    [Fact]
    public async Task The_flag_is_looked_at_live_for_every_tailnet_request()
    {
        var (web, _, _) = Make();
        _flag = true;
        await web.StartupAsync();
        Assert.True(web.Admits(IPAddress.Parse("100.64.0.9")));
        _flag = false;
        Assert.False(web.Admits(IPAddress.Parse("100.64.0.9")));
    }

    [Fact]
    public async Task Nothing_listens_while_both_switches_are_off()
    {
        var (web, door, _) = Make();
        await web.StartupAsync();
        await web.RefreshTailnetAsync();
        Assert.Equal(0, door.Starts);
        Assert.False(door.Open);
        Assert.False(web.IsOpen);
    }

    [Fact]
    public async Task The_listener_runs_for_the_tailnet_switch_alone_at_start_and_when_it_changes_later()
    {
        var (web, door, _) = Make();
        _flag = true;
        await web.StartupAsync();
        Assert.True(door.Open);
        Assert.False(web.IsOn);
        Assert.True(web.IsOpen);
        Assert.True(web.TailnetOpen);
        Assert.Equal(DoorState.Running, web.Door);

        _flag = false;
        await web.RefreshTailnetAsync();
        Assert.False(door.Open);
        Assert.False(web.IsOpen);

        _flag = true;
        await web.RefreshTailnetAsync();
        Assert.True(door.Open);
        Assert.Equal(2, door.Starts);
    }

    [Fact]
    public async Task Both_switches_share_one_listener_and_each_can_go_without_closing_the_other()
    {
        var (web, door, _) = Make();
        _flag = true;
        await web.StartupAsync();
        await web.TurnOnAsync();
        Assert.Equal(1, door.Starts);
        _flag = false;
        await web.RefreshTailnetAsync();
        Assert.True(door.Open);
        Assert.True(web.IsOn);

        _flag = true;
        await web.RefreshTailnetAsync();
        await web.TurnOffAsync();
        Assert.True(door.Open, "the tailnet switch keeps it open");
        Assert.False(web.IsOn);
        _flag = false;
        await web.RefreshTailnetAsync();
        Assert.False(door.Open);
    }

    [Fact]
    public async Task Closing_the_tailnet_door_ends_every_sign_in_and_throws_the_code_away()
    {
        var (web, _, _) = Make();
        _flag = true;
        await web.StartupAsync();
        var (code, _) = web.Code.Current();
        var token = web.SignIn("1234", code).Token;
        Assert.NotNull(token);
        Assert.NotNull(web.Sessions.Get(token));
        _flag = false;
        await web.RefreshTailnetAsync();
        Assert.Null(web.Sessions.Get(token));
    }

    [Fact]
    public async Task Sign_in_over_the_tailnet_is_the_same_as_at_home_pin_and_code_first_then_accounts()
    {
        var (web, _, _) = Make();
        _flag = true;
        await web.StartupAsync();
        Assert.False(web.IsOn);
        // No account yet: PIN and TV code, then the first account.
        Assert.Equal(SignInOutcome.Wrong, web.SignIn("1234", "000000x").Outcome);
        var (code, _) = web.Code.Current();
        var signed = web.SignIn("1234", code);
        Assert.Equal(SignInOutcome.Ok, signed.Outcome);
        Assert.True(web.Sessions.Get(signed.Token)!.Setup);
        var made = web.CreateFirstAccount(signed.Token, "mark", "correct horse battery");
        Assert.Equal(FirstAccountOutcome.Ok, made.Outcome);
        // Every later sign-in: username and password; the PIN and code no longer sign in.
        Assert.Equal(SignInOutcome.UseAccount, web.SignIn("1234", "123456").Outcome);
        Assert.Equal(SignInOutcome.Ok, web.SignInAccount("mark", "correct horse battery").Outcome);
        Assert.Equal(SignInOutcome.Wrong, web.SignInAccount("mark", "wrong password").Outcome);
    }

    [Fact]
    public async Task The_tv_code_shows_on_the_web_settings_page_when_only_the_tailnet_switch_opened_the_door()
    {
        var (web, _, _) = Make();
        _flag = true;
        await web.StartupAsync();
        var snapshot = web.Snapshot();
        Assert.False(snapshot.On);
        Assert.True(snapshot.Tailnet);
        Assert.NotNull(snapshot.Code);
        var model = new WebSettingsPageModel(web);
        Assert.False(model.IsOn);
        Assert.True(model.ShowTailnetCode);
        Assert.Equal("Turn on", model.ButtonText);
        // Once an account exists there is no code to show.
        Assert.True(web.Accounts.Create("mark", "correct horse battery").Ok);
        model.Refresh();
        Assert.False(model.ShowTailnetCode);
        Assert.Null(web.Snapshot().Code);
    }

    [Fact]
    public async Task With_both_on_the_code_shows_once_in_the_usual_place_and_off_shows_nothing()
    {
        var (web, _, _) = Make();
        var off = new WebSettingsPageModel(web);
        Assert.False(off.ShowCode);
        Assert.False(off.ShowTailnetCode);
        _flag = true;
        await web.StartupAsync();
        await web.TurnOnAsync();
        var model = new WebSettingsPageModel(web);
        Assert.True(model.ShowCode);
        Assert.False(model.ShowTailnetCode);
        Assert.Equal("http://192.168.1.50", model.AddressLine2);
    }

    [Fact]
    public void The_flag_counts_only_while_tailscale_is_installed()
    {
        var paths = new AppsPaths { AppsDir = Path.Combine(_dir.FullName, "apps") };
        var door = new TailnetDoorFlag(paths);
        Assert.False(door.IsWanted());
        Directory.CreateDirectory(Path.GetDirectoryName(door.FlagFile)!);
        File.WriteAllText(door.FlagFile, "on\n");
        Assert.False(door.IsWanted());
        InstalledStore.Write(paths, [new InstalledApp("tailscale", "1", "system", "", "", [], DateTimeOffset.UtcNow)]);
        Assert.True(door.IsWanted());
        File.Delete(door.FlagFile);
        Assert.False(door.IsWanted());
    }

    [Fact]
    public async Task The_watcher_looks_again_by_itself()
    {
        var (web, door, _) = Make();
        var watcher = new TailnetDoorWatcher(web, TimeSpan.FromMilliseconds(20));
        await watcher.StartAsync(CancellationToken.None);
        try
        {
            _flag = true;
            await WaitFor(() => door.Open);
            _flag = false;
            await WaitFor(() => !door.Open);
        }
        finally
        {
            await watcher.StopAsync(CancellationToken.None);
        }
    }

    private static async Task WaitFor(Func<bool> condition)
    {
        for (var i = 0; i < 100 && !condition(); i++)
        {
            await Task.Delay(30);
        }

        Assert.True(condition());
    }
}

public class TailnetWebOverHttpTests : IDisposable
{
    private readonly DirectoryInfo _dir = Directory.CreateTempSubdirectory("couchbox-tshttp-");
    private readonly string? _oldPort = Environment.GetEnvironmentVariable("COUCHBOX_WEB_PORT");
    private readonly int _port;
    private readonly PinStore _pin;
    private readonly WebSettingsService _web;
    private readonly HttpClient _http;
    private bool _flag;

    public TailnetWebOverHttpTests()
    {
        var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        _port = ((IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        Environment.SetEnvironmentVariable("COUCHBOX_WEB_PORT", _port.ToString());
        _pin = new PinStore(new PinPaths { Directory = Path.Combine(_dir.FullName, "pin") });
        Assert.True(_pin.Create("1234"));
        var updatePaths = new UpdatePaths
        {
            VersionFile = Path.Combine(_dir.FullName, "version"),
            OsRelease = Path.Combine(_dir.FullName, "os-release"),
            StateDir = Path.Combine(_dir.FullName, "state"),
            StatusDir = Path.Combine(_dir.FullName, "status"),
            RunDir = Path.Combine(_dir.FullName, "run"),
        };
        File.WriteAllText(updatePaths.VersionFile, "0.6.11\n");
        var door = new WebDoor(new WebShared(_pin, new MockFolderClient(), new UpdateService(updatePaths, new NoChecker()), new FolderChangeNotifier(), new RemoteMode(new RemotePaths()), new Couchbox.Launcher.Look.LookStore(new Couchbox.Launcher.Look.LookPaths { Directory = Path.Combine(Path.GetTempPath(), "cbx-nolook") })));
        var webPaths = new WebSettingsPaths { Directory = Path.Combine(_dir.FullName, "web") };
        _web = new WebSettingsService(webPaths, _pin, door, address: () => "192.168.1.50", hostName: new FixedHostName("couchbox"), accounts: new WebAccounts(webPaths, null, 100_000), tailnetWanted: () => _flag);
        _http = new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false }) { BaseAddress = new Uri($"http://127.0.0.1:{_port}"), Timeout = TimeSpan.FromSeconds(20) };
    }

    private sealed class NoChecker : IUpdateChecker
    {
        public Task<UpdateOffer?> CheckAsync(CancellationToken cancellation) => Task.FromResult<UpdateOffer?>(null);
    }

    public void Dispose()
    {
        _web.TurnOffAsync().GetAwaiter().GetResult();
        _flag = false;
        _web.RefreshTailnetAsync().GetAwaiter().GetResult();
        _http.Dispose();
        Environment.SetEnvironmentVariable("COUCHBOX_WEB_PORT", _oldPort);
        _dir.Delete(true);
    }

    [Fact]
    public async Task With_only_the_tailnet_switch_on_a_home_address_gets_a_403_even_though_the_port_is_open()
    {
        _flag = true;
        await _web.StartupAsync();
        var response = await _http.GetAsync("/signin");
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task With_only_the_home_switch_on_the_page_answers_home_as_before_and_a_tailnet_flag_changes_nothing_for_it()
    {
        await _web.TurnOnAsync();
        var response = await _http.GetAsync("/signin");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        _flag = true;
        await _web.RefreshTailnetAsync();
        Assert.Equal(HttpStatusCode.OK, (await _http.GetAsync("/signin")).StatusCode);
        // The tailnet switch keeps the port open, but home addresses are refused once the home switch is off.
        await _web.TurnOffAsync();
        Assert.Equal(HttpStatusCode.Forbidden, (await _http.GetAsync("/signin")).StatusCode);
    }
}

// ============================================================================================
// the firewall: the nft files, the script and couchbox-remote
// ============================================================================================

public class TailnetFirewallFileTests
{
    private const string Tailnet = "image/mkosi.extra/usr/lib/couchbox/tailscale/tailnet-firewall.nft";
    private const string Web = "image/mkosi.extra/usr/lib/couchbox/websettings/web-firewall.nft";

    [Fact]
    public void The_tailnet_table_is_ours_alone_loaded_fresh_and_never_flushes_the_ruleset()
    {
        var all = TsRepo.Read(Tailnet);
        var code = TsRepo.Code(Tailnet);
        Assert.StartsWith("#!/usr/sbin/nft -f", all);
        Assert.Contains("table inet couchbox_tailnet", code);
        Assert.Contains("delete table inet couchbox_tailnet", code);
        Assert.DoesNotContain(code, l => l.Contains("flush"));
        foreach (var line in code.Where(l => l.StartsWith("table ") || l.StartsWith("delete table")))
        {
            Assert.Contains("inet couchbox_tailnet", line);
        }

        Assert.Contains("chain input {", code);
        Assert.Contains("type filter hook input priority -20; policy accept;", code);
    }

    [Fact]
    public void The_open_ports_set_starts_empty_and_the_rules_are_exactly_these_in_this_order()
    {
        var all = TsRepo.Read(Tailnet);
        Assert.Matches(@"set open_ports \{\s*type inet_service\s*\}", all);
        Assert.DoesNotContain("elements", all);
        var rules = TsRepo.Code(Tailnet).Where(l => l.StartsWith("iifname")).ToArray();
        Assert.Equal(
            [
                "iifname \"tailscale0\" ct state established,related accept",
                "iifname \"tailscale0\" tcp dport @open_ports accept",
                "iifname \"tailscale0\" icmp type echo-request accept",
                "iifname \"tailscale0\" icmpv6 type echo-request accept",
                "iifname \"tailscale0\" meta l4proto tcp reject with tcp reset",
                "iifname \"tailscale0\" reject",
            ],
            rules);
    }

    [Fact]
    public void Only_tailscale0_is_ever_matched_and_no_port_is_hard_coded()
    {
        var code = TsRepo.Code(Tailnet);
        Assert.All(code.Where(l => l.StartsWith("iifname")), l => Assert.StartsWith("iifname \"tailscale0\"", l));
        Assert.DoesNotContain(code, l => l.Contains("dport 80") || l.Contains("dport 22") || l.Contains("saddr") || l.Contains("drop"));
    }

    [Fact]
    public void The_home_rules_never_match_tailscale0_and_port_80_on_it_is_left_to_the_tailnet_table()
    {
        var lines = TsRepo.Code(Web);
        var v4 = lines.Single(l => l.Contains("ip saddr"));
        var v6 = lines.Single(l => l.Contains("ip6 saddr"));
        Assert.StartsWith("iifname != \"tailscale0\" tcp dport 80", v4);
        Assert.StartsWith("iifname != \"tailscale0\" tcp dport 80", v6);
        Assert.Contains("fc00::/7", v6);
        var tailnet = Array.IndexOf(lines, "iifname \"tailscale0\" tcp dport 80 accept");
        var reject = Array.IndexOf(lines, "tcp dport 80 reject with tcp reset");
        Assert.True(tailnet > Array.IndexOf(lines, v6));
        Assert.True(tailnet >= 0 && tailnet < reject);
        Assert.Equal(reject, lines.Length - 3);
        Assert.Contains("priority -10", string.Join('\n', lines));
        Assert.DoesNotContain(lines, l => l.Contains("flush"));
        // No existing table restricted port 22, so none is added here.
        Assert.DoesNotContain(lines, l => l.Contains("dport 22"));
    }

    [Fact]
    public void The_tailnet_table_runs_before_the_web_table()
    {
        Assert.Contains("priority -20", TsRepo.Read(Tailnet));
        Assert.Contains("priority -10", TsRepo.Read(Web));
    }
}

/// <summary>Runs the real couchbox-tailnet-firewall script with a fake nft on PATH and temp state folders.</summary>
public sealed class TailnetScriptHarness : IDisposable
{
    private readonly DirectoryInfo _dir = Directory.CreateTempSubdirectory("couchbox-tsfw-");

    public TailnetScriptHarness()
    {
        Directory.CreateDirectory(Bin);
        foreach (var tool in new[] { "bash", "grep", "head", "tr", "date", "mkdir", "flock", "cat", "rm", "env" })
        {
            var real = new[] { "/usr/bin", "/bin" }.Select(d => Path.Combine(d, tool)).FirstOrDefault(File.Exists);
            if (real is not null)
            {
                File.CreateSymbolicLink(Path.Combine(Bin, tool), real);
            }
        }

        Directory.CreateDirectory(Path.Combine(Apps, "system", "tailscale"));
        Directory.CreateDirectory(Remote);
        FakeNft(tablePresent: false);
    }

    public string Bin => Path.Combine(_dir.FullName, "bin");

    public string Apps => Path.Combine(_dir.FullName, "apps");

    public string Remote => Path.Combine(_dir.FullName, "remote");

    public string Log => Path.Combine(_dir.FullName, "nft.log");

    public string Script => TsRepo.Path_("image/mkosi.extra/usr/lib/couchbox/couchbox-tailnet-firewall");

    public void Dispose() => _dir.Delete(true);

    public void FakeNft(bool tablePresent, bool failAll = false)
    {
        var body = "#!/bin/bash\n"
            + $"echo \"$*\" >> '{Log}'\n"
            + (failAll ? "exit 1\n" : $"if [[ $1 == list ]]; then exit {(tablePresent ? 0 : 1)}; fi\nexit 0\n");
        var path = Path.Combine(Bin, "nft");
        File.WriteAllText(path, body);
        File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }

    public void Installed(bool on) =>
        File.WriteAllText(Path.Combine(Apps, "installed.json"), on ? "{\"version\":1,\"apps\":[{\"id\":\"games\"},{\"id\":\"tailscale\",\"kind\":\"system\"}]}" : "{\"version\":1,\"apps\":[{\"id\":\"games\"}]}");

    public void WebDoor(bool on)
    {
        var flag = Path.Combine(Apps, "system", "tailscale", "web-door");
        if (on)
        {
            File.WriteAllText(flag, "on\n");
        }
        else
        {
            File.Delete(flag);
        }
    }

    public void Diagnostic(string? text)
    {
        var until = Path.Combine(Remote, "until");
        File.Delete(until);
        if (text is not null)
        {
            File.WriteAllText(until, text);
        }
    }

    public static string InAnHour => (DateTimeOffset.UtcNow.ToUnixTimeSeconds() + 3600).ToString();

    public (int Exit, string[] Nft) Run()
    {
        File.Delete(Log);
        var info = new ProcessStartInfo("/bin/bash", Script) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        info.Environment.Clear();
        info.Environment["PATH"] = Bin;
        info.Environment["COUCHBOX_APPS_DIR"] = Apps;
        info.Environment["COUCHBOX_REMOTE_STATE"] = Remote;
        info.Environment["COUCHBOX_TAILNET_RUN"] = Path.Combine(_dir.FullName, "run");
        info.Environment["COUCHBOX_TAILNET_NFT"] = "/fake/tailnet-firewall.nft";
        using var process = Process.Start(info)!;
        process.StandardOutput.ReadToEnd();
        process.StandardError.ReadToEnd();
        process.WaitForExit();
        return (process.ExitCode, File.Exists(Log) ? File.ReadAllLines(Log) : []);
    }
}

public class TailnetFirewallScriptTests
{
    private const string Flush = "flush set inet couchbox_tailnet open_ports";
    private const string List = "list table inet couchbox_tailnet";

    private static string Add(string ports) => $"add element inet couchbox_tailnet open_ports {{ {ports} }}";

    // installed x web-door x diagnostic: every combination, with the exact nft commands.
    [Theory]
    [InlineData(false, false, false, null)]
    [InlineData(false, true, false, null)]
    [InlineData(true, false, false, null)]
    [InlineData(true, true, false, "80")]
    [InlineData(false, false, true, "22")]
    [InlineData(false, true, true, "22")]
    [InlineData(true, false, true, "22")]
    [InlineData(true, true, true, "80, 22")]
    public void The_open_ports_follow_installed_web_door_and_diagnostic(bool installed, bool webDoor, bool diagnostic, string? ports)
    {
        using var h = new TailnetScriptHarness();
        h.Installed(installed);
        h.WebDoor(webDoor);
        h.Diagnostic(diagnostic ? TailnetScriptHarness.InAnHour : null);
        h.FakeNft(tablePresent: true);
        var (exit, nft) = h.Run();
        Assert.Equal(0, exit);
        var expected = new List<string> { List, Flush };
        if (ports is not null)
        {
            expected.Add(Add(ports));
        }

        Assert.Equal(expected, nft);
    }

    [Fact]
    public void A_missing_table_is_loaded_first_and_only_our_own_file_is_ever_loaded()
    {
        using var h = new TailnetScriptHarness();
        h.Installed(true);
        h.WebDoor(true);
        h.FakeNft(tablePresent: false);
        var (exit, nft) = h.Run();
        Assert.Equal(0, exit);
        Assert.Equal([List, "-f /fake/tailnet-firewall.nft", Flush, Add("80")], nft);
        Assert.DoesNotContain(nft, l => l.Contains("ruleset") || l.Contains("couchbox_web"));
    }

    [Fact]
    public void Nothing_installed_and_no_diagnostic_mode_closes_everything()
    {
        using var h = new TailnetScriptHarness();
        var (exit, nft) = h.Run();
        Assert.Equal(0, exit);
        Assert.Equal([List, "-f /fake/tailnet-firewall.nft", Flush], nft);
    }

    [Theory]
    [InlineData("")]
    [InlineData("garbage")]
    [InlineData("1")]
    [InlineData("99999999999999")]
    [InlineData("-5")]
    public void Diagnostic_mode_with_a_wrong_or_past_end_time_does_not_open_22(string text)
    {
        using var h = new TailnetScriptHarness();
        h.Diagnostic(text);
        h.FakeNft(tablePresent: true);
        Assert.Equal([List, Flush], h.Run().Nft);
    }

    [Fact]
    public void A_symlinked_until_file_or_web_door_flag_does_not_count()
    {
        using var h = new TailnetScriptHarness();
        h.Installed(true);
        h.FakeNft(tablePresent: true);
        var real = Path.Combine(h.Remote, "real");
        File.WriteAllText(real, TailnetScriptHarness.InAnHour);
        File.CreateSymbolicLink(Path.Combine(h.Remote, "until"), real);
        File.CreateSymbolicLink(Path.Combine(h.Apps, "system", "tailscale", "web-door"), real);
        Assert.Equal([List, Flush], h.Run().Nft);
    }

    [Fact]
    public void A_failing_nft_is_reported_with_a_nonzero_exit_and_never_loops()
    {
        using var h = new TailnetScriptHarness();
        h.FakeNft(tablePresent: true, failAll: true);
        Assert.NotEqual(0, h.Run().Exit);
    }

    [Fact]
    public void It_is_idempotent_and_can_be_run_again_and_again()
    {
        using var h = new TailnetScriptHarness();
        h.Installed(true);
        h.WebDoor(true);
        h.FakeNft(tablePresent: true);
        var first = h.Run();
        var second = h.Run();
        Assert.Equal(first.Nft, second.Nft);
    }

    [Fact]
    public void The_script_is_bash_with_set_u_executable_and_never_flushes_a_ruleset()
    {
        var text = TsRepo.Read("image/mkosi.extra/usr/lib/couchbox/couchbox-tailnet-firewall");
        Assert.StartsWith("#!/bin/bash", text);
        Assert.Contains("\nset -u\n", text);
        Assert.DoesNotContain("flush ruleset", text);
        Assert.True(File.GetUnixFileMode(TsRepo.Path_("image/mkosi.extra/usr/lib/couchbox/couchbox-tailnet-firewall")).HasFlag(UnixFileMode.UserExecute));
        var p = Process.Start(new ProcessStartInfo("/bin/bash", ["-n", TsRepo.Path_("image/mkosi.extra/usr/lib/couchbox/couchbox-tailnet-firewall")]) { RedirectStandardError = true })!;
        p.WaitForExit();
        Assert.Equal(0, p.ExitCode);
    }
}

public class TailnetRemoteTests : IDisposable
{
    private readonly DirectoryInfo _dir = Directory.CreateTempSubdirectory("couchbox-tsremote-");

    public void Dispose() => _dir.Delete(true);

    private string Bin => Path.Combine(_dir.FullName, "bin");

    private string Calls => Path.Combine(_dir.FullName, "calls.log");

    private string State => Path.Combine(_dir.FullName, "state");

    private void Fake(string name, string body)
    {
        Directory.CreateDirectory(Bin);
        var path = Path.Combine(Bin, name);
        File.WriteAllText(path, "#!/bin/bash\n" + body + "\n");
        File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }

    private (int Exit, string[] Log) Run(string verb, string? request = null)
    {
        Directory.CreateDirectory(State);
        File.Delete(Calls);
        foreach (var tool in new[] { "systemctl", "loginctl", "pkill", "ip", "sync" })
        {
            Fake(tool, $"echo \"{tool} $*\" >> '{Calls}'; exit 0");
        }

        // ssh-keygen -f PATH: makes the key file.
        Fake("ssh-keygen", "while [[ $# -gt 0 ]]; do if [[ $1 == -f ]]; then : > \"$2\"; : > \"$2.pub\"; fi; shift; done");
        if (!File.Exists(Path.Combine(Bin, "tailnet-fw")))
        {
            Fake("tailnet-fw", $"echo \"tailnet-fw until=$( [[ -f '{State}/until' ]] && echo yes || echo no )\" >> '{Calls}'");
        }

        var requestFile = Path.Combine(_dir.FullName, "request");
        if (request is not null)
        {
            File.WriteAllText(requestFile, request);
        }

        var info = new ProcessStartInfo("/bin/bash", [TsRepo.Path_("image/mkosi.extra/usr/lib/couchbox/couchbox-remote"), verb]) { RedirectStandardError = true, RedirectStandardOutput = true, UseShellExecute = false };
        info.Environment["PATH"] = Bin + ":/usr/bin:/bin";
        info.Environment["COUCHBOX_REMOTE_REQUEST"] = requestFile;
        info.Environment["COUCHBOX_REMOTE_STATE"] = State;
        info.Environment["COUCHBOX_REMOTE_RUN"] = Path.Combine(_dir.FullName, "run");
        info.Environment["COUCHBOX_TAILNET_FIREWALL"] = Path.Combine(Bin, "tailnet-fw");
        using var process = Process.Start(info)!;
        process.StandardOutput.ReadToEnd();
        process.StandardError.ReadToEnd();
        process.WaitForExit();
        return (process.ExitCode, File.Exists(Calls) ? File.ReadAllLines(Calls) : []);
    }

    [Fact]
    public void Turning_diagnostic_mode_on_refreshes_the_tailnet_firewall_after_the_end_time_is_written_and_ssh_started()
    {
        var (exit, log) = Run("request", "on 2");
        Assert.Equal(0, exit);
        Assert.Contains("tailnet-fw until=yes", log);
        Assert.True(Array.IndexOf(log, "tailnet-fw until=yes") > Array.IndexOf(log, "systemctl start ssh.service"));
    }

    [Fact]
    public void Turning_it_off_refreshes_it_after_the_end_time_is_gone()
    {
        Run("request", "on 2");
        var (exit, log) = Run("request", "off");
        Assert.Equal(0, exit);
        Assert.Contains("tailnet-fw until=no", log);
        Assert.True(Array.IndexOf(log, "tailnet-fw until=no") > Array.IndexOf(log, "systemctl stop ssh.service"));
    }

    [Fact]
    public void When_the_time_runs_out_the_check_turns_it_off_and_refreshes_the_firewall()
    {
        Directory.CreateDirectory(State);
        File.WriteAllText(Path.Combine(State, "until"), (DateTimeOffset.UtcNow.ToUnixTimeSeconds() - 10).ToString());
        var (exit, log) = Run("check");
        Assert.Equal(0, exit);
        Assert.Contains("tailnet-fw until=no", log);
    }

    [Fact]
    public void A_check_while_time_is_left_does_not_touch_the_firewall_every_15_seconds()
    {
        Directory.CreateDirectory(State);
        Directory.CreateDirectory(Path.Combine(State, "hostkeys"));
        File.WriteAllText(Path.Combine(State, "hostkeys", "ssh_host_ed25519_key"), "k");
        File.WriteAllText(Path.Combine(State, "until"), (DateTimeOffset.UtcNow.ToUnixTimeSeconds() + 3000).ToString());
        var (exit, log) = Run("check");
        Assert.Equal(0, exit);
        Assert.DoesNotContain(log, l => l.StartsWith("tailnet-fw"));
    }

    [Fact]
    public void A_missing_or_failing_firewall_script_never_stops_diagnostic_mode_from_turning_off()
    {
        Fake("tailnet-fw", "exit 7");
        Directory.CreateDirectory(State);
        var (exit, _) = Run("request", "off");
        Assert.Equal(0, exit);
    }
}

public class TailnetImageTests
{
    private const string Units = "image/mkosi.extra/etc/systemd/system/";

    [Fact]
    public void The_firewall_unit_loads_after_the_web_table_before_the_launcher_and_never_blocks_boot()
    {
        var unit = TsRepo.Code(Units + "couchbox-tailnet-firewall.service");
        Assert.Contains("Type=oneshot", unit);
        Assert.Contains("RemainAfterExit=yes", unit);
        Assert.Contains("Before=couchbox-launcher.service", unit);
        Assert.Contains("After=couchbox-web-firewall.service local-fs.target", unit);
        Assert.Contains("ExecStart=-/usr/sbin/nft -f /usr/lib/couchbox/tailscale/tailnet-firewall.nft", unit);
        Assert.Contains("ExecStart=-/usr/lib/couchbox/couchbox-tailnet-firewall", unit);
        Assert.DoesNotContain(unit, l => l.Contains("network-online") || l.StartsWith("Requires=") || l.StartsWith("Wants="));
        Assert.Contains("WantedBy=multi-user.target", unit);
    }

    [Fact]
    public void The_path_unit_is_a_backstop_that_runs_the_same_script_and_nothing_waits_for_it()
    {
        var path = TsRepo.Code(Units + "couchbox-tailnet.path");
        Assert.Contains("PathChanged=/var/lib/couchbox/apps/system/tailscale", path);
        Assert.Contains("PathChanged=/var/lib/couchbox/remote", path);
        Assert.Contains("Unit=couchbox-tailnet-refresh.service", path);
        var refresh = TsRepo.Code(Units + "couchbox-tailnet-refresh.service");
        Assert.Contains("ExecStart=-/usr/lib/couchbox/couchbox-tailnet-firewall", refresh);
        Assert.DoesNotContain("RemainAfterExit=yes", refresh);
    }

    [Fact]
    public void The_units_are_enabled_in_the_preset_and_the_postinstall_and_the_script_is_made_executable()
    {
        var preset = TsRepo.Read("image/mkosi.extra/usr/lib/systemd/system-preset/80-couchbox.preset");
        Assert.Contains("enable couchbox-tailnet-firewall.service", preset);
        Assert.Contains("enable couchbox-tailnet.path", preset);
        var post = TsRepo.Read("image/mkosi.postinst.chroot");
        Assert.Contains("systemctl enable couchbox-tailnet-firewall.service couchbox-tailnet.path", post);
        Assert.Contains("chmod 755 /usr/lib/couchbox/couchbox-remote /usr/lib/couchbox/couchbox-tailnet-firewall", post);
    }

    [Fact]
    public void The_tun_module_is_loaded_at_boot_and_a_run_folder_for_the_lock_exists()
    {
        Assert.Equal("tun", TsRepo.Read("image/mkosi.extra/etc/modules-load.d/couchbox-tun.conf").Trim());
        Assert.Contains("d /run/couchbox-tailnet 0755 root root -", TsRepo.Read("image/mkosi.extra/etc/tmpfiles.d/couchbox.conf"));
        Assert.Contains("kmod", TsRepo.Read("image/mkosi.conf"));
    }

    [Fact]
    public void The_remote_script_calls_the_refresh_on_turn_on_and_turn_off_and_the_state_is_on_the_data_partition()
    {
        var script = TsRepo.Read("image/mkosi.extra/usr/lib/couchbox/couchbox-remote");
        Assert.Contains("COUCHBOX_TAILNET_FIREWALL:-/usr/lib/couchbox/couchbox-tailnet-firewall", script);
        Assert.Equal(2, System.Text.RegularExpressions.Regex.Matches(script, @"^\s+refresh_tailnet$", System.Text.RegularExpressions.RegexOptions.Multiline).Count);
        // Tailscale state: login, key and the web switch flag sit under /var/lib/couchbox, which an A/B update never touches.
        Assert.StartsWith("/var/lib/couchbox/", new AppsPaths().AppsDir);
        Assert.StartsWith("/var/lib/couchbox/apps/system/tailscale/", SystemUnit.StateDir(new AppsPaths(), "tailscale"));
        Assert.Equal("/var/lib/couchbox/apps/system/tailscale/web-door", new TailnetDoorFlag().FlagFile);
    }

    [Fact]
    public void The_version_is_bumped_and_the_readme_uses_tailscale_as_the_worked_example()
    {
        Assert.Contains("ImageVersion=0.6.64", TsRepo.Read("image/mkosi.conf"));
        var readme = TsRepo.Read("README.md");
        Assert.Contains("Worked example: Tailscale (0.6.11)", readme);
        Assert.Contains("## Tailscale (0.6.11)", readme);
    }
}
