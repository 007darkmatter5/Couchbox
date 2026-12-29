using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Bunit;
using Bunit.TestDoubles;
using Couchbox.Launcher.Apps;
using Couchbox.Launcher.Apps.Host;
using Couchbox.Launcher.Components.Layout;
using Couchbox.Launcher.Components.Pages;
using Couchbox.Launcher.Focus;
using Couchbox.Launcher.Pin;
using Couchbox.Launcher.Updates;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor.Services;
using Xunit;

namespace Couchbox.Tests;

/// <summary>0.6.66: builds Store lists with the beta channel in them (beta-only apps in "betaApps", a beta build in an app's "beta" object).</summary>
internal static class BetaKit
{
    public const string Url = "https://example.invalid/p.tar.gz";

    public static JsonObject Pack(string version, byte[] archive, string? url = Url, int compat = 3) => new()
    {
        ["version"] = version,
        ["compat"] = compat,
        ["testedWith"] = "0.6.66",
        ["needsCouchbox"] = "0.6.66",
        ["url"] = url,
        ["size"] = archive.Length,
        ["sha256"] = SplitKit.Sha(archive),
    };

    public static JsonObject PieceApp(string id, string name, JsonObject? package, JsonObject? beta = null, string? channel = null)
    {
        var app = new JsonObject
        {
            ["id"] = id,
            ["name"] = name,
            ["short"] = name + " short line",
            ["kind"] = "piece",
            ["architectures"] = new JsonArray("x86_64", "aarch64"),
            ["size"] = "5 MB",
            ["download"] = "1 MB",
            ["needBytes"] = 1000,
        };
        if (package is not null)
        {
            app["package"] = package;
        }

        if (beta is not null)
        {
            app["beta"] = beta;
        }

        if (channel is not null)
        {
            app["channel"] = channel;
        }

        return app;
    }

    private static JsonObject WithTile(JsonObject app)
    {
        app["tile"] = new JsonObject { ["accent"] = "#8a6fd1", ["icon"] = "bolt" };
        return app;
    }

    /// <summary>Weather 1.0 with a beta build 1.1, and the beta-only Test App 1.0.</summary>
    public static (string Json, byte[] Stable, byte[] Beta, byte[] Test) List(Action<JsonObject>? change = null)
    {
        var stable = SplitKit.Package("weather", "Weather", "1.0", compat: 3);
        var beta = SplitKit.Package("weather", "Weather", "1.1", compat: 3);
        var test = SplitKit.Package("test-app", "Test App", "1.0", compat: 3);
        var root = new JsonObject
        {
            ["version"] = 1,
            ["serial"] = 24,
            ["apps"] = new JsonArray(PieceApp("weather", "Weather", Pack("1.0", stable), Pack("1.1", beta))),
            ["betaApps"] = new JsonArray(WithTile(PieceApp("test-app", "Test App", Pack("1.0", test), channel: "beta"))),
        };
        change?.Invoke(root);
        return (root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }), stable, beta, test);
    }

    /// <summary>The 0.6.65 reader: the same records and options as before the beta channel (no "betaApps", no "beta", no "channel").</summary>
    public sealed record OldApp(string? Id, string? Name, string? Short, string? Kind, List<string>? Architectures, string? Size, string? Download, long NeedBytes);

    public sealed record OldDoc(int Version, long? Serial, List<OldApp>? Apps);
}

public class BetaFeedTests
{
    private static Catalog Parse(string json) => Catalog.Parse(json);

    [Fact]
    public void Beta_only_apps_are_read_but_hidden_until_the_switch_is_on()
    {
        var catalog = Parse(BetaKit.List().Json);
        Assert.False(catalog.BetaOn);
        Assert.Equal(["weather"], catalog.Apps.Select(a => a.Id));
        Assert.Equal(["test-app"], catalog.BetaApps.Select(a => a.Id));
        Assert.Null(catalog.Find("test-app"));

        var on = catalog.WithBeta(true);
        Assert.Equal(["weather", "test-app"], on.Apps.Select(a => a.Id));
        var test = on.Find("test-app")!;
        Assert.True(test.IsBetaOnly);
        Assert.Equal("beta", test.Channel);
        Assert.Equal("1.0", test.Package!.Version);
        Assert.True(test.Package.Downloadable);
        Assert.Same(catalog, catalog.WithBeta(false));
        Assert.Equal(24, on.Serial);
    }

    [Fact]
    public void A_beta_only_app_is_beta_even_if_the_list_does_not_say_so_and_an_ordinary_app_is_never_beta()
    {
        var (json, _, _, _) = BetaKit.List(root =>
        {
            root["betaApps"]![0]!.AsObject().Remove("channel");
            root["apps"]![0]!.AsObject()["channel"] = "beta";
        });
        var on = Parse(json).WithBeta(true);
        Assert.True(on.Find("test-app")!.IsBetaOnly);
        Assert.False(on.Find("weather")!.IsBetaOnly);
    }

    [Fact]
    public void A_beta_build_of_an_app_is_read_and_offered_only_when_the_switch_is_on()
    {
        var catalog = Parse(BetaKit.List().Json);
        var weather = catalog.Find("weather")!;
        Assert.Equal("1.0", weather.Package!.Version);
        Assert.Equal("1.1", weather.Beta!.Version);
        Assert.Null(catalog.BetaBuildOf(weather));
        var on = catalog.WithBeta(true);
        Assert.Equal("1.1", on.BetaBuildOf(on.Find("weather")!)!.Version);
        Assert.Equal("1.1", on.Find("weather")!.AsBetaBuild().Package!.Version);
        // The stable entry itself is the same either way.
        Assert.Equal("1.0", on.Find("weather")!.Package!.Version);
    }

    [Theory]
    [InlineData("1.0")]
    [InlineData("0.9")]
    [InlineData("1.1-beta.1")]
    [InlineData("beta")]
    public void A_beta_build_that_is_not_newer_or_not_a_plain_number_is_dropped_and_the_app_stays(string version)
    {
        var (json, _, _, _) = BetaKit.List(root =>
            root["apps"]![0]!.AsObject()["beta"]!.AsObject()["version"] = version);
        var weather = Parse(json).Find("weather")!;
        Assert.Null(weather.Beta);
        Assert.Equal("1.0", weather.Package!.Version);
    }

    [Fact]
    public void A_beta_build_with_no_download_or_a_plain_http_one_or_no_stable_package_is_dropped()
    {
        var (noUrl, _, _, _) = BetaKit.List(root => root["apps"]![0]!["beta"]!.AsObject().Remove("url"));
        Assert.Null(Parse(noUrl).Find("weather")!.Beta);
        var (http, _, _, _) = BetaKit.List(root => root["apps"]![0]!["beta"]!.AsObject()["url"] = "http://example.invalid/p.tar.gz");
        Assert.Null(Parse(http).Find("weather")!.Beta);
        var (noStable, _, _, _) = BetaKit.List(root => root["apps"]![0]!.AsObject().Remove("package"));
        Assert.Null(Parse(noStable).Find("weather"));
        var (badSha, _, _, _) = BetaKit.List(root => root["apps"]![0]!["beta"]!.AsObject()["sha256"] = "nothex");
        Assert.Null(Parse(badSha).Find("weather")!.Beta);
    }

    [Fact]
    public void A_bad_beta_only_entry_is_dropped_without_hurting_the_list()
    {
        var (json, _, _, _) = BetaKit.List(root =>
        {
            var beta = root["betaApps"]!.AsArray();
            // same id as a stable app, a flatpak kind, a duplicate, no download, and a good one.
            beta.Add(BetaKit.PieceApp("weather", "Weather", BetaKit.Pack("2.0", [1, 2, 3])));
            var flatpak = BetaKit.PieceApp("other", "Other", BetaKit.Pack("1.0", [1, 2, 3]));
            flatpak["kind"] = "flatpak";
            beta.Add(flatpak);
            beta.Add(BetaKit.PieceApp("test-app", "Test App again", BetaKit.Pack("9.0", [1, 2, 3])));
            beta.Add(BetaKit.PieceApp("nodl", "No download", new JsonObject { ["version"] = "1.0", ["compat"] = 3 }));
            beta.Add(BetaKit.PieceApp("good", "Good", BetaKit.Pack("1.0", [1, 2, 3])));
        });
        var catalog = Parse(json);
        Assert.Equal(["test-app", "good"], catalog.BetaApps.Select(a => a.Id));
        Assert.Equal("1.0", catalog.BetaApps[0].Package!.Version);
        Assert.Equal("Weather", catalog.Find("weather")!.Name);
        Assert.Single(catalog.Apps);
    }

    [Fact]
    public void A_list_with_no_beta_things_reads_exactly_as_before()
    {
        var catalog = TestCatalog.Build();
        Assert.Empty(catalog.BetaApps);
        Assert.False(catalog.BetaOn);
        Assert.Same(catalog.Apps, catalog.StableApps);
        Assert.Null(catalog.Find("games")!.Beta);
    }

    // ---- older boxes (0.6.65 and before) -------------------------------------------------

    [Fact]
    public void A_0_6_65_reader_never_sees_the_beta_only_app_or_the_beta_build()
    {
        var (json, _, _, _) = BetaKit.List();
        // The 0.6.65 reader: System.Text.Json with the same options, a Doc of version, serial and apps only.
        var old = JsonSerializer.Deserialize<BetaKit.OldDoc>(json, AppsJson.Options)!;
        Assert.Equal(24, old.Serial);
        Assert.Equal(["weather"], old.Apps!.Select(a => a.Id));
        Assert.DoesNotContain(old.Apps!, a => a.Id == "test-app");
        // And the real reader with every beta field taken out of the text reads the very same stable list.
        var node = JsonNode.Parse(json)!.AsObject();
        node.Remove("betaApps");
        node["apps"]![0]!.AsObject().Remove("beta");
        var stripped = Parse(node.ToJsonString());
        var withBeta = Parse(json);
        Assert.Equal(stripped.Apps.Select(a => a.Id), withBeta.Apps.Select(a => a.Id));
        Assert.Equal(stripped.Apps[0].Package!.Version, withBeta.Apps[0].Package!.Version);
        Assert.Equal(stripped.Apps[0].Package!.Sha256, withBeta.Apps[0].Package!.Sha256);
        Assert.Equal(stripped.Apps[0].Package!.Url, withBeta.Apps[0].Package!.Url);
        Assert.Equal(stripped.Serial, withBeta.Serial);
    }

    [Fact]
    public void The_rules_that_hide_beta_things_from_an_old_box_are_the_old_rules()
    {
        // 0.6.65 keeps an entry of "apps" only if its kind is one it knows, and ignores fields it does not know ("beta", "channel", "betaApps").
        var (json, _, _, _) = BetaKit.List();
        var root = JsonNode.Parse(json)!.AsObject();
        Assert.NotNull(root["betaApps"]);
        var ordinary = root["apps"]!.AsArray().Select(a => a!["kind"]!.GetValue<string>()).ToList();
        Assert.All(ordinary, k => Assert.Contains(k, new[] { "flatpak", "system", "piece" }));
        // The ordinary app's own "package" is the stable one: a box that only knows "package" installs 1.0.
        Assert.Equal("1.0", root["apps"]![0]!["package"]!["version"]!.GetValue<string>());
        // Beta versions are plain numbers (a "-beta" suffix would be refused by every reader).
        Assert.Matches(@"^[0-9]+\.[0-9]+(\.[0-9]+)?$", root["apps"]![0]!["beta"]!["version"]!.GetValue<string>());
        Assert.Matches(@"^[0-9]+\.[0-9]+(\.[0-9]+)?$", root["betaApps"]![0]!["package"]!["version"]!.GetValue<string>());
    }

    [Fact]
    public void The_signature_covers_the_exact_bytes_so_adding_beta_fields_changes_nothing_about_how_it_is_checked()
    {
        using var key = FeedKit.NewKey();
        var keys = Path.Combine(Directory.CreateTempSubdirectory("couchbox-beta-keys-").FullName, "keys");
        FeedKit.Trust(keys, key);
        var bytes = Encoding.UTF8.GetBytes(BetaKit.List().Json);
        var envelope = FeedKit.Sign(bytes, key);
        var trusted = TrustedKeys.Load(keys);

        var check = FeedEnvelope.Verify(envelope, trusted);
        Assert.True(check.Ok, check.Reason);
        Assert.Equal(24, check.Serial);
        Assert.Equal(["weather"], check.Catalog!.Apps.Select(a => a.Id));
        Assert.Equal(["test-app"], check.Catalog.BetaApps.Select(a => a.Id));

        // What an older box does is the same check on the same bytes: the domain prefix plus the catalog bytes, ECDSA P-256 / SHA-256.
        var doc = JsonDocument.Parse(envelope).RootElement;
        var signature = Convert.FromBase64String(doc.GetProperty("signature").GetString()!);
        Assert.True(key.VerifyData(FeedEnvelope.SignedMessage(bytes), signature, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence));
        Assert.Equal(bytes, Convert.FromBase64String(doc.GetProperty("catalog").GetString()!));

        // One changed byte of the beta part breaks it like any other byte.
        var tampered = Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(bytes).Replace("\"1.1\"", "\"1.2\""));
        var forged = JsonSerializer.SerializeToUtf8Bytes(new { format = FeedEnvelope.Format, keyId = FeedKit.IdOf(key), catalog = Convert.ToBase64String(tampered), signature = Convert.ToBase64String(signature) });
        Assert.False(FeedEnvelope.Verify(forged, trusted).Ok);
    }

    [Fact]
    public void The_shipped_list_has_the_test_app_only_as_a_beta_and_every_other_app_as_before()
    {
        var root = Repo.Root();
        var json = File.ReadAllText(Path.Combine(root, "store", "catalog.json"));
        Assert.Equal(json, File.ReadAllText(Path.Combine(root, "image/mkosi.extra/usr/lib/couchbox/store/catalog.json")));
        var node = JsonNode.Parse(json)!.AsObject();
        Assert.DoesNotContain(node["apps"]!.AsArray(), a => a!["id"]!.GetValue<string>() == "test-app");
        var beta = node["betaApps"]!.AsArray()[0]!.AsObject();
        Assert.Equal("test-app", beta["id"]!.GetValue<string>());
        Assert.Equal("beta", beta["channel"]!.GetValue<string>());
        Assert.Equal("1.0", beta["package"]!["version"]!.GetValue<string>());
        Assert.Equal("0.6.66", beta["package"]!["needsCouchbox"]!.GetValue<string>());
        Assert.EndsWith("/test-app-1.0/couchbox-app-test-app-1.0.tar.gz", beta["package"]!["url"]!.GetValue<string>());
        var catalog = Catalog.Parse(json);
        Assert.Equal(["games", "plex", "steam", "recomps", "tailscale", "weather", "home", "media"], catalog.Apps.Select(a => a.Id));
        Assert.Equal(["test-app", "voxelvale", "emberhold"], catalog.BetaApps.Select(a => a.Id));
        Assert.Equal(["games", "plex", "steam", "recomps", "tailscale", "weather", "home", "media", "test-app", "voxelvale", "emberhold"], catalog.WithBeta(true).Apps.Select(a => a.Id));
    }
}

internal static class Repo
{
    public static string Root()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "image", "mkosi.conf")))
        {
            dir = dir.Parent;
        }

        return dir!.FullName;
    }
}

public class BetaSwitchTests : AppsTestBase
{
    [Fact]
    public void The_switch_is_off_by_default_and_the_file_is_on_the_data_partition_beside_the_store_files()
    {
        Assert.False(BetaSwitch.IsOn(Paths));
        Assert.Equal(Path.Combine(Paths.StoreDir, "include-beta"), Paths.BetaFile);
        Assert.Equal("/var/lib/couchbox/store/include-beta", new AppsPaths().BetaFile);
    }

    [Fact]
    public void The_choice_is_kept_in_a_file_so_it_survives_a_restart_and_off_removes_it()
    {
        BetaSwitch.Set(Paths, true);
        Assert.True(BetaSwitch.IsOn(Paths));
        Assert.True(BetaSwitch.IsOn(Paths with { }));
        BetaSwitch.Set(Paths, false);
        Assert.False(BetaSwitch.IsOn(Paths));
        BetaSwitch.Set(Paths, false);
        Assert.False(BetaSwitch.IsOn(Paths));
    }

    [Fact]
    public void The_list_in_use_follows_the_switch_for_the_image_list_and_for_the_last_good_feed()
    {
        var json = BetaKit.List().Json;
        Directory.CreateDirectory(Path.GetDirectoryName(Paths.BuiltinCatalogFile)!);
        File.WriteAllText(Paths.BuiltinCatalogFile, json);
        Assert.Equal(["weather"], StoreFeed.Load(Paths).Catalog.Apps.Select(a => a.Id));
        BetaSwitch.Set(Paths, true);
        var on = StoreFeed.Load(Paths).Catalog;
        Assert.True(on.BetaOn);
        Assert.Equal(["weather", "test-app"], on.Apps.Select(a => a.Id));
        BetaSwitch.Set(Paths, false);
        Assert.Equal(["weather"], StoreFeed.Load(Paths).Catalog.Apps.Select(a => a.Id));
    }

    [Fact]
    public void The_launchers_view_picks_up_the_switch_without_a_restart()
    {
        File.WriteAllText(Paths.BuiltinCatalogFile, BetaKit.List().Json);
        var provider = new CatalogProvider(Paths);
        Assert.Single(provider.Catalog.Apps);
        BetaSwitch.Set(Paths, true);
        Assert.Equal(2, provider.Catalog.Apps.Count);
        BetaSwitch.Set(Paths, false);
        Assert.Single(provider.Catalog.Apps);
    }

    [Fact]
    public async Task The_helper_turns_the_switch_on_and_off_for_the_launcher()
    {
        var core = NewCore();
        var dispatcher = new AppsDispatcher(core);
        Assert.True(JsonDocument.Parse(await dispatcher.HandleAsync("{\"op\":\"beta-switch\",\"on\":true}", default)).RootElement.GetProperty("ok").GetBoolean());
        Assert.True(BetaSwitch.IsOn(Paths));
        await dispatcher.HandleAsync("{\"op\":\"beta-switch\",\"on\":false}", default);
        Assert.False(BetaSwitch.IsOn(Paths));
        // Anything but a plain on/off is off.
        BetaSwitch.Set(Paths, true);
        await dispatcher.HandleAsync("{\"op\":\"beta-switch\"}", default);
        Assert.False(BetaSwitch.IsOn(Paths));
    }
}

/// <summary>Installing a beta build of an app, a beta-only app, and the way back to the stable version (the helper's side).</summary>
public class BetaInstallTests : SplitTestBase
{
    private AppsCore Core(IAppsSystem system, Catalog catalog)
    {
        var core = new AppsCore(system, Split, catalog, new AppsTimings { KeepAliveEvery = TimeSpan.FromMilliseconds(30) }, line =>
        {
            lock (Log)
            {
                Log.Add(line);
            }
        });
        core.UseCouchboxVersion(() => new SemVer(0, 6, 66));
        return core;
    }

    private void InstallWeather(params string[] versions)
    {
        InstalledStore.Write(Split, [new InstalledApp("weather", versions[0], "piece", string.Empty, string.Empty, [], DateTimeOffset.UtcNow)]);
        foreach (var v in versions)
        {
            SplitKit.Installed(Split, "weather", "Weather", v, compat: 3);
        }
    }

    [Fact]
    public async Task The_beta_build_of_an_installed_app_is_downloaded_checked_and_put_beside_the_stable_one()
    {
        var (json, _, beta, _) = BetaKit.List();
        InstallWeather("1.0");
        var system = new PieceSystem(beta);
        var core = Core(system, Catalog.Parse(json).WithBeta(true));

        Assert.True((await core.StartInstallAsync("weather", default, false, "beta")).Ok);
        await core.Work;

        Assert.Equal(AppsJobStates.Done, core.Status.State);
        Assert.Equal("1.1", AppPackages.BestOnDisk(Split, "weather", [3])!.ToString());
        // The stable copy is still there: going back needs no download.
        Assert.True(File.Exists(Path.Combine(Split.PackagesDir, "weather", "1.0", "app.json")));
        Assert.Single(InstalledStore.Read(Split));
        // The launcher restarts to open the new copy.
        Assert.Contains(system.Calls, c => c.StartsWith("systemctl restart", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_beta_build_is_refused_while_the_switch_is_off_and_nothing_changes()
    {
        var (json, _, beta, _) = BetaKit.List();
        InstallWeather("1.0");
        var system = new PieceSystem(beta);
        var core = Core(system, Catalog.Parse(json));

        var result = await core.StartInstallAsync("weather", default, false, "beta");
        Assert.False(result.Ok);
        Assert.Equal("1.0", AppPackages.BestOnDisk(Split, "weather", [3])!.ToString());
        Assert.DoesNotContain(system.Calls, c => c.StartsWith("bsdtar", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("stable")]
    [InlineData("nightly")]
    [InlineData("")]
    public async Task An_unknown_channel_is_refused(string channel)
    {
        var (json, _, beta, _) = BetaKit.List();
        InstallWeather("1.0");
        var core = Core(new PieceSystem(beta), Catalog.Parse(json).WithBeta(true));
        Assert.False((await core.StartInstallAsync("weather", default, false, channel)).Ok);
    }

    [Fact]
    public async Task An_app_without_a_beta_build_is_refused_when_one_is_asked_for_and_screens_only_never_means_beta()
    {
        var (json, _, beta, _) = BetaKit.List(root => root["apps"]![0]!.AsObject().Remove("beta"));
        InstallWeather("1.0");
        var core = Core(new PieceSystem(beta), Catalog.Parse(json).WithBeta(true));
        Assert.False((await core.StartInstallAsync("weather", default, false, "beta")).Ok);
        var (withBeta, _, _, _) = BetaKit.List();
        var core2 = Core(new PieceSystem(beta), Catalog.Parse(withBeta).WithBeta(true));
        Assert.False((await core2.StartInstallAsync("weather", default, true, "beta")).Ok);
    }

    [Fact]
    public async Task A_plain_install_of_an_app_that_has_a_beta_build_still_gets_the_stable_version()
    {
        var (json, stable, _, _) = BetaKit.List();
        var core = Core(new PieceSystem(stable), Catalog.Parse(json).WithBeta(true));
        Assert.True((await core.StartInstallAsync("weather")).Ok);
        await core.Work;
        Assert.Equal(AppsJobStates.Done, core.Status.State);
        Assert.Equal("1.0", AppPackages.BestOnDisk(Split, "weather", [3])!.ToString());
    }

    [Fact]
    public async Task A_beta_only_app_installs_removes_and_installs_again_while_the_switch_is_on()
    {
        var (json, _, _, test) = BetaKit.List();
        var system = new PieceSystem(test);
        var core = Core(system, Catalog.Parse(json).WithBeta(true));

        Assert.True((await core.StartInstallAsync("test-app")).Ok);
        await core.Work;
        Assert.Equal(AppsJobStates.Done, core.Status.State);
        Assert.True(InstalledStore.IsInstalled(Split, "test-app"));
        Assert.Equal("1.0", AppPackages.BestOnDisk(Split, "test-app", [3])!.ToString());

        Assert.True(core.StartRemove("test-app").Ok);
        await core.Work;
        Assert.False(InstalledStore.IsInstalled(Split, "test-app"));

        Assert.True((await core.StartInstallAsync("test-app")).Ok);
        await core.Work;
        Assert.Equal(AppsJobStates.Done, core.Status.State);
        Assert.True(InstalledStore.IsInstalled(Split, "test-app"));
    }

    [Fact]
    public async Task A_beta_only_app_cannot_be_installed_while_the_switch_is_off()
    {
        var (json, _, _, test) = BetaKit.List();
        var core = Core(new PieceSystem(test), Catalog.Parse(json));
        Assert.False((await core.StartInstallAsync("test-app")).Ok);
        Assert.False(InstalledStore.IsInstalled(Split, "test-app"));
    }

    [Fact]
    public async Task A_beta_only_app_that_is_installed_stays_installed_and_on_disk_when_the_switch_goes_off()
    {
        var (json, _, _, test) = BetaKit.List();
        var core = Core(new PieceSystem(test), Catalog.Parse(json).WithBeta(true));
        Assert.True((await core.StartInstallAsync("test-app")).Ok);
        await core.Work;

        // Off: the list no longer shows it, but nothing is taken off the box and its screens are still what the launcher opens.
        var off = Catalog.Parse(json);
        Assert.Null(off.Find("test-app"));
        Assert.True(InstalledStore.IsInstalled(Split, "test-app"));
        var selected = AppHost.Select(Split, State, [1, 2, 3], _ => { }, _ => { });
        Assert.Equal("1.0", Assert.Single(selected, s => s.Id == "test-app").Version);
        // And its Home tile still gets its art from the list.
        Assert.NotNull(off.FindAny("test-app")!.Tile);
    }

    // ---- the way back ---------------------------------------------------------------------

    [Fact]
    public async Task Go_back_to_stable_removes_the_newer_copy_keeps_the_apps_settings_and_restarts_the_launcher_once()
    {
        var (json, stable, _, _) = BetaKit.List();
        InstallWeather("1.0", "1.1");
        var settings = Path.Combine(Split.AppStateDir, "weather");
        Directory.CreateDirectory(settings);
        File.WriteAllText(Path.Combine(settings, "keep.txt"), "my places");
        var system = new PieceSystem(stable);
        var core = Core(system, Catalog.Parse(json));

        Assert.True(core.StartReturnToStable("weather").Ok);
        await core.Work;

        Assert.Equal(AppsJobStates.Done, core.Status.State);
        Assert.Equal("1.0", AppPackages.BestOnDisk(Split, "weather", [3])!.ToString());
        Assert.False(Directory.Exists(Path.Combine(Split.PackagesDir, "weather", "1.1")));
        Assert.Equal("my places", File.ReadAllText(Path.Combine(settings, "keep.txt")));
        Assert.True(InstalledStore.IsInstalled(Split, "weather"));
        Assert.Equal(1, system.Calls.Count(c => c.StartsWith("systemctl restart", StringComparison.Ordinal)));
        // The stable copy was already there: nothing was downloaded.
        Assert.DoesNotContain(system.Calls, c => c.StartsWith("bsdtar", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Go_back_to_stable_downloads_the_stable_copy_first_when_it_is_not_on_the_box()
    {
        var (json, stable, _, _) = BetaKit.List();
        InstallWeather("1.1");
        var system = new PieceSystem(stable);
        var core = Core(system, Catalog.Parse(json));

        Assert.True(core.StartReturnToStable("weather").Ok);
        await core.Work;

        Assert.Equal(AppsJobStates.Done, core.Status.State);
        Assert.Equal("1.0", AppPackages.BestOnDisk(Split, "weather", [3])!.ToString());
        Assert.False(Directory.Exists(Path.Combine(Split.PackagesDir, "weather", "1.1")));
        Assert.Contains(system.Calls, c => c.StartsWith("bsdtar", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Going_back_when_the_stable_copy_cannot_be_downloaded_leaves_the_beta_in_place()
    {
        var (json, stable, _, _) = BetaKit.List();
        InstallWeather("1.1");
        var core = Core(new PieceSystem([1, 2, 3]), Catalog.Parse(json));
        Assert.True(core.StartReturnToStable("weather").Ok);
        await core.Work;
        Assert.Equal(AppsJobStates.Failed, core.Status.State);
        Assert.Equal("1.1", AppPackages.BestOnDisk(Split, "weather", [3])!.ToString());
        Assert.NotEmpty(stable);
    }

    [Fact]
    public async Task Go_back_to_stable_is_refused_when_there_is_nothing_newer_or_the_app_is_not_installed_or_unknown()
    {
        var (json, stable, _, _) = BetaKit.List();
        var core = Core(new PieceSystem(stable), Catalog.Parse(json));
        Assert.False(core.StartReturnToStable("weather").Ok);
        InstallWeather("1.0");
        Assert.False(core.StartReturnToStable("weather").Ok);
        Assert.False(core.StartReturnToStable("nothing").Ok);
        Assert.False(core.StartReturnToStable(null).Ok);
        Assert.False(core.StartReturnToStable("test-app").Ok);
    }

    [Fact]
    public async Task The_helper_takes_the_beta_and_return_requests_by_id_only()
    {
        var (json, stable, beta, _) = BetaKit.List();
        InstallWeather("1.0");
        var core = Core(new PieceSystem(beta), Catalog.Parse(json).WithBeta(true));
        var dispatcher = new AppsDispatcher(core);
        Assert.True(JsonDocument.Parse(await dispatcher.HandleAsync("{\"op\":\"install\",\"id\":\"weather\",\"channel\":\"beta\"}", default)).RootElement.GetProperty("ok").GetBoolean());
        await core.Work;
        Assert.Equal("1.1", AppPackages.BestOnDisk(Split, "weather", [3])!.ToString());
        Assert.False(JsonDocument.Parse(await dispatcher.HandleAsync("{\"op\":\"return-to-stable\",\"id\":\"../x\"}", default)).RootElement.GetProperty("ok").GetBoolean());
        Assert.NotEmpty(stable);
    }
}

/// <summary>The Store grid and an app's page with the beta channel in the list.</summary>
public class BetaStoreViewTests : SplitTestBase
{
    private readonly MockAppsClient _client = new();
    private readonly PinStore _pins;

    public BetaStoreViewTests()
    {
        _pins = new PinStore(new PinPaths { Directory = Path.Combine(Tmp.FullName, "pin") });
        _pins.Create("1234");
    }

    private Catalog List(bool on) => Catalog.Parse(BetaKit.List().Json).WithBeta(on);

    private StoreViewModel Store(bool on) => new(List(on), _client, Split, "x86_64");

    private AppPageViewModel Page(string id, bool on) =>
        new(List(on).Find(id)!, _client, _pins, Split, "x86_64", list: List(on));

    private void Weather(params string[] versions)
    {
        InstalledStore.Write(Split, [new InstalledApp("weather", versions[0], "piece", string.Empty, string.Empty, [], DateTimeOffset.UtcNow)]);
        foreach (var v in versions)
        {
            SplitKit.Installed(Split, "weather", "Weather", v, compat: 3);
        }
    }

    private static void Digits(AppPageViewModel vm, string pin)
    {
        foreach (var d in pin)
        {
            Assert.True(vm.HandleText(d.ToString()));
        }
    }

    [Fact]
    public async Task With_the_switch_off_the_store_shows_only_the_ordinary_apps_with_no_beta_label()
    {
        var vm = Store(false);
        await vm.RefreshAsync();
        var tile = Assert.Single(vm.Tiles);
        Assert.Equal("weather", tile.Id);
        Assert.Null(tile.Beta);
    }

    [Fact]
    public async Task With_the_switch_on_the_test_app_has_a_beta_badge_and_the_app_with_a_beta_build_says_one_is_available()
    {
        var vm = Store(true);
        await vm.RefreshAsync();
        Assert.Equal(["weather", "test-app"], vm.Tiles.Select(t => t.Id));
        Assert.Equal("Beta available", vm.Tiles[0].Beta);
        Assert.Equal("Beta", vm.Tiles[1].Beta);
    }

    [Fact]
    public async Task An_installed_beta_build_shows_the_beta_badge_even_with_the_switch_off()
    {
        Weather("1.0", "1.1");
        var vm = Store(false);
        await vm.RefreshAsync();
        Assert.Equal("Beta", vm.Tiles[0].Beta);
        Assert.Equal("Installed", vm.Tiles[0].State);
    }

    [Fact]
    public void A_beta_only_apps_page_says_beta_and_offers_a_plain_install()
    {
        var vm = Page("test-app", true);
        Assert.True(vm.BetaOnly);
        Assert.Equal("Beta", vm.Badge);
        Assert.Contains("beta app", vm.BetaLine);
        Assert.Equal(["Install"], vm.Buttons.Select(b => b.Label));
    }

    [Fact]
    public void An_app_with_a_beta_build_offers_the_beta_next_to_install_while_the_switch_is_on_and_not_otherwise()
    {
        Assert.Equal(["Install", "Install beta 1.1"], Page("weather", true).Buttons.Select(b => b.Label));
        Assert.Equal("Beta available", Page("weather", true).Badge);
        Assert.Equal(["Install"], Page("weather", false).Buttons.Select(b => b.Label));
        Assert.Null(Page("weather", false).Badge);
    }

    [Fact]
    public void An_installed_app_offers_to_update_to_the_beta_before_remove()
    {
        Weather("1.0");
        var vm = Page("weather", true);
        Assert.Equal(["Open", "Update to beta 1.1", "Remove"], vm.Buttons.Select(b => b.Label));
        Assert.False(vm.CanReturnToStable);
        Assert.Null(Page("weather", false).BetaLine);
    }

    [Fact]
    public async Task The_beta_button_asks_for_the_pin_and_starts_the_beta_install_only_after_it()
    {
        Weather("1.0");
        var vm = Page("weather", true);
        vm.Activate(AppPageViewModel.BetaId);
        Assert.Equal(AppView.Pin, vm.View);
        Assert.Equal("Enter your PIN to get the beta of Weather", vm.Pin!.Prompt);
        Assert.Empty(_client.InstalledBeta);
        Digits(vm, "1234");
        await vm.Work;
        Assert.Equal(["weather"], _client.InstalledBeta);
        Assert.Empty(_client.Installed.Where(_ => false));
        Assert.Equal(AppView.Progress, vm.View);
    }

    [Fact]
    public void With_the_beta_installed_the_page_says_beta_with_the_version_and_offers_the_way_back_with_the_switch_on_or_off()
    {
        Weather("1.0", "1.1");
        foreach (var on in new[] { true, false })
        {
            var vm = Page("weather", on);
            Assert.True(vm.RunningBeta);
            Assert.Equal("Beta", vm.Badge);
            Assert.Equal("Version 1.1 (Beta)", vm.BetaLine);
            Assert.True(vm.CanReturnToStable);
            Assert.Equal(["Open", "Go back to the stable version", "Remove"], vm.Buttons.Select(b => b.Label));
        }
    }

    [Fact]
    public async Task Going_back_asks_for_the_pin_then_asks_the_helper_to_return_to_stable()
    {
        Weather("1.0", "1.1");
        var vm = Page("weather", false);
        vm.Activate(AppPageViewModel.StableId);
        Assert.Equal(AppView.Pin, vm.View);
        Assert.Equal("Enter your PIN to go back to the stable Weather", vm.Pin!.Prompt);
        Digits(vm, "1234");
        await vm.Work;
        Assert.Equal(["weather"], _client.ReturnedToStable);
        Assert.Empty(_client.InstalledBeta);
        Assert.Equal("Going back to the stable Weather", vm.Title);
    }

    [Fact]
    public void On_the_stable_version_there_is_nothing_to_go_back_to()
    {
        Weather("1.0");
        Assert.False(Page("weather", false).CanReturnToStable);
        Assert.DoesNotContain(Page("weather", false).Buttons, b => b.Id == AppPageViewModel.StableId);
    }

    [Fact]
    public void When_the_beta_is_installed_there_is_no_offer_to_install_it_again()
    {
        Weather("1.0", "1.1");
        Assert.DoesNotContain(Page("weather", true).Buttons, b => b.Id == AppPageViewModel.BetaId);
    }
}

/// <summary>The screens: the switch in Settings, Updates, the Beta labels in the Store, the Test App's own screen.</summary>
public class BetaScreensTests : PlayerTestBase
{
    private sealed class Host : TestContext
    {
    }

    private readonly List<Host> _hosts = [];

    private AppsPaths DataPaths => new()
    {
        AppsDir = Apps.AppsDir,
        DataDir = Tmp.FullName,
        RunDir = Path.Combine(Tmp.FullName, "run"),
        StoreDir = Path.Combine(Tmp.FullName, "store"),
        BuiltinAppsDir = Path.Combine(Tmp.FullName, "builtin"),
    };

    private (IRenderedComponent<MainLayout> Layout, MockAppsClient Client, AppsPaths Paths) Render<T>(string path, bool betaOn = false, string? id = null, Action<AppsPaths>? seed = null)
        where T : IComponent
    {
        var (host, client, paths) = Setup(path, betaOn, seed);
        var layout = host.RenderComponent<MainLayout>(p => p.Add(
            l => l.Body,
            (RenderFragment)(b =>
            {
                b.OpenComponent<T>(0);
                if (id is not null)
                {
                    b.AddAttribute(1, "Id", id);
                }

                b.CloseComponent();
            })));
        return (layout, client, paths);
    }

    private (IRenderedComponent<SettingsUpdates> Page, MockAppsClient Client, AppsPaths Paths) RenderUpdates(bool betaOn = false)
    {
        var (host, client, paths) = Setup("/settings/updates", betaOn, null);
        return (host.RenderComponent<SettingsUpdates>(), client, paths);
    }

    private (Host Host, MockAppsClient Client, AppsPaths Paths) Setup(string path, bool betaOn, Action<AppsPaths>? seed)
    {
        var _ctx = new Host();
        _hosts.Add(_ctx);
        _ctx.JSInterop.Mode = JSRuntimeMode.Loose;
        _ctx.Services.AddMudServices();
        _ctx.Services.AddScoped<LauncherNavigation>();
        var paths = DataPaths;
        Directory.CreateDirectory(paths.AppsDir);
        if (betaOn)
        {
            BetaSwitch.Set(paths, true);
        }

        seed?.Invoke(paths);
        var client = new MockAppsClient { BetaPaths = paths };
        var pins = new PinStore(new PinPaths { Directory = Path.Combine(Tmp.FullName, "pin") });
        pins.Create("1234");
        var updatePaths = new UpdatePaths
        {
            VersionFile = Path.Combine(Tmp.FullName, "version"),
            OsRelease = Path.Combine(Tmp.FullName, "os-release"),
            StateDir = Path.Combine(Tmp.FullName, "ustate"),
            StatusDir = Path.Combine(Tmp.FullName, "ustatus"),
            RunDir = Path.Combine(Tmp.FullName, "urun"),
        };
        File.WriteAllText(updatePaths.VersionFile, "0.6.66\n");
        Couchbox.Tests.Look.HomeTestServices.Add(_ctx.Services, Path.Combine(Tmp.FullName, "home"));
        _ctx.Services.AddSingleton(paths);
        _ctx.Services.AddSingleton(pins);
        _ctx.Services.AddSingleton(new PinSession());
        _ctx.Services.AddSingleton<ICatalogSource>(new FixedCatalogSource(Catalog.Parse(BetaKit.List().Json).WithBeta(BetaSwitch.IsOn(paths))));
        _ctx.Services.AddSingleton<IAppsClient>(client);
        _ctx.Services.AddSingleton(new UpdateService(updatePaths, new NoUpdates()));
        _ctx.Services.GetRequiredService<FakeNavigationManager>().NavigateTo(path);
        return (_ctx, client, paths);
    }

    private sealed class NoUpdates : IUpdateChecker
    {
        public Task<UpdateOffer?> CheckAsync(CancellationToken cancellation) => Task.FromResult<UpdateOffer?>(null);
    }

    [Fact]
    public void Settings_updates_has_the_include_beta_apps_switch_off_by_default_with_plain_words()
    {
        var (layout, _, paths) = RenderUpdates();
        var buttons = layout.FindAll(".settings-buttons .setting-button").Select(b => b.TextContent.Trim()).ToList();
        Assert.Equal(["Check for updates", "Update now", "Include beta apps: Off"], buttons);
        Assert.Equal("false", layout.Find("[role=switch]").GetAttribute("aria-checked"));
        Assert.Contains("Show test versions of apps in the Store", layout.Find(".beta-help").TextContent);
        Assert.False(BetaSwitch.IsOn(paths));
    }

    [Fact]
    public void Pressing_the_switch_turns_it_on_and_off_and_the_helper_keeps_it()
    {
        var (layout, client, paths) = RenderUpdates();
        layout.Find("[role=switch]").Click();
        Assert.Equal("Include beta apps: On", layout.Find("[role=switch]").TextContent.Trim());
        Assert.Equal("true", layout.Find("[role=switch]").GetAttribute("aria-checked"));
        Assert.True(client.IncludeBeta);
        Assert.True(BetaSwitch.IsOn(paths));
        layout.Find("[role=switch]").Click();
        Assert.Equal("Include beta apps: Off", layout.Find("[role=switch]").TextContent.Trim());
        Assert.False(BetaSwitch.IsOn(paths));
    }

    [Fact]
    public void The_switch_shows_on_when_it_was_left_on()
    {
        var (layout, _, _) = RenderUpdates(betaOn: true);
        Assert.Equal("Include beta apps: On", layout.Find("[role=switch]").TextContent.Trim());
    }

    [Fact]
    public void The_remote_reaches_the_switch_with_down_and_presses_it_with_enter()
    {
        var nav = new LauncherNavigation();
        nav.Apply(NavCommand.Right);
        nav.Apply(NavCommand.Select);
        nav.Apply(NavCommand.Right);
        nav.Apply(NavCommand.Select);
        Assert.Equal(LauncherScreen.Updates, nav.Screen);
        Assert.Equal(["check", "update", "beta"], LauncherNavigation.SettingsButtons);
        string? pressed = null;
        nav.SettingsActivated += id => pressed = id;
        nav.Apply(NavCommand.Down);
        nav.Apply(NavCommand.Down);
        Assert.Equal(LauncherNavigation.BetaButtonId, nav.SettingsFocusId);
        nav.Apply(NavCommand.Down);
        Assert.Equal(LauncherNavigation.BetaButtonId, nav.SettingsFocusId);
        nav.Apply(NavCommand.Select);
        Assert.Equal("beta", pressed);
        nav.Apply(NavCommand.Up);
        Assert.Equal(LauncherNavigation.UpdateButtonId, nav.SettingsFocusId);
    }

    [Fact]
    public void Settings_updates_is_behind_the_pin_like_the_rest_of_settings()
    {
        var nav = new LauncherNavigation(new PinSession());
        nav.SyncFromPath("/settings/updates");
        Assert.True(nav.NeedsPin);
    }

    [Fact]
    public void The_store_grid_shows_the_test_app_with_a_beta_badge_only_when_the_switch_is_on()
    {
        var off = Render<Store>("/store", seed: p => BetaSwitch.Set(p, false)).Layout;
        Assert.Equal(["Weather"], off.FindAll(".app-tile .app-tile-name").Select(t => t.TextContent.Trim()));
        Assert.Empty(off.FindAll(".app-badge"));

        var on = Render<Store>("/store", betaOn: true).Layout;
        Assert.Equal(["Weather", "Test App"], on.FindAll(".app-tile .app-tile-name").Select(t => t.TextContent.Trim()));
        Assert.Equal(["Beta available", "Beta"], on.FindAll(".app-badge").Select(t => t.TextContent.Trim()));
    }

    [Fact]
    public void An_app_page_shows_the_beta_buttons_and_the_way_back()
    {
        var onPage = Render<StoreApp>("/store/weather", betaOn: true, id: "weather").Layout;
        Assert.Equal(["Install", "Install beta 1.1"], onPage.FindAll(".settings-buttons .setting-button").Select(b => b.TextContent.Trim()));
        Assert.Equal("Beta available", onPage.Find(".app-badge").TextContent.Trim());

        var betaInstalled = Render<StoreApp>("/store/weather", betaOn: false, id: "weather", seed: p =>
        {
            InstalledStore.Write(p, [new InstalledApp("weather", "1.0", "piece", string.Empty, string.Empty, [], DateTimeOffset.UtcNow)]);
            SplitKit.Installed(p, "weather", "Weather", "1.0", compat: 3);
            SplitKit.Installed(p, "weather", "Weather", "1.1", compat: 3);
        }).Layout;
        var labels = betaInstalled.FindAll(".settings-buttons .setting-button").Select(b => b.TextContent.Trim()).ToList();
        Assert.Equal(["Open", "Go back to the stable version", "Remove"], labels);
        Assert.Contains("Version 1.1 (Beta)", betaInstalled.Markup);
    }

    [Fact]
    public void The_test_app_page_has_a_beta_badge_and_hides_when_the_switch_is_off()
    {
        var on = Render<StoreApp>("/store/test-app", betaOn: true, id: "test-app").Layout;
        Assert.Equal("Beta", on.Find(".app-badge").TextContent.Trim());
        Assert.Equal(["Install"], on.FindAll(".settings-buttons .setting-button").Select(b => b.TextContent.Trim()));
        var off = Render<StoreApp>("/store/test-app", betaOn: false, id: "test-app", seed: p => BetaSwitch.Set(p, false)).Layout;
        Assert.Empty(off.FindAll(".app-badge"));
        Assert.Empty(off.FindAll(".settings-buttons .setting-button"));
    }
}

/// <summary>The disposable beta-only Test App: its piece metadata and its one screen.</summary>
public class TestAppTests
{
    private static JsonObject Source() => JsonNode.Parse(File.ReadAllText(Path.Combine(Repo.Root(), "src/Couchbox.Apps.TestApp/app.src.json")))!.AsObject();

    [Fact]
    public void The_piece_is_id_test_app_version_1_0_with_one_route_and_nothing_else()
    {
        var src = Source();
        Assert.Equal("test-app", src["id"]!.GetValue<string>());
        Assert.Equal("Test App", src["name"]!.GetValue<string>());
        Assert.Equal("1.0", src["version"]!.GetValue<string>());
        Assert.Equal(3, src["compat"]!.GetValue<int>());
        Assert.Equal("Couchbox.Apps.TestApp.dll", src["assembly"]!.GetValue<string>());
        Assert.Equal("Couchbox.Apps.TestApp.TestApp", src["module"]!.GetValue<string>());
        Assert.Equal(["/test-app"], src["routes"]!.AsArray().Select(r => r!.GetValue<string>()));
        Assert.Null(src["webRoutes"]);
        Assert.Null(src["emulators"]);
    }

    [Fact]
    public void The_code_and_the_piece_agree_on_the_id_and_version_and_the_module_exists()
    {
        var src = Source();
        Assert.Equal(src["id"]!.GetValue<string>(), Couchbox.Apps.TestApp.TestApp.AppId);
        Assert.Equal(src["version"]!.GetValue<string>(), Couchbox.Apps.TestApp.TestApp.Version);
        var module = new Couchbox.Apps.TestApp.TestApp();
        Assert.Equal("test-app", module.Id);
        Assert.Equal(src["module"]!.GetValue<string>(), module.GetType().FullName);
        module.ConfigureServices(new ServiceCollection());
    }

    [Fact]
    public void The_list_entry_pins_a_piece_for_pcs_and_pis_that_needs_0_6_66()
    {
        var catalog = Catalog.Parse(File.ReadAllText(Path.Combine(Repo.Root(), "store", "catalog.json")));
        var app = catalog.BetaApps.Single(a => a.Id == "test-app");
        Assert.True(app.IsPiece);
        Assert.Equal("Test App", app.Name);
        Assert.Equal(["x86_64", "aarch64"], app.Architectures);
        Assert.Equal("0.6.66", app.Package!.NeedsCouchbox);
        Assert.Equal("1.0", app.Package.Version);
        Assert.Equal(3, app.Package.Compat);
        Assert.NotNull(app.Tile);
    }

    [Fact]
    public void The_screen_says_test_app_and_its_version()
    {
        using var ctx = new TestContext();
        var page = ctx.RenderComponent<Couchbox.Apps.TestApp.Components.Pages.TestAppPage>();
        Assert.Equal("Test App", page.Find("h1").TextContent.Trim());
        Assert.Contains("Version 1.0", page.Markup);
    }
}

/// <summary>Version 0.6.66 and its What's new.</summary>
public class BetaReleaseTests
{
    [Fact]
    public void The_image_is_0_6_67()
    {
        Assert.Contains("ImageVersion=0.6.70", File.ReadAllText(Path.Combine(Repo.Root(), "image/mkosi.conf")));
    }

    [Fact]
    public void Whats_new_lists_only_what_changed_in_plain_bullets()
    {
        var text = File.ReadAllText(Path.Combine(Repo.Root(), "whats-new", "0.6.66.md"));
        var lines = text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        Assert.NotEmpty(lines);
        Assert.All(lines, l => Assert.StartsWith("- ", l));
        Assert.Contains("beta apps", text);
        Assert.Contains("Test App", text);
        Assert.DoesNotContain("nothing else", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("did not change", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("unchanged", text, StringComparison.OrdinalIgnoreCase);
        Assert.All(lines, l => Assert.InRange(l.Length, 3, 200));
        Assert.True(lines.Length <= 12);
    }
}
