using Couchbox.Launcher.Apps;
using Couchbox.Launcher.Folders;
using Xunit;

namespace Couchbox.Tests;

/// <summary>
/// Just after the box starts the Games folder can be offline for a few seconds (the network is not up yet, and the helper's
/// first look said so). Retro Games waits and looks again instead of showing "offline" at once.
/// </summary>
public class GamesBootMountRaceTests : GamesScreenBase
{
    private static readonly TimeSpan[] Quick = [TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(3)];

    private static FolderItem WithState(FolderState state) =>
        new("games", "games", FolderTypes.Smb, FolderAccess.ReadOnly, "ROMs", state, null, true);

    private (MockFolderClient Client, GameLibrary Library, List<TimeSpan> Waits) Build(FolderState first, int upAfterWaits)
    {
        var client = new MockFolderClient(WithState(first));
        var waits = new List<TimeSpan>();
        var library = new GameLibrary(
            client,
            new FolderPaths { SharesDir = Path.Combine(Tmp.FullName, "shares") },
            Games,
            () => TestCatalog.Build().Find("games")!.GameSystems,
            log: _ => { })
        {
            RetryDelays = Quick,
            Wait = (delay, ct) =>
            {
                ct.ThrowIfCancellationRequested();
                waits.Add(delay);
                if (waits.Count == upAfterWaits)
                {
                    client.SetState("games", FolderState.Online);
                }

                return Task.CompletedTask;
            },
        };
        return (client, library, waits);
    }

    [Fact]
    public async Task A_folder_that_comes_online_during_the_wait_loads_without_ever_saying_offline()
    {
        FourGames();
        var (_, library, waits) = Build(FolderState.Offline, upAfterWaits: 2);
        var vm = new GamesViewModel(library, Player);
        var seen = new List<(bool Scanning, bool Connecting, string? Empty)>();
        vm.Changed += () => seen.Add((vm.Scanning, vm.Connecting, vm.EmptyMessage));

        await vm.ScanAsync();

        Assert.Equal(2, waits.Count);
        Assert.Equal(LibraryState.Found, vm.State);
        Assert.Equal(4, vm.Games.Count);
        Assert.False(vm.Connecting);
        Assert.Contains(seen, s => s.Scanning && s.Connecting);
        Assert.DoesNotContain(seen, s => s.Empty == GamesViewModel.OfflineText);
        Assert.Equal("Connecting to your Games folder…", GamesViewModel.ConnectingText);
    }

    [Fact]
    public async Task The_page_says_connecting_while_it_waits()
    {
        FourGames();
        var gate = new TaskCompletionSource();
        var reached = new TaskCompletionSource();
        var slow = new GameLibrary(new MockFolderClient(WithState(FolderState.Offline)), new FolderPaths { SharesDir = Path.Combine(Tmp.FullName, "shares") }, Games,
            () => TestCatalog.Build().Find("games")!.GameSystems, log: _ => { })
        {
            RetryDelays = Quick,
            Wait = async (_, ct) =>
            {
                reached.TrySetResult();
                await gate.Task.WaitAsync(ct);
            },
        };
        var vm = new GamesViewModel(slow, Player);
        var work = vm.ScanAsync();
        await reached.Task;

        Assert.True(vm.Scanning);
        Assert.True(vm.Connecting);
        Assert.Equal(GamesViewModel.ConnectingText, vm.ScanningLine);
        Assert.Null(vm.EmptyMessage);

        vm.CancelScan();
        await work;
        Assert.False(vm.Connecting);
    }

    [Fact]
    public async Task A_folder_that_never_answers_says_offline_only_after_every_try()
    {
        FourGames();
        var (_, library, waits) = Build(FolderState.Offline, upAfterWaits: 99);
        var vm = new GamesViewModel(library, Player);
        var seen = new List<string?>();
        vm.Changed += () => seen.Add(vm.Scanning ? null : vm.EmptyMessage);

        await vm.ScanAsync();

        Assert.Equal(Quick, waits);
        Assert.Equal(LibraryState.Offline, vm.State);
        Assert.Equal(GamesViewModel.OfflineText, vm.EmptyMessage);
        Assert.False(vm.Scanning);
        Assert.False(vm.Connecting);
        // Only the last change shows the offline line.
        Assert.Single(seen, GamesViewModel.OfflineText);
        Assert.Equal(GamesViewModel.OfflineText, seen[^1]);
    }

    [Fact]
    public async Task A_folder_that_is_online_at_once_does_not_wait()
    {
        FourGames();
        var (_, library, waits) = Build(FolderState.Online, upAfterWaits: 99);
        var vm = new GamesViewModel(library, Player);
        await vm.ScanAsync();

        Assert.Empty(waits);
        Assert.Equal(4, vm.Games.Count);
    }

    [Fact]
    public async Task No_Games_folder_added_does_not_wait()
    {
        var waits = 0;
        var library = new GameLibrary(new MockFolderClient(), new FolderPaths { SharesDir = Path.Combine(Tmp.FullName, "shares") }, Games,
            () => TestCatalog.Build().Find("games")!.GameSystems, log: _ => { })
        {
            Wait = (_, _) =>
            {
                waits++;
                return Task.CompletedTask;
            },
        };
        var result = await library.ScanWhenReadyAsync();
        Assert.Equal(LibraryState.NoFolder, result.State);
        Assert.Equal(0, waits);
    }

    [Fact]
    public async Task Leaving_during_the_wait_stops_at_once_and_shows_nothing_stale()
    {
        FourGames();
        var inWait = new TaskCompletionSource();
        var client = new MockFolderClient(WithState(FolderState.Offline));
        var library = new GameLibrary(client, new FolderPaths { SharesDir = Path.Combine(Tmp.FullName, "shares") }, Games,
            () => TestCatalog.Build().Find("games")!.GameSystems, log: _ => { })
        {
            // A real, long wait: only cancelling can end it in time.
            RetryDelays = [TimeSpan.FromMinutes(5)],
            RetryWindow = TimeSpan.FromMinutes(10),
        };
        var vm = new GamesViewModel(library, Player);
        var changes = 0;
        vm.Changed += () =>
        {
            changes++;
            if (vm.Connecting)
            {
                inWait.TrySetResult();
            }
        };

        var work = vm.ScanAsync();
        await inWait.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var before = changes;
        var started = DateTime.UtcNow;
        vm.CancelScan();
        await work.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.True(DateTime.UtcNow - started < TimeSpan.FromSeconds(2));
        Assert.Equal(before, changes); // no late update after leaving
        Assert.False(vm.Connecting);
        Assert.Empty(vm.Games);
    }

    [Fact]
    public async Task The_library_stops_with_a_cancel_and_not_with_an_answer()
    {
        var (_, library, _) = Build(FolderState.Offline, upAfterWaits: 99);
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => library.ScanWhenReadyAsync(null, cts.Token));
    }

    [Fact]
    public async Task Each_retry_asks_the_helper_for_a_fresh_look()
    {
        FourGames();
        var refreshes = 0;
        var inner = new MockFolderClient(WithState(FolderState.Offline));
        var client = new CountingClient(inner, () => refreshes++);
        var library = new GameLibrary(client, new FolderPaths { SharesDir = Path.Combine(Tmp.FullName, "shares") }, Games,
            () => TestCatalog.Build().Find("games")!.GameSystems, log: _ => { })
        {
            RetryDelays = Quick,
            Wait = (_, _) => Task.CompletedTask,
        };
        await library.ScanWhenReadyAsync();
        Assert.Equal(Quick.Length, refreshes);
    }

    [Fact]
    public async Task A_Couchbox_whose_folder_client_has_no_refresh_still_gets_the_waits_and_the_answer()
    {
        FourGames();
        var inner = new MockFolderClient(WithState(FolderState.Offline));
        var client = new CountingClient(inner, () => throw new MissingMethodException("IFolderClient.RefreshAsync"));
        var library = new GameLibrary(client, new FolderPaths { SharesDir = Path.Combine(Tmp.FullName, "shares") }, Games,
            () => TestCatalog.Build().Find("games")!.GameSystems, log: _ => { })
        {
            RetryDelays = Quick,
            Wait = (_, _) => Task.CompletedTask,
        };
        var result = await library.ScanWhenReadyAsync();
        Assert.Equal(LibraryState.Offline, result.State);
    }

    private sealed class CountingClient(MockFolderClient inner, Action onRefresh) : IFolderClient
    {
        public Task<FolderResult> RefreshAsync(CancellationToken ct = default)
        {
            onRefresh();
            return Task.FromResult(FolderResult.Success());
        }

        public Task<FolderItem[]?> ListAsync(CancellationToken ct = default) => inner.ListAsync(ct);

        public Task<FolderResult> TestSavedAsync(string id, CancellationToken ct = default) => inner.TestSavedAsync(id, ct);

        public Task<FolderResult> TestAsync(FolderDraft draft, CancellationToken ct = default) => inner.TestAsync(draft, ct);

        public Task<FolderResult> AddAsync(FolderDraft draft, CancellationToken ct = default) => inner.AddAsync(draft, ct);

        public Task<FolderResult> RemoveAsync(string id, CancellationToken ct = default) => inner.RemoveAsync(id, ct);

        public Task<FolderResult> DiscoverAsync(CancellationToken ct = default) => inner.DiscoverAsync(ct);

        public Task<FolderResult> DiscoverResultAsync(CancellationToken ct = default) => inner.DiscoverResultAsync(ct);

        public Task<FolderResult> SharesAsync(string server, string? user, string? password, CancellationToken ct = default) => inner.SharesAsync(server, user, password, ct);

        public Task<FolderResult> BrowseAsync(string server, string share, string path, string? user, string? password, CancellationToken ct = default) =>
            inner.BrowseAsync(server, share, path, user, password, ct);

        public Task<FolderResult> SetAccessAsync(string id, string access, CancellationToken ct = default) => inner.SetAccessAsync(id, access, ct);
    }
}
