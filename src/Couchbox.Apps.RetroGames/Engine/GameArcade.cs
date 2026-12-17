using System.Text.RegularExpressions;

namespace Couchbox.Launcher.Apps;

/// <summary>
/// An arcade zip in an arcade folder that is not shown as a game, and why (a sentence from <see cref="Reasons"/>).
/// Nothing is moved: it stays in its folder, and the Needs attention list only tells about it.
/// </summary>
public sealed record HiddenArcade(string Path, string ReasonCode, string Reason);

/// <summary>Asks a folder scan to show arcade zips (in folders named Arcade, mame ...) as games of this system.</summary>
/// <param name="System">The arcade "system" from the catalog: its core and name.</param>
/// <param name="HiddenOnly">Only look for the zips that cannot be shown (the Needs attention list); no games are collected.</param>
public sealed record ArcadeScan(GameSystem System, bool HiddenOnly = false);

/// <summary>
/// Arcade games: MAME 2010 zips kept as they are in a folder named Arcade (Couchbox style) or mame (ES-DE style), the
/// names tidy-up files them under. A zip anywhere else behaves as it always did. What a zip is comes from the same
/// rules tidy-up uses (<see cref="TidyWalker.ClassifyToc"/>); a split clone also needs its parent zip (and a BIOS
/// zip such as neogeo.zip) in the SAME folder, because MAME looks for them beside the game.
/// </summary>
public static class ArcadeFolders
{
    /// <summary>The folder names tidy-up knows as arcade (the same as its Import folder hints), any capitals.</summary>
    public static readonly HashSet<string> Names = new(["arcade", "mame", "mame2010"], StringComparer.OrdinalIgnoreCase);

    private static readonly Regex Tags = new(@"\([^)]*\)|\[[^\]]*\]", RegexOptions.CultureInvariant);
    private static readonly Regex Spaces = new(@"\s+", RegexOptions.CultureInvariant);

    public static bool IsArcadeFolderName(string name) => Names.Contains(name);

    /// <summary>"Altered Beast (set 8, 8751 317-0078)" becomes "Altered Beast". Falls back to the set's own name.</summary>
    public static string FriendlyName(ArcadeSet set)
    {
        var cleaned = Spaces.Replace(Tags.Replace(set.Description, " "), " ").Trim();
        return cleaned.Length > 0 ? cleaned : set.Name;
    }

    /// <summary>What a pass over one arcade folder's archives found. Archives that are not shown are only counted, like elsewhere.</summary>
    public sealed record FolderResult(List<GameEntry> Games, List<HiddenArcade> Hidden, int Several);

    private sealed class Entry
    {
        public required string Path { get; init; }

        public required string Base { get; init; }

        public required bool IsZip { get; init; }

        public TidyWalker.ArchiveClass Class { get; set; } = new(CandidateKind.NotAGameFile);

        /// <summary>The first zip that is not there (or not usable) down this set's chain of parents, once it is known.</summary>
        public string? MissingZip { get; set; }

        public bool IsSet => Class.Kind == CandidateKind.Arcade;
    }

    /// <summary>
    /// Decides every .zip and .7z of ONE arcade folder (the paths are all in that folder). One game of another system
    /// inside an archive is that game, as it is anywhere. Several games inside is skipped and counted, as it is anywhere.
    /// </summary>
    public static FolderResult Resolve(IReadOnlyList<string> archives, IReadOnlyList<GameSystem> systems, GameSystem arcade)
    {
        var entries = new List<Entry>();
        foreach (var path in archives)
        {
            var e = new Entry
            {
                Path = path,
                Base = System.IO.Path.GetFileNameWithoutExtension(path),
                IsZip = path.EndsWith(".zip", StringComparison.OrdinalIgnoreCase),
            };
            e.Class = TidyWalker.ClassifyToc(GameArchives.ReadToc(path, systems), e.Base, !e.IsZip, systems);
            entries.Add(e);
        }

        // A parent or BIOS is found by name among the zips of this folder; a .7z is never one (MAME 2010 cannot read it).
        var zips = entries.Where(e => e.IsZip).GroupBy(e => e.Base, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var sets = entries.Where(e => e.IsSet).ToList();
        for (var changed = true; changed;)
        {
            changed = false;
            foreach (var e in sets.Where(s => s.MissingZip is null && s.Class.Set!.Needs is not null))
            {
                var need = e.Class.Set!.Needs!;
                if (!zips.TryGetValue(need, out var found) || !found.IsSet)
                {
                    e.MissingZip = need + ".zip";
                    changed = true;
                }
                else if (found.MissingZip is { } deeper)
                {
                    // The parent is there but cannot play either: name what is really missing.
                    e.MissingZip = deeper;
                    changed = true;
                }
            }
        }

        var games = new List<GameEntry>();
        var hidden = new List<HiddenArcade>();
        var several = 0;
        foreach (var e in entries)
        {
            switch (e.Class.Kind)
            {
                case CandidateKind.Cartridge:
                    var item = e.Class.Game!;
                    var system = e.Class.System!;
                    games.Add(new GameEntry(GameTitles.Clean(System.IO.Path.GetFileName(e.Path)), system.Id, system.Name, system.Core, e.Path, item.Name, item.Size, item.Crc, Engine: system.Engine));
                    break;
                case CandidateKind.SeveralGames:
                    several++;
                    break;
                case CandidateKind.NotAGameFile:
                    hidden.Add(new HiddenArcade(e.Path, Reasons.NotAGameFile, Reasons.NotAGameFileText));
                    break;
                case CandidateKind.NotPlayable:
                case CandidateKind.LeaveAlone:
                    hidden.Add(new HiddenArcade(e.Path, Reasons.NotPlayable, Reasons.NotPlayableText));
                    break;
                case CandidateKind.Arcade when e.Class.Set!.IsBios:
                    // A support file (neogeo.zip ...): not a game, and not listed anywhere.
                    break;
                case CandidateKind.Arcade when e.MissingZip is { } missing:
                    hidden.Add(new HiddenArcade(e.Path, Reasons.NeedsParent, Reasons.NeedsParentText(missing)));
                    break;
                case CandidateKind.Arcade:
                    var set = e.Class.Set!;
                    games.Add(new GameEntry(FriendlyName(set), arcade.Id, arcade.Name, arcade.Core, e.Path, ArtName: set.Description));
                    break;
            }
        }

        return new FolderResult(games, hidden, several);
    }
}
