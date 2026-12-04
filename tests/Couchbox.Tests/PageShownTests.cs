using System.Runtime.CompilerServices;
using Couchbox.Launcher.Diagnostics;
using Xunit;

namespace Couchbox.Tests;

internal static class PageShownTestSetup
{
    // Rendering MainLayout in other tests must not touch a real /run/couchbox.
    [ModuleInitializer]
    internal static void Init() =>
        Environment.SetEnvironmentVariable("COUCHBOX_PAGE_SHOWN_FILE", Path.Combine(Path.GetTempPath(), "couchbox-test-page-shown-" + Environment.ProcessId));
}

public class PageShownTests : IDisposable
{
    private readonly DirectoryInfo _dir = Directory.CreateTempSubdirectory("couchbox-pageshown-");

    public void Dispose() => _dir.Delete(true);

    [Fact]
    public void Writes_the_uptime_once_per_process()
    {
        var up = Path.Combine(_dir.FullName, "uptime");
        File.WriteAllText(up, "123.45 99.00\n");
        var marker = Path.Combine(_dir.FullName, "page-shown");
        var once = new PageShownMarker();
        once.Mark(marker, up);
        Assert.Equal("123", File.ReadAllText(marker).Trim());
        File.WriteAllText(up, "200.00 1.00\n");
        once.Mark(marker, up);
        Assert.Equal("123", File.ReadAllText(marker).Trim());
    }

    [Fact]
    public void Never_throws_and_does_not_create_the_directory()
    {
        var marker = Path.Combine(_dir.FullName, "missing", "page-shown");
        new PageShownMarker().Mark(marker, "/no/such/uptime");
        Assert.False(Directory.Exists(Path.Combine(_dir.FullName, "missing")));
        new PageShownMarker().Mark(_dir.FullName, "/no/such/uptime");
    }

    [Fact]
    public void The_path_can_be_overridden_by_the_environment()
    {
        Assert.Contains("couchbox-test-page-shown-", PageShownMarker.FilePath);
        Assert.Equal("/run/couchbox/page-shown", PageShownMarker.DefaultFile);
    }
}
