using Couchbox.Launcher.Folders;
using Couchbox.Launcher.Look;
using Couchbox.Launcher.Updates;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Xunit;

namespace Couchbox.Tests.Look;

/// <summary>0.6.27 as shipped: the image folder, the notes, the README, the version, and the launcher's wiring.</summary>
public sealed class RotationReleaseTests : IDisposable
{
    private readonly RotationRig _rig = new();

    public void Dispose() => _rig.Dispose();

    private static string Repo(string relative) =>
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "../../../../..", relative));

    [Fact]
    public void The_image_makes_and_repairs_the_rotation_folder_0700_for_the_launcher_user()
    {
        var text = Repo("image/mkosi.extra/etc/tmpfiles.d/couchbox.conf");
        Assert.Contains("d /var/lib/couchbox/look/rotation 0700 couch couch -", text);
        Assert.Contains("Z /var/lib/couchbox/look/rotation - couch couch -", text);
        Assert.Contains("d /var/lib/couchbox/look 0700 couch couch -", text);
    }

    [Fact]
    public void The_image_has_the_current_version()
    {
        Assert.Contains("ImageVersion=0.6.35", Repo("image/mkosi.conf"));
    }

    [Fact]
    public void The_notes_are_plain_bullets_with_nothing_about_what_did_not_change()
    {
        var lines = Repo("whats-new/0.6.27.md").Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(8, lines.Length);
        Assert.All(lines, l =>
        {
            Assert.StartsWith("- ", l);
            Assert.True(l.TrimEnd('\r')[2..].Length <= UpdateList.MaxNoteChars, l);
            Assert.DoesNotContain("**", l);
            Assert.DoesNotContain("did not change", l, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("nothing else", l, StringComparison.OrdinalIgnoreCase);
        });
        Assert.StartsWith("- New: rotating backgrounds.", lines[0]);
        Assert.Contains("off until you turn it on", lines[^1]);
    }

    [Fact]
    public void The_README_has_the_section_with_the_hosts_the_keys_and_the_limits()
    {
        var readme = Repo("README.md");
        var section = readme[readme.IndexOf("## Rotating backgrounds (0.6.27)", StringComparison.Ordinal)..];
        section = section[..section.IndexOf("### Releasing", StringComparison.Ordinal)];
        foreach (var host in new[] { "images-api.nasa.gov", "images-assets.nasa.gov", "commons.wikimedia.org", "upload.wikimedia.org", "thumb.wikimedia.org", "api.unsplash.com", "images.unsplash.com", "api.pexels.com", "images.pexels.com" })
        {
            Assert.Contains(host, section);
        }

        Assert.Contains("keys.json", section);
        Assert.Contains("never logged", section);
        Assert.Contains("50 pictures and 300 MB", section);
        Assert.Contains("1 GB free", section);
    }

    [Fact]
    public void No_new_package_or_native_library_came_with_rotation()
    {
        var csproj = Repo("src/Couchbox.Launcher/Couchbox.Launcher.csproj");
        Assert.Equal(5, System.Text.RegularExpressions.Regex.Matches(csproj, "<PackageReference ").Count);
    }

    [Fact]
    public void The_source_files_log_no_path_key_address_or_name()
    {
        foreach (var file in Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "../../../../..", "src/Couchbox.Launcher/Look/Rotation"), "*.cs"))
        {
            foreach (var line in File.ReadAllLines(file).Where(l => l.Contains("Console.Error") || l.Contains("Console.Write")))
            {
                // Only fixed sentences: no interpolation, no variables.
                Assert.Matches("Console\\.(Error\\.)?WriteLine\\(\"couchbox-look: [a-z ]+\"\\);", line.Trim());
            }
        }
    }

    [Fact]
    public async Task The_launcher_wiring_builds_everything_and_does_nothing_while_off()
    {
        var look = Path.Combine(_rig.Root, "wired");
        var paths = new UpdatePaths
        {
            VersionFile = Path.Combine(_rig.Root, "version"),
            OsRelease = Path.Combine(_rig.Root, "os-release"),
            StateDir = Path.Combine(_rig.Root, "state"),
            StatusDir = Path.Combine(_rig.Root, "status"),
            RunDir = Path.Combine(_rig.Root, "run"),
        };
        File.WriteAllText(paths.VersionFile, "0.6.27\n");
        var services = new ServiceCollection();
        services.AddSingleton(new LookPaths { Directory = look });
        services.AddSingleton(new UpdateService(paths, new NoChecker()));
        services.AddSingleton<IFolderClient>(new MockFolderClient());
        services.AddRotatingBackgrounds();
        await using var provider = services.BuildServiceProvider();

        var store = provider.GetRequiredService<LookStore>();
        var engine = provider.GetRequiredService<RotationEngine>();
        Assert.Same(engine, store.Rotation);
        Assert.False(provider.GetRequiredService<RotationSettingsStore>().Current.Enabled);
        Assert.NotNull(provider.GetRequiredService<RotationControl>());
        Assert.Contains(provider.GetServices<IHostedService>(), s => s is RotationService);

        await engine.TickAsync(default);
        Assert.False(Directory.Exists(Path.Combine(look, "rotation")));
        Assert.Null(store.Current);
        Assert.Null(store.Credit);
    }

    private sealed class NoChecker : IUpdateChecker
    {
        public Task<UpdateOffer?> CheckAsync(CancellationToken cancellation) => Task.FromResult<UpdateOffer?>(null);
    }
}
