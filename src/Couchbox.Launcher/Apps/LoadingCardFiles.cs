using StbImageWriteSharp;
using WriteColor = StbImageWriteSharp.ColorComponents;

namespace Couchbox.Launcher.Apps;

/// <summary>
/// The files of the Loading card, written fresh before each game: RUNDIR/loading/card.png (the card), blank.png (a 1 x 1
/// transparent picture) and overlay.cfg (RetroArch's overlay list: card first, blank second; "OVERLAY_NEXT" on its stdin
/// switches from one to the other). The run folder is in RAM, belongs to the launcher and is read-only inside the game's sandbox.
/// Also the screenshot folder SAVES/.loading, the one place RetroArch may write to while the card is up.
/// Nothing here may stop a game from starting: every failure is "no card" (false), and what was written is removed again.
/// </summary>
public static class LoadingCardFiles
{
    public const string FolderName = "loading";
    public const string CardName = "card.png";
    public const string BlankName = "blank.png";
    public const string OverlayName = "overlay.cfg";
    public const string ShotsFolder = ".loading";

    /// <summary>Box art on a share that does not answer must not hold the game back: after this long the card is made without it.</summary>
    public static readonly TimeSpan ArtReadTimeout = TimeSpan.FromSeconds(1.5);

    public const long MaxArtBytes = 20 * 1024 * 1024;

    public static string Dir(GamesPaths games) => Path.Combine(games.RunDir, FolderName);

    public static string OverlayFile(GamesPaths games) => Path.Combine(Dir(games), OverlayName);

    public static string ShotsDir(AppsPaths apps) => Path.Combine(apps.SavesDir, ShotsFolder);

    /// <summary>RetroArch's overlay list. Both overlays are full screen and normalized; neither has any buttons.</summary>
    public static string OverlayText() =>
        "overlays = 2\n"
        + "overlay0_overlay = \"" + CardName + "\"\n"
        + "overlay0_full_screen = true\n"
        + "overlay0_normalized = true\n"
        + "overlay0_descs = 0\n"
        + "overlay1_overlay = \"" + BlankName + "\"\n"
        + "overlay1_full_screen = true\n"
        + "overlay1_normalized = true\n"
        + "overlay1_descs = 0\n";

    /// <summary>
    /// Clears the old files, draws the card (name, and the box art file if there is a readable one) and writes the three files, then
    /// makes the screenshot folder ready and empty. True when the overlay can be used. Never throws; on any failure nothing is left behind.
    /// </summary>
    public static async Task<bool> PrepareAsync(GamesPaths games, AppsPaths apps, string title, string? artPath, LoadingCardFont? font = null)
    {
        try
        {
            Clear(games);
            var art = artPath is null ? null : await ReadArtAsync(artPath, ArtReadTimeout);
            await Task.Run(() =>
            {
                var card = LoadingCardRenderer.RenderPng(title, art, font);
                Directory.CreateDirectory(Dir(games));
                File.WriteAllBytes(Path.Combine(Dir(games), CardName), card);
                File.WriteAllBytes(Path.Combine(Dir(games), BlankName), BlankPng());
                File.WriteAllText(OverlayFile(games), OverlayText());
                PrepareShots(apps);
            });
            return true;
        }
        catch (Exception)
        {
            Clear(games);
            return false;
        }
    }

    /// <summary>Removes the card files (the whole run-folder subfolder). Never throws.</summary>
    public static void Clear(GamesPaths games)
    {
        try
        {
            var dir = Dir(games);
            if (new DirectoryInfo(dir).LinkTarget is not null)
            {
                File.Delete(dir);
            }
            else if (Directory.Exists(dir))
            {
                Directory.Delete(dir, recursive: true);
            }
            else if (File.Exists(dir))
            {
                File.Delete(dir);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
    }

    /// <summary>
    /// SAVES/.loading as a real folder of the launcher's own (mode 0700, empty). It must exist before RetroArch starts or RetroArch
    /// ignores the setting. The game can write in the saves folder, so a link or file standing where the folder should be is removed, never followed.
    /// Throws when it can't.
    /// </summary>
    public static void PrepareShots(AppsPaths apps)
    {
        var dir = ShotsDir(apps);
        if (new DirectoryInfo(dir).LinkTarget is not null || File.Exists(dir))
        {
            File.Delete(dir);
        }

        Directory.CreateDirectory(dir, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        File.SetUnixFileMode(dir, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        EmptyShots(apps, throwOnError: true);
    }

    /// <summary>Takes everything out of SAVES/.loading (links inside are deleted, never followed). Never throws.</summary>
    public static void ClearShots(AppsPaths apps) => EmptyShots(apps, throwOnError: false);

    private static void EmptyShots(AppsPaths apps, bool throwOnError)
    {
        try
        {
            var dir = ShotsDir(apps);
            var info = new DirectoryInfo(dir);
            if (info.LinkTarget is not null)
            {
                // Someone put a link there: the link goes, what it points at is not touched.
                File.Delete(dir);
                return;
            }

            if (!info.Exists)
            {
                return;
            }

            foreach (var entry in info.EnumerateFileSystemInfos())
            {
                if (entry is DirectoryInfo sub && sub.LinkTarget is null)
                {
                    sub.Delete(recursive: true);
                }
                else
                {
                    entry.Delete();
                }
            }
        }
        catch (Exception e) when (!throwOnError && e is IOException or UnauthorizedAccessException)
        {
        }
    }

    private static byte[] BlankPng()
    {
        using var ms = new MemoryStream();
        new ImageWriter().WritePng(new byte[4], 1, 1, WriteColor.RedGreenBlueAlpha, ms);
        return ms.ToArray();
    }

    private static async Task<byte[]?> ReadArtAsync(string path, TimeSpan timeout)
    {
        var read = Task.Run(() =>
        {
            try
            {
                using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
                if (stream.Length is <= 0 or > MaxArtBytes)
                {
                    return null;
                }

                var bytes = new byte[stream.Length];
                stream.ReadExactly(bytes);
                return bytes;
            }
            catch (Exception)
            {
                return null;
            }
        });
        return await Task.WhenAny(read, Task.Delay(timeout)) == read ? await read : null;
    }
}
