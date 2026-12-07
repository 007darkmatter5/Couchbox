using System.Net;
using System.Text;
using Couchbox.Launcher.Share;
using Couchbox.Launcher.Updates;
using Xunit;

namespace Couchbox.Tests;

/// <summary>A clock that only moves when the test's fake wait moves it, so the retry runs instantly.</summary>
public sealed class ManualStepClock : TimeProvider
{
    private long _ticks;

    public override long TimestampFrequency => TimeSpan.TicksPerSecond;

    public override long GetTimestamp() => _ticks;

    public void Advance(TimeSpan by) => _ticks += by.Ticks;
}

/// <summary>0.6.14: the boot-time update list refresh waits for the network and retries with a growing wait.</summary>
public sealed class RefreshListRetryTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "couchbox-refresh-" + Guid.NewGuid().ToString("N"));
    private readonly UpdatePaths _paths;
    private static readonly string DefaultUrl = UpdateList.DefaultUrls[0];

    public RefreshListRetryTests()
    {
        Directory.CreateDirectory(_dir);
        _paths = new UpdatePaths
        {
            VersionFile = Path.Combine(_dir, "version"),
            OsRelease = Path.Combine(_dir, "os-release"),
            StateDir = Path.Combine(_dir, "state"),
            StatusDir = Path.Combine(_dir, "status"),
            RunDir = Path.Combine(_dir, "run"),
            KeysDir = Path.Combine(_dir, "keys"),
        };
        File.WriteAllText(_paths.VersionFile, "0.2.0\n");
    }

    public void Dispose() => Directory.Delete(_dir, true);

    private sealed class Router(Func<int, HttpResponseMessage> route) : HttpMessageHandler
    {
        public List<Uri> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request.RequestUri!);
            return Task.FromResult(route(Requests.Count));
        }
    }

    private static string ListJson(long serial) =>
        "{\"format\":\"couchbox-updates/1\",\"serial\":" + serial + ",\"releases\":[]}";

    private static HttpResponseMessage Ok(string body) => new(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8) };

    private (UpdaterCli.UpdaterSeams Seams, List<TimeSpan> Waits) Seams(Router router, TimeSpan? budget = null)
    {
        var clock = new ManualStepClock();
        var waits = new List<TimeSpan>();
        return (new UpdaterCli.UpdaterSeams
        {
            Feed = UpdaterCli.CreateFeed(_paths, router),
            Time = clock,
            Jitter = () => 0.5, // exactly the nominal wait
            ListRetryBudget = budget,
            Delay = (span, _) =>
            {
                waits.Add(span);
                clock.Advance(span);
                return Task.CompletedTask;
            },
        }, waits);
    }

    [Fact]
    public async Task Fails_twice_then_succeeds_waiting_5_then_10_seconds_and_never_asks_the_api()
    {
        var router = new Router(n => n <= 2 ? throw new HttpRequestException("no route") : Ok(ListJson(700)));
        var (seams, waits) = Seams(router);

        Assert.Equal(0, await UpdaterCli.RunAsync(["refresh-list"], _paths, new ShareContext { Update = _paths }, null, seams));

        Assert.Equal([TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(10)], waits);
        Assert.Equal(3, router.Requests.Count);
        Assert.All(router.Requests, u => Assert.Equal(new Uri(DefaultUrl), u));
        Assert.True(File.Exists(_paths.RootListCacheFile));
        Assert.False(File.Exists(_paths.StatusFile));
        Assert.False(File.Exists(_paths.LauncherListCacheFile));
    }

    [Fact]
    public async Task The_waits_grow_5_10_20_40_60_then_stay_at_60()
    {
        var router = new Router(_ => throw new HttpRequestException("down"));
        var (seams, waits) = Seams(router);

        await UpdaterCli.RunAsync(["refresh-list"], _paths, new ShareContext { Update = _paths }, null, seams);

        Assert.Equal(
            [5, 10, 20, 40, 60, 60, 60],
            waits.Take(7).Select(w => (int)w.TotalSeconds));
    }

    [Fact]
    public async Task Never_succeeding_gives_up_inside_the_ten_minute_budget_and_exits_0_without_the_api()
    {
        var router = new Router(_ => throw new HttpRequestException("down"));
        var (seams, waits) = Seams(router);

        var code = await UpdaterCli.RunAsync(["refresh-list"], _paths, new ShareContext { Update = _paths }, null, seams);

        Assert.Equal(0, code);
        Assert.True(waits.Sum(w => w.TotalSeconds) <= 600);
        Assert.True(waits.Sum(w => w.TotalSeconds) > 400);
        Assert.Equal(waits.Count + 1, router.Requests.Count);
        Assert.DoesNotContain(router.Requests, u => u.Host == "api.github.com");
        Assert.False(File.Exists(_paths.RootListCacheFile));
    }

    [Fact]
    public async Task An_unusable_list_is_not_retried()
    {
        var router = new Router(_ => Ok("this is not a list"));
        var (seams, waits) = Seams(router);

        Assert.Equal(0, await UpdaterCli.RunAsync(["refresh-list"], _paths, new ShareContext { Update = _paths }, null, seams));

        Assert.Empty(waits);
        Assert.Single(router.Requests);
        Assert.False(File.Exists(_paths.RootListCacheFile));
    }

    [Fact]
    public async Task A_list_older_than_the_saved_one_is_not_retried_and_the_saved_one_stays()
    {
        var first = new Router(_ => Ok(ListJson(900)));
        await UpdaterCli.RunAsync(["refresh-list"], _paths, new ShareContext { Update = _paths }, null, Seams(first).Seams);
        var before = File.ReadAllText(_paths.RootListCacheFile);

        var router = new Router(_ => Ok(ListJson(100)));
        var (seams, waits) = Seams(router);
        Assert.Equal(0, await UpdaterCli.RunAsync(["refresh-list"], _paths, new ShareContext { Update = _paths }, null, seams));

        Assert.Empty(waits);
        Assert.Single(router.Requests);
        Assert.Equal(before, File.ReadAllText(_paths.RootListCacheFile));
    }

    [Fact]
    public async Task A_server_error_counts_as_a_network_problem_and_is_retried()
    {
        var router = new Router(n => n == 1 ? new HttpResponseMessage(HttpStatusCode.BadGateway) : Ok(ListJson(5)));
        var (seams, waits) = Seams(router);

        await UpdaterCli.RunAsync(["refresh-list"], _paths, new ShareContext { Update = _paths }, null, seams);

        Assert.Single(waits);
        Assert.True(File.Exists(_paths.RootListCacheFile));
    }

    [Fact]
    public async Task With_the_list_step_off_it_does_nothing_and_does_not_retry()
    {
        Directory.CreateDirectory(_paths.StateDir);
        File.WriteAllText(_paths.ConfFile, "FeedUrl=http://feed.test/releases.json\n");
        var router = new Router(_ => Ok(ListJson(5)));
        var (seams, waits) = Seams(router);

        Assert.Equal(0, await UpdaterCli.RunAsync(["refresh-list"], _paths, new ShareContext { Update = _paths }, null, seams));

        Assert.Empty(waits);
        Assert.Empty(router.Requests);
    }
}
