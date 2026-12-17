namespace Couchbox.Launcher.Apps;

/// <summary>One game found in a Games folder. The path stays in memory: it is never logged or reported.</summary>
public sealed record GameEntry(string Title, string SystemId, string SystemName, string Core, string Path,
    string? InnerName = null, long? InnerSize = null, string? InnerCrc = null, string? ArtName = null, string? Engine = null)
{
    // Engine: the id of the runner that plays this game (see IGameEngine); null is RetroArch, as every game was before 0.6.50.
    // ArtName: for an arcade game, the MAME description ("Altered Beast (set 8, 8751 317-0078)"), the name its libretro
    // box art is listed under. Null for every other game.

    /// <summary>
    /// For a game inside a .zip or .7z: the entry's name (folders inside the archive included), its size and its
    /// CRC32 (8 upper-case hex) as the archive's table of contents says. Null for a plain file. Path is the archive.
    /// </summary>
    public bool IsArchived => InnerName is not null;

    /// <summary>The inner file's name without folders: what an archived game's art is matched by when the archive name finds nothing.</summary>
    public string? InnerFileName => InnerName is null ? null : System.IO.Path.GetFileName(InnerName.Replace('\\', '/'));

    public string? InnerBase => InnerFileName is { Length: > 0 } n ? System.IO.Path.GetFileNameWithoutExtension(n) : null;

    /// <summary>The names art is looked up by, best first: the archive's own name, then the inner file's.</summary>
    public IReadOnlyList<string> ArtBases =>
        InnerBase is { Length: > 0 } inner && !string.Equals(inner, FileBase, StringComparison.Ordinal) ? [FileBase, inner] : [FileBase];

    public string Folder => System.IO.Path.GetDirectoryName(Path) ?? "/";

    /// <summary>The whole file name without the extension, tags included: what art is matched by.</summary>
    public string FileBase => System.IO.Path.GetFileNameWithoutExtension(Path);

    public string FileName => System.IO.Path.GetFileName(Path);
}

/// <summary>A cheap look at a folder that cannot hang the caller, even on a NAS that has gone away.</summary>
public static class FolderProbe
{
    public static async Task<bool> AnswersAsync(string path, TimeSpan timeout, CancellationToken ct = default)
    {
        var probe = Task.Run(() =>
        {
            try
            {
                return Directory.Exists(path);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return false;
            }
        });
        var done = await Task.WhenAny(probe, Task.Delay(timeout, ct));
        return done == probe && await probe;
    }
}
