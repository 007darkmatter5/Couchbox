using System.Globalization;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;

namespace Couchbox.Apps.Media;

/// <summary>SABnzbd (JSON API): read-only. Only the queue and the version are ever asked for.</summary>
public sealed class SabClient(Func<MediaConnection?> connection, HttpMessageHandler? handler = null, TimeSpan? timeout = null)
    : ServiceClient(MediaService.Sabnzbd, connection, handler, timeout)
{
    private async Task<Reply> GetAsync(string query, CancellationToken ct, MediaConnection? with = null)
    {
        var c = with ?? Connection;
        if (c is null)
        {
            return new Reply(false, 0, "");
        }

        using var request = new HttpRequestMessage(HttpMethod.Get, c.Api("/api?" + query + "&output=json" + (c.Key is { } key ? "&apikey=" + Uri.EscapeDataString(key) : "")));
        return await SendAsync(request, ct);
    }

    public async Task<ServiceResult<string>> StatusAsync(CancellationToken ct, MediaConnection? with = null)
    {
        var version = await GetAsync("mode=version", ct, with);
        if (!version.Success)
        {
            return ServiceResult<string>.Fail(StatusHealthOf(version));
        }

        if (Str(version.Json, "version") is not { Length: > 0 } v)
        {
            return ServiceResult<string>.Fail(ServiceHealth.CantReach);
        }

        // The version answer needs no key, so the queue is what proves the key works.
        var queue = await GetAsync("mode=queue&limit=1", ct, with);
        if (!queue.Success)
        {
            return ServiceResult<string>.Fail(StatusHealthOf(queue));
        }

        return queue.Json?["queue"] is null ? ServiceResult<string>.Fail(ServiceHealth.KeyRejected) : new ServiceResult<string>(ServiceHealth.Ok, v, v);
    }

    public async Task<ServiceResult<QueueView>> QueueAsync(CancellationToken ct)
    {
        var reply = await GetAsync("mode=queue", ct);
        if (!reply.Success)
        {
            return ServiceResult<QueueView>.Fail(HealthOf(reply));
        }

        if (reply.Json?["queue"] is not JsonObject queue)
        {
            return ServiceResult<QueueView>.Fail(Str(reply.Json, "error") is not null ? ServiceHealth.KeyRejected : ServiceHealth.CantReach);
        }

        var paused = Bool(queue, "paused");
        var speed = paused ? 0 : (long)((Num(queue, "kbpersec") ?? 0) * 1024);
        var items = new List<DownloadItem>();
        var firstActive = true;
        foreach (var slot in queue["slots"] as JsonArray ?? [])
        {
            var id = Str(slot, "nzo_id");
            var name = Str(slot, "filename") ?? Str(slot, "name");
            if (slot is null || name is null)
            {
                continue;
            }

            var raw = (Str(slot, "status") ?? "").ToLowerInvariant();
            var status = raw switch
            {
                "downloading" => "Downloading",
                "paused" => "Paused",
                "failed" => "Stuck",
                "propagating" or "fetching" or "grabbing" or "queued" or "checking" or "" => "Queued",
                _ => "Downloading",
            };
            var mine = status == "Downloading" && firstActive && speed > 0;
            firstActive &= !mine;
            items.Add(new DownloadItem("sab:" + (id ?? name), string.IsNullOrWhiteSpace(id) ? null : id, name, null, Math.Clamp(Num(slot, "percentage") ?? 0, 0, 100), mine ? speed : null, ParseSpan(Str(slot, "timeleft")), paused && status == "Downloading" ? "Paused" : status, MediaService.Sabnzbd, null, null));
        }

        return new ServiceResult<QueueView>(ServiceHealth.Ok, new QueueView(items, speed, true));
    }
}

/// <summary>
/// qBittorrent (WebUI API v2): read-only. The sign-in POST is the single allowed non-GET call (and is never made when an API key is saved: qBittorrent 5.2+ takes
/// the key as "Authorization: Bearer", with no sign-in and no cookie). The session cookie is held only inside this object
/// and is never logged or handed to anything else.
/// </summary>
public sealed class QbitClient : ServiceClient
{
    private string? _session;

    public QbitClient(Func<MediaConnection?> connection, HttpMessageHandler? handler = null, TimeSpan? timeout = null)
        : base(MediaService.Qbittorrent, connection, handler, timeout)
    {
    }

    /// <summary>Only the sign-in POST, at any sub-path (a Test on an address that is not saved yet has no saved base path to compare with).</summary>
    protected override bool AllowWrite(HttpRequestMessage request) =>
        request.Method == HttpMethod.Post && request.RequestUri is { } uri && uri.AbsolutePath.EndsWith("/api/v2/auth/login", StringComparison.Ordinal);

    private static bool UsesKey(MediaConnection c) => !string.IsNullOrEmpty(c.Key);

    private static bool NoLogin(MediaConnection c) => string.IsNullOrEmpty(c.User) && string.IsNullOrEmpty(c.Password);

    private async Task<(ServiceHealth Health, string? Cookie)> LoginAsync(MediaConnection c, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, c.Api("/api/v2/auth/login"))
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string> { ["username"] = c.User ?? "", ["password"] = c.Password ?? "" }),
        };
        // qBittorrent refuses a sign-in that does not say it came from its own page.
        request.Headers.TryAddWithoutValidation("Referer", c.Url + "/");
        request.Headers.TryAddWithoutValidation("Origin", new Uri(c.Url).GetLeftPart(UriPartial.Authority));
        var reply = await SendAsync(request, ct);
        if (!reply.Reached)
        {
            return (ServiceHealth.CantReach, null);
        }

        // qBittorrent 5.x (WebAPI 2.14.0+) answers a wrong user name or password with 401; older versions use 403.
        if (reply.Status is System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Forbidden)
        {
            return (ServiceHealth.KeyRejected, null);
        }

        if (!reply.Success)
        {
            return (ServiceHealth.CantReach, null);
        }

        if (!reply.Body.Trim().StartsWith("Ok", StringComparison.OrdinalIgnoreCase))
        {
            return (ServiceHealth.KeyRejected, null);
        }

        // "Ok." without a cookie is what qBittorrent says when the local-network bypass applies: carry on with no cookie and let the next call prove it.
        var cookie = reply.SetCookie?.Split(';')[0];
        return (ServiceHealth.Ok, cookie is { Length: > 0 } && cookie.Contains('=') ? cookie : "");
    }

    private async Task<Reply> GetAsync(MediaConnection c, string path, string cookie, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, c.Api(path));
        if (UsesKey(c))
        {
            request.Headers.TryAddWithoutValidation("Authorization", "Bearer " + c.Key);
        }
        else if (cookie.Length > 0)
        {
            request.Headers.TryAddWithoutValidation("Cookie", cookie);
        }

        request.Headers.TryAddWithoutValidation("Referer", c.Url + "/");
        return await SendAsync(request, ct);
    }

    /// <summary>Signs in when needed and asks; signs in again once if the saved session ran out.</summary>
    private async Task<(ServiceHealth Health, Reply? Reply)> CallAsync(MediaConnection c, string path, CancellationToken ct)
    {
        if (UsesKey(c))
        {
            // An API key is stateless: one GET with the Bearer header, no sign-in, no cookie, no second try.
            var keyed = await GetAsync(c, path, "", ct);
            return !keyed.Reached ? (ServiceHealth.CantReach, null) : keyed.Rejected ? (ServiceHealth.KeyRejected, null) : keyed.Success ? (ServiceHealth.Ok, keyed) : (ServiceHealth.CantReach, null);
        }

        for (var attempt = 0; attempt < 2; attempt++)
        {
            var cookie = _session;
            if (NoLogin(c))
            {
                cookie = "";
            }
            else if (cookie is null || attempt > 0)
            {
                var (health, fresh) = await LoginAsync(c, ct);
                if (fresh is null)
                {
                    return (health, null);
                }

                _session = cookie = fresh;
            }

            var reply = await GetAsync(c, path, cookie, ct);
            if (!reply.Reached)
            {
                return (ServiceHealth.CantReach, null);
            }

            if (reply.Rejected)
            {
                _session = null;
                continue;
            }

            return reply.Success ? (ServiceHealth.Ok, reply) : (ServiceHealth.CantReach, null);
        }

        return (ServiceHealth.KeyRejected, null);
    }

    public async Task<ServiceResult<string>> StatusAsync(CancellationToken ct, MediaConnection? with = null)
    {
        var c = with ?? Connection;
        if (c is null)
        {
            return ServiceResult<string>.Fail(ServiceHealth.NotSetUp);
        }

        // A test with typed details always signs in fresh and never reuses (or replaces) the saved session.
        // With no user name and password there is nothing to sign in with: ask directly (qBittorrent's local-network bypass).
        var cookie = "";
        if (!UsesKey(c) && !NoLogin(c))
        {
            var (health, fresh) = await LoginAsync(c, ct);
            if (fresh is null)
            {
                return ServiceResult<string>.Fail(health);
            }

            cookie = fresh;
        }

        var reply = await GetAsync(c, "/api/v2/app/version", cookie, ct);
        if (!reply.Success)
        {
            return ServiceResult<string>.Fail(StatusHealthOf(reply));
        }

        var version = reply.Body.Trim();
        return version.Length is > 0 and < 40 ? new ServiceResult<string>(ServiceHealth.Ok, version, version) : ServiceResult<string>.Fail(ServiceHealth.CantReach);
    }

    public async Task<ServiceResult<QueueView>> QueueAsync(CancellationToken ct)
    {
        if (Connection is not { } c)
        {
            return ServiceResult<QueueView>.Fail(ServiceHealth.NotSetUp);
        }

        var (health, torrents) = await CallAsync(c, "/api/v2/torrents/info?filter=all", ct);
        if (torrents is null || torrents.Json is not JsonArray list)
        {
            return ServiceResult<QueueView>.Fail(torrents is null ? health : ServiceHealth.CantReach);
        }

        var items = new List<DownloadItem>();
        foreach (var t in list)
        {
            var name = Str(t, "name");
            var hash = Str(t, "hash");
            if (name is null)
            {
                continue;
            }

            var state = Str(t, "state") ?? "";
            var status = state switch
            {
                "downloading" or "forcedDL" or "metaDL" or "forcedMetaDL" => "Downloading",
                "stalledDL" or "error" or "missingFiles" => "Stuck",
                "queuedDL" or "checkingDL" or "allocating" or "checkingResumeData" => "Queued",
                "pausedDL" or "stoppedDL" => "Paused",
                _ => null,
            };
            if (status is null || (Num(t, "progress") ?? 0) >= 1)
            {
                continue;
            }

            var eta = Num(t, "eta") is { } e and > 0 and < 8640000 ? TimeSpan.FromSeconds(e) : (TimeSpan?)null;
            var speed = Long(t, "dlspeed");
            items.Add(new DownloadItem("qbit:" + (hash ?? name), hash, name, null, Math.Clamp((Num(t, "progress") ?? 0) * 100, 0, 100), status == "Downloading" ? speed : null, status == "Downloading" ? eta : null, status, MediaService.Qbittorrent, null, null));
        }

        var transfer = (await CallAsync(c, "/api/v2/transfer/info", ct)).Reply?.Json;
        var total = Long(transfer, "dl_info_speed") ?? items.Sum(i => i.BytesPerSecond ?? 0);
        return new ServiceResult<QueueView>(ServiceHealth.Ok, new QueueView(items, total, true));
    }
}
