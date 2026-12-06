using Couchbox.Launcher.Folders;
using Xunit;

namespace Couchbox.Tests;

public class MountInfoTests
{
    private const string Path = "/mnt/couchbox/office-docs";

    private static string Line(string mountPoint, string fsType) =>
        $"101 29 0:55 / {mountPoint} rw,relatime shared:60 - {fsType} src rw";

    [Fact]
    public void An_autofs_entry_alone_is_not_a_mount() =>
        Assert.False(MountInfo.IsRealMountAt(Line(Path, "autofs"), Path));

    [Theory]
    [InlineData("cifs")]
    [InlineData("nfs")]
    [InlineData("nfs4")]
    public void A_real_file_system_at_the_path_is_a_mount(string fsType) =>
        Assert.True(MountInfo.IsRealMountAt(Line(Path, fsType), Path));

    [Fact]
    public void Autofs_with_cifs_stacked_on_it_is_a_mount()
    {
        var lines = new[] { Line(Path, "autofs"), Line(Path, "cifs") };
        Assert.Contains(lines, l => MountInfo.IsRealMountAt(l, Path));
    }

    [Fact]
    public void Escaped_spaces_in_the_path_still_match() =>
        Assert.True(MountInfo.IsRealMountAt(Line("/mnt/my\\040folder", "cifs"), "/mnt/my folder"));

    [Fact]
    public void Another_path_is_not_a_mount() =>
        Assert.False(MountInfo.IsRealMountAt(Line("/mnt/couchbox/other", "cifs"), Path));
}
