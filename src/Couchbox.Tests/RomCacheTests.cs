using Couchbox.Games;
using Xunit;

namespace Couchbox.Tests;

public class RomCacheTests
{
    [Fact]
    public void The_budget_is_the_lower_of_100_gib_and_free_space_above_8_gib()
    {
        Assert.Equal(12L * 1024 * 1024 * 1024, RomCache.Budget(20L * 1024 * 1024 * 1024, 0));
        Assert.Equal(RomCache.CeilingBytes, RomCache.Budget(200L * 1024 * 1024 * 1024, 0));
        Assert.Equal(0, RomCache.Budget(RomCache.ReserveBytes, 0));
    }

    [Fact]
    public void Eviction_drops_incomplete_copies_before_recent_games()
    {
        var entries = new List<CacheEntry>
        {
            new("/c/partial", "old", false, "2020", 50),
            new("/c/ancient", "old2", true, "2021", 40),
            new("/c/running", "now", true, "2026", 40),
        };
        for (var i = 0; i < 8; i++)
        {
            entries.Add(new CacheEntry("/c/pin" + i, "pin" + i, true, "2025-0" + i, 10));
        }

        var drop = RomCache.ChooseEvictions(entries, budget: 80, runningGameId: "now");
        Assert.Equal("/c/partial", drop[0].Path);
        Assert.Contains(drop, entry => entry.Path == "/c/ancient");
        Assert.DoesNotContain(drop, entry => entry.Path == "/c/running");
    }

    [Fact]
    public async Task A_finished_copy_is_what_plays_next_and_a_bad_hash_is_discarded()
    {
        var root = Path.Combine(Path.GetTempPath(), "couchbox-cache-" + Guid.NewGuid().ToString("N"));
        try
        {
            var library = Path.Combine(root, "library");
            var data = Path.Combine(root, "data");
            var rom = Path.Combine(library, "snes", "quest.sfc");
            Directory.CreateDirectory(Path.GetDirectoryName(rom)!);
            File.WriteAllBytes(rom, "quest-bytes"u8.ToArray());
            var coreDir = Path.Combine(root, "cores");
            Directory.CreateDirectory(coreDir);
            File.WriteAllBytes(Path.Combine(coreDir, "snes9x_libretro.so"), [1, 2, 3]);
            var retroarch = Path.Combine(root, "retroarch");
            File.WriteAllText(retroarch, "bin");
            var system = new GameSystem("snes", "Super Nintendo", "Snes9x", "1", ["sfc"], [], [], false);
            var game = new LibraryGame(
                "quest", "snes", "Quest", "quest", "USA", 1995, 1, null, "filename", false,
                [new LibraryRom("snes/quest.sfc", "primary", 11, "stamp", null, null, null)]);
            var first = RetroArchPlan.Create(game, system, library, data, false, retroarch, [coreDir], root);
            Assert.EndsWith(Path.Combine("play", "quest", "couchbox.sfc"), first.Arguments[^1]);
            Assert.Equal(Path.GetFullPath(rom), File.ResolveLinkTarget(first.Arguments[^1], returnFinalTarget: true)!.FullName);

            var cached = await RomCache.CopyAsync(rom, Path.Combine(data, "cache"), "snes", ".sfc");
            Assert.True(RomCache.HashMatchesName(cached!));
            var again = game with
            {
                Roms = [new LibraryRom("snes/quest.sfc", "primary", 11, "stamp", null, null, null, cached, true)],
            };
            var second = RetroArchPlan.Create(again, system, library, data, false, retroarch, [coreDir], root);
            Assert.Equal(first.Arguments[^1], second.Arguments[^1]);
            Assert.Equal(Path.GetFullPath(cached!), File.ResolveLinkTarget(second.Arguments[^1], returnFinalTarget: true)!.FullName);

            File.WriteAllBytes(cached!, "not-the-same"u8.ToArray());
            var broken = RetroArchPlan.Create(again, system, "", data, false, retroarch, [coreDir], root);
            Assert.False(broken.CanPlay);
            Assert.Equal(RomCache.DamagedLine, broken.Reason);
            Assert.False(File.Exists(cached));
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }
}
