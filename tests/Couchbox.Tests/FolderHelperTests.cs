using System.Text.Json;
using Couchbox.Launcher.Folders;
using Couchbox.Launcher.Network;
using Xunit;

namespace Couchbox.Tests;

/// <summary>A stand-in for the machine: records every mount and systemctl call, runs none.</summary>
public sealed class FakeFolderSystem : IFolderSystem
{
    public sealed record MountCall(string FsType, string Source, string Target, string Options);

    public List<MountCall> Mounts { get; } = [];

    public List<string> Unmounts { get; } = [];

    public List<string> Systemctl { get; } = [];

    public List<string> Tcp { get; } = [];

    /// <summary>Answers for mount, one per call; the last one repeats.</summary>
    public List<CommandResult> MountResults { get; } = [new CommandResult(0, string.Empty, string.Empty)];

    public bool TcpUp { get; set; } = true;

    public int? Entries { get; set; } = 14;

    public HashSet<string> Mounted { get; } = [];

    public bool StatOk { get; set; } = true;

    public Dictionary<string, string> Failures { get; } = [];

    /// <summary>What the scratch directory and cred file looked like during the mount.</summary>
    public List<string> SeenDuringMount { get; } = [];

    public Func<string, string, string?>? OnMount { get; set; }

    /// <summary>When set, a mount waits for it (a NAS that is slow to answer).</summary>
    public Task? MountGate { get; set; }

    public async Task<CommandResult> MountAsync(string fsType, string source, string target, string options, TimeSpan timeout, CancellationToken ct)
    {
        if (MountGate is { } gate)
        {
            await gate;
        }

        Mounts.Add(new MountCall(fsType, source, target, options));
        OnMount?.Invoke(target, options);
        var result = MountResults[Math.Min(Mounts.Count - 1, MountResults.Count - 1)];
        return result;
    }

    public Task<CommandResult> UnmountAsync(string target, CancellationToken ct)
    {
        Unmounts.Add(target);
        Mounted.Remove(target);
        return Task.FromResult(new CommandResult(0, string.Empty, string.Empty));
    }

    public Task<CommandResult> SystemctlAsync(IReadOnlyList<string> args, TimeSpan timeout, CancellationToken ct)
    {
        Systemctl.Add(string.Join(' ', args));
        return Task.FromResult(new CommandResult(0, string.Empty, string.Empty));
    }

    public Task<bool> TcpConnectAsync(string host, int port, TimeSpan timeout, CancellationToken ct)
    {
        Tcp.Add($"{host}:{port}");
        return Task.FromResult(TcpUp);
    }

    public Task<int?> CountEntriesAsync(string path, TimeSpan timeout, CancellationToken ct) => Task.FromResult(Entries);

    public Task<bool> StatAsync(string path, TimeSpan timeout, CancellationToken ct) => Task.FromResult(StatOk);

    public bool IsMounted(string path) => Mounted.Contains(path);

    public Task<string> FailureTextAsync(string unit, CancellationToken ct) =>
        Task.FromResult(Failures.GetValueOrDefault(unit) ?? string.Empty);

    /// <summary>What the kernel log says about CIFS right now.</summary>
    public string Kernel { get; set; } = string.Empty;

    public Task<string> KernelStatusTextAsync(int seconds, CancellationToken ct) => Task.FromResult(Kernel);
}

public abstract class FolderTestBase : IDisposable
{
    protected const string Secret = "hunter2,with;odd\"chars";

    protected readonly DirectoryInfo Tmp = Directory.CreateTempSubdirectory("couchbox-folders-");
    protected readonly FakeFolderSystem Sys = new();
    protected readonly List<string> Log = [];
    protected readonly FolderPaths Paths;
    protected readonly FolderCore Core;

    protected FolderTestBase()
    {
        Paths = new FolderPaths
        {
            MountsDir = Path.Combine(Tmp.FullName, "var/lib/couchbox/mounts"),
            SharesDir = Path.Combine(Tmp.FullName, "var/lib/couchbox/shares"),
            UnitDir = Path.Combine(Tmp.FullName, "run/systemd/system"),
            RunDir = Path.Combine(Tmp.FullName, "run/couchbox-mounts"),
        };
        Core = new FolderCore(Sys, Paths, log: line => Log.Add(line));
    }

    public void Dispose()
    {
        // Background folder work may still write into the temp folder while it is deleted, so retry a few times.
        for (var attempt = 0; attempt < 5; attempt++)
        {
            try { Tmp.Delete(true); return; }
            catch (DirectoryNotFoundException) { return; }
            catch (IOException) { Thread.Sleep(50); }
        }
    }

    protected static FolderRequest Smb(string name = "Office Docs", string server = "nas.local", string folder = "Docs") =>
        new("add", Name: name, Type: FolderTypes.Smb, Server: server, Folder: folder, Access: FolderAccess.ReadOnly,
            User: "mark", Password: Secret);

    protected static FolderRequest Nfs(string name = "UNAS Movies", string server = "192.168.1.20", string folder = "/var/nfs/shared/Movies") =>
        new("add", Name: name, Type: FolderTypes.Nfs, Server: server, Folder: folder, Access: FolderAccess.ReadOnly);

    protected static string Unit(string id, string suffix, FolderPaths p) => FolderUnits.UnitName(p.MountPoint(id), suffix);
}

public class FolderValidationTests
{
    [Theory]
    [InlineData("UNAS Movies", "unas-movies")]
    [InlineData("  Games  ", "games")]
    [InlineData("TV Shows!!", "tv-shows")]
    [InlineData("Café Müsic", "cafe-music")]
    [InlineData("!!!", "folder")]
    public void Ids_are_short_slugs_made_from_the_name(string name, string id) =>
        Assert.Equal(id, FolderValidator.Slug(name, []));

    [Fact]
    public void Ids_are_unique_with_a_numbered_suffix_and_stay_short()
    {
        Assert.Equal("media-2", FolderValidator.Slug("Media", ["media"]));
        Assert.Equal("media-3", FolderValidator.Slug("Media", ["media", "media-2"]));
        var long_ = FolderValidator.Slug(new string('a', 100), []);
        Assert.True(long_.Length <= FolderValidator.MaxId - 3);
        Assert.True(FolderValidator.ValidId(FolderValidator.Slug(new string('a', 100), [long_])));
    }

    [Theory]
    [InlineData("nas.local", true)]
    [InlineData("192.168.1.20", true)]
    [InlineData("my-nas", true)]
    [InlineData("fe80::1", true)]
    [InlineData("[2001:db8::5]", true)]
    [InlineData("", false)]
    [InlineData("nas local", false)]
    [InlineData("nas;rm -rf /", false)]
    [InlineData("-oProxyCommand=x", false)]
    [InlineData("nas/share", false)]
    [InlineData("nas:445", false)]
    [InlineData("nas\n", true)] // trimmed first
    [InlineData("na\ns", false)]
    [InlineData("nas,uid=0", false)]
    [InlineData("nas..local", false)]
    public void Servers_are_host_names_or_addresses_only(string server, bool ok) =>
        Assert.Equal(ok, FolderValidator.CheckServer(server) is null);

    [Theory]
    [InlineData(FolderTypes.Smb, "Movies", true)]
    [InlineData(FolderTypes.Smb, "TV Shows", true)]
    [InlineData(FolderTypes.Smb, "Movies/Action", true)]
    [InlineData(FolderTypes.Nfs, "/var/nfs/shared/Movies", true)]
    [InlineData(FolderTypes.Nfs, "var/nfs/shared", true)]
    [InlineData(FolderTypes.Smb, "", false)]
    [InlineData(FolderTypes.Smb, "..", false)]
    [InlineData(FolderTypes.Smb, "a/../b", false)]
    [InlineData(FolderTypes.Nfs, "/var/../etc", false)]
    [InlineData(FolderTypes.Smb, "a\u0001b", false)]
    [InlineData(FolderTypes.Smb, "a\nb", false)]
    [InlineData(FolderTypes.Smb, "a\\b", false)]
    [InlineData(FolderTypes.Smb, "100%", false)]
    public void Folders_have_no_dotdot_and_no_control_characters(string type, string folder, bool ok) =>
        Assert.Equal(ok, FolderValidator.CheckFolder(type, folder) is null);

    [Fact]
    public void Folders_are_stored_in_one_shape()
    {
        Assert.Equal("/var/nfs/shared/Movies", FolderValidator.Folder(FolderTypes.Nfs, "var//nfs/shared/Movies/"));
        Assert.Equal("Movies/Action", FolderValidator.Folder(FolderTypes.Smb, "/Movies//Action/"));
        Assert.Equal("2001:db8::5", FolderValidator.Server("[2001:db8::5]"));
    }

    [Fact]
    public void Long_or_control_input_is_refused_everywhere()
    {
        var tooLong = new string('a', 300);
        Assert.NotNull(FolderValidator.CheckName(tooLong));
        Assert.NotNull(FolderValidator.CheckName("a\u0007b"));
        Assert.NotNull(FolderValidator.CheckName("   "));
        Assert.NotNull(FolderValidator.CheckServer(tooLong));
        Assert.NotNull(FolderValidator.CheckFolder(FolderTypes.Smb, tooLong));
        Assert.NotNull(FolderValidator.CheckUser(tooLong));
        Assert.NotNull(FolderValidator.CheckUser("us\ner"));
        Assert.NotNull(FolderValidator.CheckPassword(new string('p', 200)));
        Assert.NotNull(FolderValidator.CheckPassword("pa\nss"));
        Assert.NotNull(FolderValidator.CheckPassword(string.Empty));
        Assert.Null(FolderValidator.CheckUser(@"WORKGROUP\mark"));
    }

    [Fact]
    public void Type_access_and_version_must_be_known_values()
    {
        var good = new FolderRequest("add", Name: "A", Type: FolderTypes.Nfs, Server: "nas", Folder: "/x", Access: FolderAccess.ReadOnly);
        Assert.Empty(FolderValidator.CheckAll(good));
        Assert.Contains("type", FolderValidator.CheckAll(good with { Type = "ftp" }).Keys);
        Assert.Contains("access", FolderValidator.CheckAll(good with { Access = "root" }).Keys);
        Assert.Contains("version", FolderValidator.CheckAll(good with { Version = "1" }).Keys);
        Assert.Contains("version", FolderValidator.CheckAll(good with { Type = FolderTypes.Smb, User = "u", Password = "p", Version = "4" }).Keys);
        Assert.Empty(FolderValidator.CheckAll(good with { Type = FolderTypes.Smb, User = "u", Password = "p", Version = "3.0" }));
    }
}

public class FolderUnitTextTests : FolderTestBase
{
    private static FolderEntry Entry(string type, string access, string server = "nas.local", string folder = "Movies", string? version = null) =>
        new("unas-movies", "UNAS Movies", type, server, folder, access, null, DateTimeOffset.UnixEpoch, version);

    [Theory]
    [InlineData("/var/lib/couchbox/shares/unas-movies", @"var-lib-couchbox-shares-unas\x2dmovies")]
    [InlineData("/var/lib/couchbox/shares/media", "var-lib-couchbox-shares-media")]
    [InlineData("/", "-")]
    [InlineData("/a b/.c", @"a\x20b-.c")]
    [InlineData("/.hidden/x", @"\x2ehidden-x")]
    [InlineData("//x//y/", "x-y")]
    [InlineData("/a_b:c.d", "a_b:c.d")]
    public void Mount_point_names_follow_systemd_escape_path(string path, string escaped) =>
        Assert.Equal(escaped, FolderUnits.EscapePath(path));

    [Fact]
    public void Unit_names_are_the_escaped_mount_point()
    {
        Assert.Equal(@"var-lib-couchbox-shares-unas\x2dmovies.automount", FolderUnits.UnitName("/var/lib/couchbox/shares/unas-movies", "automount"));
        Assert.Equal(@"var-lib-couchbox-shares-unas\x2dmovies.mount", FolderUnits.UnitName("/var/lib/couchbox/shares/unas-movies", "mount"));
    }

    [Fact]
    public void Smb_read_only_options_are_exact()
    {
        var text = FolderUnits.Options(FolderTypes.Smb, FolderAccess.ReadOnly, null, "/var/lib/couchbox/mounts/creds/x.cred");
        Assert.Equal(
            "ro,vers=3.1.1,credentials=/var/lib/couchbox/mounts/creds/x.cred,uid=root,gid=couchshare,file_mode=0444,dir_mode=0555,soft,nosuid,nodev",
            text);
    }

    [Fact]
    public void Smb_read_write_options_are_exact_and_use_the_older_version_when_stored()
    {
        var text = FolderUnits.Options(FolderTypes.Smb, FolderAccess.ReadWrite, "3.0", "/c/x.cred");
        Assert.Equal(
            "rw,vers=3.0,credentials=/c/x.cred,uid=root,gid=couchshare,file_mode=0664,dir_mode=0775,hard,nosuid,nodev",
            text);
        Assert.DoesNotContain("vers=1", text);
        Assert.DoesNotContain("vers=2", text);
    }

    [Fact]
    public void Nfs_options_are_exact()
    {
        Assert.Equal("ro,soft,timeo=50,retrans=2,nosuid,nodev", FolderUnits.Options(FolderTypes.Nfs, FolderAccess.ReadOnly, null, null));
        Assert.Equal("rw,hard,nosuid,nodev", FolderUnits.Options(FolderTypes.Nfs, FolderAccess.ReadWrite, "4", null));
        Assert.Equal("ro,vers=3,nolock,soft,timeo=50,retrans=2,nosuid,nodev", FolderUnits.Options(FolderTypes.Nfs, FolderAccess.ReadOnly, "3", null));
        Assert.Equal("nfs4", FolderUnits.FsType(FolderTypes.Nfs, null));
        Assert.Equal("nfs", FolderUnits.FsType(FolderTypes.Nfs, "3"));
        Assert.Equal("cifs", FolderUnits.FsType(FolderTypes.Smb, "3.0"));
    }

    [Fact]
    public void A_password_is_never_an_option()
    {
        foreach (var access in new[] { FolderAccess.ReadOnly, FolderAccess.ReadWrite })
        {
            var text = FolderUnits.Options(FolderTypes.Smb, access, null, "/c/x.cred");
            Assert.DoesNotContain("password", text);
            Assert.DoesNotContain("username", text);
        }
    }

    [Fact]
    public void The_smb_mount_unit_is_exact_and_not_ordered_before_boot_targets()
    {
        var unit = FolderUnits.MountUnit(Entry(FolderTypes.Smb, FolderAccess.ReadOnly, folder: "TV Shows"), Paths);
        Assert.Contains("What=//nas.local/TV Shows\n", unit);
        Assert.Contains($"Where={Paths.MountPoint("unas-movies")}\n", unit);
        Assert.Contains("Type=cifs\n", unit);
        Assert.Contains($"Options=ro,vers=3.1.1,credentials={Paths.CredFile("unas-movies")},uid=root,gid=couchshare,file_mode=0444,dir_mode=0555,soft,nosuid,nodev\n", unit);
        Assert.Contains("TimeoutSec=12\n", unit);
        Assert.Contains("JobTimeoutSec=20\n", unit);
        AssertNoNetworkOrdering(unit);
        AssertNotBootOrdered(unit);
        Assert.DoesNotContain("[Install]", unit);
    }

    [Theory]
    [InlineData(FolderTypes.Smb, FolderAccess.ReadOnly)]
    [InlineData(FolderTypes.Smb, FolderAccess.ReadWrite)]
    [InlineData(FolderTypes.Nfs, FolderAccess.ReadOnly)]
    [InlineData(FolderTypes.Nfs, FolderAccess.ReadWrite)]
    public void Mount_units_never_wait_for_the_network(string type, string access)
    {
        var unit = FolderUnits.MountUnit(Entry(type, access), Paths);
        AssertNoNetworkOrdering(unit);
        Assert.Contains("JobTimeoutSec=20\n", unit);
        Assert.Contains("TimeoutSec=12\n", unit);
    }

    private static void AssertNoNetworkOrdering(string unit)
    {
        Assert.Contains("# No network ordering on purpose", unit);
        var lines = unit.Split('\n').Where(l => !l.TrimStart().StartsWith('#')).ToList();
        foreach (var bad in new[] { "network-online", "network.target", "wait-online" })
        {
            Assert.DoesNotContain(lines, l => l.Contains(bad));
        }
    }

    [Fact]
    public void The_nfs_mount_unit_uses_nfs4_and_brackets_ipv6()
    {
        var unit = FolderUnits.MountUnit(Entry(FolderTypes.Nfs, FolderAccess.ReadWrite, "192.168.1.20", "/var/nfs/shared/TV Shows"), Paths);
        Assert.Contains("What=192.168.1.20:/var/nfs/shared/TV Shows\n", unit);
        Assert.Contains("Type=nfs4\n", unit);
        Assert.Contains("Options=rw,hard,nosuid,nodev\n", unit);
        Assert.DoesNotContain("credentials", unit);
        var v6 = FolderUnits.MountUnit(Entry(FolderTypes.Nfs, FolderAccess.ReadOnly, "2001:db8::5", "/x", "3"), Paths);
        Assert.Contains("What=[2001:db8::5]:/x\n", v6);
        Assert.Contains("Type=nfs\n", v6);
    }

    [Fact]
    public void The_automount_unit_has_the_idle_timeout_and_no_boot_ordering()
    {
        var unit = FolderUnits.AutomountUnit(Entry(FolderTypes.Smb, FolderAccess.ReadOnly), Paths);
        Assert.Contains("TimeoutIdleSec=600\n", unit);
        Assert.Contains($"Where={Paths.MountPoint("unas-movies")}\n", unit);
        AssertNotBootOrdered(unit);
        Assert.DoesNotContain("network-online", unit);
        Assert.DoesNotContain("[Install]", unit);
    }

    private static void AssertNotBootOrdered(string unit)
    {
        foreach (var target in new[] { "local-fs.target", "remote-fs.target", "multi-user.target", "sysinit.target", "basic.target" })
        {
            Assert.DoesNotContain(target, unit);
        }

        Assert.Contains("DefaultDependencies=no\n", unit);
        Assert.DoesNotContain("Requires=", unit);
        Assert.DoesNotContain("RequiresMountsFor", unit);
    }

    [Fact]
    public void The_cred_file_text_has_exactly_the_two_lines()
    {
        Assert.Equal("username=mark\npassword=" + Secret + "\n", FolderUnits.CredFileText("mark", Secret));
    }

    [Fact]
    public void Version_fallback_goes_from_the_newest_down_and_never_to_smb1()
    {
        Assert.Equal("3.0", FolderUnits.Fallback(FolderTypes.Smb, "3.1.1"));
        Assert.Null(FolderUnits.Fallback(FolderTypes.Smb, "3.0"));
        Assert.Equal("3", FolderUnits.Fallback(FolderTypes.Nfs, "4"));
        Assert.Null(FolderUnits.Fallback(FolderTypes.Nfs, "3"));
    }
}

public class FolderErrorMappingTests
{
    private static CommandResult Fail(string error, int code = 32) => new(code, string.Empty, error);

    [Theory]
    [InlineData(FolderTypes.Smb, "mount error: could not resolve address for nas: Unknown error", FolderCodes.NotFound)]
    [InlineData(FolderTypes.Smb, "mount error(113): Could not connect to nas\nmount error(113): No route to host", FolderCodes.NotFound)]
    [InlineData(FolderTypes.Smb, "mount error(112): Host is down", FolderCodes.NotFound)]
    [InlineData(FolderTypes.Nfs, "mount.nfs: Failed to resolve server nas: Name or service not known", FolderCodes.NotFound)]
    [InlineData(FolderTypes.Nfs, "mount.nfs: Connection refused", FolderCodes.NotFound)]
    [InlineData(FolderTypes.Smb, "mount error(13): Permission denied", FolderCodes.WrongPassword)]
    [InlineData(FolderTypes.Smb, "CIFS: VFS: \\\\nas Send error in SessSetup = -13\nSTATUS_LOGON_FAILURE", FolderCodes.WrongPassword)]
    [InlineData(FolderTypes.Smb, "mount error(2): No such file or directory", FolderCodes.NoFolder)]
    [InlineData(FolderTypes.Smb, "CIFS: VFS: BAD_NETWORK_NAME: \\\\nas\\nope\nSTATUS_BAD_NETWORK_NAME", FolderCodes.NoFolder)]
    [InlineData(FolderTypes.Nfs, "mount.nfs: mounting nas:/x failed, reason given by server: No such file or directory", FolderCodes.NoFolder)]
    [InlineData(FolderTypes.Nfs, "mount.nfs: access denied by server while mounting nas:/x", FolderCodes.NoFolder)]
    [InlineData(FolderTypes.Smb, "mount error(95): Operation not supported", FolderCodes.TooNew)]
    [InlineData(FolderTypes.Smb, "mount error(22): Invalid argument", FolderCodes.TooNew)]
    [InlineData(FolderTypes.Nfs, "mount.nfs: requested NFS version or transport protocol is not supported", FolderCodes.TooNew)]
    [InlineData(FolderTypes.Nfs, "mount.nfs: Connection timed out", FolderCodes.Timeout)]
    [InlineData(FolderTypes.Smb, "mount error(110): Connection timed out", FolderCodes.Timeout)]
    public void What_mount_said_becomes_one_plain_code(string type, string error, string code) =>
        Assert.Equal(code, FolderErrors.Classify(type, Fail(error)));

    [Fact]
    public void A_killed_mount_is_a_timeout_and_the_unknown_is_the_closest_plain_one()
    {
        Assert.Equal(FolderCodes.Timeout, FolderErrors.Classify(FolderTypes.Smb, new CommandResult(124, string.Empty, "timed out")));
        Assert.Equal(FolderCodes.NotFound, FolderErrors.Classify(FolderTypes.Smb, Fail("something odd")));
    }

    [Fact]
    public void Each_code_has_exactly_the_sentence_from_the_design()
    {
        Assert.Equal("Can't find that server.", FolderSentences.For(FolderCodes.NotFound));
        Assert.Equal("Wrong user name or password.", FolderSentences.For(FolderCodes.WrongPassword));
        Assert.Equal("That folder isn't shared by the server.", FolderSentences.For(FolderCodes.NoFolder));
        Assert.Equal("The server didn't answer in time.", FolderSentences.For(FolderCodes.Timeout));
        Assert.Equal("This server needs a newer sign-in type than Couchbox supports.", FolderSentences.For(FolderCodes.TooNew));
        Assert.Equal("Connected. I can see 14 folders.", FolderSentences.Connected(14));
    }
}

public class FolderCoreStorageTests : FolderTestBase
{
    [Fact]
    public async Task Adding_an_smb_folder_writes_the_cred_file_0600_and_a_secret_free_mounts_json()
    {
        var result = await Core.AddAsync(Smb());
        await Core.SettleAsync();

        Assert.True(result.Ok);
        Assert.Equal("office-docs", result.Id);

        var cred = Paths.CredFile("office-docs");
        Assert.Equal("username=mark\npassword=" + Secret + "\n", File.ReadAllText(cred));
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(cred));
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, File.GetUnixFileMode(Paths.MountsDir));
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, File.GetUnixFileMode(Paths.CredsDir));
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(Paths.MountsFile));

        var json = File.ReadAllText(Paths.MountsFile);
        Assert.DoesNotContain(Secret, json);
        Assert.DoesNotContain("password", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("mark", json);
        Assert.Contains("\"id\":\"office-docs\"", json);
        Assert.Contains("\"server\":\"nas.local\"", json);
        Assert.True(Directory.Exists(Paths.MountPoint("office-docs")));
    }

    [Fact]
    public async Task Nfs_has_no_cred_file_and_the_units_are_written_and_started()
    {
        var result = await Core.AddAsync(Nfs());
        await Core.SettleAsync();

        Assert.True(result.Ok);
        Assert.False(File.Exists(Paths.CredFile("unas-movies")));
        var mount = Path.Combine(Paths.UnitDir, Unit("unas-movies", "mount", Paths));
        var auto = Path.Combine(Paths.UnitDir, Unit("unas-movies", "automount", Paths));
        Assert.True(File.Exists(mount));
        Assert.True(File.Exists(auto));
        Assert.Contains("What=192.168.1.20:/var/nfs/shared/Movies", File.ReadAllText(mount));
        Assert.Contains("daemon-reload", Sys.Systemctl);
        Assert.Contains(Sys.Systemctl, c => c.StartsWith("start --no-block ") && c.EndsWith(".automount"));
    }

    [Fact]
    public async Task Ids_never_change_and_repeat_names_get_a_suffix()
    {
        var first = await Core.AddAsync(Nfs("Media"));
        var second = await Core.AddAsync(Nfs("Media", folder: "/var/nfs/shared/TV"));
        await Core.SettleAsync();
        Assert.Equal("media", first.Id);
        Assert.Equal("media-2", second.Id);
        Assert.Equal(["media", "media-2"], Core.List().Items!.Select(i => i.Id).ToArray());
    }

    [Fact]
    public async Task The_helper_checks_everything_again()
    {
        var bad = new[]
        {
            Nfs(server: "nas;reboot"),
            Nfs(folder: "/a/../b"),
            Nfs(name: new string('x', 100)),
            Smb() with { User = null },
            Smb() with { Password = "a\nb" },
            Nfs() with { Access = "root" },
            Nfs() with { Type = "ftp" },
        };
        foreach (var request in bad)
        {
            var result = await Core.AddAsync(request);
            Assert.False(result.Ok);
            Assert.Equal(FolderCodes.Invalid, result.Code);
        }

        Assert.Empty(Core.List().Items!);
        Assert.Empty(Sys.Mounts);
    }

    [Fact]
    public async Task Listing_and_status_never_return_the_password_or_the_server()
    {
        await Core.AddAsync(Smb());
        await Core.SettleAsync();
        var dispatcher = new FolderDispatcher(Core, line => Log.Add(line));

        foreach (var op in new[] { "list", "status" })
        {
            var reply = await dispatcher.HandleAsync($"{{\"op\":\"{op}\"}}", CancellationToken.None);
            Assert.DoesNotContain(Secret, reply);
            Assert.DoesNotContain("password", reply, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("nas.local", reply);
            Assert.DoesNotContain("mark", reply);
            Assert.Contains("\"hasSignIn\":true", reply);
            Assert.Contains("Office Docs", reply);
        }
    }

    [Fact]
    public async Task The_password_is_never_logged_even_when_things_fail()
    {
        var dispatcher = new FolderDispatcher(Core, line => Log.Add(line));
        var json = JsonSerializer.Serialize(Smb(), FolderJson.Options);
        await dispatcher.HandleAsync(json, CancellationToken.None);
        await dispatcher.HandleAsync(json.Replace("\"nas.local\"", "\"bad host\""), CancellationToken.None);
        await dispatcher.HandleAsync(json.Replace("\"add\"", "\"test\""), CancellationToken.None);
        await dispatcher.HandleAsync("{ not json " + Secret, CancellationToken.None);
        await Core.SettleAsync();

        Assert.DoesNotContain(Log, line => line.Contains(Secret));
        Assert.DoesNotContain(Log, line => line.Contains("hunter2"));
        Assert.DoesNotContain(Sys.Mounts, m => m.Options.Contains("hunter2") || m.Source.Contains("hunter2"));
        Assert.DoesNotContain(Sys.Systemctl, s => s.Contains("hunter2"));
        // A request printed by an exception or a log shows only what was asked for.
        Assert.DoesNotContain("hunter2", Smb().ToString());
        Assert.DoesNotContain("hunter2", new FolderDraft { Password = "hunter2" }.ToString());
    }

    [Fact]
    public async Task Remove_stops_unmounts_deletes_its_own_files_and_nothing_else()
    {
        await Core.AddAsync(Smb());
        await Core.AddAsync(Nfs());
        await Core.SettleAsync();
        Sys.Mounted.Add(Paths.MountPoint("office-docs"));
        // A file a person might have left in a mount point must never be walked into.
        File.WriteAllText(Path.Combine(Paths.MountPoint("office-docs"), "from-the-nas.txt"), "x");

        var result = await Core.RemoveAsync("office-docs");

        Assert.True(result.Ok);
        Assert.Contains(Sys.Systemctl, c => c.StartsWith("stop ") && c.Contains(".automount") && c.Contains(".mount"));
        Assert.Contains(Paths.MountPoint("office-docs"), Sys.Unmounts);
        Assert.False(File.Exists(Paths.CredFile("office-docs")));
        Assert.False(File.Exists(Path.Combine(Paths.UnitDir, Unit("office-docs", "mount", Paths))));
        Assert.False(File.Exists(Path.Combine(Paths.UnitDir, Unit("office-docs", "automount", Paths))));
        Assert.True(File.Exists(Path.Combine(Paths.UnitDir, Unit("unas-movies", "mount", Paths))));
        // Not empty, so the directory stays: the delete is never recursive.
        Assert.True(File.Exists(Path.Combine(Paths.MountPoint("office-docs"), "from-the-nas.txt")));
        Assert.Equal(["unas-movies"], Core.List().Items!.Select(i => i.Id).ToArray());
    }

    [Fact]
    public async Task Remove_deletes_the_empty_mount_point_and_refuses_bad_ids()
    {
        await Core.AddAsync(Nfs());
        await Core.SettleAsync();
        Assert.True((await Core.RemoveAsync("unas-movies")).Ok);
        Assert.False(Directory.Exists(Paths.MountPoint("unas-movies")));
        foreach (var bad in new[] { "../x", "a/b", "", null, "nope", "UPPER" })
        {
            Assert.False((await Core.RemoveAsync(bad)).Ok);
        }
    }

    [Fact]
    public async Task Apply_at_boot_writes_every_unit_creates_mount_points_and_never_touches_the_network()
    {
        await Core.AddAsync(Nfs());
        await Core.AddAsync(Smb());
        await Core.SettleAsync();
        foreach (var file in Directory.GetFiles(Paths.UnitDir))
        {
            File.Delete(file);
        }

        Directory.Delete(Paths.MountPoint("unas-movies"));
        Sys.Systemctl.Clear();
        Sys.Tcp.Clear();
        Sys.Mounts.Clear();

        var boot = new FolderCore(Sys, Paths, log: line => Log.Add(line));
        await boot.ApplyAtBootAsync();

        Assert.Equal(4, Directory.GetFiles(Paths.UnitDir).Length);
        Assert.True(Directory.Exists(Paths.MountPoint("unas-movies")));
        Assert.Equal("daemon-reload", Sys.Systemctl[0]);
        Assert.Equal(2, Sys.Systemctl.Count(c => c.StartsWith("start --no-block ") && c.EndsWith(".automount")));
        Assert.Empty(Sys.Tcp);
        Assert.Empty(Sys.Mounts);
        Assert.DoesNotContain(Sys.Systemctl, c => c.Contains(".mount") && !c.Contains(".automount"));
    }

    [Fact]
    public async Task Boot_apply_writes_units_without_network_online_and_starts_the_automount()
    {
        await Core.AddAsync(Smb());
        await Core.AddAsync(Nfs());
        await Core.SettleAsync();
        foreach (var file in Directory.GetFiles(Paths.UnitDir))
        {
            File.Delete(file);
        }

        Sys.Systemctl.Clear();
        Sys.Tcp.Clear();
        Sys.Mounts.Clear();

        var boot = new FolderCore(Sys, Paths, log: line => Log.Add(line));
        await boot.ApplyAtBootAsync();

        var mounts = Directory.GetFiles(Paths.UnitDir, "*.mount");
        var automounts = Directory.GetFiles(Paths.UnitDir, "*.automount");
        Assert.Equal(2, mounts.Length);
        Assert.Equal(2, automounts.Length);
        foreach (var file in mounts.Concat(automounts))
        {
            var lines = File.ReadAllLines(file).Where(l => !l.TrimStart().StartsWith('#'));
            Assert.DoesNotContain(lines, l => l.Contains("network-online") || l.Contains("network.target") || l.Contains("wait-online"));
        }

        Assert.Equal(2, Sys.Systemctl.Count(c => c.StartsWith("start --no-block ") && c.EndsWith(".automount")));
        Assert.Empty(Sys.Tcp);
        Assert.Empty(Sys.Mounts);
    }

    [Fact]
    public async Task Hand_edited_mounts_json_entries_that_are_unsafe_are_ignored()
    {
        Directory.CreateDirectory(Paths.MountsDir);
        File.WriteAllText(Paths.MountsFile, """
            {"version":1,"folders":[
              {"id":"../evil","name":"x","type":"nfs","server":"nas","folder":"/x","access":"readonly","createdAt":"2025-01-01T00:00:00Z"},
              {"id":"ok","name":"Fine","type":"nfs","server":"nas","folder":"/x","access":"readonly","createdAt":"2025-01-01T00:00:00Z"},
              {"id":"bad2","name":"x","type":"nfs","server":"a;b","folder":"/x","access":"readonly","createdAt":"2025-01-01T00:00:00Z"}
            ]}
            """);
        await Core.ApplyAtBootAsync();
        Assert.Equal(["ok"], Core.List().Items!.Select(i => i.Id).ToArray());
    }
}

public class FolderTestConnectionTests : FolderTestBase
{
    private static CommandResult Ok => new(0, string.Empty, string.Empty);

    [Fact]
    public async Task A_good_test_counts_the_folders_and_cleans_up_its_scratch_spot()
    {
        string? target = null;
        string? credSeen = null;
        Sys.OnMount = (t, options) =>
        {
            target = t;
            var credPath = options.Split(',').First(o => o.StartsWith("credentials=")).Split('=')[1];
            credSeen = File.ReadAllText(credPath);
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(credPath));
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, File.GetUnixFileMode(Path.GetDirectoryName(credPath)!));
            return null;
        };

        var result = await Core.TestAsync(Smb() with { Op = "test" });

        Assert.True(result.Ok);
        Assert.Equal("Connected. I can see 14 folders.", result.Message);
        Assert.Equal(14, result.Folders);
        Assert.Equal("3.1.1", result.Version);
        Assert.Contains(Secret, credSeen);
        // A scratch spot under /run (here: the run dir), never the saved mount point.
        Assert.StartsWith(Paths.RunDir, target);
        Assert.DoesNotContain(Paths.SharesDir, target);
        Assert.Equal([target], Sys.Unmounts);
        Assert.Empty(Directory.GetFileSystemEntries(Paths.ScratchDir));
        // It asks for the gentlest mount, and the password is not on the command line.
        var call = Sys.Mounts.Single();
        Assert.Equal("cifs", call.FsType);
        Assert.Equal("//nas.local/Docs", call.Source);
        Assert.StartsWith("ro,vers=3.1.1,credentials=", call.Options);
        Assert.DoesNotContain("hunter2", call.Options);
        Assert.False(File.Exists(Paths.MountsFile));
    }

    [Fact]
    public async Task Smb_tries_311_then_30_and_never_smb1()
    {
        Sys.MountResults.Clear();
        Sys.MountResults.Add(new CommandResult(32, string.Empty, "mount error(95): Operation not supported"));
        Sys.MountResults.Add(Ok);

        var result = await Core.TestAsync(Smb() with { Op = "test" });

        Assert.True(result.Ok);
        Assert.Equal("3.0", result.Version);
        Assert.Equal(2, Sys.Mounts.Count);
        Assert.Contains("vers=3.1.1", Sys.Mounts[0].Options);
        Assert.Contains("vers=3.0", Sys.Mounts[1].Options);
        Assert.DoesNotContain(Sys.Mounts, m => m.Options.Contains("vers=1") || m.Options.Contains("vers=2"));
    }

    [Fact]
    public async Task Both_smb_versions_refused_says_the_newer_sign_in_sentence()
    {
        Sys.MountResults.Clear();
        Sys.MountResults.Add(new CommandResult(32, string.Empty, "mount error(22): Invalid argument"));
        var result = await Core.TestAsync(Smb() with { Op = "test" });
        Assert.False(result.Ok);
        Assert.Equal("This server needs a newer sign-in type than Couchbox supports.", result.Message);
        Assert.Equal(2, Sys.Mounts.Count);
    }

    [Fact]
    public async Task Nfs_tries_nfs4_then_nfs_v3()
    {
        Sys.MountResults.Clear();
        Sys.MountResults.Add(new CommandResult(32, string.Empty, "mount.nfs: mounting 192.168.1.20:/x failed, reason given by server: No such file or directory"));
        Sys.MountResults.Add(Ok);

        var result = await Core.TestAsync(Nfs() with { Op = "test" });

        Assert.True(result.Ok);
        Assert.Equal("3", result.Version);
        Assert.Equal("nfs4", Sys.Mounts[0].FsType);
        Assert.Equal("nfs", Sys.Mounts[1].FsType);
        Assert.Contains("vers=3", Sys.Mounts[1].Options);
        Assert.Equal("192.168.1.20:/var/nfs/shared/Movies", Sys.Mounts[0].Source);
    }

    [Theory]
    [InlineData("mount error: could not resolve address for nas", "Can't find that server.")]
    [InlineData("mount error(13): Permission denied", "Wrong user name or password.")]
    [InlineData("mount error(2): No such file or directory", "That folder isn't shared by the server.")]
    [InlineData("mount error(110): Connection timed out", "The server didn't answer in time.")]
    public async Task Each_failure_is_one_plain_sentence_for_smb(string error, string sentence)
    {
        Sys.MountResults.Clear();
        Sys.MountResults.Add(new CommandResult(32, string.Empty, error));
        var result = await Core.TestAsync(Smb() with { Op = "test" });
        Assert.False(result.Ok);
        Assert.Equal(sentence, result.Message);
        Assert.Single(Sys.Mounts);
        Assert.Empty(Directory.GetFileSystemEntries(Paths.ScratchDir));
    }

    [Fact]
    public async Task A_mount_that_hangs_is_cut_off_and_reported_as_a_timeout()
    {
        Sys.MountResults.Clear();
        Sys.MountResults.Add(new CommandResult(124, string.Empty, "timed out"));
        var result = await Core.TestAsync(Nfs() with { Op = "test" });
        Assert.Equal("The server didn't answer in time.", result.Message);
    }

    [Fact]
    public async Task A_mounted_folder_that_cannot_be_read_in_time_is_a_timeout_and_is_still_unmounted()
    {
        Sys.Entries = null;
        var result = await Core.TestAsync(Nfs() with { Op = "test" });
        Assert.Equal(FolderCodes.Timeout, result.Code);
        Assert.Single(Sys.Unmounts);
    }

    [Fact]
    public async Task Testing_a_saved_folder_uses_its_cred_file_and_remembers_the_version_that_worked()
    {
        await Core.AddAsync(Smb());
        await Core.SettleAsync();
        Sys.Mounts.Clear();
        Sys.MountResults.Clear();
        Sys.MountResults.Add(new CommandResult(32, string.Empty, "mount error(95): Operation not supported"));
        Sys.MountResults.Add(Ok);

        var result = await Core.TestAsync(new FolderRequest("test", Id: "office-docs"));
        await Core.SettleAsync();

        Assert.True(result.Ok);
        Assert.Contains($"credentials={Paths.CredFile("office-docs")}", Sys.Mounts[0].Options);
        Assert.Contains("\"version\":\"3.0\"", File.ReadAllText(Paths.MountsFile));
        Assert.Contains("vers=3.0", File.ReadAllText(Path.Combine(Paths.UnitDir, Unit("office-docs", "mount", Paths))));
        // The saved mount point itself is never the target of a test.
        Assert.DoesNotContain(Sys.Mounts, m => m.Target == Paths.MountPoint("office-docs"));
    }

    [Fact]
    public async Task The_helper_refuses_to_test_nonsense()
    {
        Assert.Equal(FolderCodes.Invalid, (await Core.TestAsync(Nfs(server: "a b") with { Op = "test" })).Code);
        Assert.Equal(FolderCodes.Invalid, (await Core.TestAsync(new FolderRequest("test", Id: "../etc"))).Code);
        Assert.Empty(Sys.Mounts);
    }
}

public class FolderStatusTests : FolderTestBase
{
    private async Task<Dictionary<string, FolderStatusFile.Entry>> Check()
    {
        await Core.RefreshStatusAsync();
        return FolderStatusFile.Read(Paths);
    }

    [Fact]
    public async Task A_new_folder_is_checking_until_the_first_look()
    {
        var gate = new TaskCompletionSource();
        Sys.MountGate = gate.Task;
        await Core.AddAsync(Nfs());
        Assert.Equal(FolderState.Checking, Core.List().Items![0].State);
        gate.SetResult();
        await Core.SettleAsync();
    }

    [Fact]
    public async Task Online_when_the_port_answers_and_offline_when_it_does_not()
    {
        await Core.AddAsync(Nfs());
        await Core.AddAsync(Smb());
        await Core.SettleAsync();

        var states = await Check();
        Assert.Equal(FolderState.Online, states["unas-movies"].State);
        Assert.Contains("192.168.1.20:2049", Sys.Tcp);
        Assert.Contains("nas.local:445", Sys.Tcp);

        Sys.TcpUp = false;
        states = await Check();
        Assert.All(states.Values, e => Assert.Equal(FolderState.Offline, e.State));
        Assert.All(Core.List().Items!, i => Assert.Equal(FolderState.Offline, i.State));
    }

    [Fact]
    public async Task A_mounted_folder_that_stops_answering_a_stat_is_offline()
    {
        await Core.AddAsync(Nfs());
        await Core.SettleAsync();
        Sys.Mounted.Add(Paths.MountPoint("unas-movies"));
        Assert.Equal(FolderState.Online, (await Check())["unas-movies"].State);
        Sys.StatOk = false;
        Assert.Equal(FolderState.Offline, (await Check())["unas-movies"].State);
    }

    [Fact]
    public async Task A_login_error_shows_as_wrong_password_until_a_test_works()
    {
        await Core.AddAsync(Smb());
        await Core.SettleAsync();

        // The first check after saving ran a real test that was refused.
        Sys.MountResults.Clear();
        Sys.MountResults.Add(new CommandResult(32, string.Empty, "mount error(13): Permission denied"));
        await Core.TestAsync(new FolderRequest("test", Id: "office-docs"));
        await Core.SettleAsync();
        Assert.Equal(FolderState.WrongPassword, (await Check())["office-docs"].State);
        Assert.Equal("Wrong password", FoldersViewModel.StateWord(Core.List().Items![0].State));

        Sys.MountResults.Clear();
        Sys.MountResults.Add(new CommandResult(0, string.Empty, string.Empty));
        await Core.TestAsync(new FolderRequest("test", Id: "office-docs"));
        await Core.SettleAsync();
        Assert.Equal(FolderState.Online, (await Check())["office-docs"].State);
    }

    [Fact]
    public async Task A_failed_automount_with_a_login_error_in_its_log_is_wrong_password()
    {
        await Core.AddAsync(Smb());
        await Core.SettleAsync();
        Sys.Failures[Unit("office-docs", "mount", Paths)] = "mount error(13): Permission denied";
        Assert.Equal(FolderState.WrongPassword, (await Check())["office-docs"].State);
    }

    [Fact]
    public async Task The_status_file_is_written_whole_and_holds_no_names_or_secrets()
    {
        await Core.AddAsync(Smb());
        await Core.SettleAsync();
        await Check();

        var text = File.ReadAllText(Paths.StatusFile);
        Assert.Contains("\"office-docs\"", text);
        Assert.Contains("\"state\":\"online\"", text);
        Assert.Contains("checkedAt", text);
        Assert.DoesNotContain(Secret, text);
        Assert.DoesNotContain("nas.local", text);
        Assert.False(File.Exists(Paths.StatusFile + ".tmp"));
    }

    [Fact]
    public async Task Listing_only_reads_the_status_file_and_never_touches_the_network_or_a_mount()
    {
        await Core.AddAsync(Nfs());
        await Core.SettleAsync();
        Sys.Tcp.Clear();
        Sys.Mounts.Clear();
        Sys.Unmounts.Clear();
        Core.List();
        Assert.Empty(Sys.Tcp);
        Assert.Empty(Sys.Mounts);
        Assert.Empty(Sys.Unmounts);
    }

    [Fact]
    public void The_status_file_round_trips()
    {
        Directory.CreateDirectory(Paths.RunDir);
        var now = DateTimeOffset.UtcNow;
        FolderStatusFile.Write(Paths, new Dictionary<string, FolderStatusFile.Entry>
        {
            ["a"] = new(FolderState.WrongPassword, now),
            ["b"] = new(FolderState.Checking, now),
        });
        var read = FolderStatusFile.Read(Paths);
        Assert.Equal(FolderState.WrongPassword, read["a"].State);
        Assert.Equal(FolderState.Checking, read["b"].State);
        Assert.Empty(FolderStatusFile.Read(new FolderPaths { RunDir = Path.Combine(Tmp.FullName, "nothing") }));
    }
}

public class FolderProtocolTests : FolderTestBase
{
    [Fact]
    public async Task Unknown_and_broken_requests_get_a_plain_refusal()
    {
        var dispatcher = new FolderDispatcher(Core, line => Log.Add(line));
        Assert.Contains("\"ok\":false", await dispatcher.HandleAsync("{\"op\":\"mount-everything\"}", CancellationToken.None));
        Assert.Contains("Bad request", await dispatcher.HandleAsync("garbage", CancellationToken.None));
        Assert.Contains("\"ok\":false", await dispatcher.HandleAsync("{\"op\":\"remove\",\"id\":\"../../etc\"}", CancellationToken.None));
    }

    [Fact]
    public async Task The_whole_add_remove_cycle_works_through_json_lines()
    {
        var dispatcher = new FolderDispatcher(Core, line => Log.Add(line));
        var add = JsonSerializer.Serialize(Nfs(), FolderJson.Options);
        var reply = JsonSerializer.Deserialize<FolderResult>(await dispatcher.HandleAsync(add, CancellationToken.None), FolderJson.Options)!;
        await Core.SettleAsync();
        Assert.True(reply.Ok);

        var list = JsonSerializer.Deserialize<FolderResult>(await dispatcher.HandleAsync("{\"op\":\"list\"}", CancellationToken.None), FolderJson.Options)!;
        Assert.Equal("UNAS Movies", list.Items!.Single().Name);

        var remove = await dispatcher.HandleAsync("{\"op\":\"remove\",\"id\":\"unas-movies\"}", CancellationToken.None);
        Assert.Contains("\"ok\":true", remove);
        Assert.Empty(Core.List().Items!);
    }

    [Fact]
    public async Task The_socket_server_answers_a_client_over_a_unix_socket_and_stops_on_cancel()
    {
        Directory.CreateDirectory(Paths.RunDir);
        using var listener = new System.Net.Sockets.Socket(System.Net.Sockets.AddressFamily.Unix, System.Net.Sockets.SocketType.Stream, System.Net.Sockets.ProtocolType.Unspecified);
        var path = Path.Combine("/tmp", "cbx-" + Guid.NewGuid().ToString("N")[..8] + ".sock");
        listener.Bind(new System.Net.Sockets.UnixDomainSocketEndPoint(path));
        listener.Listen(4);
        try
        {
            using var stop = new CancellationTokenSource();
            var server = MountdCli.ServeAsync(Paths, Sys, listener, stop.Token, Core);
            var client = new SocketFolderClient(new FolderPaths { RunDir = Path.GetDirectoryName(path)! });
            // The client looks for mounts.sock; talk to our own path instead.
            var raw = new System.Net.Sockets.Socket(System.Net.Sockets.AddressFamily.Unix, System.Net.Sockets.SocketType.Stream, System.Net.Sockets.ProtocolType.Unspecified);
            await raw.ConnectAsync(new System.Net.Sockets.UnixDomainSocketEndPoint(path));
            using var stream = new System.Net.Sockets.NetworkStream(raw, ownsSocket: true);
            await stream.WriteAsync(System.Text.Encoding.UTF8.GetBytes("{\"op\":\"list\"}\n"));
            var line = await new StreamReader(stream).ReadLineAsync();
            Assert.Contains("\"ok\":true", line);
            Assert.NotNull(client);

            stop.Cancel();
            await server.WaitAsync(TimeSpan.FromSeconds(10));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task Oversized_request_lines_are_dropped()
    {
        var big = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(new string('a', 10000) + "\n"));
        Assert.Null(await MountdCli.ReadLineAsync(big, CancellationToken.None));
    }

    [Fact]
    public void The_client_with_no_helper_says_so_in_plain_words()
    {
        var client = new SocketFolderClient(new FolderPaths { RunDir = Path.Combine(Tmp.FullName, "none") });
        Assert.Null(client.ListAsync().GetAwaiter().GetResult());
        var add = client.AddAsync(new FolderDraft { Type = FolderTypes.Nfs }).GetAwaiter().GetResult();
        Assert.False(add.Ok);
        Assert.Equal("Network folders aren't available right now.", add.Message);
    }
}
