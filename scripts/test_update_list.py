#!/usr/bin/env python3
"""Tests for scripts/update-list.py. Offline: fake GitHub API JSON, an injected fetcher, a throwaway openssl key."""
import base64
import contextlib
import copy
import importlib.util
import io
import json
import os
import subprocess
import tempfile
import unittest

HERE = os.path.dirname(os.path.abspath(__file__))
spec = importlib.util.spec_from_file_location("update_list", os.path.join(HERE, "update-list.py"))
tool = importlib.util.module_from_spec(spec)
spec.loader.exec_module(tool)

NOW = 1765080300


def sha(data):
    return tool.sha256_hex(data)


def make_release(version, prerelease=False, draft=False, targets=("pc", "pi4", "pi5"), with_sums=True, tag=None):
    """Returns (api_release, files) where files maps download url -> bytes."""
    base = "https://github.com/o/r/releases/download/v%s/" % version
    files, assets = {}, []
    lines = []
    for t in targets:
        name = tool.payload_name(version, t)
        data = ("payload %s %s" % (version, t)).encode()
        files[base + name] = data
        lines.append("%s  %s" % (sha(data), name))
        assets.append({"name": name, "size": len(data), "digest": "sha256:" + sha(data), "browser_download_url": base + name})
    if with_sums:
        sums = ("\n".join(lines) + "\n# uncompressed-size x 5\n").encode()
        files[base + tool.SUMS] = sums
        assets.append({"name": tool.SUMS, "size": len(sums), "digest": "sha256:" + sha(sums), "browser_download_url": base + tool.SUMS})
    return {"tag_name": tag or "v" + version, "draft": draft, "prerelease": prerelease,
            "published_at": "2026-12-01T00:00:00Z", "assets": assets}, files


class Fixture(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory()
        self.dir = self.tmp.name

    def tearDown(self):
        self.tmp.cleanup()

    def releases(self, *specs):
        api, files = [], {}
        for s in specs:
            r, f = make_release(**s)
            api.append(r)
            files.update(f)
        return api, files.__getitem__

    def key(self):
        path = os.path.join(self.dir, "private.pem")
        subprocess.run(["openssl", "ecparam", "-name", "prime256v1", "-genkey", "-noout", "-out", path], check=True, capture_output=True)
        os.chmod(path, 0o600)
        pub = subprocess.run(["openssl", "pkey", "-in", path, "-pubout", "-outform", "DER"], check=True, capture_output=True).stdout
        key_id = tool.key_id_from_der(pub)
        keys = os.path.join(self.dir, "keys")
        os.makedirs(keys, exist_ok=True)
        pem = subprocess.run(["openssl", "pkey", "-in", path, "-pubout"], check=True, capture_output=True).stdout
        open(os.path.join(keys, key_id + ".pub.pem"), "wb").write(pem)
        return path, key_id, keys

    def write(self, doc, name="updates.json"):
        path = os.path.join(self.dir, name)
        open(path, "wb").write((json.dumps(doc) + "\n").encode())
        return path


class BuildTests(Fixture):
    def test_builds_the_documented_shape(self):
        api, fetch = self.releases({"version": "0.6.12", "prerelease": True}, {"version": "0.6.11"})
        doc = tool.build_list(api, fetch, NOW)
        self.assertEqual(doc["format"], "couchbox-updates/1")
        self.assertEqual(doc["serial"], NOW)
        self.assertEqual([r["version"] for r in doc["releases"]], ["0.6.12", "0.6.11"])
        r = doc["releases"][0]
        self.assertEqual((r["tag"], r["prerelease"], r["channel"]), ("v0.6.12", True, "prerelease"))
        self.assertEqual(doc["releases"][1]["channel"], "stable")
        self.assertEqual(sorted(r["targets"]), ["pc", "pi4", "pi5"])
        t = r["targets"]["pi4"]
        self.assertEqual(t["name"], "couchbox-0.6.12-pi4-update.ext4.xz")
        self.assertEqual(t["sha256"], sha(b"payload 0.6.12 pi4"))
        self.assertEqual(t["size"], len(b"payload 0.6.12 pi4"))
        self.assertEqual(r["sums"]["sha256"], sha(fetch(r["sums"]["url"])))
        self.assertEqual(tool.check_list(doc), [])

    def test_only_published_plain_versions_with_sums(self):
        api, fetch = self.releases(
            {"version": "0.6.1"},
            {"version": "0.6.2", "draft": True},
            {"version": "0.6.3", "with_sums": False},
            {"version": "0.6.4", "tag": "v0.6.4-rc1"},
            {"version": "0.6.5", "tag": "store-feed-12"},
            {"version": "0.6.6", "targets": ("pi5",)},
        )
        api.append({"tag_name": "update-list", "draft": False, "prerelease": True, "assets": []})
        doc = tool.build_list(api, fetch, NOW)
        self.assertEqual([r["version"] for r in doc["releases"]], ["0.6.6", "0.6.1"])
        self.assertEqual(list(doc["releases"][0]["targets"]), ["pi5"])

    def test_sorts_by_version_not_text(self):
        api, fetch = self.releases({"version": "0.6.9"}, {"version": "0.6.10"})
        self.assertEqual([r["version"] for r in tool.build_list(api, fetch, NOW)["releases"]], ["0.6.10", "0.6.9"])

    def test_serial_rules(self):
        api, fetch = self.releases({"version": "0.6.1"})
        self.assertEqual(tool.build_list(api, fetch, NOW, prev_serial=5)["serial"], NOW)
        self.assertEqual(tool.build_list(api, fetch, NOW, prev_serial=NOW + 50)["serial"], NOW + 51)
        self.assertEqual(tool.build_list(api, fetch, NOW, prev_serial=NOW)["serial"], NOW + 1)
        self.assertEqual(tool.build_list(api, fetch, NOW, serial=7)["serial"], 7)

    def test_a_digest_mismatch_refuses(self):
        api, fetch = self.releases({"version": "0.6.1"})
        api[0]["assets"][0]["digest"] = "sha256:" + "0" * 64
        with self.assertRaises(tool.Bad) as c:
            tool.build_list(api, fetch, NOW)
        self.assertIn("digest", str(c.exception))

    def test_a_sums_digest_mismatch_refuses(self):
        api, fetch = self.releases({"version": "0.6.1"})
        api[0]["assets"][-1]["digest"] = "sha256:" + "1" * 64
        with self.assertRaises(tool.Bad):
            tool.build_list(api, fetch, NOW)

    def test_a_size_mismatch_refuses(self):
        api, fetch = self.releases({"version": "0.6.1"})
        api[0]["assets"][-1]["size"] += 1  # the SUMS file: GitHub's size must match what we downloaded
        with self.assertRaises(tool.Bad) as c:
            tool.build_list(api, fetch, NOW)
        self.assertIn("bytes", str(c.exception))

    def test_a_missing_digest_is_fine_but_a_sums_disagreement_is_not(self):
        api, fetch = self.releases({"version": "0.6.1"})
        for a in api[0]["assets"]:
            del a["digest"]
        self.assertEqual(len(tool.build_list(api, fetch, NOW)["releases"]), 1)
        # SUMS says one thing, GitHub's digest another
        api, fetch = self.releases({"version": "0.6.1"})
        api[0]["assets"][1]["digest"] = "sha256:" + "2" * 64
        with self.assertRaises(tool.Bad):
            tool.build_list(api, fetch, NOW)

    def test_a_payload_with_no_sums_line_refuses(self):
        api, files = [], {}
        r, f = make_release("0.6.1")
        sums_url = "https://github.com/o/r/releases/download/v0.6.1/SHA256SUMS.txt"
        f[sums_url] = b"%s  couchbox-0.6.1-pc-update.ext4.xz\n" % sha(b"payload 0.6.1 pc").encode()
        for a in r["assets"]:
            a.pop("digest", None)
        r["assets"][-1].pop("size")
        api.append(r)
        with self.assertRaises(tool.Bad) as c:
            tool.build_list(api, f.__getitem__, NOW)
        self.assertIn("no line for", str(c.exception))

    def test_cmd_build_writes_nothing_on_a_mismatch(self):
        api, fetch = self.releases({"version": "0.6.1"})
        api[0]["assets"][0]["digest"] = "sha256:" + "0" * 64
        out = os.path.join(self.dir, "updates.json")
        orig = (tool.fetch_api_releases, tool.fetch_asset)
        tool.fetch_api_releases, tool.fetch_asset = lambda repo: api, fetch
        try:
            with contextlib.redirect_stderr(io.StringIO()):
                self.assertEqual(tool.main(["build", "--repo", "o/r", "--out", out]), 1)
        finally:
            tool.fetch_api_releases, tool.fetch_asset = orig
        self.assertFalse(os.path.exists(out))

    def test_cmd_build_uses_prev_and_never_prints_the_token(self):
        api, fetch = self.releases({"version": "0.6.1"})
        prev = self.write({"format": tool.FORMAT, "serial": NOW * 2, "releases": []}, "prev.json")
        out = os.path.join(self.dir, "updates.json")
        orig = (tool.fetch_api_releases, tool.fetch_asset)
        tool.fetch_api_releases, tool.fetch_asset = lambda repo: api, fetch
        os.environ["GITHUB_TOKEN"] = "ghs_SECRETVALUE"
        buf = io.StringIO()
        try:
            with contextlib.redirect_stdout(buf), contextlib.redirect_stderr(buf):
                self.assertEqual(tool.main(["build", "--repo", "o/r", "--out", out, "--prev", prev]), 0)
        finally:
            tool.fetch_api_releases, tool.fetch_asset = orig
            del os.environ["GITHUB_TOKEN"]
        self.assertNotIn("SECRETVALUE", buf.getvalue())
        self.assertEqual(json.load(open(out))["serial"], NOW * 2 + 1)


class CheckTests(Fixture):
    def good(self):
        api, fetch = self.releases({"version": "0.6.1"})
        return tool.build_list(api, fetch, NOW)

    def test_check_accepts_a_good_list(self):
        path = self.write(self.good())
        with contextlib.redirect_stdout(io.StringIO()) as out:
            self.assertEqual(tool.main(["check", path]), 0)
        self.assertIn("serial %d, 1 release(s), unsigned" % NOW, out.getvalue())

    def test_check_rejects_breakage(self):
        cases = []
        for mutate in (
            lambda d: d.update(format="nope"),
            lambda d: d.update(serial="1"),
            lambda d: d["releases"][0].update(version="0.6"),
            lambda d: d["releases"][0].update(tag="v9.9.9"),
            lambda d: d["releases"][0].update(prerelease="no"),
            lambda d: d["releases"][0]["sums"].update(sha256="xyz"),
            lambda d: d["releases"][0]["sums"].update(url="http://x.test/s"),
            lambda d: d["releases"][0]["targets"]["pc"].update(sha256="abc"),
            lambda d: d["releases"][0]["targets"]["pc"].update(size=0),
            lambda d: d["releases"][0]["targets"]["pc"].update(name="other.xz"),
            lambda d: d["releases"][0]["targets"].update(pi9=d["releases"][0]["targets"]["pc"]),
            lambda d: d["releases"].append(copy.deepcopy(d["releases"][0])),
        ):
            doc = copy.deepcopy(self.good())
            mutate(doc)
            cases.append(doc)
        for doc in cases:
            self.assertNotEqual(tool.check_list(doc), [], doc)

    def test_check_rejects_a_missing_or_oversize_file(self):
        path = os.path.join(self.dir, "big.json")
        open(path, "wb").write(b" " * (tool.MAX_BYTES + 1))
        with contextlib.redirect_stderr(io.StringIO()):
            self.assertEqual(tool.main(["check", path]), 1)
        open(path, "wb").write(b"not json")
        with contextlib.redirect_stderr(io.StringIO()):
            self.assertEqual(tool.main(["check", path]), 1)


class SignTests(Fixture):
    def signed(self):
        api, fetch = self.releases({"version": "0.6.1"})
        path = self.write(tool.build_list(api, fetch, NOW))
        key, key_id, keys = self.key()
        with contextlib.redirect_stdout(io.StringIO()):
            self.assertEqual(tool.main(["sign", path, "--key", key, "--key-id", key_id]), 0)
        return path, key, key_id, keys

    def test_sign_makes_an_envelope_that_verifies(self):
        path, _, key_id, keys = self.signed()
        env = json.load(open(path))
        self.assertEqual((env["format"], env["keyId"]), ("couchbox-updates-signed/1", key_id))
        self.assertEqual(json.loads(base64.b64decode(env["list"]))["serial"], NOW)
        with contextlib.redirect_stdout(io.StringIO()) as out:
            self.assertEqual(tool.main(["check", path, "--keys", keys]), 0)
        self.assertIn("signed by " + key_id, out.getvalue())

    def test_the_signed_message_is_domain_separated(self):
        self.assertEqual(tool.message(b"x"), b"couchbox-updates/1\nx")
        self.assertNotEqual(tool.message(b"x"), b"couchbox-store-feed/1\nx")

    def test_a_tampered_list_fails_verification(self):
        path, _, _, keys = self.signed()
        env = json.load(open(path))
        doc = json.loads(base64.b64decode(env["list"]))
        doc["serial"] += 1
        env["list"] = base64.b64encode(json.dumps(doc).encode()).decode()
        json.dump(env, open(path, "w"))
        with contextlib.redirect_stderr(io.StringIO()) as err:
            self.assertEqual(tool.main(["check", path, "--keys", keys]), 1)
        self.assertIn("bad signature", err.getvalue())

    def test_an_unknown_key_fails_verification(self):
        path, _, _, _ = self.signed()
        empty = os.path.join(self.dir, "nokeys")
        os.makedirs(empty)
        with contextlib.redirect_stderr(io.StringIO()) as err:
            self.assertEqual(tool.main(["check", path, "--keys", empty]), 1)
        self.assertIn("unknown key", err.getvalue())

    def test_a_wrong_key_id_refuses_to_sign(self):
        api, fetch = self.releases({"version": "0.6.1"})
        path = self.write(tool.build_list(api, fetch, NOW))
        key, _, _ = self.key()
        before = open(path, "rb").read()
        with contextlib.redirect_stderr(io.StringIO()):
            self.assertEqual(tool.main(["sign", path, "--key", key, "--key-id", "0" * 16]), 1)
        self.assertEqual(open(path, "rb").read(), before)

    def test_signing_twice_is_refused(self):
        path, key, key_id, _ = self.signed()
        with contextlib.redirect_stderr(io.StringIO()):
            self.assertEqual(tool.main(["sign", path, "--key", key, "--key-id", key_id]), 1)


class PublishTests(Fixture):
    def test_publish_creates_the_release_once_and_replaces_the_asset(self):
        api, fetch = self.releases({"version": "0.6.1"})
        path = self.write(tool.build_list(api, fetch, NOW))
        calls = []
        state = {"exists": False}

        def fake_gh(*args, check=True):
            calls.append(args)
            code = 0
            out = ""
            if args[:2] == ("release", "view"):
                if "--json" in args:
                    out = json.dumps({"assets": [{"name": "updates.json", "digest": "sha256:" + tool.sha256_hex(open(path, "rb").read())}]})
                elif not state["exists"]:
                    code = 1
            if args[:2] == ("release", "create"):
                state["exists"] = True
            return type("R", (), {"returncode": code, "stdout": out, "stderr": ""})()

        orig = tool.gh
        tool.gh = fake_gh
        try:
            with contextlib.redirect_stdout(io.StringIO()):
                self.assertEqual(tool.main(["publish", path, "--repo", "o/r"]), 0)
                self.assertEqual(tool.main(["publish", path, "--repo", "o/r"]), 0)
        finally:
            tool.gh = orig
        creates = [c for c in calls if c[:2] == ("release", "create")]
        self.assertEqual(len(creates), 1)
        c = creates[0]
        self.assertIn("update-list", c)
        self.assertIn("--prerelease", c)
        self.assertIn("--latest=false", c)
        self.assertIn("Couchbox update list (not a version)", c)
        uploads = [c for c in calls if c[:2] == ("release", "upload")]
        self.assertEqual(len(uploads), 2)
        self.assertTrue(all(u[3].endswith("/updates.json") and "--clobber" in u for u in uploads))
        self.assertFalse([c for c in calls if c[:2] == ("release", "delete")])

    def test_publish_refuses_a_bad_list(self):
        path = self.write({"format": tool.FORMAT, "serial": -1, "releases": []})
        with contextlib.redirect_stderr(io.StringIO()):
            self.assertEqual(tool.main(["publish", path, "--repo", "o/r"]), 1)


class NotesTests(Fixture):
    def test_body_heading_variants(self):
        for h in ("## What's new", "### What's new", "## WHAT'S NEW", "## What’s new", "## What's new:", "## What's new ##"):
            self.assertEqual(tool.notes_from_body("Intro\n\n%s\n- one\n* two\n" % h), ["one", "two"], h)

    def test_body_continuation_and_stop_at_heading(self):
        body = "## What's new\n- first line\n  goes on\n\n- second\n## Other\n- not me\n"
        self.assertEqual(tool.notes_from_body(body), ["first line goes on", "second"])

    def test_body_crlf(self):
        self.assertEqual(tool.notes_from_body("## What's new\r\n- a\r\n- b\r\n"), ["a", "b"])

    def test_body_without_section_or_empty(self):
        self.assertEqual(tool.notes_from_body("- just a list\n"), [])
        self.assertEqual(tool.notes_from_body("## What's new\n\n## Next\n- x\n"), [])
        self.assertEqual(tool.notes_from_body(None), [])
        self.assertEqual(tool.notes_from_body(""), [])

    def test_cleaning(self):
        self.assertEqual(tool.clean_bullet("**Big** *news* _here_ `code` [link](http://x.y/z)  now"), "Big news here code link now")
        self.assertEqual(tool.clean_bullet("snake_case_name stays"), "snake_case_name stays")
        long = tool.clean_bullet("x" * 500)
        self.assertEqual(len(long), 200)
        self.assertTrue(long.endswith("…"))
        self.assertEqual(len(tool.clean_bullet("y" * 200)), 200)

    def test_cap_and_empty_dropped(self):
        body = "## What's new\n" + "".join("- item %d\n" % i for i in range(20))
        notes = tool.notes_from_body(body)
        self.assertEqual(len(notes), 12)
        self.assertEqual(notes[0], "item 0")
        self.assertEqual(tool.notes_from_body("## What's new\n- ``\n- ok\n"), ["ok"])

    def write_note(self, version, text):
        d = os.path.join(self.dir, "whats-new")
        os.makedirs(d, exist_ok=True)
        with open(os.path.join(d, version + ".md"), "w") as fh:
            fh.write(text)
        return d

    def test_file_fallback(self):
        d = self.write_note("0.6.9", "# Heading\n\n- from file\n\n- second **one**\n")
        api, fetch = self.releases({"version": "0.6.9"})
        doc = tool.build_list(api, fetch, NOW, notes_dir=d)
        self.assertEqual(doc["releases"][0]["notes"], ["from file", "second one"])

    def test_body_wins_over_file(self):
        d = self.write_note("0.6.9", "- from file\n")
        api, fetch = self.releases({"version": "0.6.9"})
        api[0]["body"] = "## What's new\n- from body\n"
        doc = tool.build_list(api, fetch, NOW, notes_dir=d)
        self.assertEqual(doc["releases"][0]["notes"], ["from body"])

    def test_empty_body_section_falls_back_to_file(self):
        d = self.write_note("0.6.9", "- from file\n")
        api, fetch = self.releases({"version": "0.6.9"})
        api[0]["body"] = "## What's new\n"
        self.assertEqual(tool.build_list(api, fetch, NOW, notes_dir=d)["releases"][0]["notes"], ["from file"])

    def test_notes_absent_when_none(self):
        api, fetch = self.releases({"version": "0.6.9"}, {"version": "0.6.8"})
        api[0]["body"] = "nothing here"
        doc = tool.build_list(api, fetch, NOW, notes_dir=os.path.join(self.dir, "missing"))
        self.assertTrue(all("notes" not in r for r in doc["releases"]))
        self.assertEqual(tool.check_list(doc), [])
        self.assertTrue(all("notes" not in r for r in tool.build_list(api, fetch, NOW)["releases"]))

    def test_check_list_notes(self):
        api, fetch = self.releases({"version": "0.6.9"})
        doc = tool.build_list(api, fetch, NOW)
        for good in (["a"], ["a"] * 12, ["x" * 200]):
            doc["releases"][0]["notes"] = good
            self.assertEqual(tool.check_list(doc), [], good)
        for bad in ([], ["a"] * 13, [""], ["  "], [1], "text", {"a": 1}, None, ["x" * 201]):
            doc["releases"][0]["notes"] = bad
            self.assertTrue(tool.check_list(doc), bad)
        del doc["releases"][0]["notes"]
        self.assertEqual(tool.check_list(doc), [])

    def test_format_unchanged_and_old_shape_intact(self):
        api, fetch = self.releases({"version": "0.6.9"})
        api[0]["body"] = "## What's new\n- hi\n"
        doc = tool.build_list(api, fetch, NOW)
        self.assertEqual(doc["format"], "couchbox-updates/1")
        old = {k for k in doc["releases"][0] if k != "notes"}
        self.assertEqual(old, {"version", "tag", "prerelease", "channel", "published", "sums", "targets"})

    def test_build_command_passes_notes_dir(self):
        d = self.write_note("0.6.9", "- cli note\n")
        api, fetch = self.releases({"version": "0.6.9"})
        out = os.path.join(self.dir, "out.json")
        o1, o2 = tool.fetch_api_releases, tool.fetch_asset
        tool.fetch_api_releases, tool.fetch_asset = lambda repo: api, fetch
        try:
            with contextlib.redirect_stdout(io.StringIO()):
                self.assertEqual(tool.main(["build", "--repo", "o/r", "--out", out, "--notes-dir", d]), 0)
        finally:
            tool.fetch_api_releases, tool.fetch_asset = o1, o2
        with open(out) as fh:
            self.assertEqual(json.load(fh)["releases"][0]["notes"], ["cli note"])


if __name__ == "__main__":
    unittest.main()
