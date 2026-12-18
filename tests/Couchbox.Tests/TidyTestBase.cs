using System.IO.Compression;
using System.Text;
using Couchbox.Launcher.Apps;
using Xunit;

namespace Couchbox.Tests;

public sealed class FakeTidyRoots : ITidyRootSource
{
    public List<TidyRoot> List { get; } = [];

    /// <summary>While set, a look at the folders waits for it: lets a test hold a preview in "Looking at your games…".</summary>
    public Task? Hold { get; set; }

    public async Task<IReadOnlyList<TidyRoot>> ListAsync(CancellationToken ct = default)
    {
        if (Hold is { } hold)
        {
            await hold.WaitAsync(ct);
        }

        return List.ToList();
    }
}

/// <summary>Writes a stored (uncompressed) 7z with one file, so the tests can make .7z games without a 7z program.</summary>
public static class SevenZipWriter
{
    private static void Number(List<byte> o, ulong v)
    {
        if (v < 0x80)
        {
            o.Add((byte)v);
        }
        else if (v < 0x4000)
        {
            o.Add((byte)(0x80 | (v >> 8)));
            o.Add((byte)v);
        }
        else if (v < 0x200000)
        {
            o.Add((byte)(0xC0 | (v >> 16)));
            o.Add((byte)v);
            o.Add((byte)(v >> 8));
        }
        else
        {
            o.Add((byte)(0xE0 | (v >> 24)));
            o.Add((byte)v);
            o.Add((byte)(v >> 8));
            o.Add((byte)(v >> 16));
        }
    }

    public static byte[] Store(string name, byte[] data)
    {
        var crc = Crc32Util.Of(data);
        var h = new List<byte> { 0x01, 0x04 };
        h.Add(0x06); Number(h, 0); Number(h, 1); h.Add(0x09); Number(h, (ulong)data.Length); h.Add(0x00);
        h.Add(0x07); h.Add(0x0B); Number(h, 1); h.Add(0x00);
        Number(h, 1); h.Add(0x01); h.Add(0x00);
        h.Add(0x0C); Number(h, (ulong)data.Length); h.Add(0x00);
        h.Add(0x08); h.Add(0x0A); h.Add(0x01); h.AddRange(BitConverter.GetBytes(crc)); h.Add(0x00);
        h.Add(0x00);
        h.Add(0x05); Number(h, 1);
        var nameBytes = Encoding.Unicode.GetBytes(name + "\0");
        h.Add(0x11); Number(h, (ulong)nameBytes.Length + 1); h.Add(0x00); h.AddRange(nameBytes);
        h.Add(0x00);
        h.Add(0x00);
        var header = h.ToArray();

        var start = new List<byte>();
        start.AddRange(BitConverter.GetBytes((long)data.Length));
        start.AddRange(BitConverter.GetBytes((long)header.Length));
        start.AddRange(BitConverter.GetBytes(Crc32Util.Of(header)));
        var file = new List<byte> { (byte)'7', (byte)'z', 0xBC, 0xAF, 0x27, 0x1C, 0, 4 };
        file.AddRange(BitConverter.GetBytes(Crc32Util.Of(start.ToArray())));
        file.AddRange(start);
        file.AddRange(data);
        file.AddRange(header);
        return file.ToArray();
    }
}

/// <summary>Temp ROMs folder, saves, art and logs, a fake list of folders, and a tidy service over them. Everything is built from the shipped game lists with forged content, never real games.</summary>
public abstract class TidyTestBase : IDisposable
{
    protected static readonly IReadOnlyList<GameSystem> Systems = TestCatalog.Build().Find("games")!.GameSystems;

    protected readonly DirectoryInfo Tmp = Directory.CreateTempSubdirectory("couchbox-tidy-");
    protected readonly string Roms;
    protected readonly string BoxDir;
    protected readonly GamesPaths Games;
    protected readonly AppsPaths Apps;
    protected readonly FakeTidyRoots RootList = new();
    protected readonly TidyGate Gate = new();
    protected readonly List<string> Logged = [];
    protected bool GameRunning;
    protected TidyRoot Root;
    private GameTidyService? _svc;

    protected TidyTestBase()
    {
        Roms = Path.Combine(Tmp.FullName, "mount", "ROMs");
        BoxDir = Path.Combine(Tmp.FullName, "box");
        Directory.CreateDirectory(Roms);
        Directory.CreateDirectory(BoxDir);
        Games = new GamesPaths
        {
            LocalGamesDir = BoxDir,
            RunDir = Path.Combine(Tmp.FullName, "run"),
            ArtDir = Path.Combine(Tmp.FullName, "art"),
            ConfigDir = Path.Combine(Tmp.FullName, "config"),
            TidyDir = Path.Combine(Tmp.FullName, "tidy"),
        };
        Apps = new AppsPaths { AppsDir = Path.Combine(Tmp.FullName, "apps") };
        Directory.CreateDirectory(Apps.SavesDir);
        Root = new TidyRoot("folder-1", "Media", Roms, true);
        RootList.List.Add(Root);
    }

    protected GameTidyService Svc => _svc ??= Make();

    protected GameTidyService Make(TidyOptions? options = null, int keep = 10)
    {
        var o = new TidyOptions { RootAnswers = options?.RootAnswers, Crash = options?.Crash, KeepRuns = keep, Now = options?.Now ?? NextTime };
        return _svc = new GameTidyService(RootList, Games, Apps, () => SystemsForTests, Gate, () => GameRunning, "test", Logged.Add, o, arcade: () => ArcadeForTests);
    }

    /// <summary>The systems the service knows about: NES and SNES from the test catalog unless a test class adds more.</summary>
    protected virtual IReadOnlyList<GameSystem> SystemsForTests => Systems;

    /// <summary>The Arcade system the service knows about. Null (as before 0.6.34) unless a test class turns arcade on.</summary>
    protected virtual GameSystem? ArcadeForTests => null;

    private int _tick;

    private DateTimeOffset NextTime() => new DateTimeOffset(2026, 12, 8, 15, 0, 0, TimeSpan.Zero).AddSeconds(++_tick);

    public virtual void Dispose()
    {
        NoOverwrite.UseKernelNoReplace = true;
        Tmp.Delete(true);
    }

    // ---- content built from the shipped lists ----

    protected static (string Crc, long Size) Entry(string system, string name)
    {
        using var raw = typeof(GameLists).Assembly.GetManifestResourceStream($"GameLists.{system}.txt.gz")!;
        using var gz = new GZipStream(raw, CompressionMode.Decompress);
        using var reader = new StreamReader(gz);
        while (reader.ReadLine() is { } line)
        {
            var p = line.Split('\t');
            if (p[3] == name && p[2] != "u")
            {
                return (p[0], long.Parse(p[1]));
            }
        }

        throw new InvalidOperationException("no such entry");
    }

    /// <summary>Bytes of this length whose CRC32 is the one asked for (the last four bytes are worked out).</summary>
    protected static byte[] Forge(long size, string crcHex, int seed = 1, byte[]? head = null, Action<byte[]>? patch = null)
    {
        var data = new byte[size];
        var rnd = new Random(seed);
        rnd.NextBytes(data);
        head?.CopyTo(data, 0);
        patch?.Invoke(data);
        var target = Convert.ToUInt32(crcHex, 16);
        var table = new uint[256];
        for (uint n = 0; n < 256; n++)
        {
            var c = n;
            for (var k = 0; k < 8; k++)
            {
                c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
            }

            table[n] = c;
        }

        var s0 = ~Crc32Util.Of(data.AsSpan(0, (int)size - 4));
        var r = ~target;
        for (var i = 0; i < 4; i++)
        {
            uint j = 0;
            while ((table[j] >> 24) != (r >> 24))
            {
                j++;
            }

            r = ((r ^ table[j]) << 8) | j;
        }

        BitConverter.GetBytes(s0 ^ r).CopyTo(data, size - 4);
        Assert.Equal(target, Crc32Util.Of(data));
        return data;
    }

    protected static byte[] Rom(string system, string name, int seed = 1)
    {
        var (crc, size) = Entry(system, name);
        return Forge(size, crc, seed);
    }

    protected const string BoxBoy = "Box Boy (World) (Aftermarket) (Unl)";
    protected const string NinjaMuncher = "Ninja Muncher (World) (Proto) (Aftermarket) (Unl)";
    protected const string Memory = "Memory (World) (Proto) (Aftermarket) (Unl)";
    protected const string TriStar = "Tri-Star (USA) (Unl)";
    protected const string Super8 = "Super 8 (USA) (Unl)";

    // ---- the files ----

    protected string P(string rel) => Path.Combine(Roms, rel.Replace('/', Path.DirectorySeparatorChar));

    protected string Put(string rel, byte[] bytes)
    {
        var path = P(rel);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, bytes);
        return path;
    }

    protected string PutText(string rel, string text) => Put(rel, Encoding.UTF8.GetBytes(text));

    protected string Zip(string rel, params (string Name, byte[] Data)[] files)
    {
        var path = P(rel);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        foreach (var (name, data) in files)
        {
            using var s = zip.CreateEntry(name).Open();
            s.Write(data);
        }

        return path;
    }

    protected string SevenZip(string rel, string inner, byte[] data) => Put(rel, SevenZipWriter.Store(inner, data));

    protected bool Has(string rel) => File.Exists(P(rel)) || Directory.Exists(P(rel));

    protected string Save(string name, string text = "save")
    {
        var path = Path.Combine(Apps.SavesDir, name);
        File.WriteAllText(path, text);
        return path;
    }

    protected bool HasSave(string name) => File.Exists(Path.Combine(Apps.SavesDir, name));

    protected async Task<TidyPreview> PreviewAsync(TidyPreviewKind kind = TidyPreviewKind.Tidy) => await Svc.BuildPreviewAsync(kind);

    protected async Task<TidyResult> TidyAsync(TidyPreviewKind kind = TidyPreviewKind.Tidy)
    {
        var p = await PreviewAsync(kind);
        Assert.True(p.CanApply, p.Blocked ?? "nothing to do");
        return await Svc.ApplyAsync(p.Id);
    }

    protected void SetStyle(TidyStyle style, bool prefer = true) => Svc.SaveSettings(new TidySettings(style, prefer));

    protected static IEnumerable<string> RowReasons(TidyPreview p) => p.Groups.Single(g => g.Id == "needs").Rows.Select(r => r.Reason!);

    protected async Task<AttentionItem> OneAttentionAsync(string fileName) =>
        (await Svc.GetNeedsAttentionAsync()).Single(i => i.FileName == fileName);
}
