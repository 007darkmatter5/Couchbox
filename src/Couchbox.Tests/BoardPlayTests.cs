using Couchbox.Games;
using Xunit;

namespace Couchbox.Tests;

public class BoardPlayTests
{
    [Fact]
    public void Pi_4_hides_play_for_the_heavy_systems_and_keeps_the_sentence()
    {
        var text = File.ReadAllText(Path.Combine(
            FindRepo(), "config", "games", "boards", "pi4.toml"));
        var blocked = BoardPlay.ParseBlocked(text);
        Assert.Contains("gc", blocked);
        Assert.Contains("wii", blocked);
        Assert.Contains("ps2", blocked);
        Assert.Contains("n3ds", blocked);
        Assert.DoesNotContain("snes", blocked);
        Assert.Equal("Not playable on this platform", BoardPlay.NotPlayable);

        var root = Path.Combine(Path.GetTempPath(), "couchbox-board-" + Guid.NewGuid().ToString("n"));
        Directory.CreateDirectory(root);
        try
        {
            BoardPlay.Directory = root;
            File.WriteAllText(Path.Combine(root, "rpi4.toml"), text);
            Assert.True(BoardPlay.IsBlocked("rpi4", "ps2"));
            Assert.False(BoardPlay.IsBlocked("rpi4", "snes"));
            Assert.False(BoardPlay.IsBlocked("x86_64", "ps2"));
            Assert.False(BoardPlay.IsBlocked("", "ps2"));
        }
        finally
        {
            BoardPlay.Directory = "/usr/share/couchbox/boards";
            Directory.Delete(root, true);
        }
    }

    private static string FindRepo()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "config", "games", "boards", "pi4.toml")))
            {
                return dir.FullName;
            }

            dir = dir.Parent;
        }

        throw new InvalidOperationException("repo root not found");
    }
}
