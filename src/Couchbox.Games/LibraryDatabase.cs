using System.Text;
using Microsoft.Data.Sqlite;

namespace Couchbox.Games;

public sealed record LibraryRom(
    string RelativePath,
    string Role,
    long Size,
    string Stamp,
    long? Crc32,
    string? Sha1,
    string? Serial,
    string? CachePath = null,
    bool CacheComplete = false);

public sealed record LibraryGame(
    string Id,
    string SystemId,
    string Title,
    string SortTitle,
    string? Region,
    int? Year,
    int? Players,
    string? Genre,
    string IdentifiedBy,
    bool BiosNeeded,
    IReadOnlyList<LibraryRom> Roms,
    bool Favorite = false,
    string? LastPlayed = null,
    string SystemName = "",
    string Tier = "1",
    bool OnBox = false,
    string? Rating = null);

/// <summary>SQLite library on the data partition. WAL, so a scan does not block a reader for long.</summary>
public sealed class LibraryDatabase : IDisposable
{
    private readonly SqliteConnection _db;
    private SqliteTransaction? _tx;

    static LibraryDatabase()
    {
        SQLitePCL.Batteries_V2.Init();
    }

    public LibraryDatabase(string path)
    {
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        _db = new SqliteConnection($"Data Source={path}");
        _db.Open();
        Exec("PRAGMA journal_mode=WAL;");
        Exec("""
            CREATE TABLE IF NOT EXISTS systems(
              id TEXT PRIMARY KEY,
              name TEXT NOT NULL,
              core TEXT NOT NULL,
              tier TEXT NOT NULL,
              bios_state TEXT NOT NULL)
            """);
        Exec("""
            CREATE TABLE IF NOT EXISTS games(
              id TEXT PRIMARY KEY,
              system_id TEXT NOT NULL,
              title TEXT NOT NULL,
              sort_title TEXT NOT NULL,
              region TEXT NULL,
              year INTEGER NULL,
              players INTEGER NULL,
              genre TEXT NULL,
              rating TEXT NULL,
              favorite INTEGER NOT NULL,
              identified_by TEXT NOT NULL,
              art_kind TEXT NOT NULL,
              bios_needed INTEGER NOT NULL,
              updated_at TEXT NOT NULL)
            """);
        Exec("""
            CREATE TABLE IF NOT EXISTS roms(
              id TEXT PRIMARY KEY,
              game_id TEXT NOT NULL,
              role TEXT NOT NULL,
              relative_path TEXT NOT NULL,
              size INTEGER NOT NULL,
              stamp TEXT NOT NULL,
              crc32 INTEGER NULL,
              sha1 TEXT NULL,
              serial TEXT NULL,
              cache_path TEXT NULL,
              cache_bytes INTEGER NULL,
              cache_complete INTEGER NOT NULL,
              last_played_at TEXT NULL)
            """);
        Exec("""
            CREATE TABLE IF NOT EXISTS play_history(
              id INTEGER PRIMARY KEY,
              profile_id TEXT NOT NULL,
              game_id TEXT NOT NULL,
              started_at TEXT NOT NULL,
              ended_at TEXT NULL)
            """);
    }

    public void Replace(IReadOnlyList<GameSystem> systems, IReadOnlyDictionary<string, string> biosState, IReadOnlyList<LibraryGame> games)
    {
        using var tx = _db.BeginTransaction();
        _tx = tx;
        try
        {
            Exec("DELETE FROM roms;");
            Exec("DELETE FROM games;");
            Exec("DELETE FROM systems;");
            foreach (var system in systems)
            {
                var state = biosState.TryGetValue(system.Id, out var found) ? found : "none";
                Exec(
                    "INSERT INTO systems(id, name, core, tier, bios_state) VALUES ($id, $name, $core, $tier, $state)",
                    ("$id", system.Id),
                    ("$name", system.Name),
                    ("$core", system.Core),
                    ("$tier", system.Tier),
                    ("$state", state));
            }

            if (!systems.Any(system => system.Id.Equals("unsorted", StringComparison.OrdinalIgnoreCase)))
            {
                Exec(
                    "INSERT INTO systems(id, name, core, tier, bios_state) VALUES ('unsorted', 'Unsorted', '', '0', 'none')");
            }

            var now = DateTimeOffset.UtcNow.ToString("o");
            foreach (var game in games)
            {
                Exec(
                    """
                INSERT INTO games(id, system_id, title, sort_title, region, year, players, genre, rating, favorite, identified_by, art_kind, bios_needed, updated_at)
                VALUES ($id, $system, $title, $sort, $region, $year, $players, $genre, NULL, 0, $how, 'card', $bios, $at)
                """,
                    ("$id", game.Id),
                    ("$system", game.SystemId),
                    ("$title", game.Title),
                    ("$sort", game.SortTitle),
                    ("$region", (object?)game.Region ?? DBNull.Value),
                    ("$year", (object?)game.Year ?? DBNull.Value),
                    ("$players", (object?)game.Players ?? DBNull.Value),
                    ("$genre", (object?)game.Genre ?? DBNull.Value),
                    ("$how", game.IdentifiedBy),
                    ("$bios", game.BiosNeeded ? 1 : 0),
                    ("$at", now));
                foreach (var rom in game.Roms)
                {
                    Exec(
                        """
                    INSERT INTO roms(id, game_id, role, relative_path, size, stamp, crc32, sha1, serial, cache_path, cache_bytes, cache_complete, last_played_at)
                    VALUES ($id, $game, $role, $path, $size, $stamp, $crc, $sha, $serial, NULL, NULL, $cached, NULL)
                    """,
                        ("$id", IdOf(rom.RelativePath)),
                        ("$game", game.Id),
                        ("$role", rom.Role),
                        ("$path", rom.RelativePath),
                        ("$size", rom.Size),
                        ("$stamp", rom.Stamp),
                        ("$crc", (object?)rom.Crc32 ?? DBNull.Value),
                        ("$sha", (object?)rom.Sha1 ?? DBNull.Value),
                        ("$serial", (object?)rom.Serial ?? DBNull.Value),
                        ("$cached", game.OnBox ? 1 : 0));
                }
            }

            tx.Commit();
        }
        finally
        {
            _tx = null;
        }
    }

    public void FillBlanks(string id, int? year, int? players, string? genre, string? rating)
    {
        Exec(
            """
            UPDATE games SET
              year = COALESCE(year, $year),
              players = COALESCE(players, $players),
              genre = COALESCE(genre, $genre),
              rating = COALESCE(rating, $rating)
            WHERE id = $id
            """,
            ("$year", (object?)year ?? DBNull.Value),
            ("$players", (object?)players ?? DBNull.Value),
            ("$genre", (object?)genre ?? DBNull.Value),
            ("$rating", (object?)rating ?? DBNull.Value),
            ("$id", id));
    }

    public void SetFavorite(string id, bool favorite)
    {
        Exec("UPDATE games SET favorite = $favorite WHERE id = $id", ("$favorite", favorite ? 1 : 0), ("$id", id));
    }

    public void SetCache(string relativePath, string? cachePath, long bytes, bool complete)
    {
        Exec(
            "UPDATE roms SET cache_path = $path, cache_bytes = $bytes, cache_complete = $done WHERE relative_path = $rel",
            ("$path", (object?)cachePath ?? DBNull.Value),
            ("$bytes", bytes),
            ("$done", complete ? 1 : 0),
            ("$rel", relativePath));
    }

    public void NotePlay(string id, string startedAt)
    {
        Exec(
            "INSERT INTO play_history(profile_id, game_id, started_at) VALUES ('default', $id, $at)",
            ("$id", id),
            ("$at", startedAt));
    }

    public IReadOnlyList<LibraryGame> ReadGames()
    {
        var roms = new Dictionary<string, List<LibraryRom>>(StringComparer.Ordinal);
        using (var cmd = _db.CreateCommand())
        {
            cmd.CommandText = "SELECT game_id, role, relative_path, size, stamp, crc32, sha1, serial, cache_path, cache_complete FROM roms ORDER BY relative_path";
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                var gameId = reader.GetString(0);
                if (!roms.TryGetValue(gameId, out var list))
                {
                    list = [];
                    roms[gameId] = list;
                }

                list.Add(new LibraryRom(
                    reader.GetString(2),
                    reader.GetString(1),
                    reader.GetInt64(3),
                    reader.GetString(4),
                    reader.IsDBNull(5) ? null : reader.GetInt64(5),
                    reader.IsDBNull(6) ? null : reader.GetString(6),
                    reader.IsDBNull(7) ? null : reader.GetString(7),
                    reader.IsDBNull(8) ? null : reader.GetString(8),
                    !reader.IsDBNull(9) && reader.GetInt64(9) != 0));
            }
        }

        var games = new List<LibraryGame>();
        using (var cmd = _db.CreateCommand())
        {
            cmd.CommandText = """
                SELECT g.id, g.system_id, g.title, g.sort_title, g.region, g.year, g.players, g.genre,
                       g.identified_by, g.bios_needed, g.favorite,
                       (SELECT MAX(started_at) FROM play_history p WHERE p.game_id = g.id),
                       COALESCE(s.name, g.system_id),
                       COALESCE(s.tier, '1'),
                       EXISTS(SELECT 1 FROM roms r WHERE r.game_id = g.id AND r.cache_complete != 0),
                       g.rating
                FROM games g
                LEFT JOIN systems s ON s.id = g.system_id
                ORDER BY g.system_id, g.sort_title
                """;
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                var id = reader.GetString(0);
                games.Add(new LibraryGame(
                    id,
                    reader.GetString(1),
                    reader.GetString(2),
                    reader.GetString(3),
                    reader.IsDBNull(4) ? null : reader.GetString(4),
                    reader.IsDBNull(5) ? null : reader.GetInt32(5),
                    reader.IsDBNull(6) ? null : reader.GetInt32(6),
                    reader.IsDBNull(7) ? null : reader.GetString(7),
                    reader.GetString(8),
                    reader.GetInt32(9) != 0,
                    roms.TryGetValue(id, out var list) ? list : [],
                    reader.GetInt32(10) != 0,
                    reader.IsDBNull(11) ? null : reader.GetString(11),
                    reader.GetString(12),
                    reader.GetString(13),
                    reader.GetInt32(14) != 0,
                    reader.IsDBNull(15) ? null : reader.GetString(15)));
            }
        }

        return games;
    }

    public void Dispose() => _db.Dispose();

    private void Exec(string sql, params (string Name, object Value)[] args)
    {
        using var cmd = _db.CreateCommand();
        cmd.Transaction = _tx;
        cmd.CommandText = sql;
        foreach (var (name, value) in args)
        {
            cmd.Parameters.AddWithValue(name, value);
        }

        cmd.ExecuteNonQuery();
    }

    private static string IdOf(string text)
    {
        var hash = System.Security.Cryptography.SHA1.HashData(Encoding.UTF8.GetBytes(text));
        return Convert.ToHexString(hash).ToLowerInvariant();
    }
}
