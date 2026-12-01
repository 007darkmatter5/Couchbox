using System.Net.Http.Headers;

namespace Couchbox.Launcher.Updates;

public interface IUpdateChecker
{
    /// <summary>The newest usable newer release, or null when up to date. Throws when the feed cannot be read.</summary>
    Task<UpdateOffer?> CheckAsync(CancellationToken cancellation);
}

/// <summary>Reads the release feed. Used by the launcher (no root) and by the root updater.</summary>
public sealed class FeedClient(UpdatePaths paths, HttpMessageHandler? handler = null) : IUpdateChecker
{
    public const string DefaultFeed = "https://api.github.com/repos/007darkmatter5/Couchbox/releases?per_page=100";

    private readonly HttpClient _http = CreateHttp(handler);

    public static HttpClient CreateHttp(HttpMessageHandler? handler = null)
    {
        var http = handler is null ? new HttpClient() : new HttpClient(handler, disposeHandler: false);
        http.Timeout = Timeout.InfiniteTimeSpan; // callers bound each call with a token
        http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("Couchbox-Updater", "1"));
        http.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        http.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json", 0.9));
        return http;
    }

    public Task<UpdateOffer?> CheckAsync(CancellationToken cancellation) => FindAsync(skip: null, cancellation);

    /// <summary>The newest offer, leaving out versions in <paramref name="skip"/> (the overnight job passes failed ones).</summary>
    public async Task<UpdateOffer?> FindAsync(IReadOnlySet<SemVer>? skip, CancellationToken cancellation)
    {
        var target = paths.DetectTarget() ?? throw new InvalidOperationException("unknown machine");
        var conf = UpdateConf.Load(paths.ConfFile);
        var overridden = conf.FeedUrl is not null;
        var url = conf.FeedUrl ?? DefaultFeed;

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        using var response = await _http.GetAsync(url, timeout.Token);
        response.EnsureSuccessStatusCode();
        var json = await response.Content.ReadAsStringAsync(timeout.Token);

        var current = VersionInfo.Read(paths);
        return ReleaseFeed.Select(json, current, target, skip, allowHttp: overridden);
    }

    public bool AllowHttp => UpdateConf.Load(paths.ConfFile).FeedUrl is not null;
}
