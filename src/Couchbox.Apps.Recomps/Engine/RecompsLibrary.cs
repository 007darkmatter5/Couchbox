namespace Couchbox.Launcher.Apps;

/// <summary>
/// The Recomps library: resolves the picked recomps folder, scans it on a pool thread with a time limit (a NAS that is off never freezes the
/// screen) and names what it finds from RecompLauncher's own catalog when that is known. Paths and names are never logged.
/// </summary>
public sealed class RecompsLibrary(RecompsFolderService folder, RecompsCatalog? catalog = null)
{
    public TimeSpan ScanTimeout { get; init; } = TimeSpan.FromSeconds(30);

    private RecompsScanResult? _recent;

    public RecompsFolderService Folder => folder;

    public RecompsCatalog? Catalog => catalog;

    public async Task<RecompsScanResult> ScanAsync(CancellationToken ct = default)
    {
        var (state, path) = await folder.ResolveAsync(ct);
        if (state != RecompsFolderState.Ok || path is null)
        {
            var empty = new RecompsScanResult(state switch
            {
                RecompsFolderState.NoPick => RecompsScanState.ChooseFolder,
                RecompsFolderState.Offline => RecompsScanState.Offline,
                _ => RecompsScanState.FolderMissing,
            }, []);
            return _recent = empty;
        }

        var (done, games) = await RomsPath.LookAsync(() => RecompsScanner.Scan(path, ct), ScanTimeout, ct);
        if (!done)
        {
            return _recent = new RecompsScanResult(RecompsScanState.Offline, []);
        }

        var named = (games ?? []).Select(g => catalog?.Identify(g) ?? g).ToList();
        return _recent = new RecompsScanResult(named.Count == 0 ? RecompsScanState.Empty : RecompsScanState.Found, named);
    }

    public RecompsScanResult? Recent => _recent;
}
