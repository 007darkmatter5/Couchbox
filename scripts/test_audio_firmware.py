#!/usr/bin/env python3
"""Offline tests for image/audio-firmware/audio-firmware.py and image/mkosi.prepare.

Run: python3 scripts/test_audio_firmware.py
"""
import gzip
import importlib.util
import json
import lzma
import os
import stat
import struct
import subprocess
import sys
import tempfile
import unittest

HERE = os.path.dirname(os.path.abspath(__file__))
REPO = os.path.dirname(HERE)
TOOL = os.path.join(REPO, "image", "audio-firmware", "audio-firmware.py")
PROFILES = os.path.join(REPO, "image", "audio-firmware", "profiles.json")
PREPARE = os.path.join(REPO, "image", "mkosi.prepare")

spec = importlib.util.spec_from_file_location("audio_firmware", TOOL)
af = importlib.util.module_from_spec(spec)
sys.modules["audio_firmware"] = af
spec.loader.exec_module(af)


def make_ko(modinfo, extra_strings=()):
    """A minimal little-endian ELF64 relocatable with .modinfo and a string section."""
    sec_modinfo = b"".join(s.encode() + b"\x00" for s in modinfo)
    sec_str = b"\x00" + b"".join(s.encode() + b"\x00" for s in extra_strings)
    names = b"\x00.modinfo\x00.rodata.str1.1\x00.shstrtab\x00"
    n_modinfo, n_str, n_shstr = 1, 10, 25
    body = sec_modinfo + sec_str + names
    off_modinfo = 64
    off_str = off_modinfo + len(sec_modinfo)
    off_names = off_str + len(sec_str)
    shoff = off_names + len(names)
    header = bytearray(64)
    header[0:4] = b"\x7fELF"
    header[4], header[5], header[6] = 2, 1, 1
    struct.pack_into("<HHIQQQIHHHHHH", header, 16, 1, 62, 1, 0, 0, shoff, 0, 64, 0, 0, 64, 4, 3)

    def sh(name, typ, off, size):
        return struct.pack("<IIQQQQIIQQ", name, typ, 0, 0, off, size, 0, 0, 1, 0)

    sections = (sh(0, 0, 0, 0) + sh(n_modinfo, 1, off_modinfo, len(sec_modinfo))
                + sh(n_str, 1, off_str, len(sec_str)) + sh(n_shstr, 3, off_names, len(names)))
    return bytes(header) + body + sections


SOF_STRINGS = ["intel/sof-ipc4/arl", "sof-arl.ri", "intel/sof-ipc4/mtl", "sof-mtl.ri",
               "intel/sof-ipc4/arl-s", "sof-arl-s.ri", "intel/sof-ace-tplg", "sof-arl-nocodec.tplg",
               "intel/sof-ipc4/lnl"]  # lnl has a directory string but no .ri string: no file derived

CONTENTS = """\
usr/lib/firmware/intel/sof-ipc4/arl/sof-arl.ri            non-free-firmware/kernel/firmware-sof-signed
usr/lib/firmware/intel/sof-ipc4/mtl/sof-mtl.ri            non-free-firmware/kernel/firmware-sof-signed
usr/lib/firmware/intel/sof-ipc4/arl-s/sof-arl-s.ri        non-free-firmware/kernel/firmware-sof-signed
usr/lib/firmware/intel/sof-extra/extra.bin               non-free-firmware/kernel/firmware-sof-signed
usr/lib/firmware/intel/sof-ace-tplg                       non-free-firmware/kernel/firmware-sof-signed
usr/lib/firmware/intel/sof-ipc4-tplg/sof-hda-generic.tplg non-free-firmware/kernel/firmware-sof-signed
usr/lib/firmware/cirrus/cs35l41-dsp1-spk-prot.wmfw        non-free-firmware/kernel/firmware-cirrus,non-free-firmware/kernel/firmware-other
usr/share/doc/firmware-sof-signed/copyright               non-free-firmware/kernel/firmware-sof-signed
"""


def write(path, data=b"", mode="wb"):
    os.makedirs(os.path.dirname(path), exist_ok=True)
    with open(path, mode) as fh:
        fh.write(data)


class Fixture:
    """A fake kernel module tree plus Contents sample in a temp dir."""

    def __init__(self, test):
        self.tmp = tempfile.TemporaryDirectory()
        test.addCleanup(self.tmp.cleanup)
        self.base = self.tmp.name
        self.root = os.path.join(self.base, "root")
        mods = os.path.join(self.root, "usr/lib/modules/6.12.0-test/kernel")
        write(os.path.join(mods, "sound/soc/sof/intel/snd-sof-pci-intel-mtl.ko.xz"), lzma.compress(make_ko([
            "license=GPL", "alias=pci:v00008086d00007728sv*sd*bc*sc*i*",
            "alias=pci:v00008086d00007E28sv*sd*bc*sc*i*",
            "depends=snd-sof-intel-hda-common,snd-sof", "name=snd_sof_pci_intel_mtl"], SOF_STRINGS)))
        write(os.path.join(mods, "sound/soc/sof/snd-sof.ko.xz"), lzma.compress(make_ko([
            "firmware=intel/sof-extra/extra.bin", "depends=", "name=snd_sof"])))
        write(os.path.join(mods, "sound/soc/sof/intel/snd-sof-intel-hda-common.ko.xz"), lzma.compress(make_ko([
            "depends=snd-hda-core", "name=snd_sof_intel_hda_common"])))
        write(os.path.join(mods, "sound/hda/snd-hda-core.ko"), make_ko(["depends=", "name=snd_hda_core"]))
        write(os.path.join(mods, "sound/pci/hda/snd-hda-intel.ko.xz"), lzma.compress(make_ko([
            "alias=pci:v00008086d*sv*sd*bc04sc03i00*", "depends=snd-hda-core"])))
        write(os.path.join(mods, "sound/pci/snd-emu10k1.ko.xz"), lzma.compress(make_ko([
            "alias=pci:v00001102d00000002sv*sd*bc*sc*i*", "firmware=emu/audio_dock.fw"])))
        write(os.path.join(mods, "drivers/net/ethernet/dummy.ko"), make_ko(["depends="]))
        self.contents = os.path.join(self.base, "Contents-all.gz")
        with gzip.open(self.contents, "wb") as fh:
            fh.write(CONTENTS.encode())

    def profile(self, **over):
        prof = {"id": "t1", "name": "Test", "pci": ["8086:7728"], "pci_class": ["0403"],
                "require": ["intel/sof-ipc4/arl/sof-arl.ri", "intel/sof-ace-tplg/sof-hda-generic.tplg"],
                "packages": ["firmware-sof-signed"]}
        prof.update(over)
        data = {"format": af.FORMAT, "notes": [], "generic": [
            {"id": "intel-sof", "packages": ["firmware-sof-signed"]},
            {"id": "cirrus", "packages": ["firmware-cirrus"]}], "profiles": [prof]}
        path = os.path.join(self.base, "profiles.json")
        with open(path, "w") as fh:
            json.dump(data, fh)
        return path

    def install_firmware(self, packages=("firmware-sof-signed", "firmware-cirrus"), absolute_link=False):
        fw = os.path.join(self.root, "usr/lib/firmware/intel")
        write(os.path.join(fw, "sof-ipc4/mtl/intel-signed/sof-mtl.ri"), b"signed firmware")
        write(os.path.join(fw, "sof-ipc4-tplg/sof-hda-generic.tplg"), b"topology")
        write(os.path.join(fw, "sof-extra/extra.bin"), b"extra")
        os.makedirs(os.path.join(fw, "sof-ipc4/arl/intel-signed"), exist_ok=True)
        os.symlink("../../mtl/intel-signed/sof-mtl.ri", os.path.join(fw, "sof-ipc4/arl/intel-signed/sof-arl.ri"))
        if absolute_link:
            # Points at /usr/lib/firmware/... which exists only inside the root, never on the host.
            os.symlink("/usr/lib/firmware/intel/sof-ipc4/arl/intel-signed/sof-arl.ri",
                       os.path.join(fw, "sof-ipc4/arl/sof-arl.ri"))
        else:
            os.symlink("intel-signed/sof-arl.ri", os.path.join(fw, "sof-ipc4/arl/sof-arl.ri"))
        os.symlink("sof-ipc4-tplg", os.path.join(fw, "sof-ace-tplg"))
        status = "".join(f"Package: {p}\nStatus: install ok installed\n\n" for p in packages)
        write(os.path.join(self.root, "var/lib/dpkg/status"), status.encode())


def run_cli(*argv):
    p = subprocess.run([sys.executable, "-I", TOOL, *argv], capture_output=True, text=True)
    return p.returncode, p.stdout, p.stderr


class ModuleTests(unittest.TestCase):
    def setUp(self):
        self.fx = Fixture(self)
        self.tree = af.KernelTree(self.fx.root)

    def test_pci_id_matches_the_sof_module_and_the_class_alias(self):
        self.assertEqual(self.tree.match_pci("8086:7728", ["0403"]), ["snd_hda_intel", "snd_sof_pci_intel_mtl"])
        self.assertEqual(self.tree.match_pci("8086:7E28", ["0403"]), ["snd_hda_intel", "snd_sof_pci_intel_mtl"])
        self.assertEqual(self.tree.match_pci("1102:0002", ["0403"]), ["snd_emu10k1"])

    def test_unknown_pci_id_matches_nothing(self):
        self.assertEqual(self.tree.match_pci("10de:1234", ["0403"]), [])

    def test_modules_outside_the_sound_directories_are_not_audio(self):
        self.assertNotIn("dummy", self.tree.audio)
        self.assertIn("dummy", self.tree.by_name)

    def test_sof_rule_derives_paths_from_the_plain_strings(self):
        mod = self.tree.module("snd_sof_pci_intel_mtl")
        self.assertEqual(mod.firmware, [])  # the honest fact: nothing is declared
        self.assertEqual(mod.sof_files(), [
            ("arl", "intel/sof-ipc4/arl/sof-arl.ri"),
            ("arl-s", "intel/sof-ipc4/arl-s/sof-arl-s.ri"),
            ("mtl", "intel/sof-ipc4/mtl/sof-mtl.ri")])

    def test_modinfo_firmware_of_a_dependency_is_used(self):
        _m, files = af.derive(self.tree, json.load(open(self.fx.profile()))["profiles"][0])
        by = {f["path"]: f for f in files}
        self.assertIn("intel/sof-extra/extra.bin", by)
        self.assertEqual(by["intel/sof-extra/extra.bin"]["sources"], ["modinfo:snd_sof"])

    def test_other_platforms_are_optional_when_the_profile_names_one(self):
        _m, files = af.derive(self.tree, json.load(open(self.fx.profile()))["profiles"][0])
        by = {f["path"]: f for f in files}
        self.assertTrue(by["intel/sof-ipc4/arl/sof-arl.ri"]["needed"])
        self.assertEqual(sorted(by["intel/sof-ipc4/arl/sof-arl.ri"]["sources"]), ["require", "sof-rule:snd_sof_pci_intel_mtl"])
        self.assertFalse(by["intel/sof-ipc4/mtl/sof-mtl.ri"]["needed"])
        self.assertFalse(by["intel/sof-ipc4/arl-s/sof-arl-s.ri"]["needed"])

    def test_all_platforms_are_needed_when_the_profile_names_none(self):
        prof = json.load(open(self.fx.profile(require=[])))["profiles"][0]
        _m, files = af.derive(self.tree, prof)
        self.assertTrue(all(f["needed"] for f in files if f["path"].endswith(".ri")))

    def test_a_module_tree_without_sound_modules_is_an_error(self):
        empty = os.path.join(self.fx.base, "nosound")
        write(os.path.join(empty, "usr/lib/modules/1/kernel/drivers/x.ko"), make_ko(["depends="]))
        with self.assertRaises(af.Fail):
            af.KernelTree(empty)


class ContentsTests(unittest.TestCase):
    def setUp(self):
        fx = Fixture(self)
        self.c = af.Contents()
        self.c.load_file(fx.contents)

    def test_exact_path_maps_to_its_package(self):
        self.assertEqual(self.c.lookup("intel/sof-ipc4/arl/sof-arl.ri", [])[0], ["firmware-sof-signed"])

    def test_non_firmware_lines_are_ignored(self):
        self.assertNotIn("firmware-sof-signed/copyright", self.c.map)
        self.assertEqual(len(self.c.map), 7)

    def test_directory_symlink_falls_back_to_the_prefix_owner(self):
        pkgs, how = self.c.lookup("intel/sof-ace-tplg/sof-hda-generic.tplg", [])
        self.assertEqual(pkgs, ["firmware-sof-signed"])
        self.assertEqual(how, "contents-prefix:intel/sof-ace-tplg")

    def test_a_hint_wins_between_two_owners(self):
        self.assertEqual(self.c.lookup("cirrus/cs35l41-dsp1-spk-prot.wmfw", ["firmware-other"])[0], ["firmware-other"])
        self.assertEqual(self.c.lookup("cirrus/cs35l41-dsp1-spk-prot.wmfw", [])[0], ["firmware-cirrus"])

    def test_unknown_file_has_no_owner(self):
        self.assertEqual(self.c.lookup("nothing/here.bin", []), ([], None))


class PlanTests(unittest.TestCase):
    def setUp(self):
        self.fx = Fixture(self)

    def plan(self, profiles=None, extra=()):
        out = os.path.join(self.fx.base, "plan.json")
        code, so, se = run_cli("plan", "--root", self.fx.root, "--profiles", profiles or self.fx.profile(),
                               "--contents", self.fx.contents, "--json", out, *extra)
        data = json.load(open(out)) if os.path.exists(out) else None
        return code, so, se, data

    def test_plan_lists_profile_and_generic_packages_sorted(self):
        code, so, se, data = self.plan()
        self.assertEqual(code, 0, se)
        self.assertEqual(data["packages"], ["firmware-cirrus", "firmware-sof-signed"])
        files = {f["path"]: f for f in data["profiles"][0]["files"]}
        self.assertEqual(files["intel/sof-ipc4/arl/sof-arl.ri"]["package"], "firmware-sof-signed")
        self.assertEqual(files["intel/sof-ace-tplg/sof-hda-generic.tplg"]["package"], "firmware-sof-signed")
        self.assertEqual(files["intel/sof-ace-tplg/sof-hda-generic.tplg"]["owner_from"], "contents-prefix:intel/sof-ace-tplg")
        self.assertIn("intel/sof-ipc4/arl/sof-arl.ri", so)

    def test_a_pci_id_that_matches_no_module_fails(self):
        code, _so, se, _d = self.plan(self.fx.profile(pci=["8086:ffff"]))
        self.assertEqual(code, 1)
        self.assertIn("8086:ffff is only matched by class-wide aliases", se)

    def test_an_id_no_alias_covers_at_all_fails(self):
        code, _so, se, _d = self.plan(self.fx.profile(pci=["10de:ffff"]))
        self.assertEqual(code, 1)
        self.assertIn("10de:ffff matches no sound module", se)

    def test_class_only_matches_are_allowed_when_the_profile_says_so(self):
        code, _so, se, data = self.plan(self.fx.profile(pci=["8086:ffff"], allow_class_only=True, require=[]))
        self.assertEqual(code, 0, se)
        self.assertEqual(data["profiles"][0]["modules"], ["snd_hda_intel"])

    def test_a_needed_file_without_an_owner_fails(self):
        code, _so, se, _d = self.plan(self.fx.profile(require=["vendor/unowned.bin"]))
        self.assertEqual(code, 1)
        self.assertIn("vendor/unowned.bin", se)
        self.assertIn("no owning Debian package", se)

    def test_a_needed_file_already_in_the_image_needs_no_owner(self):
        write(os.path.join(self.fx.root, "usr/lib/firmware/vendor/unowned.bin"), b"x")
        code, _so, se, _d = self.plan(self.fx.profile(require=["vendor/unowned.bin"]))
        self.assertEqual(code, 0, se)

    def test_without_a_contents_index_the_hints_and_generic_families_are_used(self):
        out = os.path.join(self.fx.base, "plan.json")
        code, _so, se = run_cli("plan", "--root", self.fx.root, "--profiles", self.fx.profile(),
                                "--offline", "--json", out)
        self.assertEqual(code, 0, se)
        self.assertEqual(json.load(open(out))["packages"], ["firmware-cirrus", "firmware-sof-signed"])

    def test_a_failed_download_falls_back_instead_of_failing(self):
        out = os.path.join(self.fx.base, "plan.json")
        orig = af.download
        af.download = lambda url, **k: (_ for _ in ()).throw(af.Fail("no network in this test"))
        self.addCleanup(setattr, af, "download", orig)
        old = sys.stderr
        sys.stderr = open(os.devnull, "w")
        try:
            code = af.main(["plan", "--root", self.fx.root, "--profiles", self.fx.profile(), "--json", out,
                            "--release", "trixie", "--arch", "x86-64"])
        finally:
            sys.stderr.close()
            sys.stderr = old
        self.assertEqual(code, 0)
        data = json.load(open(out))
        self.assertEqual(data["contents"], "unavailable")
        self.assertEqual(data["packages"], ["firmware-cirrus", "firmware-sof-signed"])

    def test_the_shipped_profiles_file_is_valid(self):
        data = af.load_profiles(PROFILES)
        ids = [p["id"] for p in data["profiles"]]
        self.assertIn("geekom-it15", ids)
        it15 = next(p for p in data["profiles"] if p["id"] == "geekom-it15")
        self.assertEqual(it15["pci"], ["8086:7728"])
        self.assertIn("intel/sof-ipc4/arl/sof-arl.ri", it15["require"])
        self.assertIn("firmware-sof-signed", [p for g in data["generic"] for p in g["packages"]])


class VerifyTests(unittest.TestCase):
    def setUp(self):
        self.fx = Fixture(self)
        self.profiles = self.fx.profile()

    def verify(self):
        return run_cli("verify", "--root", self.fx.root, "--profiles", self.profiles)

    def test_a_good_root_passes_and_prints_a_manifest(self):
        self.fx.install_firmware()
        code, so, se = self.verify()
        self.assertEqual(code, 0, se + so)
        self.assertIn("intel/sof-ipc4/arl/sof-arl.ri", so)
        self.assertIn("sof-mtl.ri", so)
        self.assertRegex(so, r"15 bytes sha256 [0-9a-f]{64}|16 bytes sha256 [0-9a-f]{64}")
        self.assertIn("Sound firmware check passed", so)

    def test_an_empty_root_fails_naming_profile_and_file(self):
        code, so, se = self.verify()
        self.assertEqual(code, 1)
        self.assertIn("profile t1: intel/sof-ipc4/arl/sof-arl.ri is missing", se)
        self.assertIn("profile t1: intel/sof-ace-tplg/sof-hda-generic.tplg is missing", se)

    def test_a_missing_file_fails(self):
        self.fx.install_firmware()
        os.unlink(os.path.join(self.fx.root, "usr/lib/firmware/intel/sof-ipc4-tplg/sof-hda-generic.tplg"))
        code, _so, se = self.verify()
        self.assertEqual(code, 1)
        self.assertIn("sof-hda-generic.tplg is missing", se)

    def test_a_dangling_symlink_fails(self):
        self.fx.install_firmware()
        os.unlink(os.path.join(self.fx.root, "usr/lib/firmware/intel/sof-ipc4/mtl/intel-signed/sof-mtl.ri"))
        code, _so, se = self.verify()
        self.assertEqual(code, 1)
        self.assertIn("sof-arl.ri is missing", se)
        self.assertIn("dangling", se)

    def test_an_empty_file_fails(self):
        self.fx.install_firmware()
        write(os.path.join(self.fx.root, "usr/lib/firmware/intel/sof-ipc4/mtl/intel-signed/sof-mtl.ri"), b"")
        code, _so, se = self.verify()
        self.assertEqual(code, 1)
        self.assertIn("sof-arl.ri exists but is empty", se)

    def test_an_absolute_symlink_target_is_resolved_inside_the_root(self):
        self.fx.install_firmware(absolute_link=True)
        # A decoy at the same absolute path on the host must not matter; the file exists only in ROOT.
        self.assertFalse(os.path.exists("/usr/lib/firmware/intel/sof-ipc4/arl/intel-signed/sof-arl.ri"))
        code, so, se = self.verify()
        self.assertEqual(code, 0, se + so)

    def test_an_absolute_link_to_a_missing_root_file_fails_even_if_the_host_has_it(self):
        self.fx.install_firmware()
        fw = os.path.join(self.fx.root, "usr/lib/firmware/intel/sof-ipc4/arl/sof-arl.ri")
        os.unlink(fw)
        host_file = os.path.join(self.fx.base, "host-only.bin")  # outside ROOT, exists on the host
        write(host_file, b"host")
        os.symlink(host_file, fw)
        code, _so, se = self.verify()
        self.assertEqual(code, 1)
        self.assertIn("sof-arl.ri is missing", se)

    def test_a_dotdot_link_cannot_escape_the_root(self):
        self.fx.install_firmware()
        fw = os.path.join(self.fx.root, "usr/lib/firmware/intel/sof-ipc4/arl/sof-arl.ri")
        os.unlink(fw)
        write(os.path.join(self.fx.base, "outside.bin"), b"outside")
        os.symlink("../../../../../../../../../../outside.bin", fw)  # clamps at ROOT, which has no outside.bin
        code, _so, _se = self.verify()
        self.assertEqual(code, 1)

    def test_a_missing_generic_package_fails(self):
        self.fx.install_firmware(packages=("firmware-sof-signed",))
        code, _so, se = self.verify()
        self.assertEqual(code, 1)
        self.assertIn("package firmware-cirrus is not installed", se)

    def test_a_removed_package_does_not_count_as_installed(self):
        self.fx.install_firmware()
        write(os.path.join(self.fx.root, "var/lib/dpkg/status"),
              b"Package: firmware-sof-signed\nStatus: deinstall ok config-files\n\n"
              b"Package: firmware-cirrus\nStatus: install ok installed\n\n")
        code, _so, se = self.verify()
        self.assertEqual(code, 1)
        self.assertIn("package firmware-sof-signed is not installed", se)

    def test_firmware_declared_by_other_modules_is_only_a_warning(self):
        self.fx.install_firmware()
        code, so, _se = self.verify()
        self.assertEqual(code, 0)
        self.assertIn("WARNING", so)
        self.assertIn("emu/audio_dock.fw", so)


class PrepareTests(unittest.TestCase):
    def test_prepare_is_valid_bash_and_executable(self):
        self.assertTrue(os.stat(PREPARE).st_mode & stat.S_IXUSR)
        self.assertEqual(subprocess.run(["bash", "-n", PREPARE]).returncode, 0)

    def run_prepare(self, arch, arg="final"):
        tmp = tempfile.TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        marker = os.path.join(tmp.name, "called")
        fake = os.path.join(tmp.name, "bin", "mkosi-install")
        write(fake, f"#!/bin/bash\necho called >> {marker}\nexit 99\n".encode())
        os.chmod(fake, 0o755)
        env = {"PATH": os.path.dirname(fake) + ":/usr/bin:/bin", "BUILDROOT": os.path.join(tmp.name, "root"),
               "SRCDIR": os.path.join(REPO, "image")}
        if arch:
            env["ARCHITECTURE"] = arch
        p = subprocess.run(["bash", PREPARE, arg], env=env, capture_output=True, text=True)
        return p, marker

    def test_arm64_is_skipped_and_installs_nothing(self):
        p, marker = self.run_prepare("arm64")
        self.assertEqual(p.returncode, 0, p.stderr)
        self.assertIn("skipped", p.stdout)
        self.assertFalse(os.path.exists(marker))

    def test_the_build_pass_is_skipped_too(self):
        p, marker = self.run_prepare("x86-64", arg="build")
        self.assertEqual(p.returncode, 0, p.stderr)
        self.assertFalse(os.path.exists(marker))

    def test_an_unknown_architecture_is_skipped(self):
        p, marker = self.run_prepare("")
        self.assertEqual(p.returncode, 0, p.stderr)
        self.assertFalse(os.path.exists(marker))

    def test_x86_64_runs_the_plan_and_stops_on_a_bad_root(self):
        # An empty BUILDROOT has no kernel modules: the plan must fail the build, and nothing is installed.
        p, marker = self.run_prepare("x86-64")
        self.assertNotEqual(p.returncode, 0)
        self.assertIn("no kernel modules", p.stderr)
        self.assertFalse(os.path.exists(marker))


if __name__ == "__main__":
    unittest.main(verbosity=1)
