using Xunit;

namespace Couchbox.Tests;

/// <summary>Diagnostic mode (0.6.6), image side: key-only SSH, off by default, only while the helper says so.</summary>
public class RemoteImageTests
{
    private static string Read(string relative) =>
        File.ReadAllText(Path.Combine(CollectorHarness.RepoRoot(), relative));

    private static string[] Lines(string relative) =>
        Read(relative).Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0 && !l.StartsWith('#')).ToArray();

    private const string Units = "image/mkosi.extra/etc/systemd/system/";
    private const string Helper = "image/mkosi.extra/usr/lib/couchbox/couchbox-remote";

    [Fact]
    public void The_image_installs_openssh_and_sudo_and_names_the_version()
    {
        var conf = Read("image/mkosi.conf");
        Assert.Contains("openssh-server", conf);
        Assert.Matches(@"(?m)^\s+sudo\s*$", conf);
        Assert.Contains("ImageVersion=0.6.11", conf);
    }

    [Fact]
    public void Sshd_is_key_only_for_the_one_admin_account()
    {
        var lines = Lines("image/mkosi.extra/etc/ssh/sshd_config.d/couchbox.conf");
        foreach (var expected in new[]
        {
            "HostKey /var/lib/couchbox/remote/hostkeys/ssh_host_ed25519_key",
            "AllowUsers cbxadmin", "PermitRootLogin no", "PasswordAuthentication no",
            "KbdInteractiveAuthentication no", "AuthenticationMethods publickey", "PubkeyAuthentication yes",
            "AuthorizedKeysFile /usr/lib/couchbox/remote/authorized_keys", "UsePAM yes", "X11Forwarding no",
            "PermitEmptyPasswords no", "MaxAuthTries 3", "LoginGraceTime 30",
        })
        {
            Assert.Contains(expected, lines);
        }
    }

    [Fact]
    public void Exactly_one_public_key_is_authorized()
    {
        var lines = Lines("image/mkosi.extra/usr/lib/couchbox/remote/authorized_keys");
        Assert.Equal(["ssh-ed25519 AAAAC3NzaC1lZDI1NTE5AAAAIN7utYMUo4qO4BsT3w96FcEZDN69SKlxfMM/7J7/ERI3 couchbox-admin@grokbot"], lines);
    }

    [Fact]
    public void The_admin_account_is_pinned_and_has_passwordless_sudo()
    {
        var lines = Lines("image/mkosi.extra/etc/sysusers.d/couchbox.conf");
        var g = Array.FindIndex(lines, l => l == "g cbxadmin 1500");
        var u = Array.FindIndex(lines, l => l.StartsWith("u cbxadmin 1500:1500 "));
        Assert.True(g >= 0 && g < u, "group first, then user");
        Assert.Contains("/var/lib/couchbox/remote/home /bin/bash", lines[u]);
        Assert.Equal(["cbxadmin ALL=(ALL) NOPASSWD: ALL"], Lines("image/mkosi.extra/etc/sudoers.d/cbxadmin"));
        Assert.Contains("chmod 440 /etc/sudoers.d/cbxadmin", Read("image/mkosi.postinst.chroot"));
    }

    [Fact]
    public void The_directories_are_made_at_boot()
    {
        var tmp = Lines("image/mkosi.extra/etc/tmpfiles.d/couchbox.conf");
        Assert.Contains("d /var/lib/couchbox/remote 0755 root root -", tmp);
        Assert.Contains("d /var/lib/couchbox/remote/hostkeys 0700 root root -", tmp);
        Assert.Contains("d /var/lib/couchbox/remote/home 0700 cbxadmin cbxadmin -", tmp);
        Assert.Contains("d /run/couchbox-remote 0755 root root -", tmp);
    }

    [Fact]
    public void Ssh_never_starts_by_itself_and_only_the_watcher_and_the_timer_are_enabled()
    {
        var postinst = Read("image/mkosi.postinst.chroot");
        Assert.Contains("systemctl disable ssh.service", postinst);
        Assert.Contains("systemctl mask ssh.socket", postinst);
        Assert.Contains("/etc/systemd/system-generators/systemd-ssh-generator", postinst);
        Assert.Contains("/dev/null", postinst);
        Assert.Contains("rm -f /etc/ssh/ssh_host_*", postinst);
        Assert.Contains("systemctl enable couchbox-remote.path couchbox-remote-check.timer", postinst);
        Assert.DoesNotContain("systemctl enable ssh", postinst);
        Assert.Contains("chmod 755 /usr/lib/couchbox/couchbox-remote", postinst);
        Assert.Contains("bash -n /usr/lib/couchbox/couchbox-remote", postinst);
        Assert.Contains("for tool in sshd ssh-keygen sudo loginctl ", postinst);

        var preset = Lines("image/mkosi.extra/usr/lib/systemd/system-preset/80-couchbox.preset");
        Assert.Contains("enable couchbox-remote.path", preset);
        Assert.Contains("enable couchbox-remote-check.timer", preset);
        Assert.Contains("disable ssh.service", preset);
        Assert.Contains("disable ssh.socket", preset);
        Assert.DoesNotContain(preset, l => l.StartsWith("enable ssh"));
    }

    [Fact]
    public void Ssh_service_cannot_start_while_the_mode_is_off()
    {
        var lines = Lines("image/mkosi.extra/etc/systemd/system/ssh.service.d/couchbox.conf");
        Assert.Contains("ConditionPathExists=/var/lib/couchbox/remote/until", lines);
        Assert.Contains("ConditionPathExists=/var/lib/couchbox/remote/hostkeys/ssh_host_ed25519_key", lines);
    }

    [Fact]
    public void The_units_run_the_helper_and_check_at_boot_and_tick_only_while_on()
    {
        var path = Read(Units + "couchbox-remote.path");
        Assert.Contains("PathExists=/run/couchbox/remote-request", path);
        Assert.Contains("Unit=couchbox-remote.service", path);
        var service = Read(Units + "couchbox-remote.service");
        Assert.Contains("Type=oneshot", service);
        Assert.Contains("RequiresMountsFor=/var/lib/couchbox", service);
        Assert.Contains("ExecStart=/usr/lib/couchbox/couchbox-remote request", service);
        Assert.DoesNotContain("ExecStartPre", service);
        Assert.Contains("ExecStart=/usr/lib/couchbox/couchbox-remote check", Read(Units + "couchbox-remote-check.service"));
        var timer = Read(Units + "couchbox-remote-check.timer");
        Assert.Contains("OnBootSec=30s", timer);
        Assert.DoesNotContain("OnCalendar", timer);
        Assert.Contains("AccuracySec=5s", timer);
        Assert.Contains("Persistent=no", timer);
        var tick = Read(Units + "couchbox-remote-tick.timer");
        Assert.Contains("OnCalendar=*:*:0/15", tick);
        Assert.Contains("AccuracySec=1s", tick);
        Assert.Contains("Unit=couchbox-remote-check.service", tick);
        Assert.DoesNotContain("[Install]", tick);
        var postinst = Read("image/mkosi.postinst.chroot");
        Assert.DoesNotContain("enable couchbox-remote-tick", postinst);
        Assert.DoesNotContain("couchbox-remote-tick", string.Join("\n", Lines("image/mkosi.extra/usr/lib/systemd/system-preset/80-couchbox.preset")));
        var helper = Read(Helper);
        Assert.Contains("systemctl start couchbox-remote-tick.timer", helper);
        Assert.Contains("systemctl stop couchbox-remote-tick.timer", helper);
    }

    [Fact]
    public void The_helper_is_strict_about_the_request_and_turns_everything_off()
    {
        var script = Read(Helper);
        Assert.Contains("set -euo pipefail", script);
        Assert.Contains("[[ -L $REQUEST || ! -f $REQUEST ]]", script);
        Assert.Contains("head -c 32", script);
        Assert.Contains("\"on 2\" | \"on 12\" | \"on 24\" | \"off\")", script);
        Assert.Contains("systemctl stop ssh.service", script);
        Assert.Contains("loginctl terminate-user cbxadmin", script);
        Assert.Contains("pkill -KILL -u cbxadmin", script);
        Assert.Contains("ssh-keygen -q -t ed25519 -N '' -f", script);
        Assert.Contains("MAX_SECONDS=$((24 * 3600 + 300))", script);
        Assert.DoesNotContain("systemctl enable", script);
    }
}
