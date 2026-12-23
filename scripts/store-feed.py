#!/usr/bin/env python3
"""Couchbox Store feed tool (python3 standard library + the openssl CLI + gh).

  check   store/catalog.json                         strict check of the plain catalog
  attach  store/catalog.json --apps apps.json --out FILE [--builtin | --base-url URL] [--notes ID=LINE]... [--needs 0.6.48] [--serial N]
                                                     fill each app's "package" block from scripts/build-apps.py's apps.json
  sign    store/catalog.json --key PATH --out FILE [--serial N]
                                                     make the signed envelope (--serial rewrites "serial" in the
                                                     signed bytes, nothing else)
  next-serial --repo OWNER/NAME [--catalog FILE]...  1 + max(highest store-feed-N release incl. drafts, the catalogs' serials)
  verify  FILE --keys DIR [--serial N]               check an envelope against the trusted keys
  pins    store/catalog.json                         download each pinned file, check size + sha256 (slow)
  publish FILE --repo OWNER/NAME [--target SHA]      DRAFT pre-release store-feed-N with the one asset
  publish-live FILE --repo OWNER/NAME --i-have-marks-ok
                                                     undraft it, then download the public file and re-verify

It never prints key material, never takes key material on the command line (only a key FILE path, which must
not be readable by group or others), and never deletes or edits an existing release or tag.
The rules mirror the C# reader (src/Couchbox.Launcher/Apps/Catalog.cs and StoreFeed.cs).
"""
import argparse
import base64
import hashlib
import json
import os
import re
import shutil
import stat
import subprocess
import sys
import tempfile
import urllib.request

FORMAT = "couchbox-store-feed/1"
ASSET = "couchbox-store-feed.json"
MAX_ENVELOPE = 1024 * 1024
KINDS = ("flatpak", "system", "piece")
ARCHES = ("x86_64", "aarch64")

ID = re.compile(r"^[a-z0-9][a-z0-9-]{0,30}$")
HEX64 = re.compile(r"^[0-9a-f]{64}$")
REF = re.compile(r"^app/[A-Za-z0-9._-]+/[A-Za-z0-9_]+/[A-Za-z0-9._-]+$")
EXT_REF = re.compile(r"^runtime/[A-Za-z0-9._-]+/([A-Za-z0-9_]+)/[A-Za-z0-9._-]+$")
MAX_EXTENSIONS = 4
CORE = re.compile(r"^[A-Za-z0-9._-]+_libretro\.so$")
SYSVER = re.compile(r"^[0-9][0-9A-Za-z.+_-]{0,31}$")
SYSNAME = re.compile(r"^[A-Za-z0-9._/-]{1,200}$")
ARGCHARS = re.compile(r"^[A-Za-z0-9._,:=/@+-]{1,200}$")
KEYID = re.compile(r"^[0-9a-f]{16}$")


class Bad(Exception):
    pass


def safe_name(name):
    return (isinstance(name, str) and SYSNAME.match(name) and not name.startswith("/") and not name.endswith("/")
            and all(p not in ("", ".", "..") for p in name.split("/")))


def valid_arg(arg):
    if not isinstance(arg, str) or not arg or len(arg) > 200:
        return False
    rest = arg
    for holder in ("{state}", "{run}", "{app}"):
        rest = rest.replace(holder, "")
    return rest == "" or ("{" not in rest and "}" not in rest and bool(ARGCHARS.match(rest)))


def https_url(url, allow_http=False):
    return isinstance(url, str) and (url.startswith("https://") or (allow_http and url.startswith("http://")))


def check_extensions(app, f, errs, where):
    """The optional flatpak.extensions list (Plex: the Intel VA-API driver): only on a plain flatpak app, at most
    MAX_EXTENSIONS, each a runtime ref of an architecture the app has plus a full commit, none twice."""
    if not isinstance(f, dict) or "extensions" not in f:
        return
    exts = f["extensions"]
    if app.get("cores") is not None or app.get("id") == "games" or not isinstance(exts, list) or len(exts) > MAX_EXTENSIONS:
        errs.append(where + ": flatpak.extensions is wrong")
        return
    seen = set()
    for e in exts:
        m = EXT_REF.match(e["ref"]) if isinstance(e, dict) and isinstance(e.get("ref"), str) else None
        if not m or m.group(1) not in (app.get("architectures") or []) or e["ref"] in seen \
                or not isinstance(e.get("commit"), str) or not HEX64.match(e["commit"]):
            errs.append(where + ": a flatpak extension is wrong")
            continue
        seen.add(e["ref"])


def check_flatpak(app, errs, where):
    f, c = app.get("flatpak"), app.get("cores")
    if not isinstance(f, dict) or not isinstance(f.get("ref"), str) or not REF.match(f["ref"]) \
            or not f.get("appId") or not f["ref"].startswith("app/%s/" % f["appId"]) \
            or not f.get("remote") or not isinstance(f.get("commit"), str) or not HEX64.match(f["commit"]):
        errs.append(where + ": flatpak block is wrong")
    check_extensions(app, f, errs, where)
    if c is None and app.get("id") != "games" and not app.get("systems") and "arcade" not in app:
        # A plain flatpak app (Plex): the flatpak block is all it needs. Only the games app must have cores.
        return
    if not isinstance(c, dict) or not (isinstance(c.get("url"), str) and c["url"].startswith("https://")) \
            or not isinstance(c.get("size"), int) or c["size"] <= 0 or not HEX64.match(str(c.get("sha256"))) \
            or not c.get("prefix") or not isinstance(c.get("files"), list) or not c["files"]:
        errs.append(where + ": cores block is wrong")
        return
    names = set()
    for x in c["files"]:
        if not isinstance(x, dict) or not CORE.match(str(x.get("name"))) or not HEX64.match(str(x.get("sha256"))):
            errs.append(where + ": a core file is wrong")
        else:
            names.add(x["name"])
    for s in app.get("systems") or []:
        if not isinstance(s, dict) or s.get("core") not in names or not s.get("extensions") \
                or ("fallbackCore" in s and s["fallbackCore"] not in names):
            errs.append(where + ": a game system is wrong")
    # Arcade sits beside "systems" (older versions ignore it). The launcher drops an arcade object that fails this
    # (the rest of the app still works); here it is an error, so a list that would lose arcade is never published.
    if "arcade" in app:
        a = app["arcade"]
        if not isinstance(a, dict) or a.get("id") != "arcade" or not isinstance(a.get("name"), str) \
                or not 0 < len(a["name"]) <= 30 or not a["name"].strip() or a.get("core") not in names:
            errs.append(where + ": the arcade block is wrong")


def check_system(app, errs, where):
    for key in ("size", "download"):
        if not isinstance(app.get(key), str) or not app[key].strip():
            errs.append("%s: %s is missing" % (where, key))
    sys_ = app.get("system")
    if not isinstance(sys_, dict) or not SYSVER.match(str(sys_.get("version"))):
        errs.append(where + ": system.version is wrong")
        return
    payloads = sys_.get("payloads")
    service = sys_.get("service")
    if not isinstance(payloads, list) or not 0 < len(payloads) <= 4:
        errs.append(where + ": system.payloads is wrong")
        return
    if not isinstance(service, dict) or not safe_name(service.get("exec")):
        errs.append(where + ": service.exec is wrong")
        return
    args = service.get("args") or []
    if not isinstance(args, list) or len(args) > 16 or not all(valid_arg(a) for a in args):
        errs.append(where + ": service.args is wrong")
    seen = set()
    for p in payloads:
        if not isinstance(p, dict) or p.get("arch") not in ARCHES or p["arch"] in seen:
            errs.append(where + ": a payload arch is wrong or repeated")
            continue
        seen.add(p["arch"])
        url = p.get("url")
        if not https_url(url) or not re.search(r"\.(tar\.gz|tgz)$", url.split("?")[0], re.I):
            errs.append(where + ": a payload url must be https and a .tar.gz/.tgz")
        if not isinstance(p.get("size"), int) or p["size"] <= 0 or not HEX64.match(str(p.get("sha256"))):
            errs.append(where + ": a payload size/sha256 is wrong")
        prefix = p.get("prefix") or ""
        if prefix and (not prefix.endswith("/") or not safe_name(prefix.rstrip("/"))):
            errs.append(where + ": a payload prefix is wrong")
        files = p.get("files")
        if not isinstance(files, list) or not 0 < len(files) <= 64:
            errs.append(where + ": a payload file list is wrong")
            continue
        names = set()
        for f in files:
            if not isinstance(f, dict) or not safe_name(f.get("name")) or f["name"] in names \
                    or not HEX64.match(str(f.get("sha256"))):
                errs.append(where + ": a payload file is wrong")
            else:
                names.add(f["name"])
        if not any(isinstance(f, dict) and f.get("name") == service["exec"] and f.get("executable") is True for f in files):
            errs.append(where + ": service.exec is not an executable file of the %s payload" % p["arch"])


APPVER = re.compile(r"^[0-9]+\.[0-9]+(\.[0-9]+)?$")
CBXVER = re.compile(r"^[0-9]+\.[0-9]+\.[0-9]+$")


def check_piece(app, errs, where):
    """A piece app (0.6.55, Recomps): only its piece. Mirrors Catalog.UsablePiece: no flatpak, cores, systems or system block; the program it
    needs is named in the piece's own app.json, not here. A piece with a program to install (Recomps) lists only the architectures
    that program is built for; one that is only managed code and web pages (Weather, 0.6.59) can list both."""
    for key in ("flatpak", "cores", "systems", "system", "arcade"):
        if key in app:
            errs.append("%s: a piece app has no %s" % (where, key))
    for key in ("size", "download"):
        if not isinstance(app.get(key), str) or not app[key].strip():
            errs.append("%s: %s is missing" % (where, key))
    if app.get("architectures") not in (["x86_64"], ["aarch64"], ["x86_64", "aarch64"]):
        errs.append(where + ": a piece app lists x86_64, aarch64 or both")


def check_package(app, errs, where):
    """The optional "package" block (0.6.47): the app's own piece (its screens). Mirrors Catalog.CleanPackage: a bad block
    is dropped by the box (the app stays listed), but a list that carries one should not be published."""
    if "package" not in app:
        return
    p = app["package"]
    if app.get("kind") not in ("flatpak", "piece") or not isinstance(p, dict):
        errs.append(where + ": package is wrong")
        return
    if not isinstance(p.get("version"), str) or not APPVER.match(p["version"]):
        errs.append(where + ": package.version is wrong")
    if not isinstance(p.get("compat"), int) or isinstance(p.get("compat"), bool) or p["compat"] < 1:
        errs.append(where + ": package.compat must be an integer >= 1")
    for key in ("testedWith", "needsCouchbox"):
        if key in p and not (isinstance(p[key], str) and CBXVER.match(p[key])):
            errs.append("%s: package.%s must look like 0.6.47" % (where, key))
    carried = [k for k in ("url", "size", "sha256") if k in p]
    if carried:
        # STORE_FEED_ALLOW_HTTP=1 is for the test harness only (a plain-http test server); the box itself accepts http only with a test FeedBase.
        if len(carried) != 3 or not https_url(p["url"], allow_http=os.environ.get("STORE_FEED_ALLOW_HTTP") == "1") or not p["url"].endswith(".tar.gz") \
                or not isinstance(p["size"], int) or not 0 < p["size"] <= 64 * 1024 * 1024 \
                or not isinstance(p["sha256"], str) or not HEX64.match(p["sha256"]):
            errs.append(where + ": package needs an https .tar.gz url, a size (up to 64 MB) and a sha256 together")
    notes = p.get("notes", [])
    if not isinstance(notes, list) or len(notes) > 12 or not all(isinstance(n, str) and 0 < len(n.strip()) <= 200 for n in notes):
        errs.append(where + ": package.notes must be up to 12 short lines")


def version_tuple(text):
    return tuple(int(x) for x in text.split("."))


def check_beta_build(app, errs, where):
    """The optional "beta" object on an ordinary app (0.6.66): a beta build of that app, in the same shape as "package". Older boxes ignore the
    unknown field. Mirrors Catalog.CleanBetaBuild: needs a stable package to sit beside, must be downloadable and a higher version than it."""
    if "beta" not in app:
        return
    b = app["beta"]
    stable = app.get("package")
    if app.get("kind") not in ("flatpak", "piece") or not isinstance(b, dict) or not isinstance(stable, dict):
        errs.append(where + ": beta needs a piece or flatpak app that has a package")
        return
    check_package({"kind": app["kind"], "package": b}, errs, where + " beta")
    if not all(k in b for k in ("url", "size", "sha256")):
        errs.append(where + ": beta needs a url, size and sha256")
    elif isinstance(b.get("version"), str) and isinstance(stable.get("version"), str) and APPVER.match(b["version"]) \
            and APPVER.match(stable["version"]) and version_tuple(b["version"]) <= version_tuple(stable["version"]):
        errs.append(where + ": the beta version must be higher than the stable version")


def check_beta_apps(cat, ids, errs):
    """The optional top-level "betaApps" list (0.6.66): apps that only exist as a beta. It is a field older boxes do not know, so they never see
    these. Each one is a piece app with a downloadable package; its id may not be one of the ordinary apps or repeat."""
    if "betaApps" not in cat:
        return
    beta = cat["betaApps"]
    if not isinstance(beta, list):
        errs.append('"betaApps" must be a list')
        return
    for i, app in enumerate(beta):
        where = "betaApps[%d]" % i
        if not isinstance(app, dict) or not isinstance(app.get("id"), str) or not ID.match(app["id"]):
            errs.append(where + ": id is wrong")
            continue
        where = "beta app " + app["id"]
        if app["id"] in ids:
            errs.append(where + ": id is also an ordinary app or repeated")
        ids.add(app["id"])
        if app.get("kind") != "piece":
            errs.append(where + ": a beta-only app must be a piece app")
            continue
        if "channel" in app and app["channel"] != "beta":
            errs.append(where + ': channel, if given, must be "beta"')
        if "beta" in app:
            errs.append(where + ": a beta-only app has no beta build of its own")
        for key in ("name", "short"):
            if not isinstance(app.get(key), str) or not app[key].strip():
                errs.append("%s: %s is missing" % (where, key))
        archs = app.get("architectures")
        if not isinstance(archs, list) or not archs or not all(a in ARCHES for a in archs):
            errs.append(where + ": architectures must be a list of " + "/".join(ARCHES))
        if not isinstance(app.get("needBytes", 0), int) or app.get("needBytes", 0) < 0:
            errs.append(where + ": needBytes is wrong")
        check_piece(app, errs, where)
        check_package(app, errs, where)
        if not isinstance(app.get("package"), dict) or not all(k in app["package"] for k in ("url", "size", "sha256")):
            errs.append(where + ": needs a package with a url, size and sha256")


def check_catalog(cat):
    """Returns a list of problems (empty = fine)."""
    errs = []
    if not isinstance(cat, dict):
        return ["the catalog is not a JSON object"]
    if cat.get("version") != 1 or isinstance(cat.get("version"), bool):
        errs.append('"version" must be 1')
    serial = cat.get("serial")
    if not isinstance(serial, int) or isinstance(serial, bool) or not 1 <= serial <= 2**31 - 1:
        errs.append('"serial" must be an integer >= 1')
    if "issued" in cat and not (isinstance(cat["issued"], str) and re.match(r"^\d{4}-\d\d-\d\dT[\d:.]+Z$", cat["issued"])):
        errs.append('"issued" must be an ISO-8601 UTC string like 2026-12-06T12:00:00Z')
    apps = cat.get("apps")
    if not isinstance(apps, list):
        errs.append('"apps" must be a list')
        return errs
    ids = set()
    for i, app in enumerate(apps):
        where = "apps[%d]" % i
        if not isinstance(app, dict):
            errs.append(where + " is not an object")
            continue
        if not isinstance(app.get("id"), str) or not ID.match(app["id"]):
            errs.append(where + ": id is wrong")
            continue
        where = "app " + app["id"]
        if app["id"] in ids:
            errs.append(where + ": id is repeated")
        ids.add(app["id"])
        if app.get("kind") not in KINDS:
            errs.append("%s: unknown kind %r (known: %s)" % (where, app.get("kind"), ", ".join(KINDS)))
            continue
        for key in ("name", "short"):
            if not isinstance(app.get(key), str) or not app[key].strip():
                errs.append("%s: %s is missing" % (where, key))
        archs = app.get("architectures")
        if not isinstance(archs, list) or not archs or not all(a in ARCHES for a in archs):
            errs.append(where + ": architectures must be a list of " + "/".join(ARCHES))
        if not isinstance(app.get("needBytes", 0), int) or app.get("needBytes", 0) < 0:
            errs.append(where + ": needBytes is wrong")
        {"flatpak": check_flatpak, "system": check_system, "piece": check_piece}[app["kind"]](app, errs, where)
        check_package(app, errs, where)
        check_beta_build(app, errs, where)
    check_beta_apps(cat, ids, errs)
    return errs


def load_json(path):
    with open(path, "rb") as fh:
        raw = fh.read()
    return raw, json.loads(raw.decode("utf-8"))


def cmd_check(a):
    try:
        _, cat = load_json(a.catalog)
    except (OSError, ValueError) as e:
        print("check: cannot read %s: %s" % (a.catalog, e.__class__.__name__), file=sys.stderr)
        return 1
    errs = check_catalog(cat)
    for e in errs:
        print("check: " + e, file=sys.stderr)
    if errs:
        return 1
    print("ok: serial %d, %d app(s): %s" % (cat["serial"], len(cat["apps"]),
                                           ", ".join("%s (%s)" % (x["id"], x["kind"]) for x in cat["apps"])))
    beta = [x["id"] + " " + x["beta"]["version"] for x in cat["apps"] if "beta" in x]
    if cat.get("betaApps") or beta:
        print("ok: beta: %d beta-only app(s): %s; beta builds: %s" % (
            len(cat.get("betaApps") or []), ", ".join(x["id"] for x in cat.get("betaApps") or []) or "none", ", ".join(beta) or "none"))
    return 0


def openssl(*args, data=None):
    try:
        r = subprocess.run(["openssl", *args], input=data, capture_output=True)
    except FileNotFoundError:
        raise Bad("the openssl command is not installed")
    return r


def key_id_from_der(der):
    return hashlib.sha256(der).hexdigest()[:16]


def pub_der(path, private):
    args = ["pkey", "-in", path, "-pubout", "-outform", "DER"] if private else ["pkey", "-pubin", "-in", path, "-outform", "DER"]
    r = openssl(*args)
    if r.returncode != 0 or not r.stdout:
        raise Bad("%s is not a usable %s key file" % (os.path.basename(path), "private" if private else "public"))
    return r.stdout


def message(catalog_bytes):
    return (FORMAT + "\n").encode("ascii") + catalog_bytes


def set_serial(raw, serial):
    """Returns the catalog bytes with the top-level "serial" number replaced and every other byte unchanged."""
    text = raw.decode("utf-8")
    depth, i, n = 0, 0, len(text)
    found = None
    while i < n:
        c = text[i]
        if c == '"':
            j = i + 1
            while j < n and text[j] != '"':
                j += 2 if text[j] == "\\" else 1
            if depth == 1 and text[i + 1:j] == "serial":
                m = re.compile(r"\s*:\s*(-?\d+(?:\.\d+)?(?:[eE][-+]?\d+)?)").match(text, j + 1)
                if m:
                    found = (m.start(1), m.end(1))
                    break
            i = j + 1
            continue
        if c in "{[":
            depth += 1
        elif c in "}]":
            depth -= 1
        i += 1
    if found is None:
        raise Bad('the catalog has no top-level "serial" to rewrite')
    new = text[:found[0]] + str(serial) + text[found[1]:]
    old_doc, new_doc = json.loads(text), json.loads(new)
    old_doc["serial"] = serial
    if old_doc != new_doc:
        raise Bad("rewriting the serial changed something else; refusing")
    return new.encode("utf-8")


def cmd_attach(a):
    """Writes a catalog with each app's "package" block filled from build-apps.py's apps.json.
    --base-url is where the .tar.gz files are published; --builtin leaves url/size/sha256 out (the image carries the piece).
    --notes ID=LINE adds a What's new line to that app (repeat for more)."""
    raw, cat = load_json(a.catalog)
    pieces = {p["id"]: p for p in json.loads(open(a.apps, "rb").read())}
    notes = {}
    for item in a.notes or []:
        pid, _, line = item.partition("=")
        notes.setdefault(pid, []).append(line)
    for app in cat["apps"] + (cat.get("betaApps") or []):
        piece = pieces.get(app["id"])
        if piece is None or app["kind"] not in ("flatpak", "piece"):
            continue
        if app["kind"] == "piece" and a.builtin:
            # The image cannot carry a piece app's program: it is only offered from the online list, which has the download.
            continue
        block = {"version": piece["version"], "compat": piece["compat"], "testedWith": piece["testedWith"]}
        if a.needs:
            block["needsCouchbox"] = a.needs
        if not a.builtin:
            block.update(url=a.base_url.rstrip("/") + "/" + piece["file"], size=piece["size"], sha256=piece["sha256"])
        if notes.get(app["id"]):
            block["notes"] = notes[app["id"]]
        app["package"] = block
    if a.serial:
        cat["serial"] = a.serial
    errs = check_catalog(cat)
    if errs:
        raise Bad("the result does not pass check: " + errs[0])
    with open(a.out, "w") as f:
        json.dump(cat, f, indent=2)
        f.write("\n")
    print("attached: %s" % ", ".join("%s %s" % (x["id"], x["package"]["version"]) for x in cat["apps"] + (cat.get("betaApps") or []) if "package" in x))
    return 0


def cmd_sign(a):
    st = os.stat(a.key)
    if not stat.S_ISREG(st.st_mode):
        raise Bad("--key must be a file")
    if st.st_mode & 0o077:
        raise Bad("the key file is readable by group or others; chmod 600 it")
    raw, cat = load_json(a.catalog)
    if a.serial is not None:
        if isinstance(a.serial, bool) or not 1 <= a.serial <= 2**31 - 1:
            raise Bad("--serial must be an integer >= 1")
        raw = set_serial(raw, a.serial)
        cat = json.loads(raw.decode("utf-8"))
    errs = check_catalog(cat)
    if errs:
        raise Bad("the catalog does not pass check: " + errs[0])
    key_id = key_id_from_der(pub_der(a.key, private=True))
    with tempfile.TemporaryDirectory() as tmp:
        msg = os.path.join(tmp, "msg")
        with open(msg, "wb") as fh:
            fh.write(message(raw))
        r = openssl("dgst", "-sha256", "-sign", a.key, "-out", os.path.join(tmp, "sig"), msg)
        if r.returncode != 0:
            raise Bad("openssl could not sign (is it an ECDSA P-256 key?)")
        sig = open(os.path.join(tmp, "sig"), "rb").read()
    env = {"format": FORMAT, "keyId": key_id, "catalog": base64.b64encode(raw).decode(),
           "signature": base64.b64encode(sig).decode()}
    with open(a.out, "w") as fh:
        json.dump(env, fh, separators=(",", ":"))
    print("signed serial %d with key %s -> %s" % (cat["serial"], key_id, a.out))
    return 0


def verify_envelope(raw, keys_dir):
    """Returns (catalog_bytes, catalog_dict, key_id). Raises Bad."""
    if not 0 < len(raw) <= MAX_ENVELOPE:
        raise Bad("wrong size")
    try:
        env = json.loads(raw.decode("utf-8"))
    except ValueError:
        raise Bad("bad json")
    if not isinstance(env, dict) or env.get("format") != FORMAT:
        raise Bad("wrong format")
    key_id = env.get("keyId")
    if not isinstance(key_id, str) or not KEYID.match(key_id):
        raise Bad("bad keyId")
    try:
        cat_bytes = base64.b64decode(env["catalog"], validate=True)
        sig = base64.b64decode(env["signature"], validate=True)
    except (KeyError, TypeError, ValueError):
        raise Bad("bad base64")
    pem = os.path.join(keys_dir, key_id + ".pub.pem")
    if not os.path.isfile(pem):
        raise Bad("unknown key")
    if key_id_from_der(pub_der(pem, private=False)) != key_id:
        raise Bad("the key file name is not its key id")
    with tempfile.TemporaryDirectory() as tmp:
        msg, sigf = os.path.join(tmp, "msg"), os.path.join(tmp, "sig")
        open(msg, "wb").write(message(cat_bytes))
        open(sigf, "wb").write(sig)
        r = openssl("dgst", "-sha256", "-verify", pem, "-signature", sigf, msg)
    if r.returncode != 0:
        raise Bad("bad signature")
    try:
        cat = json.loads(cat_bytes.decode("utf-8"))
    except ValueError:
        raise Bad("catalog is not parseable")
    errs = check_catalog(cat)
    if errs:
        raise Bad("catalog: " + errs[0])
    return cat_bytes, cat, key_id


def cmd_verify(a):
    raw = open(a.file, "rb").read()
    _, cat, key_id = verify_envelope(raw, a.keys)
    if a.serial is not None and cat["serial"] != a.serial:
        raise Bad("serial is %d, expected %d" % (cat["serial"], a.serial))
    print("verified: key %s, serial %d" % (key_id, cat["serial"]))
    return 0


def cmd_pins(a):
    _, cat = load_json(a.catalog)
    errs = check_catalog(cat)
    if errs:
        raise Bad("the catalog does not pass check: " + errs[0])
    pins = []
    for app in cat["apps"]:
        if app["kind"] == "flatpak":
            c = app.get("cores")
            if c is not None:
                pins.append((app["id"], c["url"], c["size"], c["sha256"]))
            pk = app.get("package")
            if pk is not None and "url" in pk:
                pins.append((app["id"] + "/package", pk["url"], pk["size"], pk["sha256"]))
        elif app["kind"] == "piece":
            # A piece app has no flatpak and no system payloads: its pin is the package (the piece's own tarball).
            pk = app.get("package")
            if pk is not None and "url" in pk:
                pins.append((app["id"] + "/package", pk["url"], pk["size"], pk["sha256"]))
        else:
            for p in app["system"]["payloads"]:
                pins.append((app["id"] + "/" + p["arch"], p["url"], p["size"], p["sha256"]))
        # A beta build of an ordinary app is pinned like its stable package (0.6.66).
        bt = app.get("beta")
        if bt is not None and "url" in bt:
            pins.append((app["id"] + "/beta", bt["url"], bt["size"], bt["sha256"]))
    # Beta-only apps (0.6.66): their package is pinned too.
    for app in cat.get("betaApps") or []:
        pk = app.get("package")
        if pk is not None and "url" in pk:
            pins.append((app["id"] + "/beta-package", pk["url"], pk["size"], pk["sha256"]))
    bad = 0
    for name, url, size, sha in pins:
        h, n = hashlib.sha256(), 0
        req = urllib.request.Request(url, headers={"User-Agent": "Couchbox-StoreFeed-Tool/1"})
        try:
            with urllib.request.urlopen(req, timeout=60) as resp:
                while chunk := resp.read(1 << 20):
                    h.update(chunk)
                    n += len(chunk)
        except OSError as e:
            print("pins: %s: could not download (%s)" % (name, e.__class__.__name__), file=sys.stderr)
            bad += 1
            continue
        ok = n == size and h.hexdigest() == sha
        print("pins: %s: %s" % (name, "ok" if ok else "MISMATCH (size %d, sha256 %s)" % (n, h.hexdigest())))
        bad += 0 if ok else 1
    return 1 if bad else 0


def gh(*args):
    try:
        r = subprocess.run(["gh", *args], capture_output=True, text=True)
    except FileNotFoundError:
        raise Bad("the gh command is not installed")
    if r.returncode != 0:
        raise Bad("gh %s failed: %s" % (args[0] + " " + args[1], r.stderr.strip().splitlines()[-1] if r.stderr.strip() else "no message"))
    return r.stdout


def feed_serial(raw):
    env = json.loads(raw.decode("utf-8"))
    return json.loads(base64.b64decode(env["catalog"]).decode("utf-8"))["serial"]


def highest_existing(repo):
    out = gh("release", "list", "--repo", repo, "--limit", "1000", "--json", "tagName")
    nums = [int(m.group(1)) for r in json.loads(out or "[]") if (m := re.fullmatch(r"store-feed-(\d+)", r["tagName"]))]
    return max(nums, default=0)


def cmd_next_serial(a):
    serials = [highest_existing(a.repo)]
    for path in a.catalog or []:
        _, cat = load_json(path)
        n = cat.get("serial") if isinstance(cat, dict) else None
        if not isinstance(n, int) or isinstance(n, bool) or n < 1:
            raise Bad("%s has no valid serial" % path)
        serials.append(n)
    print(1 + max(serials))
    return 0


def cmd_publish(a):
    raw = open(a.file, "rb").read()
    serial = feed_serial(raw)
    highest = highest_existing(a.repo)
    if serial <= highest:
        raise Bad("serial %d is not higher than the highest existing store-feed release (%d); bump the serial" % (serial, highest))
    tag = "store-feed-%d" % serial
    sha = hashlib.sha256(raw).hexdigest()
    with tempfile.TemporaryDirectory() as tmp:
        asset = os.path.join(tmp, ASSET)
        shutil.copyfile(a.file, asset)
        cmd = ["release", "create", tag, asset, "--repo", a.repo, "--draft", "--prerelease", "--latest=false",
               "--title", "Store feed %d" % serial,
               "--notes", "Couchbox Store feed, serial %d. Not an OS image. sha256 %s" % (serial, sha)]
        if a.target:
            cmd += ["--target", a.target]
        gh(*cmd)
    info = json.loads(gh("release", "view", tag, "--repo", a.repo, "--json", "assets,isDraft"))
    asset_info = next((x for x in info["assets"] if x["name"] == ASSET), None)
    if asset_info is None:
        raise Bad("the asset is not on the draft release")
    digest = asset_info.get("digest")
    if digest != "sha256:" + sha:
        raise Bad("GitHub's digest for the asset (%s) is not the file's sha256" % digest)
    print("draft pre-release %s created; asset sha256 verified (%s). It is NOT public." % (tag, sha))
    return 0


def cmd_publish_live(a):
    if not a.i_have_marks_ok:
        raise Bad("refusing: pass --i-have-marks-ok only after Mark has said OK")
    raw = open(a.file, "rb").read()
    serial = feed_serial(raw)
    tag = "store-feed-%d" % serial
    info = json.loads(gh("release", "view", tag, "--repo", a.repo, "--json", "isDraft,isPrerelease"))
    if info["isDraft"]:
        gh("release", "edit", tag, "--repo", a.repo, "--draft=false", "--latest=false")
    url = "https://github.com/%s/releases/download/%s/%s" % (a.repo, tag, ASSET)
    req = urllib.request.Request(url, headers={"User-Agent": "Couchbox-StoreFeed-Tool/1"})
    try:
        with urllib.request.urlopen(req, timeout=60) as resp:
            body = resp.read(MAX_ENVELOPE + 1)
    except OSError as e:
        raise Bad("could not download the public file (%s)" % e.__class__.__name__)
    if hashlib.sha256(body).hexdigest() != hashlib.sha256(raw).hexdigest():
        raise Bad("the public file is not the file that was uploaded")
    _, cat, key_id = verify_envelope(body, a.keys)
    print("live: %s serial %d, key %s, sha256 and signature verified from the public URL" % (tag, cat["serial"], key_id))
    return 0


def main(argv=None):
    ap = argparse.ArgumentParser(description="Couchbox Store feed tool")
    sub = ap.add_subparsers(dest="cmd", required=True)
    p = sub.add_parser("check"); p.add_argument("catalog"); p.set_defaults(fn=cmd_check)
    p = sub.add_parser("attach"); p.add_argument("catalog"); p.add_argument("--apps", required=True); p.add_argument("--base-url", default="")
    p.add_argument("--builtin", action="store_true"); p.add_argument("--needs"); p.add_argument("--notes", action="append"); p.add_argument("--serial", type=int)
    p.add_argument("--out", required=True); p.set_defaults(fn=cmd_attach)
    p = sub.add_parser("sign"); p.add_argument("catalog"); p.add_argument("--key", required=True); p.add_argument("--out", required=True); p.add_argument("--serial", type=int); p.set_defaults(fn=cmd_sign)
    p = sub.add_parser("next-serial"); p.add_argument("--repo", required=True); p.add_argument("--catalog", action="append"); p.set_defaults(fn=cmd_next_serial)
    p = sub.add_parser("verify"); p.add_argument("file"); p.add_argument("--keys", required=True); p.add_argument("--serial", type=int); p.set_defaults(fn=cmd_verify)
    p = sub.add_parser("pins"); p.add_argument("catalog"); p.set_defaults(fn=cmd_pins)
    p = sub.add_parser("publish"); p.add_argument("file"); p.add_argument("--repo", required=True); p.add_argument("--target"); p.set_defaults(fn=cmd_publish)
    p = sub.add_parser("publish-live"); p.add_argument("file"); p.add_argument("--repo", required=True)
    p.add_argument("--keys", default="image/mkosi.extra/usr/lib/couchbox/store/keys")
    p.add_argument("--i-have-marks-ok", dest="i_have_marks_ok", action="store_true"); p.set_defaults(fn=cmd_publish_live)
    args = ap.parse_args(argv)
    try:
        return args.fn(args)
    except Bad as e:
        print("store-feed: " + str(e), file=sys.stderr)
        return 1


if __name__ == "__main__":
    sys.exit(main())
