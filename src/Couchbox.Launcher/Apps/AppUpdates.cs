using Couchbox.Launcher.Apps.Host;
using Couchbox.Launcher.Updates;

namespace Couchbox.Launcher.Apps;

/// <summary>
/// One installed app that has something new to install. <see cref="Reason"/> is a short plain phrase. A new piece of the app itself
/// (its screens) has a <see cref="NewVersion"/> and the app's own What's new <see cref="Notes"/>; when that piece needs a newer Couchbox
/// than the box has, <see cref="NeedsCouchbox"/> is set and nothing of this app is installed until Couchbox is.
/// </summary>
public sealed record PendingAppUpdate(
    string Id,
    string Name,
    string Reason,
    string? NewVersion = null,
    IReadOnlyList<string>? Notes = null,
    bool NeedsCouchbox = false)
{
    public const string NeedsCouchboxSentence = "needs a Couchbox update first. It installs right after.";
    public const string NeedsNewerSentence = "needs a newer Couchbox than is out yet. It installs once that arrives.";

    /// <summary>The line the Updates screens show: "Retro Games: new arcade emulator", "Retro Games 1.2 — new N64 controller layout" or "Retro Games 1.3 needs a Couchbox update first. It installs right after."</summary>
    public string Line => Describe(couchboxUpdateOut: true);

    /// <summary>The app's own notes to list under the line (only when there are several; one note is part of the line).</summary>
    public IReadOnlyList<string> ListedNotes => !NeedsCouchbox && Notes is { Count: > 1 } notes ? notes : [];

    public string Describe(bool couchboxUpdateOut)
    {
        if (NewVersion is null)
        {
            return $"{Name}: {Reason}";
        }

        if (NeedsCouchbox)
        {
            return $"{Name} {NewVersion} {(couchboxUpdateOut ? NeedsCouchboxSentence : NeedsNewerSentence)}";
        }

        return Notes is { Count: 1 } one ? $"{Name} {NewVersion} — {one[0]}" : $"{Name} {NewVersion}";
    }
}

/// <summary>What the app update logic needs to know about this box: where app pieces live, which Couchbox this is, and which shared API numbers it runs.</summary>
public sealed record AppUpdateContext(AppsPaths Paths, SemVer Couchbox, IReadOnlyCollection<int> Supported, AppState? State = null);

/// <summary>What the Updates screens know about apps: what is pending, and whether any app is installed at all.</summary>
public sealed record AppUpdateReport(IReadOnlyList<PendingAppUpdate> Pending, bool AnyInstalled)
{
    public static AppUpdateReport None { get; } = new([], false);
}

/// <summary>
/// The one place that decides which installed apps need an update: the Store's Update button, the Updates screens
/// and the automatic updater all ask here. Retro Games needs one when its list names a core file that its install
/// record lacks (by name or checksum), which is what happens when a new emulator arrives with an OS update.
/// </summary>
public static class AppUpdates
{
    public const string NewArcadeEmulator = "new arcade emulator";
    public const string NewEmulatorFiles = "new emulator files";
    public const string NewVersion = "new version";

    /// <summary>The installed apps of this catalog that need an update, in catalog order. Empty on a box the apps are not for.</summary>
    public static IReadOnlyList<PendingAppUpdate> Pending(Catalog catalog, IReadOnlyList<InstalledApp> installed, string arch, AppUpdateContext? context = null)
    {
        var found = new List<PendingAppUpdate>();
        foreach (var app in catalog.Apps)
        {
            if (For(app, installed, arch, context) is { } pending)
            {
                found.Add(pending);
            }
        }

        return found;
    }

    /// <summary>Reads installed.json and the list in use.</summary>
    public static AppUpdateReport Report(ICatalogSource catalog, AppsPaths paths, string arch, AppUpdateContext? context = null)
    {
        var installed = InstalledStore.Read(paths);
        return new AppUpdateReport(Pending(catalog.Catalog, installed, arch, context), installed.Count > 0);
    }

    private static bool HasExtension(InstalledApp record, CatalogExtension wanted) =>
        record.Extensions?.Any(x => x.Ref == wanted.Ref && string.Equals(x.Commit, wanted.Commit, StringComparison.OrdinalIgnoreCase)) == true;

    /// <summary>The update this one app needs, or null (not installed, not for this box, a system app, or nothing missing).</summary>
    public static PendingAppUpdate? For(CatalogApp app, IReadOnlyList<InstalledApp> installed, string arch, AppUpdateContext? context = null)
    {
        var parts = Backend(app, installed, arch);
        if (context is not null && !app.IsSystem && app.Id is not null && app.SupportsArch(arch) && installed.Any(a => a.Id == app.Id)
            && AppPackages.Evaluate(app, context.Paths, context.Supported, context.Couchbox, context.State) is { } offer)
        {
            return new PendingAppUpdate(app.Id, offer.Name, parts?.Reason ?? NewVersion, offer.Version, offer.Notes, offer.Status == PackageStatus.NeedsCouchbox);
        }

        return parts;
    }

    private static PendingAppUpdate? Backend(CatalogApp app, IReadOnlyList<InstalledApp> installed, string arch)
    {
        if (app.IsSystem || string.IsNullOrEmpty(app.Id) || !app.SupportsArch(arch)
            || installed.FirstOrDefault(a => a.Id == app.Id) is not { } record)
        {
            return null;
        }

        if (app.Cores?.Files is { } files)
        {
            var have = record.Cores ?? [];
            var missing = files.Where(f => !have.Any(c => c.File == f.Name && string.Equals(c.Sha256, f.Sha256, StringComparison.OrdinalIgnoreCase))).ToList();
            if (missing.Count > 0)
            {
                var arcade = app.Arcade?.Core;
                var reason = arcade is not null && missing.Any(f => f.Name == arcade) ? NewArcadeEmulator : NewEmulatorFiles;
                return new PendingAppUpdate(app.Id, app.Name ?? app.Id, reason);
            }
        }

        // A flatpak app without cores (Plex) whose installed commit is not the one the list pins: a new tested version.
        // Retro Games keeps its own rule above, exactly as it was.
        // It is also pending when a pinned extension (the Intel VA-API driver) is missing from its record or pinned to another commit.
        if (app.Cores is null && app.Flatpak is { } flatpak
            && (flatpak.Commit is { Length: > 0 } pinned && !string.Equals(record.Commit, pinned, StringComparison.OrdinalIgnoreCase)
                || flatpak.ExtensionList.Any(e => !HasExtension(record, e))))
        {
            return new PendingAppUpdate(app.Id, app.Name ?? app.Id, NewVersion);
        }

        return null;
    }
}
