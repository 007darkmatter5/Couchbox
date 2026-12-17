using System.Text.Json;

namespace Couchbox.Launcher.Apps;

/// <summary>How the Games page shows the games.</summary>
public enum GamesView
{
    Tiles,
    List,
}

/// <summary>
/// games-view.json in the Games app's config folder: {"view":"list"} or {"view":"tiles"}. Strict and never throws: a missing,
/// big, odd or unreadable file means tiles (what people had before). Written through a temp file and a rename, readable by
/// the launcher user only, like <see cref="LeaveGameStore"/>.
/// </summary>
public sealed class GamesViewStore(GamesPaths paths)
{
    public const int MaxBytes = 1024;

    private static readonly string[] Words = ["tiles", "list"];

    public GamesView Load()
    {
        try
        {
            var info = new FileInfo(paths.ViewFile);
            if (!info.Exists || info.Length > MaxBytes)
            {
                return GamesView.Tiles;
            }

            using var doc = JsonDocument.Parse(File.ReadAllBytes(paths.ViewFile));
            var root = doc.RootElement;
            if (root.ValueKind == JsonValueKind.Object
                && root.TryGetProperty("view", out var view)
                && view.ValueKind == JsonValueKind.String
                && Array.IndexOf(Words, view.GetString()) is var index and >= 0)
            {
                return (GamesView)index;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
        {
        }

        return GamesView.Tiles;
    }

    /// <summary>False when it could not be saved (the page still switches for this visit).</summary>
    public bool Save(GamesView view)
    {
        if (!Enum.IsDefined(view))
        {
            return false;
        }

        var temp = paths.ViewFile + ".tmp";
        try
        {
            Directory.CreateDirectory(paths.ConfigDir);
            File.WriteAllText(temp, "{\"view\":\"" + Words[(int)view] + "\"}\n");
            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(temp, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            }

            File.Move(temp, paths.ViewFile, overwrite: true);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
