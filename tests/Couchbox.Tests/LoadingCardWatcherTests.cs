using Couchbox.Launcher.Apps;
using Xunit;

namespace Couchbox.Tests;

/// <summary>When the Loading card goes away: the screenshot checks and the one OVERLAY_NEXT.</summary>
public sealed class LoadingCardWatcherTests : IDisposable
{
    private static readonly TimeSpan FirstAt = TimeSpan.FromMilliseconds(1000);

    private readonly DirectoryInfo _tmp = Directory.CreateTempSubdirectory("couchbox-watch-");
    private readonly CardClock _clock = new();
    private readonly FakeGame _game = new();
    private readonly List<string> _log = [];
    private readonly List<TimeSpan> _requests = [];
    private readonly CancellationTokenSource _stop = new();

    // What RetroArch answers to the next SCREENSHOT: bytes to put in the folder, or null for no answer.
    private readonly Queue<byte[]?> _answers = new();
    private byte[]? _repeat;

    public LoadingCardWatcherTests()
    {
        Directory.CreateDirectory(Shots);
        _game.Accept = line =>
        {
            if (line == LoadingCardWatcher.ScreenshotCommand)
            {
                lock (_requests)
                {
                    _requests.Add(_clock.Now);
                }

                var answer = _answers.Count > 0 ? _answers.Dequeue() : _repeat;
                if (answer is not null)
                {
                    File.WriteAllBytes(Path.Combine(Shots, "avsp.png"), answer);
                }
            }

            return true;
        };
    }

    private string Shots => Path.Combine(_tmp.FullName, ".loading");

    private Task<LoadingEnd> Start() => Task.Run(() => new LoadingCardWatcher(_game, Shots, _clock, l => { lock (_log) { _log.Add(l); } }).RunAsync(_stop.Token));

    private string[] Written() => _game.Written();

    private int Count(string line) => Written().Count(l => l == line);

    private TimeSpan[] Requests()
    {
        lock (_requests)
        {
            return [.. _requests];
        }
    }

    private string[] Log()
    {
        lock (_log)
        {
            return [.. _log];
        }
    }

    public void Dispose()
    {
        _stop.Cancel();
        _game.Exit(0);
        _tmp.Delete(true);
    }

    [Fact]
    public async Task Black_frames_then_a_real_frame_send_exactly_one_overlay_next()
    {
        _answers.Enqueue(CardKit.Black());
        _answers.Enqueue(CardKit.Black());
        _repeat = CardKit.Real();
        var run = Start();
        Assert.Equal(LoadingEnd.Picture, await Finish(run));
        Assert.Equal(
            ["SCREENSHOT", "SCREENSHOT", "SCREENSHOT", "OVERLAY_NEXT"],
            Written());
        Assert.Matches(@"^couchbox-games: loading card hidden after \d+ ms \(picture\)$", Assert.Single(Log()));
        Assert.Equal(0, _clock.Pending);
    }

    [Fact]
    public async Task A_real_frame_at_once_hides_the_card_right_after_the_first_request()
    {
        _repeat = CardKit.Real();
        var run = Start();
        Assert.Equal(LoadingEnd.Picture, await Finish(run));
        Assert.Equal(["SCREENSHOT", "OVERLAY_NEXT"], Written());
        Assert.Equal(FirstAt, Assert.Single(Requests()));
        Assert.Contains("hidden after 1000 ms (picture)", Assert.Single(Log()));
    }

    [Fact]
    public async Task Unreadable_files_are_tried_again_and_a_real_frame_after_them_wins()
    {
        _answers.Enqueue([]);
        _answers.Enqueue([1, 2, 3, 4, 5]);
        var half = CardKit.Real();
        _answers.Enqueue(half[..(half.Length / 2)]);
        _repeat = CardKit.Real();
        var run = Start();
        Assert.Equal(LoadingEnd.Picture, await Finish(run));
        Assert.Equal(4, Count("SCREENSHOT"));
        Assert.Equal(1, Count("OVERLAY_NEXT"));
    }

    [Fact]
    public async Task A_missing_file_is_waited_for_a_quarter_of_a_second_then_the_next_request_comes()
    {
        // No answer to the first request; the second is a real frame.
        _answers.Enqueue(null);
        _repeat = CardKit.Real();
        var run = Start();
        Assert.Equal(LoadingEnd.Picture, await Finish(run));
        var times = Requests();
        Assert.Equal(2, times.Length);
        Assert.Equal(FirstAt, times[0]);
        Assert.Equal(FirstAt + LoadingCardWatcher.Interval, times[1]);
    }

    [Fact]
    public async Task A_frame_that_arrives_late_within_the_wait_is_still_looked_at()
    {
        var run = Start();
        await WaitForRequest(1);
        // Nothing yet at the request; 100 ms later the PNG is there.
        _clock.Advance(TimeSpan.FromMilliseconds(100));
        File.WriteAllBytes(Path.Combine(Shots, "avsp.png"), CardKit.Real());
        Assert.Equal(LoadingEnd.Picture, await Finish(run));
        Assert.Equal(1, Count("SCREENSHOT"));
    }

    [Fact]
    public async Task The_first_request_is_not_before_1000_ms_and_then_one_comes_every_500_ms()
    {
        _repeat = CardKit.Black();
        var run = Start();
        await WaitForTimer();
        _clock.Advance(TimeSpan.FromMilliseconds(999));
        await Task.Delay(30);
        Assert.Empty(Written());
        _clock.Advance(TimeSpan.FromMilliseconds(1));
        await WaitForRequest(1);
        Assert.Equal(FirstAt, Requests()[0]);

        await _clock.RunAsync(TimeSpan.FromMilliseconds(4000), () => Requests().Length >= 6);
        var times = Requests();
        Assert.True(times.Length >= 6);
        for (var i = 1; i < times.Length; i++)
        {
            Assert.Equal(LoadingCardWatcher.Interval, times[i] - times[i - 1]);
        }

        Assert.Equal(0, Count("OVERLAY_NEXT"));
        _stop.Cancel();
        Assert.Equal(LoadingEnd.Stopped, await Finish(run));
    }

    [Fact]
    public async Task A_black_picture_for_ninety_seconds_gives_one_overlay_next_and_a_log_line()
    {
        _repeat = CardKit.Black();
        var run = Start();
        Assert.Equal(LoadingEnd.Timeout, await Finish(run, TimeSpan.FromMinutes(5)));
        Assert.Equal(1, Count("OVERLAY_NEXT"));
        Assert.True(_clock.Now >= TimeSpan.FromSeconds(90));
        Assert.True(_clock.Now < TimeSpan.FromSeconds(91));
        Assert.Matches(@"^couchbox-games: loading card hidden after 90\d{3} ms \(timeout\)$", Assert.Single(Log()));
        Assert.Equal("OVERLAY_NEXT", Written()[^1]);
        Assert.Equal(0, _clock.Pending);
    }

    [Fact]
    public async Task When_the_game_ends_first_nothing_is_sent_and_nothing_is_left_waiting()
    {
        _repeat = CardKit.Black();
        var run = Start();
        await WaitForRequest(2);
        var before = Count("OVERLAY_NEXT");
        _game.Exit(0);
        Assert.Equal(LoadingEnd.GameEnded, await Finish(run, TimeSpan.Zero));
        Assert.Equal(0, before);
        Assert.Equal(0, Count("OVERLAY_NEXT"));
        Assert.Contains("(game ended)", Assert.Single(Log()));
        Assert.Equal(0, _clock.Pending);
    }

    [Fact]
    public async Task A_game_that_is_already_over_is_never_asked_anything()
    {
        _game.Exit(1);
        Assert.Equal(LoadingEnd.GameEnded, await Finish(Start(), TimeSpan.Zero));
        Assert.Empty(Written());
        Assert.Equal(0, _clock.Pending);
    }

    [Fact]
    public async Task Stopping_it_sends_nothing_and_leaves_no_timer_behind()
    {
        _repeat = CardKit.Black();
        var run = Start();
        await WaitForRequest(1);
        _stop.Cancel();
        Assert.Equal(LoadingEnd.Stopped, await Finish(run, TimeSpan.Zero));
        Assert.Equal(0, Count("OVERLAY_NEXT"));
        Assert.Empty(Log());
        Assert.Equal(0, _clock.Pending);
    }

    [Fact]
    public async Task Stopped_before_it_starts_does_nothing()
    {
        _stop.Cancel();
        Assert.Equal(LoadingEnd.Stopped, await Finish(Start(), TimeSpan.Zero));
        Assert.Empty(Written());
    }

    [Fact]
    public async Task An_old_file_in_the_folder_is_not_counted_it_is_deleted_before_each_request()
    {
        // A real frame left over from before; RetroArch never answers.
        var stale = Path.Combine(Shots, "avsp.png");
        File.WriteAllBytes(stale, CardKit.Real());
        var run = Start();
        await WaitForRequest(1);
        Assert.False(File.Exists(stale));
        await _clock.RunAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(0, Count("OVERLAY_NEXT"));
        Assert.True(Count("SCREENSHOT") > 5);
        _stop.Cancel();
        Assert.Equal(LoadingEnd.Stopped, await Finish(run, TimeSpan.Zero));
    }

    [Fact]
    public async Task Writes_that_fail_never_throw_and_the_card_is_still_given_up_at_the_timeout()
    {
        _game.Accept = _ => false;
        var run = Start();
        Assert.Equal(LoadingEnd.Timeout, await Finish(run, TimeSpan.FromMinutes(5)));
        Assert.Empty(Written());
        Assert.Contains("couchbox-games: loading card could not be hidden", Log());
        Assert.Equal(0, _clock.Pending);
    }

    [Fact]
    public async Task A_hide_that_was_not_taken_is_tried_again_and_counts_once_when_it_goes_through()
    {
        var refused = 0;
        _repeat = CardKit.Real();
        var accept = _game.Accept!;
        _game.Accept = line => line == "OVERLAY_NEXT" && refused++ < 1 ? false : accept(line);
        var run = Start();
        Assert.Equal(LoadingEnd.Picture, await Finish(run));
        Assert.Equal(1, Count("OVERLAY_NEXT"));
        Assert.Equal(2, refused);
        Assert.Single(Log());
    }

    [Fact]
    public async Task A_folder_that_is_gone_or_a_writer_that_throws_never_breaks_it()
    {
        Directory.Delete(Shots, true);
        var run = Start();
        await WaitForRequest(2);
        _game.Accept = _ => throw new IOException("closed");
        var result = await Finish(run, TimeSpan.FromMinutes(5));
        Assert.True(result is LoadingEnd.Stopped or LoadingEnd.Timeout);
    }

    [Fact]
    public async Task A_link_in_the_folder_is_never_read()
    {
        var outside = Path.Combine(_tmp.FullName, "outside.png");
        File.WriteAllBytes(outside, CardKit.Real());
        var linkGame = new FakeGame();
        linkGame.Accept = line =>
        {
            File.CreateSymbolicLink(Path.Combine(Shots, "avsp.png"), outside);
            return true;
        };
        var watcher = new LoadingCardWatcher(linkGame, Shots, _clock);
        var run = Task.Run(() => watcher.RunAsync(_stop.Token));
        await _clock.RunAsync(TimeSpan.FromSeconds(3));
        Assert.Empty(linkGame.Written().Where(l => l == "OVERLAY_NEXT"));
        _stop.Cancel();
        Assert.Equal(LoadingEnd.Stopped, await Finish(run, TimeSpan.Zero));
    }

    // ---- helpers ----

    private async Task WaitForTimer()
    {
        for (var i = 0; i < 2000 && _clock.Pending == 0; i++)
        {
            await Task.Delay(1);
        }

        Assert.True(_clock.Pending > 0, "the watcher never waited");
    }

    private async Task WaitForRequest(int n)
    {
        // Move time until the n-th request has been made.
        while (Requests().Length < n)
        {
            Assert.True(await _clock.StepAsync(), "the watcher stopped waiting");
        }
    }

    // Moves time until the watcher is done (or the limit passes).
    private async Task<LoadingEnd> Finish(Task<LoadingEnd> run, TimeSpan? limit = null)
    {
        var until = DateTime.UtcNow.AddSeconds(20);
        var maxClock = limit ?? TimeSpan.FromMinutes(1);
        while (!run.IsCompleted && DateTime.UtcNow < until && _clock.Now < maxClock + TimeSpan.FromSeconds(1))
        {
            if (limit == TimeSpan.Zero)
            {
                await Task.Delay(1);
            }
            else
            {
                await _clock.StepAsync(null, () => run.IsCompleted);
            }
        }

        return await run.WaitAsync(TimeSpan.FromSeconds(10));
    }
}
