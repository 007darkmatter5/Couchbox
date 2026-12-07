using System.Collections.Concurrent;
using Couchbox.Launcher.Network;

namespace Couchbox.Launcher.Folders;

/// <summary>
/// The privileged half of Settings, Network folders (it runs as root in <c>Couchbox.Launcher --mountd</c>).
/// Verbs: list, test, add, remove, status. Every input is checked again here. The password is read
/// only from an add or test request, written only to a 0600 file, and never logged or sent back.
/// </summary>
public sealed class FolderCore
{
    public static readonly TimeSpan TestLimit = TimeSpan.FromSeconds(10);
    public static readonly TimeSpan ConnectLimit = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan CheckLimit = TimeSpan.FromSeconds(8);

    private readonly IFolderSystem _sys;
    private readonly FolderPaths _paths;
    private readonly FolderStore _store;
    private readonly TimeProvider _time;
    private readonly Action<string> _log;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly SemaphoreSlim _testGate = new(1, 1);
    private readonly SemaphoreSlim _statusGate = new(1, 1);
    private readonly ConcurrentDictionary<string, string> _login = new(); // folder id -> FolderCodes.WrongPassword or FolderCodes.AccessDenied
    private readonly ConcurrentDictionary<string, FolderStatusFile.Entry> _states = new();
    private readonly ICommandRunner _runner;
    private readonly ILanScanner _scanner;
    private readonly SemaphoreSlim _sharesGate = new(1, 1);
    private readonly object _scanLock = new();
    private Scan? _scan;

    public FolderCore(
        IFolderSystem sys,
        FolderPaths paths,
        TimeProvider? time = null,
        Action<string>? log = null,
        ICommandRunner? runner = null,
        ILanScanner? scanner = null)
    {
        _runner = runner ?? new ProcessRunner();
        _scanner = scanner ?? new LanScanner();
        _sys = sys;
        _paths = paths;
        _store = new FolderStore(paths);
        _time = time ?? TimeProvider.System;
        _log = log ?? (line => Console.Error.WriteLine(line));
    }

    // ---- boot ---------------------------------------------------------------------------

    /// <summary>
    /// couchbox-mounts-apply: write the units for every saved folder and start their automounts.
    /// Nothing here touches the network, so a NAS that is off cannot slow the boot.
    /// </summary>
    public async Task ApplyAtBootAsync(CancellationToken ct = default)
    {
        _store.EnsureDirectories();
        Directory.CreateDirectory(_paths.RunDir);
        var folders = _store.Load();
        foreach (var e in folders)
        {
            _store.EnsureMountPoint(e.Id);
        }

        _store.WriteUnits(folders);
        await _sys.SystemctlAsync(["daemon-reload"], TimeSpan.FromSeconds(30), ct);
        foreach (var e in folders)
        {
            await StartAutomountAsync(e.Id, ct);
        }

        // Keep what the running helper already knows (its first look may have finished before this ran). Only a
        // folder with no known state is "Checking"; the caller then asks the helper for a new look at once.
        var known = FolderStatusFile.Read(_paths);
        foreach (var e in folders)
        {
            _states[e.Id] = known.TryGetValue(e.Id, out var previous)
                ? previous
                : new FolderStatusFile.Entry(FolderState.Checking, _time.GetUtcNow());
        }

        WriteStatus(folders);
    }

    private Task StartAutomountAsync(string id, CancellationToken ct) =>
        _sys.SystemctlAsync(
            ["start", "--no-block", FolderUnits.UnitName(_paths.MountPoint(id), "automount")],
            TimeSpan.FromSeconds(15),
            ct);

    // ---- list and status ----------------------------------------------------------------

    /// <summary>The saved folders with the last known state, read from status.json. Never touches a mount point.</summary>
    public FolderResult List()
    {
        var folders = _store.Load();
        var states = FolderStatusFile.Read(_paths);
        var items = folders.Select(e =>
        {
            states.TryGetValue(e.Id, out var s);
            return new FolderItem(
                e.Id,
                e.Name,
                e.Type,
                e.Access,
                e.UsedFor,
                s?.State ?? FolderState.Checking,
                s?.CheckedAt,
                _store.HasSignIn(e.Id));
        }).ToArray();
        return new FolderResult(true, FolderCodes.Ok, Items: items);
    }

    /// <summary>Look again now (within a few seconds), then answer like list.</summary>
    public async Task<FolderResult> StatusAsync(CancellationToken ct = default)
    {
        await RefreshStatusAsync(ct);
        return List();
    }

    public async Task RunStatusLoopAsync(TimeSpan every, CancellationToken stop)
    {
        using var timer = new PeriodicTimer(every);
        try
        {
            do
            {
                try
                {
                    await RefreshStatusAsync(stop);
                }
                catch (Exception e) when (e is not OperationCanceledException)
                {
                    _log($"couchbox-mounts: status check failed: {e.GetType().Name}");
                }
            }
            while (await timer.WaitForNextTickAsync(stop));
        }
        catch (OperationCanceledException)
        {
        }
    }

    private int _refreshQueued;

    /// <summary>
    /// "refresh": look at every folder again now and answer at once. Asking while one is already waiting its turn
    /// joins it, so a burst of requests costs one look.
    /// </summary>
    public FolderResult RequestRefresh()
    {
        if (Interlocked.Exchange(ref _refreshQueued, 1) == 0)
        {
            Spawn(() => RefreshStatusAsync(CancellationToken.None, fromRequest: true));
        }

        return FolderResult.Success();
    }

    public async Task RefreshStatusAsync(CancellationToken ct = default, bool fromRequest = false)
    {
        await _statusGate.WaitAsync(ct);
        try
        {
            if (fromRequest)
            {
                // Anything asked from here on needs a look of its own: this one has not read the folders yet.
                Volatile.Write(ref _refreshQueued, 0);
            }

            var folders = _store.Load();
            var checks = folders.Select(e => CheckWithLimitAsync(e, ct)).ToArray();
            var results = await Task.WhenAll(checks);
            var now = _time.GetUtcNow();
            for (var i = 0; i < folders.Count; i++)
            {
                _states[folders[i].Id] = new FolderStatusFile.Entry(results[i], now);
            }

            WriteStatus(folders);
        }
        finally
        {
            _statusGate.Release();
        }
    }

    private void WriteStatus(IReadOnlyList<FolderEntry> folders)
    {
        var map = new Dictionary<string, FolderStatusFile.Entry>();
        foreach (var e in folders)
        {
            map[e.Id] = _states.GetValueOrDefault(e.Id) ?? new FolderStatusFile.Entry(FolderState.Checking, _time.GetUtcNow());
        }

        try
        {
            FolderStatusFile.Write(_paths, map);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            _log("couchbox-mounts: could not write the status file");
        }
    }

    private async Task<FolderState> CheckWithLimitAsync(FolderEntry entry, CancellationToken ct)
    {
        var task = Task.Run(() => CheckAsync(entry, ct), ct);
        var done = await Task.WhenAny(task, Task.Delay(CheckLimit, ct));
        if (done != task)
        {
            return FolderState.Offline;
        }

        try
        {
            return await task;
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            return FolderState.Offline;
        }
    }

    /// <summary>A short connect, then a cheap look if it is mounted. Nothing here can wait on the NAS for long.</summary>
    private async Task<FolderState> CheckAsync(FolderEntry e, CancellationToken ct)
    {
        var port = e.Type == FolderTypes.Smb ? 445 : 2049;
        if (!await _sys.TcpConnectAsync(e.Server, port, ConnectLimit, ct))
        {
            return FolderState.Offline;
        }

        var mountPoint = _paths.MountPoint(e.Id);
        if (_sys.IsMounted(mountPoint))
        {
            if (await _sys.StatAsync(mountPoint, ConnectLimit, ct))
            {
                _login.TryRemove(e.Id, out _);
                return FolderState.Online;
            }

            return FolderState.Offline;
        }

        if (e.Type == FolderTypes.Smb)
        {
            var text = await _sys.FailureTextAsync(FolderUnits.UnitName(mountPoint, "mount"), ct);
            if (text.Length > 0)
            {
                if (FolderErrors.LooksLikeLoginError(text))
                {
                    _login[e.Id] = FolderCodes.WrongPassword;
                }
                else if (FolderErrors.LooksLikeAccessDenied(text))
                {
                    _login[e.Id] = FolderCodes.AccessDenied;
                }
                else if (!_login.ContainsKey(e.Id))
                {
                    return FolderState.Offline;
                }
            }
        }

        return _login.TryGetValue(e.Id, out var why)
            ? (why == FolderCodes.AccessDenied ? FolderState.AccessDenied : FolderState.WrongPassword)
            : FolderState.Online;
    }

    // ---- test ---------------------------------------------------------------------------

    /// <summary>Test a saved folder (by id) or a folder not saved yet (all the fields, and the password).</summary>
    public async Task<FolderResult> TestAsync(FolderRequest request, CancellationToken ct = default)
    {
        FolderEntry candidate;
        string? savedCred = null;
        string? savedId = null;
        if (!string.IsNullOrEmpty(request.Id))
        {
            savedId = request.Id;
            var found = FolderValidator.ValidId(request.Id) ? _store.Load().FirstOrDefault(e => e.Id == request.Id) : null;
            if (found is null)
            {
                return FolderResult.Fail(FolderCodes.Invalid, "That folder isn't in the list.");
            }

            candidate = found;
            if (found.Type == FolderTypes.Smb)
            {
                savedCred = _paths.CredFile(found.Id);
            }
        }
        else
        {
            var errors = FolderValidator.CheckForTest(request);
            if (errors.Count > 0)
            {
                return FolderResult.Fail(FolderCodes.Invalid, errors.Values.First(), errors);
            }

            candidate = new FolderEntry(
                "test",
                request.Name ?? "test",
                request.Type!,
                FolderValidator.Server(request.Server),
                FolderValidator.Folder(request.Type, request.Folder),
                FolderAccess.ReadOnly,
                null,
                _time.GetUtcNow(),
                request.Version);
        }

        await _testGate.WaitAsync(ct);
        try
        {
            var outcome = await RunTestAsync(candidate, savedCred, request.User, request.Password, ct);
            if (savedId is not null)
            {
                await NoteSavedTestAsync(candidate, outcome, ct);
            }

            return outcome.Code == FolderCodes.Ok
                ? new FolderResult(true, FolderCodes.Ok, FolderSentences.Connected(outcome.Folders), outcome.Folders, null, outcome.Version)
                : FolderResult.Fail(outcome.Code, FolderSentences.For(outcome.Code));
        }
        finally
        {
            _testGate.Release();
        }
    }

    private sealed record Outcome(string Code, int Folders, string? Version);

    /// <summary>A real, short mount to a scratch spot under /run. Never the saved mount point. Ten seconds in all.</summary>
    private async Task<Outcome> RunTestAsync(FolderEntry e, string? savedCred, string? user, string? password, CancellationToken ct)
    {
        string? scratch = null;
        string? tempCred = null;
        try
        {
            Directory.CreateDirectory(_paths.RunDir);
            PrivateDirectory(_paths.ScratchDir);
            scratch = Path.Combine(_paths.ScratchDir, "t-" + Guid.NewGuid().ToString("N")[..12]);
            PrivateDirectory(scratch);
            var target = Path.Combine(scratch, "mnt");
            Directory.CreateDirectory(target);

            var cred = savedCred;
            if (e.Type == FolderTypes.Smb && cred is null)
            {
                tempCred = Path.Combine(scratch, "cred");
                WriteSecretFile(tempCred, FolderUnits.CredFileText(user ?? string.Empty, password ?? string.Empty));
                cred = tempCred;
            }

            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(TestLimit);
            var started = _time.GetTimestamp();
            var version = e.Version ?? FolderUnits.DefaultVersion(e.Type);
            var code = FolderCodes.Failed;
            while (true)
            {
                var left = TestLimit - _time.GetElapsedTime(started);
                if (left <= TimeSpan.FromMilliseconds(200))
                {
                    code = FolderCodes.Timeout;
                    break;
                }

                // A test always asks for the gentlest kind of mount: read only, never waiting for ever.
                var options = FolderUnits.Options(e.Type, FolderAccess.ReadOnly, version, cred);
                var result = await _sys.MountAsync(
                    FolderUnits.FsType(e.Type, version), FolderUnits.Source(e), target, options, left, limit.Token);
                if (result.ExitCode == 0)
                {
                    var count = await _sys.CountEntriesAsync(target, TimeSpan.FromSeconds(3), limit.Token);
                    await UnmountQuietlyAsync(target);
                    if (count is null)
                    {
                        code = FolderCodes.Timeout;
                        break;
                    }

                    return new Outcome(FolderCodes.Ok, count.Value, version);
                }

                code = FolderErrors.Classify(e.Type, result);
                if (e.Type == FolderTypes.Smb && code == FolderCodes.WrongPassword
                    && !(result.Error + result.Output).Contains("status_", StringComparison.OrdinalIgnoreCase))
                {
                    // A bare "Permission denied": the kernel log may say which SMB status the server really sent.
                    var kernel = await _sys.KernelStatusTextAsync(30, limit.Token);
                    if (kernel.Length > 0)
                    {
                        code = FolderErrors.Classify(e.Type, result.Error + "\n" + result.Output + "\n" + kernel);
                    }
                }

                if (FolderErrors.IsVersionProblem(code) && FolderUnits.Fallback(e.Type, version) is { } next)
                {
                    version = next;
                    continue;
                }

                // NFS: version 4 can fail for reasons only version 3 gets past (a server with no v4).
                if (e.Type == FolderTypes.Nfs && version == "4"
                    && code is FolderCodes.NoFolder or FolderCodes.Failed)
                {
                    version = "3";
                    continue;
                }

                break;
            }

            return new Outcome(code, 0, null);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return new Outcome(FolderCodes.Timeout, 0, null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _log($"couchbox-mounts: test could not start: {ex.GetType().Name}");
            return new Outcome(FolderCodes.Failed, 0, null);
        }
        finally
        {
            if (tempCred is not null)
            {
                try
                {
                    File.Delete(tempCred);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                }
            }

            if (scratch is not null)
            {
                try
                {
                    // Not recursive: if the unmount did not take, nothing on the server is walked into.
                    Directory.Delete(Path.Combine(scratch, "mnt"), false);
                    Directory.Delete(scratch, false);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                }
            }
        }
    }

    private async Task UnmountQuietlyAsync(string target)
    {
        try
        {
            await _sys.UnmountAsync(target, CancellationToken.None);
        }
        catch (Exception e) when (e is IOException or InvalidOperationException)
        {
        }
    }

    /// <summary>A test of a saved folder: remember a login failure, and the version that worked.</summary>
    private async Task NoteSavedTestAsync(FolderEntry saved, Outcome outcome, CancellationToken ct)
    {
        if (outcome.Code is FolderCodes.WrongPassword or FolderCodes.AccessDenied)
        {
            _login[saved.Id] = outcome.Code;
        }
        else if (outcome.Code == FolderCodes.Ok)
        {
            _login.TryRemove(saved.Id, out _);
        }

        if (outcome.Code == FolderCodes.Ok && outcome.Version is { } v && v != saved.Version)
        {
            await _gate.WaitAsync(ct);
            try
            {
                var all = _store.Load();
                var index = all.FindIndex(x => x.Id == saved.Id);
                if (index >= 0)
                {
                    all[index] = all[index] with { Version = v };
                    _store.Save(all);
                    _store.WriteUnits(all);
                    await _sys.SystemctlAsync(["daemon-reload"], TimeSpan.FromSeconds(30), ct);
                }
            }
            finally
            {
                _gate.Release();
            }
        }

        Spawn(() => RefreshStatusAsync(CancellationToken.None));
    }

    /// <summary>The last thing started in the background (a first check, a refresh). Tests wait for it.</summary>
    public Task Background { get; private set; } = Task.CompletedTask;

    /// <summary>Wait until nothing is running in the background, including what that work started.</summary>
    public async Task SettleAsync()
    {
        Task seen;
        do
        {
            seen = Background;
            await seen;
        }
        while (!ReferenceEquals(seen, Background));
    }

    private void Spawn(Func<Task> work)
    {
        var started = Task.Run(async () =>
        {
            try
            {
                await work();
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                _log($"couchbox-mounts: background check failed: {e.GetType().Name}");
            }
        });
        lock (_states)
        {
            Background = Task.WhenAll(Background, started);
        }
    }

    // ---- add ----------------------------------------------------------------------------

    public async Task<FolderResult> AddAsync(FolderRequest request, CancellationToken ct = default)
    {
        var errors = FolderValidator.CheckAll(request);
        if (errors.Count > 0)
        {
            return FolderResult.Fail(FolderCodes.Invalid, errors.Values.First(), errors);
        }

        await _gate.WaitAsync(ct);
        try
        {
            _store.EnsureDirectories();
            var all = _store.Load();
            if (all.Count >= FolderValidator.MaxFolders)
            {
                return FolderResult.Fail(FolderCodes.Invalid, "That's the most folders this box can keep. Remove one first.");
            }

            var type = request.Type!;
            var id = FolderValidator.Slug(request.Name!, all.Select(a => a.Id).ToList());
            var entry = new FolderEntry(
                id,
                request.Name!.Trim(),
                type,
                FolderValidator.Server(request.Server),
                FolderValidator.Folder(type, request.Folder),
                request.Access ?? FolderAccess.ReadOnly,
                string.IsNullOrWhiteSpace(request.UsedFor) ? null : request.UsedFor.Trim(),
                _time.GetUtcNow(),
                request.Version ?? FolderUnits.DefaultVersion(type));

            try
            {
                if (type == FolderTypes.Smb)
                {
                    _store.WriteCred(id, request.User!, request.Password!);
                }

                all.Add(entry);
                _store.Save(all);
                _store.EnsureMountPoint(id);
                _store.WriteUnits(all);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                _store.DeleteCred(id);
                _log($"couchbox-mounts: add failed: {e.GetType().Name}");
                return FolderResult.Fail(FolderCodes.Failed, "Couldn't save that folder.");
            }

            await _sys.SystemctlAsync(["daemon-reload"], TimeSpan.FromSeconds(30), ct);
            await StartAutomountAsync(id, ct);
            _states[id] = new FolderStatusFile.Entry(FolderState.Checking, _time.GetUtcNow());
            WriteStatus(all);

            // A first real look, so a wrong password shows up on the card without anyone pressing Test.
            Spawn(() => TestAsync(new FolderRequest("test", Id: id), CancellationToken.None));
            return new FolderResult(true, FolderCodes.Ok, Id: id);
        }
        finally
        {
            _gate.Release();
        }
    }

    // ---- find on my network ---------------------------------------------------------------

    /// <summary>How long the three kinds of search listen. Hosts are then checked for port 445 and named.</summary>
    public static readonly TimeSpan ScanWindow = TimeSpan.FromSeconds(4);

    private static readonly TimeSpan PortLimit = TimeSpan.FromSeconds(1.5);
    private static readonly TimeSpan ScanCap = TimeSpan.FromSeconds(12);
    private static readonly TimeSpan ShareLimit = TimeSpan.FromSeconds(15);

    private sealed class Scan
    {
        public readonly object Gate = new();
        public readonly Dictionary<string, DiscoveredServer> Hosts = [];
        public volatile bool Done;
        public Task Task = Task.CompletedTask;
    }

    /// <summary>The search that is running or ran last. Tests wait for it.</summary>
    public Task DiscoverTask => _scan?.Task ?? Task.CompletedTask;

    /// <summary>
    /// Start a search and return at once; "discoverResult" answers with what it has so far. Asking again
    /// while one is running joins it, so the 2-second polls of the page never wait for it.
    /// </summary>
    public FolderResult StartDiscover()
    {
        lock (_scanLock)
        {
            if (_scan is { Done: false })
            {
                return FolderResult.Success();
            }

            var scan = new Scan();
            _scan = scan;
            scan.Task = Task.Run(async () =>
            {
                try
                {
                    using var cap = new CancellationTokenSource(ScanCap);
                    await _scanner.ScanAsync(
                        ScanWindow,
                        (host, port, token) => _sys.TcpConnectAsync(host, port, PortLimit, token),
                        server =>
                        {
                            lock (scan.Gate)
                            {
                                scan.Hosts[server.Address] = server;
                            }
                        },
                        cap.Token);
                }
                catch (Exception e) when (e is not OperationCanceledException)
                {
                    _log($"couchbox-mounts: search failed: {e.GetType().Name}");
                }
                catch (OperationCanceledException)
                {
                }
                finally
                {
                    scan.Done = true;
                }
            });
            return FolderResult.Success();
        }
    }

    /// <summary>The servers found so far (sorted by name) and whether the search has finished.</summary>
    public FolderResult DiscoverResult()
    {
        Scan? scan;
        lock (_scanLock)
        {
            scan = _scan;
        }

        if (scan is null)
        {
            return new FolderResult(true, FolderCodes.Ok, Servers: [], Done: true);
        }

        var done = scan.Done;
        DiscoveredServer[] hosts;
        lock (scan.Gate)
        {
            hosts = scan.Hosts.Values
                .OrderBy(h => h.Name, StringComparer.OrdinalIgnoreCase)
                .ThenBy(h => h.Address, StringComparer.Ordinal)
                .ToArray();
        }

        return new FolderResult(true, FolderCodes.Ok, Servers: hosts, Done: done);
    }

    /// <summary>
    /// The folders one server shares, from smbclient. Without a user name it asks as a guest. The
    /// password goes into a 0600 file in the private scratch directory (smbclient -A), is never on a
    /// command line or in the log, and the file is gone as soon as smbclient has finished.
    /// </summary>
    public async Task<FolderResult> SharesAsync(FolderRequest request, CancellationToken ct = default)
    {
        if (CheckSignIn(request) is { } bad)
        {
            return bad;
        }

        var host = request.Server!;
        var (user, password, signedIn) = SignInOf(request);
        var result = await RunSmbClientAsync(user, password, signedIn, auth => SmbShares.Arguments(host, auth), "shares", ct);
        if (result is null)
        {
            return FolderResult.Fail(FolderCodes.Failed, FolderSentences.NoShares);
        }

        switch (SmbShares.Classify(result, signedIn))
        {
            case ShareOutcome.Listed:
                var shares = SmbShares.Parse(result.Output);
                return shares.Length > 0
                    ? new FolderResult(true, FolderCodes.Ok, Shares: shares)
                    : FolderResult.Fail(FolderCodes.Failed, FolderSentences.NoShares);
            case ShareOutcome.AccessDenied:
                return FolderResult.Fail(FolderCodes.AccessDenied, FolderSentences.AccessDenied);
            case ShareOutcome.SignInNeeded:
                return FolderResult.Fail(
                    FolderCodes.WrongPassword,
                    signedIn ? FolderSentences.SignInFailed : "This server needs a user name and password.");
            default:
                return FolderResult.Fail(FolderCodes.NotFound, FolderSentences.NoShares);
        }
    }

    /// <summary>
    /// "browse": the folders inside one share, at Path below it (empty for the top). Same sign-in handling,
    /// auth file and time limit as "shares". Only folders come back; a long list is cut and says so.
    /// </summary>
    public async Task<FolderResult> BrowseAsync(FolderRequest request, CancellationToken ct = default)
    {
        if (CheckSignIn(request) is { } bad)
        {
            return bad;
        }

        if (!SmbBrowse.TryParse(request.Share, request.Path, out var below))
        {
            return FolderResult.Fail(FolderCodes.Invalid, SmbBrowse.BadPathText);
        }

        var host = request.Server!;
        var share = request.Share!;
        var (user, password, signedIn) = SignInOf(request);
        var result = await RunSmbClientAsync(user, password, signedIn, auth => SmbBrowse.Arguments(host, share, below, auth), "browse", ct);
        if (result is null)
        {
            return FolderResult.Fail(FolderCodes.Failed, SmbBrowse.FailedText);
        }

        var outcome = SmbBrowse.Classify(result, signedIn);
        return outcome.Kind switch
        {
            BrowseKind.Listed => new FolderResult(
                true, FolderCodes.Ok, outcome.Dirs.Length == 0 ? SmbBrowse.EmptyText : null, Dirs: outcome.Dirs, More: outcome.More),
            BrowseKind.NotAllowed => FolderResult.Fail(FolderCodes.WrongPassword, SmbBrowse.NotAllowedText),
            BrowseKind.AccessDenied => FolderResult.Fail(FolderCodes.AccessDenied, SmbBrowse.AccessDeniedText),
            BrowseKind.NotFound => FolderResult.Fail(FolderCodes.NoFolder, SmbBrowse.NotFoundText),
            BrowseKind.TimedOut => FolderResult.Fail(FolderCodes.Timeout, FolderSentences.Timeout),
            _ => FolderResult.Fail(FolderCodes.Failed, SmbBrowse.FailedText),
        };
    }

    private static FolderResult? CheckSignIn(FolderRequest request)
    {
        if (!SmbHost.Valid(request.Server))
        {
            return FolderResult.Fail(FolderCodes.Invalid, "That doesn't look like a server name or address.");
        }

        var (user, password, signedIn) = SignInOf(request);
        return signedIn && (FolderValidator.CheckUser(user) ?? FolderValidator.CheckPassword(password)) is { } problem
            ? FolderResult.Fail(FolderCodes.Invalid, problem)
            : null;
    }

    private static (string User, string Password, bool SignedIn) SignInOf(FolderRequest request)
    {
        var user = request.User ?? string.Empty;
        var password = request.Password ?? string.Empty;
        return (user, password, user.Length > 0 && !(user == "guest" && password.Length == 0));
    }

    /// <summary>
    /// One smbclient run, one at a time. The password goes into a 0600 file in the private scratch directory
    /// (smbclient -A), is never on a command line or in the log, and the file is gone as soon as smbclient has finished.
    /// Null when it could not even start.
    /// </summary>
    private async Task<CommandResult?> RunSmbClientAsync(
        string user, string password, bool signedIn, Func<string?, string[]> arguments, string what, CancellationToken ct)
    {
        await _sharesGate.WaitAsync(ct);
        string? authFile = null;
        try
        {
            if (signedIn)
            {
                Directory.CreateDirectory(_paths.RunDir);
                PrivateDirectory(_paths.ScratchDir);
                authFile = Path.Combine(_paths.ScratchDir, "s-" + Guid.NewGuid().ToString("N")[..12] + ".auth");
                WriteSecretFile(authFile, SmbShares.AuthFileText(user, password));
            }

            return await _runner.RunAsync(SmbShares.SmbClient, arguments(authFile), ShareLimit, ct);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            _log($"couchbox-mounts: {what} could not start: {e.GetType().Name}");
            return null;
        }
        finally
        {
            if (authFile is not null)
            {
                try
                {
                    File.Delete(authFile);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                }
            }

            _sharesGate.Release();
        }
    }

    // ---- change access ------------------------------------------------------------------

    /// <summary>
    /// "setAccess": a saved folder becomes read only or can change files. Its record and mount unit are written
    /// again, the old mount is let go, and the automount mounts it again with the new options the next time it is
    /// opened. The saved sign-in is not touched, and nothing on the server is.
    /// </summary>
    public async Task<FolderResult> SetAccessAsync(string? id, string? access, CancellationToken ct = default)
    {
        if (!FolderValidator.ValidId(id) || !FolderAccess.Valid(access))
        {
            return FolderResult.Fail(FolderCodes.Invalid, "That folder isn't in the list.");
        }

        await _gate.WaitAsync(ct);
        try
        {
            var all = _store.Load();
            var index = all.FindIndex(e => e.Id == id);
            if (index < 0)
            {
                return FolderResult.Fail(FolderCodes.Invalid, "That folder isn't in the list.");
            }

            if (all[index].Access == access)
            {
                return FolderResult.Success();
            }

            all[index] = all[index] with { Access = access! };
            _store.Save(all);
            _store.WriteUnits(all);
            var mountPoint = _paths.MountPoint(id!);
            await _sys.SystemctlAsync(["daemon-reload"], TimeSpan.FromSeconds(30), ct);
            await _sys.SystemctlAsync(["stop", FolderUnits.UnitName(mountPoint, "mount")], TimeSpan.FromSeconds(20), ct);
            if (_sys.IsMounted(mountPoint))
            {
                await _sys.UnmountAsync(mountPoint, ct);
            }

            await StartAutomountAsync(id!, ct);
            _states[id!] = new FolderStatusFile.Entry(FolderState.Checking, _time.GetUtcNow());
            WriteStatus(all);
            RequestRefresh();
            return FolderResult.Success();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            _log($"couchbox-mounts: set access failed: {e.GetType().Name}");
            return FolderResult.Fail(FolderCodes.Failed, "Couldn't change that folder.");
        }
        finally
        {
            _gate.Release();
        }
    }

    // ---- remove -------------------------------------------------------------------------

    /// <summary>Stops and unmounts, deletes the units, the sign-in file and the empty mount point. Never touches the server.</summary>
    public async Task<FolderResult> RemoveAsync(string? id, CancellationToken ct = default)
    {
        if (!FolderValidator.ValidId(id))
        {
            return FolderResult.Fail(FolderCodes.Invalid, "That folder isn't in the list.");
        }

        await _gate.WaitAsync(ct);
        try
        {
            var all = _store.Load();
            if (all.All(e => e.Id != id))
            {
                return FolderResult.Fail(FolderCodes.Invalid, "That folder isn't in the list.");
            }

            var mountPoint = _paths.MountPoint(id!);
            await _sys.SystemctlAsync(
                [
                    "stop",
                    FolderUnits.UnitName(mountPoint, "automount"),
                    FolderUnits.UnitName(mountPoint, "mount"),
                ],
                TimeSpan.FromSeconds(20),
                ct);
            if (_sys.IsMounted(mountPoint))
            {
                await _sys.UnmountAsync(mountPoint, ct);
            }

            all.RemoveAll(e => e.Id == id);
            _store.Save(all);
            _store.DeleteUnits(id!);
            _store.DeleteCred(id!);
            _store.RemoveMountPoint(id!);
            await _sys.SystemctlAsync(["daemon-reload"], TimeSpan.FromSeconds(30), ct);
            _states.TryRemove(id!, out _);
            _login.TryRemove(id!, out _);
            WriteStatus(all);
            return FolderResult.Success();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            _log($"couchbox-mounts: remove failed: {e.GetType().Name}");
            return FolderResult.Fail(FolderCodes.Failed, "Couldn't remove that folder.");
        }
        finally
        {
            _gate.Release();
        }
    }

    // ---- files --------------------------------------------------------------------------

    private static void PrivateDirectory(string path)
    {
        Directory.CreateDirectory(path);
        File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }

    private static void WriteSecretFile(string path, string text)
    {
        var options = new FileStreamOptions
        {
            Mode = FileMode.CreateNew,
            Access = FileAccess.Write,
            UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite,
        };
        using var stream = new FileStream(path, options);
        using var writer = new StreamWriter(stream);
        writer.Write(text);
    }
}
