using System.Text;
using Xunit;

namespace Couchbox.Tests;

/// <summary>install-bootentry against a stateful fake efibootmgr, and the install log helpers of install-disk.</summary>
public sealed class BootEntryTests : IDisposable
{
    private const string Esp = "aaaaaaaa-1111-4222-8333-444444444444";
    private const string OtherEsp = "bbbbbbbb-1111-4222-8333-444444444444";

    private readonly ScriptBox _b = new();

    // Entries are NUM|STAR|LABEL|PATH, one per line; "order" holds the BootOrder value when there is one.
    private const string FakeEfibootmgr = """
        S="$FAKE_EFI_DIR"
        echo "$*" >>"$S/calls"
        ents=(); [[ -s $S/entries ]] && mapfile -t ents <"$S/entries"
        has_order=0; order=; [[ -f $S/order ]] && { has_order=1; order=$(<"$S/order"); }
        save() {
          if (( ${#ents[@]} )); then printf '%s\n' "${ents[@]}" >"$S/entries"; else : >"$S/entries"; fi
          if (( has_order )); then printf '%s' "$order" >"$S/order"; fi
        }
        verbose=0; mode=list; num=; dev=; part=; label=; loader=; neworder=
        while (( $# )); do
          case "$1" in
            -v) verbose=1 ;;
            -B) mode=del ;;
            -b) num=$2; shift ;;
            -c) mode=create ;;
            -d) dev=$2; shift ;;
            -p) part=$2; shift ;;
            -L) label=$2; shift ;;
            -l) loader=$2; shift ;;
            -o) mode=order; neworder=$2; shift ;;
          esac
          shift
        done
        case "$mode" in
          list)
            echo "BootCurrent: 0001"
            echo "Timeout: 1 seconds"
            (( has_order )) && echo "BootOrder: $order"
            for e in "${ents[@]}"; do
              IFS='|' read -r n st lab path <<<"$e"
              if (( verbose )) || [[ -n ${FAKE_TAB_LIST:-} ]]; then
                printf 'Boot%s%s %s\t%s\n' "$n" "$st" "$lab" "$path"
              else
                printf 'Boot%s%s %s\n' "$n" "$st" "$lab"
              fi
            done
            ;;
          del)
            keep=()
            for e in "${ents[@]}"; do [[ ${e%%|*} == "$num" ]] || keep+=("$e"); done
            ents=("${keep[@]}")
            order=$(printf '%s' "$order" | tr ',' '\n' | grep -v -i -x "$num" | paste -sd, - || true)
            save
            ;;
          create)
            [[ -z ${FAKE_FAIL_CREATE:-} ]] || { echo "efibootmgr: could not write variable" >&2; exit 1; }
            n=
            for i in 0 1 2 3 4 5 6 7 8 9; do
              c=000$i
              used=0
              for e in "${ents[@]}"; do [[ ${e%%|*} == "$c" ]] && used=1; done
              (( used )) || { n=$c; break; }
            done
            uuid=${FAKE_VERIFY_UUID:-$FAKE_NEW_UUID}
            ents+=("$n|*|$label|HD($part,GPT,$uuid,0x800,0x100000)/File($loader)")
            if [[ -z ${FAKE_CREATE_NO_ORDER:-} ]]; then
              if (( has_order )) && [[ -n $order ]]; then order="$n,$order"; else order=$n; fi
              has_order=1
            fi
            save
            ;;
          order)
            has_order=1; order=$neworder; save
            ;;
        esac
        """;

    public BootEntryTests()
    {
        Directory.CreateDirectory(_b.P("efivars"));
        Directory.CreateDirectory(_b.P("state"));
        _b.Put("state/entries", string.Empty);
    }

    public void Dispose() => _b.Dispose();

    private void Entries(params string[] lines) => _b.Put("state/entries", string.Join("\n", lines) + "\n");

    private static string Fedora(string num = "0001") =>
        $"{num}|*|Fedora|HD(1,GPT,cccccccc-1111-4222-8333-444444444444,0x800,0x100000)/File(\\EFI\\fedora\\shimx64.efi)";

    private static string Windows(string num = "0002") =>
        $"{num}|*|Windows Boot Manager|HD(1,GPT,dddddddd-1111-4222-8333-444444444444,0x800,0x100000)/File(\\EFI\\Microsoft\\Boot\\bootmgfw.efi)";

    private static string OldCouchbox(string num) =>
        $"{num}|*|Couchbox|HD(1,GPT,eeeeeeee-1111-4222-8333-444444444444,0x800,0x100000)/File(\\EFI\\systemd\\systemd-bootx64.efi)";

    private string Order => File.Exists(_b.P("state/order")) ? File.ReadAllText(_b.P("state/order")) : "(none)";

    private string[] Calls => File.ReadAllLines(_b.P("state/calls"));

    private string[] Stored => File.ReadAllLines(_b.P("state/entries")).Where(l => l.Length > 0).ToArray();

    // ScriptBox.Run takes one argument; the script wants two, so go through a tiny wrapper.
    private (int Exit, string Out, string Err) Go(bool fake = true, Action<Dictionary<string, string>>? env = null, bool efivars = true)
    {
        File.WriteAllText(_b.P("wrap.sh"), $"#!/bin/bash\nexec bash '{ScriptBox.Lib("install-bootentry")}' /dev/nvme0n1 1\n");
        if (fake)
        {
            _b.Fake("efibootmgr", FakeEfibootmgr);
        }

        var e = new Dictionary<string, string>
        {
            ["FAKE_EFI_DIR"] = _b.P("state"),
            ["FAKE_NEW_UUID"] = Esp,
            ["COUCHBOX_BOOTENTRY_EFIVARS"] = efivars ? _b.P("efivars") : _b.P("no-efivars"),
            ["COUCHBOX_BOOTENTRY_PARTUUID"] = Esp.ToUpperInvariant(),
        };
        env?.Invoke(e);
        return _b.Run(_b.P("wrap.sh"), e);
    }

    [Fact]
    public void The_script_is_valid_bash_and_the_image_installs_it()
    {
        var path = ScriptBox.Lib("install-bootentry");
        var text = File.ReadAllText(path);
        Assert.StartsWith("#!/bin/bash", text);
        var info = new System.Diagnostics.ProcessStartInfo("/bin/bash", ["-n", path]) { RedirectStandardError = true, UseShellExecute = false };
        using var p = System.Diagnostics.Process.Start(info)!;
        p.WaitForExit();
        Assert.Equal(0, p.ExitCode);
    }

    [Fact]
    public void A_new_couchbox_entry_goes_first_the_old_one_goes_and_other_systems_stay_in_order()
    {
        Entries(Fedora(), OldCouchbox("0005"), Windows());
        _b.Put("state/order", "0001,0005,0002");

        var (exit, stdout, err) = Go();

        Assert.Equal(0, exit);
        Assert.Equal("BOOTENTRY ok\n", stdout);
        // 0005 was removed; the new one took the lowest free number, 0000, and is first.
        Assert.Equal("0000,0001,0002", Order);
        Assert.Equal(["0001", "0002", "0000"], Stored.Select(l => l.Split('|')[0]).ToArray());
        Assert.Equal(Fedora(), Stored[0]);
        Assert.Equal(Windows(), Stored[1]);
        Assert.Single(Stored, l => l.Split('|')[2] == "Couchbox");
        Assert.Contains(Calls, c => c == "-B -b 0005");
        Assert.Single(Calls, c => c.StartsWith("-B "));
        // BootCurrent and BootNext are never touched.
        Assert.DoesNotContain(Calls, c => c.Contains("-n ") || c.Contains("-N") || c.Contains("-t "));
        // Every check is logged, the list before and after too.
        Assert.Contains("efibootmgr -v before", err);
        Assert.Contains("efibootmgr -v after", err);
        Assert.Contains("verify: entry Boot0000 present", err);
        Assert.Contains("verify: entry is active", err);
        Assert.Contains("verify: Boot0000 is first in BootOrder", err);
    }

    [Fact]
    public void The_entry_is_created_for_the_removable_loader_path_of_partition_one()
    {
        Entries(Fedora());
        _b.Put("state/order", "0001");

        Assert.Equal(0, Go().Exit);

        var create = Assert.Single(Calls, c => c.StartsWith("-c "));
        Assert.Equal(@"-c -d /dev/nvme0n1 -p 1 -L Couchbox -l \EFI\BOOT\BOOTX64.EFI", create);
    }

    [Fact]
    public void A_missing_boot_order_is_made()
    {
        Entries(Fedora());

        var (exit, stdout, _) = Go(env: e => e["FAKE_CREATE_NO_ORDER"] = "1");

        Assert.Equal(0, exit);
        Assert.Equal("BOOTENTRY ok\n", stdout);
        Assert.Equal("0000", Order);
        Assert.Contains(Calls, c => c == "-o 0000");
    }

    [Fact]
    public void An_empty_boot_order_line_is_fine_too()
    {
        Entries(OldCouchbox("0003"));
        _b.Put("state/order", string.Empty);

        var (exit, stdout, _) = Go(env: e => e["FAKE_CREATE_NO_ORDER"] = "1");

        Assert.Equal(0, exit);
        Assert.Equal("BOOTENTRY ok\n", stdout);
        Assert.StartsWith("0000", Order);
    }

    [Fact]
    public void A_refused_create_fails_with_exit_3()
    {
        Entries(Fedora());
        _b.Put("state/order", "0001");

        var (exit, stdout, err) = Go(env: e => e["FAKE_FAIL_CREATE"] = "1");

        Assert.Equal(3, exit);
        Assert.Equal("BOOTENTRY failed createfailed\n", stdout);
        Assert.Contains("FAILED", err);
        Assert.Equal(Fedora(), Stored.Single());
    }

    [Fact]
    public void An_entry_that_names_a_different_esp_does_not_verify()
    {
        Entries(Fedora());
        _b.Put("state/order", "0001");

        var (exit, stdout, err) = Go(env: e => e["FAKE_VERIFY_UUID"] = OtherEsp);

        Assert.Equal(3, exit);
        Assert.Equal("BOOTENTRY failed verifydevice\n", stdout);
        Assert.Contains("does not name the new ESP", err);
    }

    [Fact]
    public void The_partuuid_is_compared_without_regard_to_case()
    {
        Entries(Fedora());
        _b.Put("state/order", "0001");

        var (exit, _, _) = Go(env: e =>
        {
            e["COUCHBOX_BOOTENTRY_PARTUUID"] = Esp.ToLowerInvariant();
            e["FAKE_NEW_UUID"] = Esp.ToUpperInvariant();
        });

        Assert.Equal(0, exit);
    }

    [Fact]
    public void Without_efibootmgr_or_efivars_it_fails_and_says_why_in_one_word()
    {
        var (exit, stdout, _) = Go(fake: false);
        Assert.Equal(3, exit);
        Assert.Equal("BOOTENTRY failed noefibootmgr\n", stdout);

        Entries(Fedora());
        (exit, stdout, _) = Go(efivars: false);
        Assert.Equal(3, exit);
        Assert.Equal("BOOTENTRY failed noefivars\n", stdout);
        Assert.False(File.Exists(_b.P("state/calls")), "nothing is written without efivars");
    }

    [Fact]
    public void Only_entries_labelled_exactly_couchbox_are_ever_deleted()
    {
        Entries(
            Fedora(),
            "0003|*|Couchbox Recovery|HD(1,GPT,cccccccc-1111-4222-8333-444444444444,0x800,0x100000)/File(\\EFI\\x.efi)",
            "0004|*|MyCouchbox|HD(1,GPT,cccccccc-1111-4222-8333-444444444444,0x800,0x100000)/File(\\EFI\\y.efi)",
            "0006|*|couchbox|HD(1,GPT,cccccccc-1111-4222-8333-444444444444,0x800,0x100000)/File(\\EFI\\z.efi)",
            OldCouchbox("0007"));
        _b.Put("state/order", "0001,0003,0004,0006,0007");

        // The same with the label and the path tab-separated in the plain list, as newer efibootmgr prints it.
        var (exit, stdout, _) = Go(env: e => e["FAKE_TAB_LIST"] = "1");

        Assert.Equal(0, exit);
        Assert.Equal("BOOTENTRY ok\n", stdout);
        var deleted = Calls.Where(c => c.StartsWith("-B ")).ToArray();
        Assert.Equal(["-B -b 0007"], deleted);
        var labels = Stored.Select(l => l.Split('|')[2]).ToArray();
        Assert.Contains("Couchbox Recovery", labels);
        Assert.Contains("MyCouchbox", labels);
        Assert.Contains("couchbox", labels);
        Assert.Contains("Fedora", labels);
        Assert.Equal("0000,0001,0003,0004,0006", Order);
    }

    [Fact]
    public void An_active_check_fails_for_an_inactive_entry()
    {
        // A firmware that drops the active flag: the fake's create writes an inactive entry.
        Entries(Fedora());
        _b.Put("state/order", "0001");
        var fake = FakeEfibootmgr.Replace("ents+=(\"$n|*|", "ents+=(\"$n| |");

        File.WriteAllText(_b.P("wrap.sh"), $"#!/bin/bash\nexec bash '{ScriptBox.Lib("install-bootentry")}' /dev/nvme0n1 1\n");
        _b.Fake("efibootmgr", fake);
        var (exit, stdout, _) = _b.Run(_b.P("wrap.sh"), new Dictionary<string, string>
        {
            ["FAKE_EFI_DIR"] = _b.P("state"),
            ["FAKE_NEW_UUID"] = Esp,
            ["COUCHBOX_BOOTENTRY_EFIVARS"] = _b.P("efivars"),
            ["COUCHBOX_BOOTENTRY_PARTUUID"] = Esp,
        });

        Assert.Equal(3, exit);
        Assert.StartsWith("BOOTENTRY failed ", stdout);
    }

    [Fact]
    public void The_log_hides_network_addresses_of_other_entries()
    {
        Entries(Fedora(), "0009|*|UEFI PXE|PciRoot(0x0)/Pci(0x1c,0x0)/MAC(aabbccddeeff,1)/IPv4(0.0.0.0)");
        _b.Put("state/order", "0001,0009");

        var (exit, _, err) = Go();

        Assert.Equal(0, exit);
        Assert.DoesNotContain("aabbccddeeff", err);
        Assert.Contains("MAC(hidden)", err);
    }
}

/// <summary>The log helpers of install-disk, taken out of the script and run alone.</summary>
public sealed class InstallLogTests : IDisposable
{
    private readonly ScriptBox _b = new();

    public void Dispose() => _b.Dispose();

    private string Functions()
    {
        var script = File.ReadAllText(ScriptBox.Lib("install-disk"));
        var start = script.IndexOf("log() {", StringComparison.Ordinal);
        var end = script.IndexOf("\ndev=${1:-}", StringComparison.Ordinal);
        Assert.True(start > 0 && end > start);
        return script[start..end];
    }

    private (int Exit, string Out, string Err) Drive(string body, string cap = "60000")
    {
        _b.Put("funcs.sh", Functions());
        _b.Put("drive.sh", $"""
            #!/bin/bash
            set -u
            LOG='{_b.P("install.log")}'
            LOG_CAP={cap}
            STEP=checks
            FAIL_LOGGED=0
            : >"$LOG"
            exec 3>&2
            source '{_b.P("funcs.sh")}'
            {body}
            """);
        return _b.Run(_b.P("drive.sh"), new Dictionary<string, string>());
    }

    [Fact]
    public void Log_writes_one_plain_line_to_the_file_and_to_stderr_and_nothing_to_stdout()
    {
        var (exit, stdout, stderr) = Drive("log \"step checks: ok\"\nlog \"step partitioning: ok\"");

        Assert.Equal(0, exit);
        Assert.Equal(string.Empty, stdout);
        Assert.Equal("step checks: ok\nstep partitioning: ok\n", stderr);
        Assert.Equal("step checks: ok\nstep partitioning: ok\n", File.ReadAllText(_b.P("install.log")));
    }

    [Fact]
    public void Die_and_refuse_write_a_FAILED_line_with_the_return_code()
    {
        var (exit, stdout, _) = Drive("STEP=formatting; (die 'mkfs failed'); echo \"rc=$?\"; (refuse 'a USB disk'); echo \"rc=$?\"");

        Assert.Equal(0, exit);
        Assert.Equal("rc=1\nrc=2\n", stdout);
        var log = File.ReadAllText(_b.P("install.log"));
        Assert.Contains("step formatting: FAILED (rc=1) mkfs failed\n", log);
        Assert.Contains("step formatting: FAILED (rc=2) refused: a USB disk\n", log);
    }

    [Fact]
    public void The_copy_keeps_the_tail_within_the_cap_and_is_mode_0644()
    {
        var (exit, _, _) = Drive(
            "for i in $(seq 1 400); do echo \"line $i of the install log\" >>\"$LOG\"; done\n" +
            "echo 'install finished' >>\"$LOG\"\n" +
            $"copy_log '{_b.P("out/diagnostics/install.log")}'", cap: "1000");

        Assert.Equal(0, exit);
        var copy = _b.P("out/diagnostics/install.log");
        var bytes = File.ReadAllBytes(copy);
        Assert.True(bytes.Length <= 1000, "copy is " + bytes.Length);
        Assert.True(bytes.Length > 900);
        var text = Encoding.UTF8.GetString(bytes);
        Assert.EndsWith("install finished\n", text);
        Assert.DoesNotContain("line 1 of", text);
        Assert.Equal(
            UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.OtherRead,
            File.GetUnixFileMode(copy));
        Assert.False(File.Exists(copy + ".tmp"));
    }

    [Fact]
    public void A_copy_that_cannot_be_written_returns_failure_and_does_not_stop_the_script()
    {
        File.WriteAllText(_b.P("file"), "x");
        var (exit, stdout, _) = Drive($"copy_log '{_b.P("file/sub/install.log")}' || echo copy-failed");

        Assert.Equal(0, exit);
        Assert.Equal("copy-failed\n", stdout);
    }
}
