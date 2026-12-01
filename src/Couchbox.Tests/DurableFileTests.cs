using System.Xml.Linq;
using Couchbox.Games;
using Couchbox.Launcher.Hosting;
using Xunit;

namespace Couchbox.Tests;

public class DurableFileTests
{
    [Fact]
    public void A_replacement_is_complete_and_the_temp_file_is_gone()
    {
        var dir = Path.Combine(Path.GetTempPath(), "couchbox-durable-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var path = Path.Combine(dir, "games.cred");
            DurableFile.Write(path, "username=guest\npassword=\n", UnixFileMode.UserRead | UnixFileMode.UserWrite);
            DurableFile.Write(path, "username=cbuser\npassword=secret\n", UnixFileMode.UserRead | UnixFileMode.UserWrite);
            Assert.Equal("username=cbuser\npassword=secret\n", File.ReadAllText(path));
            Assert.False(File.Exists(path + ".next"));
            Assert.False(File.Exists(path + ".writing"));
            if (OperatingSystem.IsLinux())
            {
                Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(path));
            }

            var keys = new DurableKeyRepository(dir);
            keys.StoreElement(new XElement("key", new XAttribute("id", "1")), "key-sample");
            Assert.Contains(keys.GetAllElements(), element => element.Name.LocalName == "key");
            Assert.False(Directory.EnumerateFiles(dir, "*.next").Any());
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }
}
