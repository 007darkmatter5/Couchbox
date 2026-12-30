#!/usr/bin/env python3
"""Tests for scripts/build-apps.py (needs the dotnet SDK): the app pieces build, say what they are, and build the same twice."""
import gzip
import hashlib
import io
import json
import subprocess
import sys
import tarfile
import tempfile
import unittest
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
TOOL = ROOT / "scripts" / "build-apps.py"


def run(*args):
    return subprocess.run([sys.executable, str(TOOL), *args], check=True, capture_output=True, text=True)


class BuildApps(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.one = tempfile.TemporaryDirectory()
        cls.two = tempfile.TemporaryDirectory()
        run("package", "--out", cls.one.name)
        run("package", "--out", cls.two.name)

    def test_lists_retro_games_1_8_plex_1_0_steam_1_1_recomps_1_4_weather_1_0_home_1_0_and_media_1_2(self):
        out = run("list", "--out", self.one.name).stdout.split("\n")
        self.assertIn("games 1.8", out)
        self.assertIn("plex 1.0", out)
        self.assertIn("steam 1.1", out)
        self.assertIn("recomps 1.4", out)
        self.assertIn("weather 1.0", out)
        self.assertIn("home 1.0", out)
        self.assertIn("media 1.2", out)
        self.assertIn("test-app 1.0", out)
        self.assertIn("voxelvale 0.4.0", out)
        self.assertIn("emberhold 0.3.0", out)

    def test_the_same_sources_give_the_same_bytes(self):
        a = json.loads((Path(self.one.name) / "apps.json").read_text())
        b = json.loads((Path(self.two.name) / "apps.json").read_text())
        self.assertEqual(a, b)
        for piece in a:
            self.assertEqual(
                (Path(self.one.name) / piece["file"]).read_bytes(),
                (Path(self.two.name) / piece["file"]).read_bytes(),
            )

    def test_each_package_holds_its_manifest_and_dll_and_the_checksums_match(self):
        for piece in json.loads((Path(self.one.name) / "apps.json").read_text()):
            data = (Path(self.one.name) / piece["file"]).read_bytes()
            self.assertEqual(hashlib.sha256(data).hexdigest(), piece["sha256"])
            self.assertEqual(len(data), piece["size"])
            with tarfile.open(fileobj=io.BytesIO(gzip.decompress(data))) as tar:
                names = sorted(tar.getnames())
                manifest = json.loads(tar.extractfile("app.json").read())
                self.assertEqual(names, sorted(["app.json", manifest["assembly"]]))
                dll = tar.extractfile(manifest["assembly"]).read()
                self.assertEqual(manifest["files"], [{"name": manifest["assembly"], "sha256": hashlib.sha256(dll).hexdigest()}])
                for member in tar.getmembers():
                    self.assertEqual((member.mtime, member.uid, member.gid), (0, 0, 0))
            self.assertEqual(manifest["id"], piece["id"])
            self.assertEqual(manifest["version"], piece["version"])
            self.assertEqual(manifest["compat"], {"games": 3, "plex": 1, "steam": 3, "recomps": 3, "weather": 3, "home": 3, "media": 3, "test-app": 3}[manifest["id"]])
            self.assertEqual(manifest.get("webRoutes"), {"games": ["/games", "/games-library"], "weather": ["/weather"], "home": ["/home-assistant"], "media": ["/media"]}.get(manifest["id"]))
            # Recomps names the RecompLauncher program (a payload for PCs) that Couchbox's helper installs with the piece.
            if manifest["id"] == "recomps":
                (emulator,) = manifest["emulators"]
                self.assertEqual((emulator["id"], emulator["kind"]), ("recomp-launcher", "payload"))
                self.assertEqual([p["arch"] for p in emulator["payloads"]], ["x86_64"])
            elif manifest["id"] == "weather":
                # Weather is only managed code and web pages: no program to install, one piece for every architecture, pages at /weather and /weather/settings.
                self.assertNotIn("emulators", manifest)
                self.assertEqual(manifest["routes"], ["/weather", "/weather/settings"])
            elif manifest["id"] == "home":
                # Home is only managed code and web pages too: no program to install, TV pages at /home and /home/settings, its web page at /home-assistant.
                self.assertNotIn("emulators", manifest)
                self.assertEqual(manifest["routes"], ["/home", "/home/settings"])
            elif manifest["id"] == "media":
                # Media is only managed code and web pages too: no program to install, TV pages at /media and /media/settings, its web page at /media.
                self.assertNotIn("emulators", manifest)
                self.assertEqual(manifest["routes"], ["/media", "/media/settings"])
            elif manifest["id"] == "test-app":
                # Test App (0.6.66, beta only) is one tiny screen: no program, no web page, one route.
                self.assertNotIn("emulators", manifest)
                self.assertIsNone(manifest.get("webRoutes"))
                self.assertEqual(manifest["routes"], ["/test-app"])
                self.assertEqual((manifest["name"], manifest["version"]), ("Test App", "1.0"))
            elif manifest["id"] == "steam":
                # Steam is only managed code: the Steam tile page and its settings, no program of its own (Steam itself is the Flathub app), no web page.
                self.assertNotIn("emulators", manifest)
                self.assertEqual(manifest["routes"], ["/steam", "/steam/settings"])
            else:
                self.assertNotIn("recomps", manifest["id"])

    def test_without_its_payload_voxelvale_is_skipped_so_ci_needs_no_77_mb_file_in_git(self):
        ids = [p["id"] for p in json.loads((Path(self.one.name) / "apps.json").read_text())]
        self.assertNotIn("voxelvale", ids)
        self.assertNotIn("emberhold", ids)
        self.assertEqual(8, len(ids))  # the other pieces still build

    def test_voxelvale_payload_is_pinned_and_never_in_the_repo(self):
        src = json.loads((ROOT / "src" / "Couchbox.Apps.VoxelVale" / "app.src.json").read_text())
        self.assertEqual((src["id"], src["version"], src["compat"]), ("voxelvale", "0.4.0", 3))
        self.assertEqual(src["payload"]["name"], "VoxelVale.x86_64")
        self.assertEqual(src["payload"]["size"], 76234760)
        self.assertRegex(src["payload"]["sha256"], "^[0-9a-f]{64}$")
        self.assertEqual(src["payload"]["env"], "VOXELVALE_BINARY")
        self.assertEqual([], [p for p in (ROOT / "src" / "Couchbox.Apps.VoxelVale").rglob("*") if p.is_file() and p.stat().st_size > 1_000_000 and "bin" not in p.parts and "obj" not in p.parts])

    def test_emberhold_payload_is_pinned_and_never_in_the_repo(self):
        src = json.loads((ROOT / "src" / "Couchbox.Apps.Emberhold" / "app.src.json").read_text())
        self.assertEqual((src["id"], src["version"], src["compat"]), ("emberhold", "0.3.0", 3))
        self.assertEqual(src["payload"]["name"], "emberhold.x86_64")
        self.assertEqual(src["payload"]["size"], 81032464)
        self.assertEqual(src["payload"]["sha256"], "0527d14d71fbe005df94c02b2f08322b2d17a63633ccafbda90c3362f4a35392")
        self.assertEqual(src["payload"]["extras"], [{"name": "libsigterm.linux.x86_64.so", "size": 16168, "sha256": "ab6644813081a78f59dfa66231d6a60ab742e6b1cc803ea636a14c8c24a9f314"}])
        self.assertEqual(src["payload"]["env"], "EMBERHOLD_BINARY")
        self.assertEqual([], [p for p in (ROOT / "src" / "Couchbox.Apps.Emberhold").rglob("*") if p.is_file() and p.stat().st_size > 1_000_000 and "bin" not in p.parts and "obj" not in p.parts])

    def test_a_payload_that_is_not_the_pinned_file_stops_the_build(self):
        with tempfile.TemporaryDirectory() as tmp, tempfile.TemporaryDirectory() as out:
            fake = Path(tmp) / "VoxelVale.x86_64"
            fake.write_bytes(b"\x7fELF not the real program")
            with self.assertRaises(subprocess.CalledProcessError) as caught:
                subprocess.run([sys.executable, str(TOOL), "stage", "--out", out, "--payload", f"voxelvale={fake}"], check=True, capture_output=True, text=True)
            self.assertIn("pinned", caught.exception.stderr)

    def test_require_payloads_turns_a_missing_payload_into_an_error(self):
        with tempfile.TemporaryDirectory() as out:
            with self.assertRaises(subprocess.CalledProcessError) as caught:
                subprocess.run([sys.executable, str(TOOL), "stage", "--out", out, "--require-payloads"], check=True, capture_output=True, text=True, env={"PATH": __import__("os").environ["PATH"], "HOME": __import__("os").environ.get("HOME", "/")})
            self.assertIn("payload is needed", caught.exception.stderr)

    def test_a_voxelvale_piece_holds_the_program_next_to_its_dll_and_lists_both_checksums(self):
        with tempfile.TemporaryDirectory() as tmp, tempfile.TemporaryDirectory() as out:
            fake = Path(tmp) / "VoxelVale.x86_64"
            fake.write_bytes(b"\x7fELF" + bytes(range(256)) * 40)
            run("package", "--out", out, "--payload", f"voxelvale={fake}", "--unpinned-payloads")
            piece = next(p for p in json.loads((Path(out) / "apps.json").read_text()) if p["id"] == "voxelvale")
            with tarfile.open(fileobj=io.BytesIO(gzip.decompress((Path(out) / piece["file"]).read_bytes()))) as tar:
                self.assertEqual(sorted(tar.getnames()), ["Couchbox.Apps.VoxelVale.dll", "VoxelVale.x86_64", "app.json"])
                manifest = json.loads(tar.extractfile("app.json").read())
                listed = {f["name"]: f["sha256"] for f in manifest["files"]}
                self.assertEqual(listed["VoxelVale.x86_64"], hashlib.sha256(fake.read_bytes()).hexdigest())
                self.assertEqual(listed["Couchbox.Apps.VoxelVale.dll"], hashlib.sha256(tar.extractfile("Couchbox.Apps.VoxelVale.dll").read()).hexdigest())
                self.assertEqual(tar.extractfile("VoxelVale.x86_64").read(), fake.read_bytes())
            self.assertEqual(manifest["routes"], ["/voxelvale"])
            self.assertEqual((manifest["name"], manifest["version"], manifest["compat"]), ("VoxelVale", "0.4.0", 3))
            self.assertNotIn("emulators", manifest)

    def test_an_emberhold_piece_holds_the_program_and_its_sigterm_library_and_lists_both_checksums(self):
        with tempfile.TemporaryDirectory() as tmp, tempfile.TemporaryDirectory() as out:
            program, lib = Path(tmp) / "emberhold.x86_64", Path(tmp) / "libsigterm.linux.x86_64.so"
            program.write_bytes(b"\x7fELF" + bytes(range(256)) * 40)
            lib.write_bytes(b"\x7fELF lib" + bytes(range(100)))
            run("package", "--out", out, "--payload", f"emberhold={program}", "--unpinned-payloads")
            piece = next(p for p in json.loads((Path(out) / "apps.json").read_text()) if p["id"] == "emberhold")
            with tarfile.open(fileobj=io.BytesIO(gzip.decompress((Path(out) / piece["file"]).read_bytes()))) as tar:
                self.assertEqual(sorted(tar.getnames()), ["Couchbox.Apps.Emberhold.dll", "app.json", "emberhold.x86_64", "libsigterm.linux.x86_64.so"])
                listed = {f["name"]: f["sha256"] for f in json.loads(tar.extractfile("app.json").read())["files"]}
                self.assertEqual(listed["emberhold.x86_64"], hashlib.sha256(program.read_bytes()).hexdigest())
                self.assertEqual(listed["libsigterm.linux.x86_64.so"], hashlib.sha256(lib.read_bytes()).hexdigest())
                self.assertEqual(tar.extractfile("libsigterm.linux.x86_64.so").read(), lib.read_bytes())

    def test_a_missing_sigterm_library_stops_the_emberhold_build(self):
        with tempfile.TemporaryDirectory() as tmp, tempfile.TemporaryDirectory() as out:
            program = Path(tmp) / "emberhold.x86_64"
            program.write_bytes(b"\x7fELF" + bytes(range(256)) * 40)
            with self.assertRaises(subprocess.CalledProcessError) as caught:
                subprocess.run([sys.executable, str(TOOL), "stage", "--out", out, "--payload", f"emberhold={program}", "--unpinned-payloads"], check=True, capture_output=True, text=True)
            self.assertIn("payload extra", caught.exception.stderr)

    def test_stage_writes_the_app_folders(self):
        with tempfile.TemporaryDirectory() as out:
            run("stage", "--out", out)
            for app in ("games", "plex", "steam", "recomps", "weather", "home", "media", "test-app"):
                manifest = json.loads((Path(out) / app / "app.json").read_text())
                self.assertTrue((Path(out) / app / manifest["assembly"]).is_file())


if __name__ == "__main__":
    unittest.main()
