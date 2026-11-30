using Couchbox.Launcher.Hosting;
using Xunit;

namespace Couchbox.Tests;

public class DataProtectionKeysTests
{
    [Fact]
    public void A_truncated_key_is_removed_and_a_real_key_stays()
    {
        var dir = Path.Combine(Path.GetTempPath(), "couchbox-keys-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var good = Path.Combine(dir, "key-good.xml");
            File.WriteAllText(good, "<key id=\"1\"><descriptor /></key>\n");
            File.WriteAllText(Path.Combine(dir, "key-empty.xml"), "");
            File.WriteAllText(Path.Combine(dir, "key-cut.xml"), "<key id=\"2\">");
            Assert.Equal(2, DataProtectionKeys.DropBroken(dir));
            Assert.True(File.Exists(good));
            Assert.False(File.Exists(Path.Combine(dir, "key-empty.xml")));
            Assert.False(File.Exists(Path.Combine(dir, "key-cut.xml")));
            Assert.Equal(0, DataProtectionKeys.DropBroken(dir));
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void A_missing_directory_is_left_alone()
    {
        var dir = Path.Combine(Path.GetTempPath(), "couchbox-keys-missing-" + Guid.NewGuid().ToString("N"));
        Assert.Equal(0, DataProtectionKeys.DropBroken(dir));
    }
}
