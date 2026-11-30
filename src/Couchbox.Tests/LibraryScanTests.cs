using System.IO.Compression;
using System.Text;
using Couchbox.Games;
using Xunit;
using Xunit.Abstractions;

namespace Couchbox.Tests;

public class LibraryScanTests
{
    private readonly ITestOutputHelper _output;

    public LibraryScanTests(ITestOutputHelper output) => _output = output;

    [Fact]
    public void A_fixture_shelf_becomes_library_rows_and_an_unknown_folder_is_unsorted()
    {
        var root = Path.Combine(Path.GetTempPath(), "couchbox-games-" + Guid.NewGuid().ToString("N"));
        var library = Path.Combine(root, "library");
        var rdb = Path.Combine(root, "rdb");
        var database = Path.Combine(root, "db", "library.db");
        var playlists = Path.Combine(root, "playlists");
        try
        {
            WriteShelf(library, out var questCrc, out var flightSha);
            RdbCatalog.Write(Path.Combine(rdb, "snes.rdb"),
            [
                new RdbEntry("Synthetic Quest (USA)", questCrc, null, null, 1995, 1, "RPG"),
            ]);
            RdbCatalog.Write(Path.Combine(rdb, "dreamcast.rdb"),
            [
                new RdbEntry("Synthetic Flight (USA)", null, flightSha, "SYNTH-1", null, null, null),
            ]);

            var scanner = new LibraryScanner(SystemCatalog.Load(SystemsToml()), RdbCatalog.Load(rdb));
            var games = scanner.Scan(library, database, playlists);
            foreach (var game in games.OrderBy(item => item.SystemId, StringComparer.Ordinal).ThenBy(item => item.Title, StringComparer.Ordinal))
            {
                _output.WriteLine($"{game.SystemId}  {game.IdentifiedBy}  bios={(game.BiosNeeded ? "needed" : "ok")}  {game.Title}");
                foreach (var rom in game.Roms)
                {
                    _output.WriteLine($"  {rom.Role}  {rom.RelativePath}");
                }
            }

            var demo = One(games, "snes", "Demo Game");
            Assert.Equal("filename", demo.IdentifiedBy);
            Assert.False(demo.BiosNeeded);

            var quest = One(games, "snes", "Synthetic Quest (USA)");
            Assert.Equal("rdb", quest.IdentifiedBy);
            Assert.Equal(1995, quest.Year);
            Assert.Equal(1, quest.Players);
            Assert.Equal("RPG", quest.Genre);
            Assert.Equal("USA", quest.Region);
            Assert.Contains(quest.Roms, rom => rom.RelativePath == "snes/quest.zip" && rom.Crc32 == questCrc);

            var dupe = One(games, "snes", "Dupe");
            Assert.Equal("USA", dupe.Region);
            Assert.Contains(dupe.Roms, rom => rom.Role == "primary" && rom.RelativePath.Contains("USA"));
            Assert.Contains(dupe.Roms, rom => rom.Role == "alternate" && rom.RelativePath.Contains("Japan"));

            var one = One(games, "psx", "One");
            Assert.True(one.BiosNeeded);
            Assert.Contains(one.Roms, rom => rom.Role == "primary" && rom.RelativePath == "psx/One.cue");
            Assert.Contains(one.Roms, rom => rom.Role == "part" && rom.RelativePath == "psx/One.bin");
            Assert.DoesNotContain(games, game => game.Roms.Any(rom => rom.Role == "primary" && rom.RelativePath == "psx/One.bin"));

            var saga = One(games, "psx", "Saga");
            Assert.Equal(2, saga.Roms.Count(rom => rom.Role == "disc"));
            var playlist = File.ReadAllText(Path.Combine(playlists, "psx-saga.m3u"));
            Assert.Contains("Saga (Disc 1).bin", playlist);
            Assert.Contains("Saga (Disc 2).bin", playlist);

            var album = One(games, "psx", "Album");
            Assert.Contains(album.Roms, rom => rom.Role == "primary" && rom.RelativePath == "psx/Album.m3u");
            Assert.Equal(2, album.Roms.Count(rom => rom.Role == "part"));
            Assert.DoesNotContain(games, game => game.Title == "Album-1");

            var flight = One(games, "dreamcast", "Synthetic Flight (USA)");
            Assert.Equal("rdb", flight.IdentifiedBy);
            Assert.Contains(flight.Roms, rom => rom.Sha1 == Convert.ToHexString(flightSha).ToLowerInvariant() && rom.Serial == "SYNTH-1");

            Assert.Contains(games, game => game.SystemId == "snes" && game.Title == "broken" && game.IdentifiedBy == "filename");

            var unsorted = One(games, "unsorted", "random");
            Assert.Equal("filename", unsorted.IdentifiedBy);
            Assert.DoesNotContain(games, game => game.Title.Contains("note", StringComparison.OrdinalIgnoreCase));

            using var again = new LibraryDatabase(database);
            var stored = again.ReadGames();
            Assert.Equal(games.Count, stored.Count);
            Assert.Contains(stored, game => game.SystemId == "unsorted" && game.Title == "random");
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    private static void WriteShelf(string library, out uint questCrc, out byte[] flightSha)
    {
        Write(library, "SNES - Super Nintendo Entertainment System/Demo Game.sfc", "demo");
        Write(library, "snes/Dupe (USA).sfc", "usa");
        Write(library, "snes/Dupe (Japan).sfc", "japan");
        Write(library, "snes/broken.zip", "this is not a zip");
        var zipPath = Path.Combine(library, "snes", "quest.zip");
        Directory.CreateDirectory(Path.GetDirectoryName(zipPath)!);
        using (var zip = ZipFile.Open(zipPath, ZipArchiveMode.Create))
        {
            var entry = zip.CreateEntry("quest.sfc", CompressionLevel.NoCompression);
            using var writer = new StreamWriter(entry.Open(), Encoding.ASCII);
            writer.Write("SYNTHETIC-ROM-SNES");
        }

        using (var zip = ZipFile.OpenRead(zipPath))
        {
            questCrc = unchecked((uint)zip.Entries[0].Crc32);
        }

        Write(library, "psx/One.cue", "FILE \"One.bin\" BINARY\n  TRACK 01 MODE1/2352\n    INDEX 01 00:00:00\n");
        Write(library, "psx/One.bin", "bin-one");
        Write(library, "psx/Saga (Disc 1).bin", "disc-1");
        Write(library, "psx/Saga (Disc 2).bin", "disc-2");
        Write(library, "psx/Album.m3u", "Album-1.bin\nAlbum-2.bin\n");
        Write(library, "psx/Album-1.bin", "a1");
        Write(library, "psx/Album-2.bin", "a2");
        flightSha = Enumerable.Range(0, 20).Select(i => (byte)(0xA0 + i)).ToArray();
        WriteChd(Path.Combine(library, "dreamcast", "flight.chd"), flightSha);
        Write(library, "Attic/random.dat", "mystery");
        Write(library, "BIOS/note.txt", "not a game");
    }

    private static void WriteChd(string path, byte[] sha1)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var header = new byte[124];
        "MComprHD"u8.CopyTo(header);
        header[8] = 0;
        header[9] = 0;
        header[10] = 0;
        header[11] = 124;
        header[15] = 5;
        sha1.CopyTo(header.AsSpan(64));
        sha1.CopyTo(header.AsSpan(84));
        header[55] = 124;
        var serial = "SERIAL: SYNTH-1"u8.ToArray();
        var meta = new byte[16 + serial.Length];
        "IDNT"u8.CopyTo(meta);
        meta[6] = (byte)serial.Length;
        serial.CopyTo(meta.AsSpan(16));
        File.WriteAllBytes(path, header.Concat(meta).ToArray());
    }

    private static void Write(string root, string relative, string text)
    {
        var path = Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }

    private static LibraryGame One(IReadOnlyList<LibraryGame> games, string system, string title)
    {
        var matches = games.Where(game => game.SystemId == system && game.Title == title).ToList();
        Assert.Single(matches);
        return matches[0];
    }

    private static string SystemsToml()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            var candidate = Path.Combine(dir.FullName, "config", "games", "systems.toml");
            if (File.Exists(candidate))
            {
                return candidate;
            }

            dir = dir.Parent;
        }

        throw new InvalidOperationException("config/games/systems.toml was not found.");
    }
}
