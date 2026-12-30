#!/usr/bin/env python3
"""Tests for scripts/store-feed.py. Uses a throwaway key made with the openssl CLI in a temp dir."""
import base64
import contextlib
import copy
import importlib.util
import io
import json
import os
import subprocess
import sys
import tempfile
import unittest

HERE = os.path.dirname(os.path.abspath(__file__))
spec = importlib.util.spec_from_file_location("store_feed", os.path.join(HERE, "store-feed.py"))
tool = importlib.util.module_from_spec(spec)
spec.loader.exec_module(tool)
ROOT = os.path.dirname(HERE)
SOURCE = os.path.join(ROOT, "store", "catalog.json")


def system_app():
    sha = "a" * 64
    return {
        "id": "thing", "name": "Thing", "short": "s", "kind": "system", "architectures": ["x86_64", "aarch64"],
        "size": "5 MB", "download": "2 MB", "needBytes": 5000000, "note": "n",
        "system": {"version": "1.2.3", "payloads": [
            {"arch": a, "url": "https://example.invalid/t-%s.tar.gz" % a, "size": 10, "sha256": sha, "prefix": "t/",
             "files": [{"name": "bin/thing", "sha256": sha, "executable": True}]} for a in ("x86_64", "aarch64")],
            "service": {"exec": "bin/thing", "args": ["--state={state}/s", "--socket={run}/s.sock"]}}}


class ToolTests(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory()
        self.dir = self.tmp.name
        self.key = os.path.join(self.dir, "private.pem")
        subprocess.run(["openssl", "ecparam", "-name", "prime256v1", "-genkey", "-noout", "-out", self.key], check=True, capture_output=True)
        os.chmod(self.key, 0o600)
        self.keys = os.path.join(self.dir, "keys")
        os.mkdir(self.keys)
        der = tool.pub_der(self.key, private=True)
        self.key_id = tool.key_id_from_der(der)
        pem = subprocess.run(["openssl", "pkey", "-in", self.key, "-pubout"], check=True, capture_output=True).stdout
        with open(os.path.join(self.keys, self.key_id + ".pub.pem"), "wb") as fh:
            fh.write(pem)
        self.cat = json.load(open(SOURCE))
        self.cat["serial"] = 3

    def tearDown(self):
        self.tmp.cleanup()

    def write_catalog(self, cat=None):
        path = os.path.join(self.dir, "catalog.json")
        with open(path, "w") as fh:
            json.dump(cat or self.cat, fh)
        return path

    def run_tool(self, *args):
        return tool.main(list(args))

    def test_the_source_and_built_in_catalogs_pass_check_and_built_in_is_not_ahead(self):
        builtin = os.path.join(ROOT, "image/mkosi.extra/usr/lib/couchbox/store/catalog.json")
        self.assertEqual(0, self.run_tool("check", SOURCE))
        self.assertEqual(0, self.run_tool("check", builtin))
        self.assertLessEqual(json.load(open(builtin))["serial"], json.load(open(SOURCE))["serial"])

    def test_a_system_app_passes_and_each_rule_is_enforced(self):
        self.cat["apps"].append(system_app())
        self.assertEqual([], tool.check_catalog(self.cat))
        edits = [
            lambda a: a.update(kind="appimage"),
            lambda a: a.update(id="Bad Id"),
            lambda a: a["system"]["payloads"][0].update(url="http://example.invalid/t.tar.gz"),
            lambda a: a["system"]["payloads"][0].update(url="https://example.invalid/t.zip"),
            lambda a: a["system"]["payloads"][0].update(sha256="zz"),
            lambda a: a["system"]["payloads"][0]["files"][0].update(name="../x"),
            lambda a: a["system"]["payloads"][0]["files"][0].update(executable=False),
            lambda a: a["system"]["service"].update(exec="bin/other"),
            lambda a: a["system"]["service"].update(args=["--x={bad}"]),
            lambda a: a["system"]["service"].update(args=["a"] * 17),
            lambda a: a["system"]["payloads"].append(copy.deepcopy(a["system"]["payloads"][0])),
            lambda a: a.update(architectures=["riscv"]),
        ]
        for edit in edits:
            cat = copy.deepcopy(self.cat)
            edit(cat["apps"][-1])
            self.assertNotEqual([], tool.check_catalog(cat))

    def test_plex_is_a_flatpak_app_without_cores_and_games_still_needs_its_cores(self):
        by_id = {a["id"]: a for a in self.cat["apps"]}
        plex = by_id["plex"]
        self.assertEqual("flatpak", plex["kind"])
        self.assertEqual(["x86_64"], plex["architectures"])
        self.assertNotIn("cores", plex)
        self.assertEqual("app/tv.plex.PlexHTPC/x86_64/stable", plex["flatpak"]["ref"])
        self.assertEqual([], tool.check_catalog(self.cat))
        self.assertEqual(3, self.cat["serial"])
        # Games without cores is still wrong.
        cat = copy.deepcopy(self.cat)
        del [a for a in cat["apps"] if a["id"] == "games"][0]["cores"]
        self.assertNotEqual([], tool.check_catalog(cat))
        # Plex's flatpak block is checked like Games'.
        edits = [
            lambda a: a["flatpak"].update(commit="abc"),
            lambda a: a["flatpak"].update(ref="app/other.App/x86_64/stable"),
            lambda a: a["flatpak"].update(remote=""),
            lambda a: a.pop("flatpak"),
            lambda a: a.update(systems=[{"id": "x", "name": "X", "extensions": [".x"], "core": "x_libretro.so"}]),
            lambda a: a.update(arcade={"id": "arcade", "name": "Arcade", "core": "x_libretro.so"}),
        ]
        for edit in edits:
            cat = copy.deepcopy(self.cat)
            edit([a for a in cat["apps"] if a["id"] == "plex"][0])
            self.assertNotEqual([], tool.check_catalog(cat))

    def test_steam_is_a_pc_only_flatpak_app_with_its_piece_pinned_for_0_6_70(self):
        source = json.load(open(SOURCE))
        steam = [a for a in source["apps"] if a["id"] == "steam"][0]
        self.assertEqual("flatpak", steam["kind"])
        self.assertEqual(["x86_64"], steam["architectures"])  # PC only: hidden on Pi 4 and Pi 5
        self.assertNotIn("cores", steam)
        self.assertEqual("app/com.valvesoftware.Steam/x86_64/stable", steam["flatpak"]["ref"])
        self.assertRegex(steam["flatpak"]["commit"], "^[0-9a-f]{64}$")
        self.assertEqual({"accent": "#2a475e", "icon": "gamepad"}, steam["tile"])
        package = steam["package"]
        self.assertEqual("1.1", package["version"])
        self.assertEqual("0.6.70", package["testedWith"])
        self.assertEqual("0.6.70", package["needsCouchbox"])
        self.assertEqual("https://github.com/007darkmatter5/Couchbox/releases/download/steam-1.1/couchbox-app-steam-1.1.tar.gz", package["url"])
        self.assertRegex(package["sha256"], "^[0-9a-f]{64}$")
        self.assertGreater(package["size"], 1000)
        self.assertEqual([], tool.check_catalog(source))
        # Games, Plex and every other app are unchanged by adding it.
        self.assertEqual(["games", "plex", "steam", "recomps", "tailscale", "weather", "home", "media"], [a["id"] for a in source["apps"]])

    def test_plex_extensions_are_checked_strictly_and_the_shipped_one_is_the_intel_vaapi_driver(self):
        source = json.load(open(SOURCE))
        builtin = json.load(open(os.path.join(ROOT, "image/mkosi.extra/usr/lib/couchbox/store/catalog.json")))
        self.assertEqual(source, builtin)
        self.assertEqual(12, source["serial"])
        plex = [a for a in source["apps"] if a["id"] == "plex"][0]
        self.assertEqual(
            [{"ref": "runtime/org.freedesktop.Platform.VAAPI.Intel/x86_64/23.08",
              "commit": "7eeba1b5e659586dca8b285eec6d8bc561b71cfe9ff814810da7ca25cab84b79"}],
            plex["flatpak"]["extensions"])
        self.assertEqual("770 MB", plex["download"])
        self.assertEqual([], tool.check_catalog(source))

        def entry(i=0, commit="e" * 64, ref=None):
            return {"ref": ref or "runtime/a.b%d/x86_64/23.08" % i, "commit": commit}

        good = [
            [entry()],
            [entry(i) for i in range(4)],
            [],
        ]
        for exts in good:
            cat = copy.deepcopy(source)
            [a for a in cat["apps"] if a["id"] == "plex"][0]["flatpak"]["extensions"] = exts
            self.assertEqual([], tool.check_catalog(cat), exts)
        bad = [
            [entry(ref="runtime/a.b/aarch64/23.08")],
            [entry(ref="app/a.b/x86_64/23.08")],
            [entry(ref="runtime/a.b/x86_64")],
            [entry(ref="runtime/a b/x86_64/23.08")],
            [entry(ref="runtime/a;b/x86_64/23.08")],
            [entry(commit="abc")],
            [entry(commit="E" * 64)],
            [entry(commit="")],
            [entry(), entry()],
            [entry(i) for i in range(5)],
            [None],
            ["runtime/a.b/x86_64/23.08"],
            [{"ref": "runtime/a.b/x86_64/23.08"}],
            [{"commit": "e" * 64}],
            "runtime/a.b/x86_64/23.08",
            {"ref": "runtime/a.b/x86_64/23.08", "commit": "e" * 64},
        ]
        for exts in bad:
            cat = copy.deepcopy(source)
            [a for a in cat["apps"] if a["id"] == "plex"][0]["flatpak"]["extensions"] = exts
            self.assertNotEqual([], tool.check_catalog(cat), exts)
        # Retro Games (it has cores) may not carry extensions.
        cat = copy.deepcopy(source)
        [a for a in cat["apps"] if a["id"] == "games"][0]["flatpak"]["extensions"] = [entry()]
        self.assertNotEqual([], tool.check_catalog(cat))

    def test_the_arcade_block_is_checked_and_the_shipped_one_is_valid(self):
        games = self.cat["apps"][0]
        self.assertEqual({"id": "arcade", "name": "Arcade", "core": "mame2010_libretro.so"}, games["arcade"])
        self.assertIn("mame2010_libretro.so", [f["name"] for f in games["cores"]["files"]])
        self.assertEqual([], tool.check_catalog(self.cat))
        # The "systems" list keeps its old shape: arcade is never a system there.
        self.assertEqual(["nes", "snes", "n64"], [s["id"] for s in games["systems"]])
        edits = [
            lambda a: a["arcade"].update(core="other_libretro.so"),
            lambda a: a["arcade"].update(core=None),
            lambda a: a["arcade"].update(id="mame"),
            lambda a: a["arcade"].update(name=""),
            lambda a: a["arcade"].update(name="x" * 31),
            lambda a: a["arcade"].update(name=5),
            lambda a: a.update(arcade="Arcade"),
            lambda a: a.update(arcade=[]),
        ]
        for edit in edits:
            cat = copy.deepcopy(self.cat)
            edit(cat["apps"][0])
            self.assertNotEqual([], tool.check_catalog(cat))
        # No arcade block at all is fine (an older list).
        cat = copy.deepcopy(self.cat)
        del cat["apps"][0]["arcade"]
        self.assertEqual([], tool.check_catalog(cat))

    def test_the_package_block_is_checked_and_attach_fills_it_from_the_build_output(self):
        with open(SOURCE) as f:
            cat = json.load(f)
        games = next(a for a in cat["apps"] if a["id"] == "games")
        sha = "b" * 64
        good = {"version": "1.1", "compat": 1, "testedWith": "0.6.47", "url": "https://example.invalid/p.tar.gz", "size": 100, "sha256": sha, "notes": ["One thing"]}
        games["package"] = dict(good)
        self.assertEqual([], tool.check_catalog(cat))
        for bad in ({"version": "x"}, {"compat": 0}, {"url": "http://example.invalid/p.tar.gz"}, {"url": "https://example.invalid/p.zip"},
                    {"size": 0}, {"sha256": "nope"}, {"needsCouchbox": "soon"}, {"notes": ["a"] * 13}, {"notes": [""]}):
            games["package"] = {**good, **bad}
            self.assertNotEqual([], tool.check_catalog(cat), bad)
        games["package"] = {"version": "1.0", "compat": 1, "testedWith": "0.6.47"}  # built in only: no download
        self.assertEqual([], tool.check_catalog(cat))
        tailscale = next(a for a in cat["apps"] if a["id"] == "tailscale")
        tailscale["package"] = {"version": "1.0", "compat": 1}
        self.assertNotEqual([], tool.check_catalog(cat))  # only flatpak apps have pieces

        apps_json = os.path.join(self.dir, "apps.json")
        with open(apps_json, "w") as f:
            json.dump([{"id": "games", "version": "1.2", "compat": 1, "testedWith": "0.6.47", "file": "couchbox-app-games-1.2.tar.gz", "size": 123, "sha256": sha}], f)
        out = os.path.join(self.dir, "out.json")
        args = type("A", (), dict(catalog=SOURCE, apps=apps_json, base_url="https://example.invalid/pieces/", builtin=False,
                                  needs="0.6.48", notes=["games=What changed"], serial=7, out=out))
        with contextlib.redirect_stdout(io.StringIO()):
            self.assertEqual(0, tool.cmd_attach(args))
        with open(out) as f:
            made = json.load(f)
        block = next(a for a in made["apps"] if a["id"] == "games")["package"]
        self.assertEqual(7, made["serial"])
        self.assertEqual({"version": "1.2", "compat": 1, "testedWith": "0.6.47", "needsCouchbox": "0.6.48",
                          "url": "https://example.invalid/pieces/couchbox-app-games-1.2.tar.gz", "size": 123, "sha256": sha,
                          "notes": ["What changed"]}, block)

    def test_serial_rules(self):
        for bad in (0, -1, "3", 1.5, True, None):
            cat = copy.deepcopy(self.cat)
            cat["serial"] = bad
            self.assertNotEqual([], tool.check_catalog(cat), bad)
        del self.cat["serial"]
        self.assertNotEqual([], tool.check_catalog(self.cat))

    def test_sign_then_verify_round_trip_and_tamper_detection(self):
        cat = self.write_catalog()
        out = os.path.join(self.dir, "feed.json")
        self.assertEqual(0, self.run_tool("sign", cat, "--key", self.key, "--out", out))
        self.assertEqual(0, self.run_tool("verify", out, "--keys", self.keys, "--serial", "3"))
        self.assertEqual(1, self.run_tool("verify", out, "--keys", self.keys, "--serial", "4"))
        env = json.load(open(out))
        self.assertEqual(self.key_id, env["keyId"])
        raw = bytearray(base64.b64decode(env["catalog"]))
        raw[10] ^= 1
        env["catalog"] = base64.b64encode(bytes(raw)).decode()
        bad = os.path.join(self.dir, "bad.json")
        json.dump(env, open(bad, "w"))
        self.assertEqual(1, self.run_tool("verify", bad, "--keys", self.keys))

    def test_the_signed_message_has_the_domain_prefix(self):
        cat = self.write_catalog()
        out = os.path.join(self.dir, "feed.json")
        self.run_tool("sign", cat, "--key", self.key, "--out", out)
        env = json.load(open(out))
        raw = base64.b64decode(env["catalog"])
        sig = os.path.join(self.dir, "sig")
        open(sig, "wb").write(base64.b64decode(env["signature"]))
        pem = os.path.join(self.keys, self.key_id + ".pub.pem")
        for body, expected in ((b"couchbox-store-feed/1\n" + raw, 0), (raw, 1)):
            msg = os.path.join(self.dir, "msg")
            open(msg, "wb").write(body)
            r = subprocess.run(["openssl", "dgst", "-sha256", "-verify", pem, "-signature", sig, msg], capture_output=True)
            self.assertEqual(expected, 0 if r.returncode == 0 else 1)

    def test_an_unknown_key_and_a_misnamed_key_are_refused(self):
        cat = self.write_catalog()
        out = os.path.join(self.dir, "feed.json")
        self.run_tool("sign", cat, "--key", self.key, "--out", out)
        empty = os.path.join(self.dir, "empty")
        os.mkdir(empty)
        self.assertEqual(1, self.run_tool("verify", out, "--keys", empty))
        wrong = os.path.join(self.dir, "wrong")
        os.mkdir(wrong)
        os.rename(os.path.join(self.keys, self.key_id + ".pub.pem"), os.path.join(wrong, self.key_id + ".pub.pem.x"))
        pem = open(os.path.join(wrong, self.key_id + ".pub.pem.x"), "rb").read()
        open(os.path.join(wrong, self.key_id + ".pub.pem"), "wb").write(pem)
        os.remove(os.path.join(wrong, self.key_id + ".pub.pem.x"))
        # Same file under another name's id: the id is checked against the key.
        env = json.load(open(out))
        env["keyId"] = "0123456789abcdef"
        os.rename(os.path.join(wrong, self.key_id + ".pub.pem"), os.path.join(wrong, "0123456789abcdef.pub.pem"))
        json.dump(env, open(out, "w"))
        self.assertEqual(1, self.run_tool("verify", out, "--keys", wrong))

    def test_a_key_file_readable_by_others_is_refused(self):
        cat = self.write_catalog()
        os.chmod(self.key, 0o644)
        self.assertEqual(1, self.run_tool("sign", cat, "--key", self.key, "--out", os.path.join(self.dir, "o.json")))

    def test_sign_refuses_a_bad_catalog(self):
        del self.cat["serial"]
        cat = self.write_catalog()
        self.assertEqual(1, self.run_tool("sign", cat, "--key", self.key, "--out", os.path.join(self.dir, "o.json")))

    def test_publish_live_needs_the_explicit_flag(self):
        self.assertEqual(1, self.run_tool("publish-live", "x.json", "--repo", "o/r"))

    def test_sign_serial_rewrites_only_the_serial_bytes(self):
        text = '{\n  "version": 1,\n  "serial": 3,\n  "note": "serial 3 is \\"serial\\": 9",\n  "apps": ' + json.dumps(self.cat["apps"]) + '\n}\n'
        path = os.path.join(self.dir, "c.json")
        open(path, "w").write(text)
        out = os.path.join(self.dir, "feed.json")
        self.assertEqual(0, self.run_tool("sign", path, "--key", self.key, "--out", out, "--serial", "12"))
        signed = base64.b64decode(json.load(open(out))["catalog"]).decode()
        self.assertEqual(text.replace('"serial": 3,', '"serial": 12,'), signed)
        self.assertEqual(text, open(path).read())
        self.assertEqual(0, self.run_tool("verify", out, "--keys", self.keys, "--serial", "12"))
        for bad in ("0", "-2"):
            self.assertEqual(1, self.run_tool("sign", path, "--key", self.key, "--out", out, "--serial", bad))

    def test_sign_serial_ignores_nested_serial_keys_and_needs_a_top_level_one(self):
        raw = b'{"version":1,"apps":[],"x":{"serial":5}}'
        with self.assertRaises(tool.Bad):
            tool.set_serial(raw, 9)
        raw = b'{"x":{"serial":5},"version":1,"serial":2,"apps":[]}'
        self.assertEqual(b'{"x":{"serial":5},"version":1,"serial":9,"apps":[]}', tool.set_serial(raw, 9))

    def test_next_serial_is_one_above_the_highest_of_releases_and_catalogs(self):
        calls = []

        def fake_gh(*args):
            calls.append(args)
            return json.dumps([{"tagName": "store-feed-7"}, {"tagName": "store-feed-12"}, {"tagName": "v0.6.8"}, {"tagName": "store-feed-x"}])

        real = tool.gh
        tool.gh = fake_gh
        try:
            a = self.write_catalog()                                 # serial 3
            builtin = os.path.join(self.dir, "b.json")
            json.dump(dict(self.cat, serial=20), open(builtin, "w"))
            for catalogs, expected in (([a], "13"), ([a, builtin], "21"), ([], "13")):
                out = io.StringIO()
                with contextlib.redirect_stdout(out):
                    argv = ["next-serial", "--repo", "o/r"]
                    for c in catalogs:
                        argv += ["--catalog", c]
                    self.assertEqual(0, self.run_tool(*argv))
                self.assertEqual(expected, out.getvalue().strip())
            self.assertIn("--repo", calls[0])
            tool.gh = lambda *a: "[]"
            out = io.StringIO()
            with contextlib.redirect_stdout(out):
                self.run_tool("next-serial", "--repo", "o/r")
            self.assertEqual("1", out.getvalue().strip())
        finally:
            tool.gh = real

    def test_next_serial_works_with_a_fake_gh_on_the_path(self):
        bindir = os.path.join(self.dir, "bin")
        os.mkdir(bindir)
        fake = os.path.join(bindir, "gh")
        open(fake, "w").write('#!/bin/sh\necho \'[{"tagName":"store-feed-30"}]\'\n')
        os.chmod(fake, 0o755)
        old = os.environ["PATH"]
        os.environ["PATH"] = bindir + os.pathsep + old
        try:
            out = io.StringIO()
            with contextlib.redirect_stdout(out):
                self.assertEqual(0, self.run_tool("next-serial", "--repo", "o/r"))
            self.assertEqual("31", out.getvalue().strip())
        finally:
            os.environ["PATH"] = old

    def test_pins_checks_a_piece_apps_package_instead_of_failing_on_a_missing_system_block(self):
        import types
        import urllib.request
        piece = next(a for a in self.cat["apps"] if a["kind"] == "piece")
        body = b"the piece"
        piece["package"]["size"] = len(body)
        piece["package"]["sha256"] = __import__("hashlib").sha256(body).hexdigest()
        path = os.path.join(self.dir, "cat.json")
        json.dump(self.cat, open(path, "w"))
        asked = []

        class Resp(io.BytesIO):
            def __enter__(self):
                return self

            def __exit__(self, *a):
                return False

        def fake(req, timeout=0):
            asked.append(req.full_url)
            return Resp(body)

        real = urllib.request.urlopen
        urllib.request.urlopen = fake
        try:
            with contextlib.redirect_stdout(io.StringIO()) as out:
                rc = tool.cmd_pins(types.SimpleNamespace(catalog=path))
        finally:
            urllib.request.urlopen = real
        self.assertIn(piece["package"]["url"], asked)
        self.assertIn("recomps/package: ok", out.getvalue())
        # The other pins (made-up bytes here) do not match; the piece's own line does.
        self.assertEqual(1, rc)

    def test_a_piece_app_may_list_pcs_pis_or_both_but_nothing_else(self):
        base = {"size": "5 MB", "download": "1 MB"}
        for archs, ok in ((["x86_64"], True), (["aarch64"], True), (["x86_64", "aarch64"], True), ([], False), (["armv7"], False), (["x86_64", "armv7"], False), ("x86_64", False)):
            errs = []
            tool.check_piece(dict(base, architectures=archs), errs, "w")
            self.assertEqual(ok, not errs, archs)

    def test_the_shipped_weather_entry_is_a_piece_for_pcs_and_pis_with_its_pin_and_the_hook_gate(self):
        weather = next(a for a in self.cat["apps"] if a["id"] == "weather")
        self.assertEqual("piece", weather["kind"])
        self.assertEqual(["x86_64", "aarch64"], weather["architectures"])
        self.assertEqual("cloud", weather["tile"]["icon"])
        self.assertEqual("0.6.59", weather["package"]["needsCouchbox"])
        self.assertTrue(weather["package"]["url"].endswith("/weather-1.0/couchbox-app-weather-1.0.tar.gz"))

    def test_the_shipped_home_entry_is_a_piece_for_pcs_and_pis_with_its_pin_and_the_launcher_gate(self):
        home = next(a for a in self.cat["apps"] if a["id"] == "home")
        self.assertEqual("piece", home["kind"])
        self.assertEqual("Home", home["name"])
        self.assertEqual("Control lights, thermostat, cameras and scenes", home["short"])
        self.assertEqual(["x86_64", "aarch64"], home["architectures"])
        self.assertEqual("home", home["tile"]["icon"])
        # Home needs the corner-card hook and the Store remove question, which are not in 0.6.60: it is gated to the next OS release (0.6.61), the first that has them.
        self.assertEqual("0.6.61", home["package"]["needsCouchbox"])
        self.assertTrue(home["package"]["url"].endswith("/home-1.0/couchbox-app-home-1.0.tar.gz"))
        errs = []
        tool.check_piece(home, errs, "home")
        self.assertEqual([], errs)

    def test_the_shipped_media_entry_is_a_piece_for_pcs_and_pis_with_the_film_tile(self):
        media = next(a for a in self.cat["apps"] if a["id"] == "media")
        self.assertEqual("piece", media["kind"])
        self.assertEqual("Media", media["name"])
        self.assertEqual(["x86_64", "aarch64"], media["architectures"])
        self.assertEqual("film", media["tile"]["icon"])
        # Media needs nothing newer than the release it was built against (no OS change).
        self.assertEqual("0.6.63", media["package"]["needsCouchbox"])
        self.assertTrue(media["package"]["url"].endswith("/media-1.2/couchbox-app-media-1.2.tar.gz"))
        errs = []
        tool.check_piece(media, errs, "media")
        self.assertEqual([], errs)

    # ---- 0.6.66: the beta channel ----------------------------------------------------------

    def beta_cat(self):
        cat = copy.deepcopy(self.cat)
        weather = next(a for a in cat["apps"] if a["id"] == "weather")
        weather["beta"] = dict(weather["package"], version="1.1", sha256="b" * 64, size=1234,
                               url="https://github.com/007darkmatter5/Couchbox/releases/download/weather-1.1/couchbox-app-weather-1.1.tar.gz")
        return cat, weather

    def test_the_shipped_catalog_lists_the_test_app_only_as_a_beta_only_app(self):
        self.assertNotIn("test-app", [a["id"] for a in self.cat["apps"]])
        beta = self.cat["betaApps"][0]
        self.assertEqual(("test-app", "piece", "beta"), (beta["id"], beta["kind"], beta["channel"]))
        self.assertEqual("0.6.66", beta["package"]["needsCouchbox"])
        self.assertEqual("1.0", beta["package"]["version"])
        self.assertEqual([], tool.check_catalog(self.cat))

    def test_the_shipped_catalog_lists_voxelvale_only_as_a_beta_only_pc_app(self):
        self.assertNotIn("voxelvale", [a["id"] for a in self.cat["apps"]])
        self.assertEqual(["test-app", "voxelvale", "emberhold"], [a["id"] for a in self.cat["betaApps"]])
        app = self.cat["betaApps"][1]
        self.assertEqual(("VoxelVale", "piece", "beta", ["x86_64"]), (app["name"], app["kind"], app["channel"], app["architectures"]))
        package = app["package"]
        self.assertEqual(("0.4.0", 3, "0.6.66", "0.6.66"), (package["version"], package["compat"], package["needsCouchbox"], package["testedWith"]))
        self.assertEqual("https://github.com/007darkmatter5/Couchbox/releases/download/voxelvale-0.4.0/couchbox-app-voxelvale-0.4.0.tar.gz", package["url"])
        self.assertRegex(package["sha256"], "^[0-9a-f]{64}$")
        # The piece holds a 76 MB program: it must stay inside the 64 MiB limit of a package, with room to spare.
        self.assertLess(package["size"], 64 * 1024 * 1024)
        self.assertGreater(package["size"], 1000000)
        self.assertRegex(app["tile"]["accent"], "^#[0-9a-f]{6}$")
        self.assertEqual([], tool.check_catalog(self.cat))
        # A box without Beta Store support never sees it: the field is unknown to it, and the stable list is the same eight apps.
        self.assertEqual(8, len(self.cat["apps"]))

    def test_the_shipped_catalog_lists_emberhold_only_as_a_beta_only_pc_app(self):
        self.assertNotIn("emberhold", [a["id"] for a in self.cat["apps"]])
        app = next(a for a in self.cat["betaApps"] if a["id"] == "emberhold")
        self.assertEqual(("Emberhold", "piece", "beta", ["x86_64"]), (app["name"], app["kind"], app["channel"], app["architectures"]))
        package = app["package"]
        # The catalog only takes plain numbers, so 0.2.0-beta.1 is shown as 0.2.0 (the notes say "0.2.0-beta.1").
        self.assertEqual(("0.2.0", 3, "0.6.66", "0.6.66"), (package["version"], package["compat"], package["needsCouchbox"], package["testedWith"]))
        self.assertEqual("https://github.com/007darkmatter5/Couchbox/releases/download/emberhold-0.2.0/couchbox-app-emberhold-0.2.0.tar.gz", package["url"])
        self.assertRegex(package["sha256"], "^[0-9a-f]{64}$")
        self.assertLess(package["size"], 64 * 1024 * 1024)
        self.assertGreater(package["size"], 1000000)
        self.assertTrue(all(len(n) <= 200 for n in package["notes"]))
        self.assertRegex(app["tile"]["accent"], "^#[0-9a-f]{6}$")
        self.assertIn("0.2.0-beta.1", app["note"])
        self.assertIn("Saves supported", app["note"])
        self.assertLessEqual(len(app["note"]), 200)
        self.assertEqual([], tool.check_catalog(self.cat))

    def test_voxelvale_is_a_pc_only_piece_the_checker_would_stop_on_a_wrong_pin(self):
        def errors(change):
            cat = copy.deepcopy(self.cat)
            change(cat["betaApps"][1])
            return tool.check_catalog(cat)
        self.assertTrue(errors(lambda a: a["package"].update(size=64 * 1024 * 1024 + 1)))
        self.assertTrue(errors(lambda a: a["package"].update(sha256="xyz")))
        self.assertTrue(errors(lambda a: a["package"].update(url="http://example.invalid/x.tar.gz")))
        self.assertTrue(errors(lambda a: a.update(kind="flatpak")))
        self.assertTrue(errors(lambda a: a.update(architectures=["riscv"])))

    def test_a_beta_build_of_an_app_and_beta_only_apps_pass_check(self):
        cat, _ = self.beta_cat()
        self.assertEqual([], tool.check_catalog(cat))

    def test_beta_apps_are_checked_like_ordinary_ones_and_each_rule_is_enforced(self):
        def errors(change):
            cat, weather = self.beta_cat()
            change(cat, weather)
            return tool.check_catalog(cat)

        self.assertTrue(errors(lambda c, w: w["beta"].update(version="1.0")))               # not newer than stable
        self.assertTrue(errors(lambda c, w: w["beta"].update(version="0.9")))
        self.assertTrue(errors(lambda c, w: w["beta"].update(version="1.1-beta.1")))         # plain numbers only
        self.assertTrue(errors(lambda c, w: w["beta"].pop("url")))                           # must be downloadable
        self.assertTrue(errors(lambda c, w: w["beta"].update(url="http://example.invalid/x.tar.gz")))
        self.assertTrue(errors(lambda c, w: w["beta"].update(sha256="nope")))
        self.assertTrue(errors(lambda c, w: w["beta"].update(needsCouchbox="x")))
        self.assertTrue(errors(lambda c, w: w.pop("package")))                               # a beta build needs a stable package beside it
        self.assertTrue(errors(lambda c, w: w.update(beta="1.1")))
        self.assertTrue(errors(lambda c, w: c.update(betaApps={})))                          # a list
        self.assertTrue(errors(lambda c, w: c["betaApps"][0].update(kind="flatpak")))        # beta-only apps are pieces
        self.assertTrue(errors(lambda c, w: c["betaApps"][0].update(channel="stable")))
        self.assertTrue(errors(lambda c, w: c["betaApps"][0].update(beta=dict(w["beta"]))))
        self.assertTrue(errors(lambda c, w: c["betaApps"][0].pop("package")))
        self.assertTrue(errors(lambda c, w: c["betaApps"][0]["package"].pop("url")))
        self.assertTrue(errors(lambda c, w: c["betaApps"][0].update(id="weather")))          # clashes with an ordinary app
        self.assertTrue(errors(lambda c, w: c["betaApps"].append(dict(c["betaApps"][0]))))   # repeated
        self.assertTrue(errors(lambda c, w: c["betaApps"][0].update(architectures=["arm"])))
        self.assertTrue(errors(lambda c, w: c["betaApps"][0].update(name="")))
        self.assertTrue(errors(lambda c, w: c["betaApps"][0].update(flatpak={})))

    def test_check_prints_the_beta_parts(self):
        cat, _ = self.beta_cat()
        path = self.write_catalog(cat)
        out = io.StringIO()
        with contextlib.redirect_stdout(out):
            self.assertEqual(0, tool.main(["check", path]))
        self.assertIn("3 beta-only app(s): test-app, voxelvale, emberhold; beta builds: weather 1.1", out.getvalue())

    def test_pins_include_the_beta_build_and_the_beta_only_packages(self):
        cat, _ = self.beta_cat()
        seen = []

        class Resp:
            def __init__(self, data):
                self.data, self.done = data, False

            def read(self, n):
                if self.done:
                    return b""
                self.done = True
                return self.data

            def __enter__(self):
                return self

            def __exit__(self, *a):
                return False

        def fake(req, timeout=0):
            seen.append(req.full_url)
            return Resp(b"")

        original = tool.urllib.request.urlopen
        tool.urllib.request.urlopen = fake
        try:
            with contextlib.redirect_stdout(io.StringIO()), contextlib.redirect_stderr(io.StringIO()) as err:
                tool.main(["pins", self.write_catalog(cat)])
        finally:
            tool.urllib.request.urlopen = original
        self.assertIn("https://github.com/007darkmatter5/Couchbox/releases/download/weather-1.1/couchbox-app-weather-1.1.tar.gz", seen)
        self.assertIn("https://github.com/007darkmatter5/Couchbox/releases/download/test-app-1.0/couchbox-app-test-app-1.0.tar.gz", seen)
        self.assertIn("https://github.com/007darkmatter5/Couchbox/releases/download/weather-1.0/couchbox-app-weather-1.0.tar.gz", seen)

    def test_attach_fills_the_beta_only_apps_package_from_the_build_output(self):
        cat = copy.deepcopy(self.cat)
        cat["betaApps"][0]["package"] = {"version": "0.9", "compat": 3}
        apps = os.path.join(self.dir, "apps.json")
        with open(apps, "w") as fh:
            json.dump([{"id": "test-app", "version": "1.0", "compat": 3, "testedWith": "0.6.66", "file": "couchbox-app-test-app-1.0.tar.gz", "size": 99, "sha256": "c" * 64}], fh)
        out = os.path.join(self.dir, "attached.json")
        with contextlib.redirect_stdout(io.StringIO()):
            self.assertEqual(0, tool.main(["attach", self.write_catalog(cat), "--apps", apps, "--base-url", "https://example.invalid/test-app-1.0", "--out", out]))
        attached = json.load(open(out))
        self.assertEqual("1.0", attached["betaApps"][0]["package"]["version"])
        self.assertEqual(99, attached["betaApps"][0]["package"]["size"])

    def test_the_signature_is_over_the_exact_bytes_so_a_beta_list_signs_and_verifies_like_any_other(self):
        cat, _ = self.beta_cat()
        path = self.write_catalog(cat)
        env = os.path.join(self.dir, "env.json")
        with contextlib.redirect_stdout(io.StringIO()):
            self.assertEqual(0, tool.main(["sign", path, "--key", self.key, "--out", env, "--serial", "24"]))
            self.assertEqual(0, tool.main(["verify", env, "--keys", self.keys, "--serial", "24"]))
        envelope = json.load(open(env))
        raw = base64.b64decode(envelope["catalog"])
        self.assertEqual(24, json.loads(raw)["serial"])
        self.assertIn(b"betaApps", raw)
        # Only the serial differs from the file that was signed.
        self.assertEqual(json.loads(open(path).read()) | {"serial": 24}, json.loads(raw))

    def test_a_catalog_without_any_beta_things_checks_exactly_as_before(self):
        cat = copy.deepcopy(self.cat)
        cat.pop("betaApps")
        self.assertEqual([], tool.check_catalog(cat))

    def test_the_shipped_keys_are_named_by_their_ids(self):
        keys = os.path.join(ROOT, "image/mkosi.extra/usr/lib/couchbox/store/keys")
        for name in os.listdir(keys):
            self.assertEqual(name[:-len(".pub.pem")], tool.key_id_from_der(tool.pub_der(os.path.join(keys, name), private=False)))


if __name__ == "__main__":
    sys.exit(unittest.main())
