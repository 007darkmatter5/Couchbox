using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Couchbox.Launcher.Updates;

namespace Couchbox.Launcher.Share;

/// <summary>What is remembered between runs: last heartbeat success, recent send times, retry backoff.</summary>
public sealed class ShareSendState
{
    public DateTimeOffset? LastHeartbeatOk { get; set; }

    public List<DateTimeOffset> HeartbeatTries { get; set; } = [];

    public List<DateTimeOffset> CrashTries { get; set; } = [];

    public int BackoffSeconds { get; set; }

    public DateTimeOffset? NotBefore { get; set; }

    public static ShareSendState Load(string path)
    {
        try
        {
            return JsonSerializer.Deserialize<ShareSendState>(File.ReadAllText(path)) ?? new();
        }
        catch (Exception)
        {
            return new();
        }
    }

    public void Save(string path) => AtomicFile.Write(path, JsonSerializer.Serialize(this), UnixFileMode.UserRead | UnixFileMode.UserWrite);
}

/// <summary>
/// Sends the queue. Every call re-reads the choice, so turning sharing off stops sending at once.
/// Nothing escapes RunOnceAsync.
/// </summary>
public sealed class ShareSender
{
    public static readonly TimeSpan HeartbeatEvery = TimeSpan.FromHours(24);
    public static readonly TimeSpan FirstBackoff = TimeSpan.FromMinutes(5);
    public static readonly TimeSpan MaxBackoff = TimeSpan.FromHours(6);
    public const int MaxHeartbeatsPerDay = 4;
    public const int MaxCrashesPerHour = 3;

    private readonly ShareContext _ctx;
    private readonly ShareChoiceService _choice;
    private readonly HttpClient _http;
    private readonly HashSet<string> _warned = [];

    public ShareSender(ShareContext ctx)
    {
        _ctx = ctx;
        _choice = new ShareChoiceService(ctx.Share, ctx.Time);
        _http = ctx.Handler is null
            ? new HttpClient { Timeout = ctx.Timeout }
            : new HttpClient(ctx.Handler, disposeHandler: false) { Timeout = ctx.Timeout };
    }

    private string? InstallIdIfOn() =>
        _choice.Read() is { Sharing: true, InstallId: { } id } && SharePayload.IsInstallId(id) ? id : null;

    /// <summary>Sharing was just turned on: a fresh heartbeat replaces any pending one.</summary>
    public void QueueHeartbeatNow()
    {
        try
        {
            if (InstallIdIfOn() is not null)
            {
                new ShareQueue(_ctx).QueueHeartbeat();
            }
        }
        catch (Exception)
        {
            Warn("queue", "could not write the sharing queue");
        }
    }

    public async Task RunOnceAsync(CancellationToken cancellation = default)
    {
        try
        {
            if (InstallIdIfOn() is null)
            {
                return;
            }

            var now = _ctx.Time.GetUtcNow();
            var state = ShareSendState.Load(_ctx.Share.StateFile);
            if (state.NotBefore is { } wait && wait > now)
            {
                return;
            }

            var queue = new ShareQueue(_ctx);
            queue.Ensure();
            queue.ExpireCrashes();
            if (!queue.HasHeartbeat && (state.LastHeartbeatOk is null || now - state.LastHeartbeatOk >= HeartbeatEvery))
            {
                queue.QueueHeartbeat();
            }

            var items = new List<string>();
            if (queue.HasHeartbeat)
            {
                items.Add(queue.HeartbeatFile);
            }

            items.AddRange(queue.Crashes());
            foreach (var file in items)
            {
                if (!await SendItemAsync(file, state, cancellation))
                {
                    return;
                }
            }
        }
        catch (Exception)
        {
            Warn("queue", "sharing could not run");
        }
    }

    /// <summary>Returns false when this run should stop (retry later).</summary>
    private async Task<bool> SendItemAsync(string file, ShareSendState state, CancellationToken cancellation)
    {
        // Checked again right before each send: Stop sharing wins immediately.
        if (InstallIdIfOn() is not { } id)
        {
            return false;
        }

        var heartbeat = Path.GetFileName(file) == "heartbeat.json";
        var now = _ctx.Time.GetUtcNow();
        state.HeartbeatTries.RemoveAll(t => now - t >= TimeSpan.FromHours(24));
        state.CrashTries.RemoveAll(t => now - t >= TimeSpan.FromHours(1));
        if (heartbeat ? state.HeartbeatTries.Count >= MaxHeartbeatsPerDay : state.CrashTries.Count >= MaxCrashesPerHour)
        {
            // Our own limit; skip this kind for now. A crash waiting does not hold back the heartbeat.
            return true;
        }

        JsonObject? body;
        if (heartbeat)
        {
            body = SharePayload.Heartbeat(_ctx, id, now);
        }
        else
        {
            var stored = ShareQueue.Read(file);
            body = stored is null ? null : SharePayload.CrashBody(stored, id, now);
            if (body is null)
            {
                ShareQueue.Delete(file);
                return true;
            }
        }

        var json = body.ToJsonString();
        if (Encoding.UTF8.GetByteCount(json) > SharePayload.MaxBodyBytes)
        {
            ShareQueue.Delete(file);
            return true;
        }

        (heartbeat ? state.HeartbeatTries : state.CrashTries).Add(now);
        HttpStatusCode? status = null;
        TimeSpan? retryAfter = null;
        try
        {
            using var content = new StringContent(json, Encoding.UTF8, "application/json");
            using var response = await _http.PostAsync(_ctx.BaseUrl + (heartbeat ? "/v1/heartbeat" : "/v1/crash"), content, cancellation);
            status = response.StatusCode;
            retryAfter = response.Headers.RetryAfter?.Delta;
        }
        catch (Exception)
        {
            Warn("network", "could not reach the sharing server; will retry later");
        }

        var code = (int?)status;
        if (code is >= 200 and < 300)
        {
            ShareQueue.Delete(file);
            state.BackoffSeconds = 0;
            state.NotBefore = null;
            if (heartbeat)
            {
                state.LastHeartbeatOk = now;
            }

            Save(state);
            return true;
        }

        if (code is 400 or 413 or 415)
        {
            // This item will never be accepted.
            ShareQueue.Delete(file);
            Save(state);
            return true;
        }

        if (code is not null)
        {
            Warn("server", "the sharing server did not accept a report; will retry later");
        }

        var backoff = state.BackoffSeconds == 0
            ? FirstBackoff
            : TimeSpan.FromSeconds(Math.Min(state.BackoffSeconds * 2, MaxBackoff.TotalSeconds));
        state.BackoffSeconds = (int)backoff.TotalSeconds;
        var wait = retryAfter is { } r && r > backoff ? r : backoff;
        state.NotBefore = now + wait;
        Save(state);
        return false;
    }

    private void Save(ShareSendState state)
    {
        try
        {
            state.Save(_ctx.Share.StateFile);
        }
        catch (Exception)
        {
            Warn("queue", "could not save the sharing state");
        }
    }

    private void Warn(string kind, string message)
    {
        if (_warned.Add(kind))
        {
            Console.WriteLine("couchbox-launcher: " + message);
        }
    }
}
