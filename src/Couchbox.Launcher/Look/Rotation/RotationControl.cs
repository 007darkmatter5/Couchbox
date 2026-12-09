using Microsoft.Extensions.Hosting;

namespace Couchbox.Launcher.Look;

public enum KeyCheck
{
    Works,
    Refused,
    Unreachable,
}

/// <summary>
/// One quick call to see whether a pasted key is accepted. 401 (and, for Pexels, 403) means the key is wrong; any other
/// answer or a network failure means "can't tell right now", and the key is kept. The key goes only in the header.
/// </summary>
public sealed class RotationKeyChecker(RotationHttp http)
{
    public const string UnsplashCheck = "https://api.unsplash.com/search/photos?query=nature&per_page=1";
    public const string PexelsCheck = "https://api.pexels.com/v1/search?query=nature&per_page=1";

    public async Task<KeyCheck> CheckAsync(RotationKeyKind kind, string key, CancellationToken ct)
    {
        var unsplash = kind == RotationKeyKind.Unsplash;
        var reply = await http.GetAsync(
            unsplash ? UnsplashCheck : PexelsCheck,
            RotationLimits.Hosts(unsplash ? RotationSourceKind.Unsplash : RotationSourceKind.Pexels),
            RotationLimits.MaxJsonBytes,
            unsplash ? UnsplashSource.Headers(key) : PexelsSource.Headers(key),
            ct);
        if (reply.Ok)
        {
            return KeyCheck.Works;
        }

        return reply.Status == 401 || (!unsplash && reply.Status == 403) ? KeyCheck.Refused : KeyCheck.Unreachable;
    }
}

/// <summary>What saving a key came to: whether it was kept, and the sentence to show.</summary>
public sealed record KeyResult(bool Saved, string Message);

/// <summary>
/// What the TV page and the web page both use: every change to rotating backgrounds goes through here, so the two
/// pages can never disagree about a rule (a keyed source needs its key, the custom word is checked, and so on).
/// </summary>
public sealed class RotationControl(RotationSettingsStore settings, RotationKeyStore keys, RotationKeyChecker checker, RotationEngine engine, PicturesFolderService folders)
{
    public RotationSettings Settings => settings.Current;

    public RotationKeyStore Keys => keys;

    public PicturesFolderService Folders => folders;

    public string? StatusLine => engine.StatusLine;

    /// <summary>
    /// The web form in one go: on or off, how often, the sources, the themes and the custom word. Null when saved, else the
    /// plain sentence saying why not (a bad word saves nothing). A keyed source without its key stays off.
    /// </summary>
    public string? Apply(bool enabled, RotationFrequency frequency, IEnumerable<RotationSourceKind> sources, IEnumerable<string> themes, string? word)
    {
        if (!RotationThemes.CheckWord(word, out var cleaned))
        {
            return RotationThemes.BadWordText;
        }

        var on = sources.ToHashSet();
        var ticked = themes.ToHashSet();
        var saved = settings.Update(s =>
        {
            var next = s with
            {
                Enabled = enabled,
                Frequency = frequency,
                Themes = [.. RotationThemes.All.Where(ticked.Contains)],
                CustomWord = cleaned,
            };
            foreach (var kind in Enum.GetValues<RotationSourceKind>())
            {
                next = next.With(kind, on.Contains(kind));
            }

            return next;
        });
        return saved ? null : "We could not save that. Please try again.";
    }

    public bool SetEnabled(bool on) => settings.Update(s => s with { Enabled = on });

    public bool SetFrequency(RotationFrequency frequency) => settings.Update(s => s with { Frequency = frequency });

    /// <summary>False when the source needs a key that is not saved (it stays off).</summary>
    public bool SetSource(RotationSourceKind kind, bool on)
    {
        if (on && kind == RotationSourceKind.Unsplash && !keys.Has(RotationKeyKind.Unsplash)
            || on && kind == RotationSourceKind.Pexels && !keys.Has(RotationKeyKind.Pexels))
        {
            return false;
        }

        return settings.Update(s => s.With(kind, on));
    }

    public bool SetTheme(string theme, bool on) => RotationThemes.All.Contains(theme)
        && settings.Update(s => s with { Themes = [.. RotationThemes.All.Where(t => t == theme ? on : s.Themes.Contains(t))] });

    /// <summary>Null when saved (an empty word clears it), else the plain sentence saying why not.</summary>
    public string? SetCustomWord(string? word)
    {
        if (!RotationThemes.CheckWord(word, out var cleaned))
        {
            return RotationThemes.BadWordText;
        }

        return settings.Update(s => s with { CustomWord = cleaned }) ? null : "We could not save that. Please try again.";
    }

    public bool SetFolderTheme(string name, bool on) =>
        settings.Update(s => s with { FolderThemes = [.. s.FolderThemes.Where(n => n != name), .. (on ? new[] { name } : [])] });

    /// <summary>Replaces the ticked theme subfolders (the web form).</summary>
    public bool SetFolderThemes(IEnumerable<string> names) => settings.Update(s => s with { FolderThemes = [.. names] });

    /// <summary>Checks the key with one quick call, then saves it unless the service refused it.</summary>
    public async Task<KeyResult> SaveKeyAsync(RotationKeyKind kind, string? typed, CancellationToken ct)
    {
        if (RotationKeyStore.Clean(typed) is not { } key)
        {
            return new KeyResult(false, RotationKeyStore.BadKeyText);
        }

        var name = kind.ToString();
        KeyCheck check;
        try
        {
            check = await checker.CheckAsync(kind, key, ct);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            check = KeyCheck.Unreachable;
        }

        if (check == KeyCheck.Refused)
        {
            return new KeyResult(false, name + " refused that key. Please check it and try again.");
        }

        if (!keys.Save(kind, key))
        {
            return new KeyResult(false, "We could not save that key. Please try again.");
        }

        return check == KeyCheck.Works
            ? new KeyResult(true, RotationText.KeyWorks)
            : new KeyResult(true, "Couldn't reach " + name + " right now. The key is saved; Couchbox will try again later.");
    }

    /// <summary>Forgets the key and switches its source off.</summary>
    public void RemoveKey(RotationKeyKind kind)
    {
        keys.Remove(kind);
        settings.Update(s => s.With(kind == RotationKeyKind.Unsplash ? RotationSourceKind.Unsplash : RotationSourceKind.Pexels, false));
    }
}

/// <summary>
/// The background loop: asks the engine for a look about once a minute (sooner while the stash fills, and at once when a
/// setting changes). While rotation is off it only waits: no timer that calls out and no network.
/// </summary>
public sealed class RotationService(RotationEngine engine, RotationSettingsStore settings) : BackgroundService
{
    private readonly SemaphoreSlim _wake = new(0, 1);

    /// <summary>Look again now (a setting or a key changed).</summary>
    public void Nudge()
    {
        try
        {
            _wake.Release();
        }
        catch (SemaphoreFullException)
        {
            // Already waiting to look.
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        settings.Changed += Nudge;
        try
        {
            // A moment after start, so the TV page is up before any work.
            await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken);
            while (!stoppingToken.IsCancellationRequested)
            {
                var wait = RotationLimits.Tick;
                try
                {
                    wait = await engine.TickAsync(stoppingToken);
                }
                catch (Exception e) when (e is not OperationCanceledException)
                {
                    Console.Error.WriteLine("couchbox-look: rotation looked again later");
                }

                // Off: nothing to do until it is turned on (a nudge wakes this at once).
                if (!settings.Current.Enabled)
                {
                    wait = TimeSpan.FromMinutes(10);
                }

                using var sleep = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
                var timer = Task.Delay(wait, sleep.Token);
                await Task.WhenAny(timer, _wake.WaitAsync(sleep.Token));
                sleep.Cancel();
            }
        }
        catch (OperationCanceledException)
        {
            // Stopping.
        }
        finally
        {
            settings.Changed -= Nudge;
        }
    }
}
