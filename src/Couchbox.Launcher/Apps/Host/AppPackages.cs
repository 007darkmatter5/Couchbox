using Couchbox.Launcher.Updates;

namespace Couchbox.Launcher.Apps.Host;

public enum PackageStatus
{
    /// <summary>A newer piece of the app is on the list and fits this Couchbox: it can be installed now.</summary>
    Update,

    /// <summary>A newer piece is on the list but needs a newer Couchbox first.</summary>
    NeedsCouchbox,
}

/// <summary>A newer app piece the list offers for an installed app.</summary>
public sealed record PackageOffer(string Id, string Name, string Version, IReadOnlyList<string> Notes, PackageStatus Status, string? NeedsCouchbox);

/// <summary>The one place that decides whether the list offers an installed app a newer piece of its own (the launcher and the helper both ask here).</summary>
public static class AppPackages
{
    /// <summary>The newest copy on the box that this Couchbox can run (the image's or an installed one). Null when there is none.</summary>
    public static Version? BestOnDisk(AppsPaths paths, string id, IReadOnlyCollection<int> supported) =>
        AppHost.Order(AppHost.Discover(paths).Where(c => c.Manifest.Id == id), supported)
            .Select(c => c.Manifest.ParsedVersion).Cast<Version?>().FirstOrDefault();

    /// <summary>The offer for this app, or null when the list has no piece for it, the box already has that version or newer, or that version was set aside here.</summary>
    public static PackageOffer? Evaluate(CatalogApp app, AppsPaths paths, IReadOnlyCollection<int> supported, SemVer couchbox, AppState? state = null)
    {
        if (app.Id is null || app.Package is not { Downloadable: true } package || AppManifest.ParseVersion(package.Version) is not { } version)
        {
            return null;
        }

        var best = BestOnDisk(paths, app.Id, supported);
        if (best is not null && best >= version)
        {
            return null;
        }

        if ((state ?? new AppState(paths)).IsSetAside(app.Id, package.Version!))
        {
            return null;
        }

        var tooNew = !supported.Contains(package.Compat)
            || (SemVer.TryParse(package.NeedsCouchbox, out var needed) && needed > couchbox);
        return new PackageOffer(
            app.Id,
            app.Name ?? app.Id,
            package.Version!,
            package.NoteList,
            tooNew ? PackageStatus.NeedsCouchbox : PackageStatus.Update,
            package.NeedsCouchbox);
    }
}
