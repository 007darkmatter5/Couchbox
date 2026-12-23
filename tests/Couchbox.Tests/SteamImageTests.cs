using System.Text.RegularExpressions;
using Couchbox.Launcher.Apps;
using Couchbox.Launcher.Bluetooth;
using Couchbox.Launcher.Diagnostics;
using Xunit;

namespace Couchbox.Tests;

/// <summary>0.6.65: what the PC image carries for Steam (controller access, PipeWire on the shared dmix, the library mount) and what it leaves alone.</summary>
public class SteamImageTests
{
    private static string Root => CollectorHarness.RepoRoot();

    private static string Read(string relative) => File.ReadAllText(Path.Combine(Root, relative));

    private static string Pc(string relative) => Read("image/pc-extra/" + relative);

    [Fact]
    public void The_version_is_0_6_65_and_the_notes_only_say_what_changed_in_plain_words()
    {
        Assert.Contains("ImageVersion=0.6.65", Read("image/mkosi.conf"));
        var lines = Read("whats-new/0.6.65.md").Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.InRange(lines.Length, 2, 5);
        Assert.All(lines, l => Assert.StartsWith("- ", l));
        Assert.All(lines, l => Assert.True(l.Length <= 200));
        var text = string.Join('\n', lines).ToLowerInvariant();
        foreach (var jargon in new[] { "uinput", "pipewire", "dmix", "alsa", "udev", "flatpak", "linux" })
        {
            Assert.DoesNotContain(jargon, text);
        }

        // Mark's rule: never a line about what did not change.
        Assert.DoesNotContain("unchanged", text);
        Assert.DoesNotContain("no change", text);
        Assert.DoesNotContain("still ", text);
        Assert.DoesNotContain("not ", text);
        Assert.Contains("controllers", text);
        Assert.Contains("sound", text);
        Assert.Contains("steam", text);
    }

    [Fact]
    public void The_uinput_module_loads_at_boot_and_its_device_belongs_to_group_input()
    {
        Assert.Contains("\nuinput\n", "\n" + string.Join('\n', Pc("etc/modules-load.d/couchbox-uinput.conf").Split('\n').Where(l => !l.StartsWith('#'))));
        var rule = Pc("usr/lib/udev/rules.d/59-couchbox-uinput.rules");
        Assert.Contains("KERNEL==\"uinput\", SUBSYSTEM==\"misc\", GROUP=\"input\", MODE=\"0660\"", rule);
        Assert.Contains("static_node=uinput", rule);
    }

    [Fact]
    public void Valves_steam_device_rules_are_there_unchanged_with_their_licence_noted()
    {
        var rules = Pc("usr/lib/udev/rules.d/60-steam-input.rules");
        Assert.Contains("ValveSoftware/steam-devices", rules);
        Assert.Contains("MIT", rules);
        Assert.Contains("ATTRS{idVendor}==\"28de\"", rules);
        Assert.Contains("KERNEL==\"hidraw*\"", rules);
        // Sorted before the Couchbox rule files that need to win or lose nothing: 59 sets the group first, 60 only tags.
        Assert.True(string.CompareOrdinal("59-couchbox-uinput.rules", "60-steam-input.rules") < 0);
        Assert.DoesNotContain("GROUP=", string.Join('\n', rules.Split('\n').Where(l => l.Contains("\"uinput\"", StringComparison.Ordinal))));
    }

    [Fact]
    public void PipeWire_has_one_output_the_shared_dmix_and_wireplumber_never_touches_the_card()
    {
        var sink = Pc("etc/pipewire/pipewire.conf.d/10-couchbox-dmix-sink.conf");
        Assert.Contains("api.alsa.pcm.sink", sink);
        Assert.Contains("api.alsa.path    = \"couchbox_out\"", sink);
        Assert.Contains("media.class      = \"Audio/Sink\"", sink);
        Assert.Contains("node.pause-on-idle = true", sink);
        // The daemon survives a missing dmix (no card, or the pick has not run yet).
        Assert.Contains("flags = [ nofail ]", sink);
        var wp = Pc("etc/wireplumber/wireplumber.conf.d/50-couchbox-no-alsa-monitor.conf");
        Assert.Contains("monitor.alsa = disabled", wp);
        Assert.Contains("monitor.bluez = disabled", wp);
    }

    [Fact]
    public void The_PC_image_adds_pipewire_pulse_and_wireplumber_and_the_Pi_images_do_not()
    {
        var pc = Read("image/mkosi.conf.d/10-pc.conf");
        foreach (var package in new[] { "pipewire", "pipewire-pulse", "wireplumber" })
        {
            Assert.Matches("(?m)^\\s+" + Regex.Escape(package) + "\\s*$", pc);
        }

        Assert.DoesNotContain("pipewire", Read("image/mkosi.conf.d/10-pi.conf"), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("pipewire", Read("image/mkosi.conf"), StringComparison.OrdinalIgnoreCase);
        var post = Read("image/mkosi.postinst.chroot");
        Assert.Contains("systemctl --global enable pipewire.socket pipewire-pulse.socket wireplumber.service", post);
        // Started by its sockets, never at login: the links into default.target are taken out again.
        Assert.Contains("rm -f /etc/systemd/user/default.target.wants/pipewire.service", post);
        Assert.Contains("/etc/systemd/user/default.target.wants/pipewire-pulse.service", post);
        // That enabling is inside the PC-only block.
        Assert.True(post.IndexOf("pipewire.socket", StringComparison.Ordinal) > post.IndexOf("DISTRIBUTION_ARCHITECTURE:-} == amd64", StringComparison.Ordinal));
    }

    [Fact]
    public void The_PC_only_files_are_added_to_the_PC_rootfs_and_not_to_the_Pi_ones()
    {
        var build = Read("build.sh");
        var pcLines = build.Split('\n').Where(l => l.Contains("rootfs x86-64", StringComparison.Ordinal)).ToList();
        Assert.NotEmpty(pcLines);
        Assert.All(pcLines, l => Assert.Contains("--extra-tree=\"$(pwd)/image/pc-extra\"", l));
        Assert.All(build.Split('\n').Where(l => l.Contains("rootfs arm64", StringComparison.Ordinal)), l => Assert.DoesNotContain("pc-extra", l));
    }

    [Fact]
    public void The_library_is_a_bind_mount_of_a_data_partition_folder_with_exec_allowed_that_never_holds_the_boot()
    {
        var unit = Pc("etc/systemd/system/mnt-steam\\x2dlibrary.mount");
        Assert.Contains("What=/var/lib/couchbox/steam-library", unit);
        Assert.Contains("Where=/mnt/steam-library", unit);
        Assert.Contains("Type=none", unit);
        Assert.Matches("Options=bind(,exec)?\\s", unit);
        Assert.DoesNotContain("noexec", unit.Replace("so nobody adds noexec", string.Empty, StringComparison.Ordinal));
        Assert.Contains("After=var-lib-couchbox.mount", unit);
        // A mount unit is by default Before=local-fs.target, and tmpfiles-setup is After=local-fs.target: ordering the mount after tmpfiles
        // without DefaultDependencies=no makes a loop, and systemd drops a job (CI saw /var/lib/couchbox/keys never made, the launcher in a crash loop).
        Assert.Matches("(?m)^DefaultDependencies=no\\s*$", unit);
        Assert.DoesNotContain("local-fs.target", string.Join('\n', unit.Split('\n').Where(l => !l.StartsWith('#'))));
        Assert.Contains("ConditionPathIsDirectory=/var/lib/couchbox/steam-library", unit);
        Assert.Contains("ConditionPathIsDirectory=/mnt/steam-library", unit);
        Assert.Contains("WantedBy=multi-user.target", unit);
        // Nothing requires it, so a missing data partition cannot stop a boot.
        Assert.DoesNotContain("Requires=", unit);
        Assert.DoesNotContain("RequiredBy", unit);
        var link = Path.Combine(Root, "image/pc-extra/etc/systemd/system/multi-user.target.wants/mnt-steam\\x2dlibrary.mount");
        Assert.NotNull(new FileInfo(link).LinkTarget);
        Assert.Contains("d /var/lib/couchbox/steam-library 0755 couch couch -", Pc("etc/tmpfiles.d/couchbox-steam.conf"));
        Assert.Contains("mkdir -p /mnt/steam-library", Read("image/mkosi.postinst.chroot"));
    }

    [Fact]
    public void The_mount_point_matches_what_the_launcher_and_the_unit_name_say()
    {
        Assert.Equal("/mnt/steam-library", SteamApp.LibraryDir);
        // systemd's name for /mnt/steam-library: the dash inside "steam-library" is escaped.
        Assert.True(File.Exists(Path.Combine(Root, "image/pc-extra/etc/systemd/system/mnt-steam\\x2dlibrary.mount")));
    }

    [Fact]
    public void The_dmix_the_picker_writes_and_the_one_in_the_sandboxes_agree_so_clients_can_share_it()
    {
        // Same ipc_key, period and buffer as PlexFiles.AsoundRc, which Plex, RetroArch and the chime use.
        var plex = PlexFiles.AsoundRc("plughw:CARD=Intel,DEV=0", new SoundPaths { SoundDir = Path.Combine(Path.GetTempPath(), "nonexistent-" + Guid.NewGuid().ToString("N")) })!;
        var script = Read("image/mkosi.extra/usr/lib/couchbox/couchbox-sound");
        foreach (var line in new[] { "ipc_key 7340201", "ipc_perm 0666", "period_size 1024", "buffer_size 8192" })
        {
            Assert.Contains(line, plex);
            Assert.Contains(line, script);
        }

        Assert.Contains("pcm \"hw:CARD=Intel,DEV=0\"\n        rate 48000\n        channels 2\n        format S32_LE", plex);
    }

    [Fact]
    public void The_pick_service_and_the_choice_watcher_already_cover_a_change_in_settings()
    {
        // Settings, Sound output writes the choice file; this path unit starts the pick; the pick restarts PipeWire when the output changed.
        Assert.Contains("PathChanged=/var/lib/couchbox/sound/choice", Read("image/mkosi.extra/etc/systemd/system/couchbox-sound-choice.path"));
        Assert.Contains("try-restart pipewire.service wireplumber.service pipewire-pulse.service", Read("image/mkosi.extra/usr/lib/couchbox/couchbox-sound"));
    }

    [Fact]
    public void The_build_workflow_checks_the_picker_still_parses()
    {
        Assert.Contains("bash -n image/mkosi.extra/usr/lib/couchbox/couchbox-sound", Read(".github/workflows/image.yml"));
    }

    [Fact]
    public void Bluetooth_sound_is_still_reported_as_not_ready_because_wireplumber_has_bluetooth_switched_off()
    {
        Assert.Equal("/etc/wireplumber/wireplumber.conf.d/50-couchbox-no-alsa-monitor.conf", BluetoothCore.SteamOnlyPipeWireMarker);
        Assert.True(File.Exists(Path.Combine(Root, "image/pc-extra" + BluetoothCore.SteamOnlyPipeWireMarker)));
    }
}

public class SharedSoundTests : IDisposable
{
    private readonly DirectoryInfo _dir = Directory.CreateTempSubdirectory("couchbox-shared-");
    private readonly List<string> _log = [];

    public SharedSoundTests()
    {
        Paths = new SoundPaths { SoundDir = Path.Combine(_dir.FullName, "sound"), RunDir = Path.Combine(_dir.FullName, "run"), HomeDir = Path.Combine(_dir.FullName, "home") };
        Directory.CreateDirectory(Paths.SoundDir);
        File.WriteAllText(Paths.OutputFile, "state=ok\ncard=Intel\ndevice=0\nlabel=TV (HDMI)\n");
        File.WriteAllText(Paths.OutputsFile, "Intel:0\u001fTV (HDMI)\u001fIntel\u001f0\u001fhdmi\u001fyes\n");
    }

    private SoundPaths Paths { get; }

    public void Dispose() => _dir.Delete(true);

    private void Shared() => File.WriteAllText(Paths.HostConfFile, "pcm.couchbox_out {\n type dmix\n}\npcm.!default {\n type plug\n slave.pcm \"couchbox_out\"\n}\n");

    [Fact]
    public void Without_the_shared_dmix_retroarch_keeps_its_device_and_nothing_is_written()
    {
        Assert.False(SharedSound.IsActive(Paths));
        Assert.Equal("plughw:CARD=Intel,DEV=0", SharedSound.ForRetroArch("plughw:CARD=Intel,DEV=0", Paths, _log.Add));
        Assert.False(File.Exists(SharedSound.RetroArchRc(Paths)));
        File.WriteAllText(Paths.HostConfFile, "pcm.!default {\n type plug\n slave.pcm \"hw:CARD=Intel,DEV=0\"\n}\n");
        Assert.False(SharedSound.IsActive(Paths));
    }

    [Fact]
    public void With_the_shared_dmix_retroarch_plays_on_couchbox_out_with_the_same_setup_in_its_sandbox_as_plex()
    {
        Shared();
        Assert.True(SharedSound.IsActive(Paths));
        Assert.Equal("couchbox_out", SharedSound.ForRetroArch("plughw:CARD=Intel,DEV=0", Paths, _log.Add));
        var rc = File.ReadAllText(SharedSound.RetroArchRc(Paths));
        Assert.Equal(PlexFiles.AsoundRc("plughw:CARD=Intel,DEV=0", Paths), rc);
        Assert.EndsWith("/home/.var/app/org.libretro.RetroArch/config/alsa/asoundrc", SharedSound.RetroArchRc(Paths));
        Assert.Contains("type dmix", rc);
    }

    [Fact]
    public void An_output_chosen_for_retro_games_alone_on_another_card_keeps_the_old_exclusive_device()
    {
        Shared();
        Assert.Equal("plughw:CARD=USB,DEV=0", SharedSound.ForRetroArch("plughw:CARD=USB,DEV=0", Paths, _log.Add));
        Assert.False(File.Exists(SharedSound.RetroArchRc(Paths)));
    }

    [Fact]
    public void No_sound_output_stays_no_sound_output_and_a_pi_hdmi_device_is_left_alone()
    {
        Shared();
        Assert.Null(SharedSound.ForRetroArch(null, Paths, _log.Add));
        File.WriteAllText(Paths.OutputFile, "state=ok\ncard=vc4hdmi0\ndevice=0\nlabel=TV (HDMI)\n");
        Assert.Equal("sysdefault:CARD=vc4hdmi0", SharedSound.ForRetroArch("sysdefault:CARD=vc4hdmi0", Paths, _log.Add));
    }

    [Fact]
    public void A_sandbox_folder_that_cannot_be_written_keeps_the_old_device_and_says_so_without_throwing()
    {
        Shared();
        File.WriteAllText(Path.Combine(_dir.FullName, "home"), "a file where the folder should be");
        Assert.Equal("plughw:CARD=Intel,DEV=0", SharedSound.ForRetroArch("plughw:CARD=Intel,DEV=0", Paths, _log.Add));
        Assert.Contains(_log, l => l.Contains("could not write the shared sound setup", StringComparison.Ordinal));
    }

    [Fact]
    public void Only_the_RetroArch_engine_is_sent_to_the_shared_dmix_by_the_game_player()
    {
        var source = File.ReadAllText(Path.Combine(CollectorHarness.RepoRoot(), "src/Couchbox.Launcher/Apps/GamePlayer.cs"));
        Assert.Contains("engine.Id == SharedSound.RetroArchEngineId", source);
        Assert.Equal("retroarch", SharedSound.RetroArchEngineId);
    }
}
