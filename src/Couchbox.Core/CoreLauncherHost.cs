using System.Text.Json;
using Couchbox.Games;
using Couchbox.Launcher.Games;
using Couchbox.Launcher.Settings;
using Couchbox.Launcher.Hosting;

namespace Couchbox.Core;

public sealed class CoreLauncherHost : ILauncherHost
{
    private readonly ForegroundApps _apps;
    private readonly PlexInstaller _installer;
    private readonly LauncherChoice _choice;
    private readonly ThemeChoice _theme;
    private readonly InputActionQueue _actions;
    private readonly ArtFetcher _art;
    private int _pinFails;
    private int _pinLockMinutes = 1;
    private DateTimeOffset _pinLocked;

    public CoreLauncherHost(
        ForegroundApps apps,
        PlexInstaller installer,
        LauncherChoice choice,
        ThemeChoice theme,
        InputActionQueue actions,
        ArtFetcher art)
    {
        _apps = apps;
        _installer = installer;
        _choice = choice;
        _theme = theme;
        _actions = actions;
        _art = art;
    }

    public Task<string> VersionAsync() => Task.FromResult(ImageInfo.Version());

    public Task<string> LauncherModeAsync() => Task.FromResult(_choice.Read());

    public Task SetLauncherModeAsync(string mode)
    {
        _choice.Write(mode);
        return Task.CompletedTask;
    }

    public Task<string> ThemeAsync() => Task.FromResult(_theme.Read());

    public Task SetThemeAsync(string id)
    {
        _theme.Write(id);
        return Task.CompletedTask;
    }

    public Task<string> TimeZoneAsync()
    {
        try
        {
            if (File.Exists(BoxClock.SettingPath))
            {
                var id = File.ReadAllText(BoxClock.SettingPath).Trim();
                if (id.Length > 0)
                {
                    return Task.FromResult(id);
                }
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }

        return Task.FromResult(BoxClock.Resolve().Id);
    }

    public Task SetTimeZoneAsync(string iana)
    {
        DurableFile.Write(BoxClock.SettingPath, iana.Trim() + "\n");
        return Task.CompletedTask;
    }

    public async Task<string> OpenPlexAsync()
    {
        var body = await _apps.LaunchPlexAsync();
        return Text(body, "message", "Checking Plex.");
    }

    public async Task<string> OpenPlexWebAsync()
    {
        var body = await _apps.LaunchWebAsync();
        return Text(body, "message", "Opening Plex Web.");
    }

    public Task InstallPlexAsync()
    {
        _installer.Start();
        return Task.CompletedTask;
    }

    public Task<(string State, string Message)> PlexInstallStatusAsync()
    {
        var body = _installer.Snapshot();
        return Task.FromResult((Text(body, "state", "idle"), Text(body, "tail", "")));
    }

    public Task<string> DiagnosticsAsync(bool refresh) => DiagnosticsReport.ReadAsync(refresh);

    public Task<UpdateBody?> UpdateStatusAsync()
    {
        var body = UpdateStatus.Read();
        return Task.FromResult<UpdateBody?>(new UpdateBody(
            Text(body, "state", "idle"),
            Text(body, "target", ""),
            Text(body, "message", ""),
            Text(body, "log", ""))
        {
            Phase = Text(body, "phase", ""),
            Written = Long(body, "written"),
            Total = Long(body, "total"),
        });
    }

    public async Task<(string? Available, string Message)> CheckUpdateAsync()
    {
        var (code, stdout, stderr) = await ProcessText.RunSplitAsync("/usr/lib/couchbox/couchbox-update", ["check"]);
        if (!string.IsNullOrWhiteSpace(stderr))
        {
            Console.Error.WriteLine(stderr.Trim());
        }

        if (code != 0 || string.IsNullOrWhiteSpace(stdout))
        {
            var detail = string.IsNullOrWhiteSpace(stderr) ? "The update check failed." : stderr.Trim();
            return (null, detail);
        }

        try
        {
            using var doc = JsonDocument.Parse(stdout);
            string? available = null;
            if (doc.RootElement.TryGetProperty("available", out var offered) && offered.ValueKind == JsonValueKind.String)
            {
                available = offered.GetString();
            }

            var message = "";
            if (doc.RootElement.TryGetProperty("message", out var text) && text.ValueKind == JsonValueKind.String)
            {
                message = text.GetString() ?? "";
            }

            return (available, message);
        }
        catch (JsonException)
        {
            return (null, "The update check failed.");
        }
    }

    public Task StartUpdateAsync()
    {
        _ = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
        {
            FileName = "sudo",
            ArgumentList = { "-n", "/usr/lib/couchbox/couchbox-update", "apply" },
            UseShellExecute = false,
        });
        return Task.CompletedTask;
    }

    public Task RebootAsync()
    {
        _ = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
        {
            FileName = "sudo",
            ArgumentList = { "-n", "/usr/lib/couchbox/couchbox-update", "reboot" },
            UseShellExecute = false,
        });
        return Task.CompletedTask;
    }

    public async Task HomeAsync()
    {
        await _apps.HomeAsync();
    }

    public Task<bool> TakePlayReturnAsync() => Task.FromResult(_apps.TakePlayReturned());

    public Task<IReadOnlyList<string>?> DrainActionsAsync() =>
        Task.FromResult<IReadOnlyList<string>?>(_actions.Drain());

    public Task<GamesPage> GamesAsync()
    {
        var path = GamesDbPath();
        var dataRoot = GamesDataRoot(path);
        var rootFile = Path.Combine(dataRoot, "library-root");
        var libraryRoot = File.Exists(rootFile) ? File.ReadAllText(rootFile).Trim() : "";
        if (libraryRoot.Length == 0)
        {
            return Task.FromResult(new GamesPage([], "Where are your games?", true));
        }

        if (!File.Exists(path))
        {
            return Task.FromResult(new GamesPage([], "No games yet"));
        }

        var online = Directory.Exists(libraryRoot);
        using var db = new LibraryDatabase(path);
        var tiles = db.ReadGames().Select(game => ToTile(game, RenderPace.Lite(), dataRoot)).ToList();
        if (!online)
        {
            tiles = tiles.Where(tile => tile.OnBox).ToList();
        }

        var line = online
            ? tiles.Count == 0 ? "No games yet" : "shelf online"
            : RomCache.OfflineLine;
        return Task.FromResult(new GamesPage(tiles, line));
    }

    public Task<IReadOnlyList<DiscoveredServer>> DiscoverServersAsync() =>
        Task.Run(() =>
        {
            var found = ShareDiscovery.Find();
            IReadOnlyList<DiscoveredServer> servers = found.Select(server => new DiscoveredServer(server.Name, server.Host)).ToList();
            return servers;
        });

    public Task<ShareListing> ListSharesAsync(DiscoveredServer server, string? user, string? password, bool guest) =>
        Task.Run(() =>
        {
            var found = ShareDiscovery.ListShares(server.Host, guest, user, password);
            return new ShareListing(found.NeedsCredentials, found.Names, found.Error);
        });

    public Task<FolderListing> ListFoldersAsync(DiscoveredServer server, string share, string? relative, string? user, string? password, bool guest) =>
        Task.Run(() =>
        {
            var found = ShareDiscovery.ListFolders(server.Host, share, relative, guest, user, password);
            return new FolderListing(found.Names, found.Error);
        });

    public Task<LibraryInfo> LibraryAsync()
    {
        var data = GamesDataRoot(GamesDbPath());
        var share = ReadTrim(Path.Combine(data, "library-share"));
        var root = ReadTrim(Path.Combine(data, "library-root"));
        var kind = ReadTrim(ShareStatus.PathFor(CredentialsPath())).Split('\n')[0].Trim();
        var guest = kind == ShareStatus.Guest;
        var saved = kind == ShareStatus.User;
        return Task.FromResult(new LibraryInfo(share.Length > 0 ? share : root, saved, guest));
    }

    public Task<string> SaveLibraryAsync(string unc, string? username, string? password, bool guest) =>
        Task.Run(() => SaveLibrary(unc, username, password, guest));

    private string SaveLibrary(string unc, string? username, string? password, bool guest)
    {
        var path = unc.Trim().Replace('\\', '/');
        if (!ShareMount.TrySplit(path, out var share, out var relative))
        {
            return "That share didn't open. Check the name and password.";
        }

        var host = share.TrimStart('/').Split('/')[0];
        var shareName = share.Split('/')[^1];
        if (!ShareDiscovery.CanOpen(host, shareName, relative, guest, username, password))
        {
            return "That share didn't open. Check the name and password.";
        }

        try
        {
            ShareMount.Write(MountsDirectory(), CredentialsPath(), share, guest, username, password);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return "That share didn't open. Check the name and password.";
        }

        TryInstallShare();
        if (!ShareIsMounted())
        {
            TryMount(share, guest);
        }

        var libraryRoot = string.IsNullOrEmpty(relative)
            ? ShareMount.MountPoint
            : Path.Combine(ShareMount.MountPoint, relative.Replace('/', Path.DirectorySeparatorChar));
        if (!ShareIsMounted() || !Directory.Exists(libraryRoot))
        {
            return "That share didn't open. Check the name and password.";
        }

        try
        {
            var db = GamesDbPath();
            var data = GamesDataRoot(db);
            Directory.CreateDirectory(data);
            DurableFile.Write(Path.Combine(data, "library-share"), path + "\n");
            DurableFile.Write(Path.Combine(data, "library-root"), libraryRoot + "\n");
            var scanner = new LibraryScanner(BundledSystems(), RdbCatalog.Load("/usr/share/libretro/database"));
            scanner.Scan(libraryRoot, db, Path.Combine(data, "playlists"));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return "That share didn't open. Check the name and password.";
        }

        return "";
    }

    public Task<string> RescanAsync()
    {
        var db = GamesDbPath();
        var data = GamesDataRoot(db);
        var root = ReadTrim(Path.Combine(data, "library-root"));
        if (root.Length == 0 || !Directory.Exists(root))
        {
            return Task.FromResult("The game shelf is offline.");
        }

        try
        {
            var scanner = new LibraryScanner(BundledSystems(), RdbCatalog.Load("/usr/share/libretro/database"));
            scanner.Scan(root, db, Path.Combine(data, "playlists"));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Task.FromResult("The game shelf is offline.");
        }

        return Task.FromResult("Reading the shelf.");
    }

    public Task<bool> ScreenScraperSavedAsync() => Task.FromResult(ScreenScraperStore.IsSaved(ScraperPath()));

    public Task<string> SaveScreenScraperAsync(string devId, string devPassword, string user, string userPassword, bool clear)
    {
        var path = ScraperPath();
        try
        {
            if (clear || string.IsNullOrWhiteSpace(devId))
            {
                if (clear && File.Exists(path))
                {
                    File.Delete(path);
                }

                return Task.FromResult(clear ? "" : "Enter the developer id.");
            }

            ScreenScraperStore.Write(path, devId, devPassword, user, userPassword);
            return Task.FromResult("");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Task.FromResult("Those credentials were not saved.");
        }
    }

    public Task<bool> HasPinAsync() => Task.FromResult(new PinStore(PinPath()).Exists);

    public Task<string> UnlockPinAsync(string pin)
    {
        if (DateTimeOffset.UtcNow < _pinLocked)
        {
            return Task.FromResult("Wait a minute, then try the PIN again.");
        }

        var store = new PinStore(PinPath());
        try
        {
            if (!store.Exists)
            {
                store.Set(pin);
                _pinFails = 0;
                return Task.FromResult("");
            }

            if (!store.Check(pin))
            {
                _pinFails++;
                if (_pinFails >= 5)
                {
                    _pinFails = 0;
                    _pinLocked = DateTimeOffset.UtcNow.AddMinutes(_pinLockMinutes);
                    _pinLockMinutes = Math.Min(_pinLockMinutes * 2, 16);
                }

                return Task.FromResult("That PIN is not right.");
            }

            _pinFails = 0;
            return Task.FromResult("");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return Task.FromResult("That PIN is not right.");
        }
    }

    public Task SetFavoriteAsync(string id, bool favorite)
    {
        var path = Environment.GetEnvironmentVariable("COUCHBOX_GAMES_DB");
        if (string.IsNullOrWhiteSpace(path))
        {
            path = "/var/lib/couchbox/games/library.db";
        }

        if (!File.Exists(path))
        {
            return Task.CompletedTask;
        }

        using var db = new LibraryDatabase(path);
        db.SetFavorite(id, favorite);
        return Task.CompletedTask;
    }

    public async Task<string> PlayAsync(string id, bool resume)
    {
        var dbPath = GamesDbPath();
        if (!File.Exists(dbPath))
        {
            return "The shelf is empty.";
        }

        using var db = new LibraryDatabase(dbPath);
        var game = db.ReadGames().FirstOrDefault(item => item.Id == id);
        if (game is null)
        {
            return "That game isn't in the library.";
        }

        var dataRoot = GamesDataRoot(dbPath);
        var rootFile = Path.Combine(dataRoot, "library-root");
        var libraryRoot = File.Exists(rootFile) ? File.ReadAllText(rootFile).Trim() : "";
        var plan = RetroArchPlan.Create(
            game,
            BundledSystems().ById(game.SystemId),
            libraryRoot,
            dataRoot,
            RenderPace.Lite(),
            "/usr/bin/retroarch",
            CoreDirectories(),
            "/usr/share/couchbox/autoconfig",
            BoardFile());
        if (!plan.CanPlay)
        {
            return plan.Reason ?? RetroArchPlan.NotReadySentence;
        }

        var started = await _apps.LaunchRetroArchAsync(plan.RetroArch, plan.Arguments, plan.StateDirectory, resume ? plan.LoadCommands : "");
        if (!started)
        {
            return RetroArchPlan.MissingRetroArch;
        }

        db.NotePlay(id, DateTimeOffset.UtcNow.ToString("o"));
        var launched = plan.Arguments.Count == 0 ? "" : plan.Arguments[^1];
        var content = launched;
        try
        {
            content = File.ResolveLinkTarget(launched, returnFinalTarget: true)?.FullName ?? launched;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }

        var rom = game.Roms.FirstOrDefault(item => item.Role is "primary" or "disc") ?? game.Roms.FirstOrDefault();
        if (rom is not null && content.StartsWith(libraryRoot, StringComparison.Ordinal) && Directory.Exists(libraryRoot))
        {
            var relative = rom.RelativePath;
            var system = game.SystemId;
            var extension = Path.GetExtension(content);
            var cacheRoot = Path.Combine(dataRoot, "cache");
            Directory.CreateDirectory(cacheRoot);
            var gameId = game.Id;
            _ = Task.Run(() => KeepAsync(dbPath, cacheRoot, gameId, relative, content, system, extension));
        }

        return resume && _apps.ResumeMissed ? RetroArchPlan.ResumeMissed : "";
    }

    private static async Task KeepAsync(
        string dbPath,
        string cacheRoot,
        string gameId,
        string relative,
        string source,
        string system,
        string extension)
    {
        try
        {
            using var db = new LibraryDatabase(dbPath);
            var entries = db.ReadGames().SelectMany(game => game.Roms
                .Where(rom => !string.IsNullOrEmpty(rom.CachePath))
                .Select(rom => new CacheEntry(
                    rom.CachePath!,
                    game.Id,
                    rom.CacheComplete,
                    game.LastPlayed,
                    File.Exists(rom.CachePath) ? new FileInfo(rom.CachePath).Length : 0))).ToList();
            var free = 0L;
            try
            {
                free = new DriveInfo(cacheRoot).AvailableFreeSpace;
            }
            catch (ArgumentException)
            {
            }

            var used = entries.Sum(entry => entry.Bytes);
            foreach (var victim in RomCache.ChooseEvictions(entries, RomCache.Budget(free, used), gameId))
            {
                if (File.Exists(victim.Path))
                {
                    File.Delete(victim.Path);
                }
            }

            var final = await RomCache.CopyAsync(source, cacheRoot, system, extension);
            if (final is not null)
            {
                db.SetCache(relative, final, new FileInfo(final).Length, true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Console.WriteLine($"couchbox-core: cache copy failed: {ex.Message}");
        }
    }

    private GameTile ToTile(LibraryGame game, bool lite, string dataRoot)
    {
        var system = BundledSystems().ById(game.SystemId);
        var board = BoardFile();
        var blocked = BoardPlay.IsBlocked(board, game.SystemId)
            ? RetroArchPlan.NotPlayableSentence
            : game.SystemId.Equals("unsorted", StringComparison.OrdinalIgnoreCase) || system is null || system.Core.Length == 0
            ? game.SystemId.Equals("unsorted", StringComparison.OrdinalIgnoreCase) ? RetroArchPlan.UnsortedSentence : RetroArchPlan.NotReadySentence
            : game.BiosNeeded
                ? RetroArchPlan.BiosSentence
                : lite && RetroArchPlan.IsHeavy(game.SystemId)
                    ? RetroArchPlan.LiteSentence
                    : null;
        var versionDir = Path.Combine(dataRoot, "states", "default", game.Id);
        var resume = blocked is null && Directory.Exists(versionDir)
            && Directory.EnumerateDirectories(versionDir).Any(dir => Directory.EnumerateFiles(dir, "*.state*").Any());
        var artDir = Path.Combine(dataRoot, "art");
        var artFile = ArtFetcher.ArtPath(artDir, game.Id);
        var repo = game.IdentifiedBy == "rdb" && system?.Thumbnails.Length > 0 ? system.Thumbnails : "";
        var canonical = repo.Length == 0 ? "" : game.Title;
        ScrapeRequest? scrape = null;
        if (!File.Exists(artFile) || game.Year is null || string.IsNullOrEmpty(game.Genre))
        {
            var rom = game.Roms.FirstOrDefault(item => item.Role is "primary" or "disc") ?? game.Roms.FirstOrDefault();
            var dbPath = GamesDbPath();
            var gameId = game.Id;
            scrape = ScreenScraperStore.Read(ScraperPath(), game.SystemId, game.Title, rom?.Crc32, rom?.Size, hit =>
            {
                try
                {
                    using var db = new LibraryDatabase(dbPath);
                    db.FillBlanks(gameId, hit.Year, hit.Players, hit.Genre, hit.Rating);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                }
            });
        }

        if ((repo.Length > 0 && !File.Exists(artFile)) || scrape is not null)
        {
            _art.Enqueue(game.Id, repo, canonical, artDir, scrape);
        }

        var artUrl = File.Exists(artFile) ? "/api/games/" + Uri.EscapeDataString(game.Id) + "/art" : null;
        return new GameTile(
            game.Id,
            game.SystemId,
            game.SystemName.Length == 0 ? game.SystemId : game.SystemName,
            game.Title,
            game.Year,
            game.Players,
            game.Favorite,
            game.BiosNeeded,
            game.Tier is "2" or "3",
            game.OnBox,
            game.LastPlayed,
            blocked,
            resume,
            artUrl,
            game.Genre,
            game.Rating);
    }

    private static SystemCatalog BundledSystems()
    {
        using var stream = typeof(SystemCatalog).Assembly.GetManifestResourceStream("Couchbox.Games.systems.toml");
        if (stream is null)
        {
            return SystemCatalog.Parse("");
        }

        using var reader = new StreamReader(stream);
        return SystemCatalog.Parse(reader.ReadToEnd());
    }

    private static void TryMount(string share, bool guest)
    {
        try
        {
            Directory.CreateDirectory(ShareMount.MountPoint);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return;
        }

        var options = guest
            ? "guest,vers=3.0,ro,soft,retrans=1"
            : "credentials=" + CredentialsPath() + ",vers=3.0,ro,soft,retrans=1";
        try
        {
            using var process = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = "sudo",
                ArgumentList = { "-n", "mount", "-t", "cifs", share, ShareMount.MountPoint, "-o", options },
                UseShellExecute = false,
            });
            process?.WaitForExit(8000);
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
        }
    }

    private static void TryInstallShare()
    {
        var helper = "/usr/lib/couchbox/couchbox-share";
        if (!File.Exists(helper))
        {
            return;
        }

        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = "sudo",
                ArgumentList = { "-n", helper, "install" },
                UseShellExecute = false,
            })?.WaitForExit(20_000);
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
        }
    }

    private static bool ShareIsMounted()
    {
        try
        {
            return ShareMount.IsMounted(ShareMount.MountPoint, File.ReadAllText("/proc/self/mountinfo"));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static string MountsDirectory()
    {
        var path = Environment.GetEnvironmentVariable("COUCHBOX_MOUNTS");
        return string.IsNullOrWhiteSpace(path) ? "/var/lib/couchbox/mounts" : path;
    }

    private static string CredentialsPath()
    {
        var path = Environment.GetEnvironmentVariable("COUCHBOX_SHARE_CRED");
        return string.IsNullOrWhiteSpace(path) ? "/var/lib/couchbox/secrets/shares/games.cred" : path;
    }

    private static string ScraperPath()
    {
        var path = Environment.GetEnvironmentVariable("COUCHBOX_SCRAPER");
        return string.IsNullOrWhiteSpace(path) ? "/var/lib/couchbox/secrets/screenscraper" : path;
    }

    private static string PinPath()
    {
        var path = Environment.GetEnvironmentVariable("COUCHBOX_PIN");
        return string.IsNullOrWhiteSpace(path) ? "/var/lib/couchbox/pin" : path;
    }

    private static string ReadTrim(string path)
    {
        try
        {
            return File.Exists(path) ? File.ReadAllText(path).Trim() : "";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return "";
        }
    }

    private static string GamesDbPath()
    {
        var path = Environment.GetEnvironmentVariable("COUCHBOX_GAMES_DB");
        return string.IsNullOrWhiteSpace(path) ? "/var/lib/couchbox/games/library.db" : path;
    }

    private static string GamesDataRoot(string dbPath) =>
        Path.GetDirectoryName(dbPath) ?? "/var/lib/couchbox/games";

    public Task<string> BoardAsync() => Task.FromResult(BoardFile());

    public Task<string?> UsbInstallOfferAsync()
    {
        const string path = "/run/couchbox/usb-install";
        if (!File.Exists(path))
        {
            return Task.FromResult<string?>(null);
        }

        var disk = "";
        foreach (var line in File.ReadAllLines(path))
        {
            if (line.StartsWith("disk=", StringComparison.Ordinal))
            {
                disk = line["disk=".Length..].Trim();
            }
        }

        return Task.FromResult<string?>(disk.Length == 0 ? null : disk);
    }

    public Task<string> InstallUsbAsync()
    {
        try
        {
            using var process = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = "sudo",
                ArgumentList = { "-n", "/usr/lib/couchbox/couchbox-install-usb", "apply" },
                RedirectStandardError = true,
                UseShellExecute = false,
            });
            if (process is null)
            {
                return Task.FromResult("The installer did not start.");
            }

            var error = process.StandardError.ReadToEnd();
            process.WaitForExit();
            if (process.ExitCode != 0)
            {
                return Task.FromResult(string.IsNullOrWhiteSpace(error)
                    ? "The USB disk was not installed."
                    : error.Trim());
            }

            return Task.FromResult("");
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return Task.FromResult("The installer did not start.");
        }
    }

    private static string BoardFile()
    {
        const string path = "/etc/couchbox/board";
        if (!File.Exists(path))
        {
            return "";
        }

        return File.ReadAllText(path).Trim();
    }

    private static IEnumerable<string> CoreDirectories() =>
    [
        "/usr/lib/x86_64-linux-gnu/libretro",
        "/usr/lib/aarch64-linux-gnu/libretro",
        "/usr/lib/libretro",
    ];

    private static long Long(object body, string name)
    {
        var text = Text(body, name, "0");
        return long.TryParse(text, out var value) ? value : 0;
    }

    private static string Text(object body, string name, string fallback)
    {
        var json = JsonSerializer.Serialize(body);
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.String)
        {
            return fallback;
        }

        return value.GetString() ?? fallback;
    }
}
