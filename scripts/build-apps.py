#!/usr/bin/env python3
"""Builds the Couchbox app pieces (Retro Games, Plex Player) and their signed-list entries. Python 3 standard library + dotnet.

  stage   --out DIR                 build each app and write DIR/ID/ (the app's .dll and app.json); the image no longer carries these
  package --out DIR                 the same, then DIR/couchbox-app-ID-VERSION.tar.gz for each app and DIR/apps.json
                                    (id, version, compat, testedWith, size, sha256 of each package), for the Store list
  list    --out DIR                 print what would be built (id, version) without building

An app whose app.src.json has a "payload" (VoxelVale: one 76 MB Godot program that is far too big for git) gets that file put into its piece
from outside the repo. Where it comes from: --payload ID=PATH, else the environment variable the payload names ("env"). The file must match the
size and sha256 pinned in app.src.json, or the build stops. With neither given the app is skipped (so CI, which does not have the file, still
builds every other piece); --require-payloads makes that an error, which is what the release build uses.

Reproducible: the same sources and the same dotnet SDK give the same bytes (deterministic compile, sorted tar,
fixed times and owners, gzip without a time stamp). src/Couchbox.Apps.*/app.src.json is where an app's version lives.
"""
import argparse
import gzip
import hashlib
import io
import json
import os
import re
import shutil
import subprocess
import sys
import tarfile
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
APPS = sorted(p.parent for p in (ROOT / "src").glob("Couchbox.Apps.*/app.src.json"))
ID = re.compile(r"^[a-z0-9][a-z0-9-]{0,30}$")
VERSION = re.compile(r"^[0-9]+\.[0-9]+(\.[0-9]+)?$")


def image_version():
    for line in (ROOT / "image" / "mkosi.conf").read_text().splitlines():
        if line.startswith("ImageVersion="):
            return line.split("=", 1)[1].strip()
    raise SystemExit("no ImageVersion in image/mkosi.conf")


def sha256(path):
    h = hashlib.sha256()
    with open(path, "rb") as f:
        for block in iter(lambda: f.read(1 << 20), b""):
            h.update(block)
    return h.hexdigest()


def read_source(proj):
    src = json.loads((proj / "app.src.json").read_text())
    for key in ("id", "name", "version", "compat", "assembly", "module", "routes"):
        if key not in src:
            raise SystemExit(f"{proj.name}/app.src.json: missing {key}")
    if not ID.match(src["id"]) or not VERSION.match(src["version"]) or not isinstance(src["compat"], int) or src["compat"] < 1:
        raise SystemExit(f"{proj.name}/app.src.json: bad id, version or compat")
    return src


def payload_file(src, given, unpinned):
    """The payload file for this app, checked against its pin; None when not given. Stops the build on a wrong file."""
    spec = src.get("payload")
    if spec is None:
        return None
    for key in ("name", "size", "sha256", "env"):
        if key not in spec:
            raise SystemExit(f"{src['id']}: payload needs {key}")
    if not re.match(r"^[A-Za-z0-9._-]{1,100}$", spec["name"]) or spec["name"] in ("app.json", src["assembly"]) or not re.match(r"^[0-9a-f]{64}$", spec["sha256"]):
        raise SystemExit(f"{src['id']}: bad payload name or sha256")
    where = given.get(src["id"]) or os.environ.get(spec["env"])
    if not where:
        return None
    path = Path(where)
    if not path.is_file():
        raise SystemExit(f"{src['id']}: payload {path} is not a file")
    if not unpinned and (path.stat().st_size != spec["size"] or sha256(path) != spec["sha256"]):
        raise SystemExit(f"{src['id']}: payload {path} does not match the size and sha256 pinned in app.src.json")
    # Extra files that must sit next to the program (Emberhold's libsigterm .so): looked up in the same folder as the program, each pinned.
    for extra in spec.get("extras", []):
        for key in ("name", "size", "sha256"):
            if key not in extra:
                raise SystemExit(f"{src['id']}: payload extra needs {key}")
        if not re.match(r"^[A-Za-z0-9._-]{1,100}$", extra["name"]) or extra["name"] in ("app.json", src["assembly"], spec["name"]) or not re.match(r"^[0-9a-f]{64}$", extra["sha256"]):
            raise SystemExit(f"{src['id']}: bad payload extra name or sha256")
        epath = path.parent / extra["name"]
        if not epath.is_file():
            raise SystemExit(f"{src['id']}: payload extra {epath} is not a file")
        if not unpinned and (epath.stat().st_size != extra["size"] or sha256(epath) != extra["sha256"]):
            raise SystemExit(f"{src['id']}: payload extra {epath} does not match the size and sha256 pinned in app.src.json")
    return path


def build(proj):
    cmd = ["dotnet", "build", str(proj), "-c", "Release", "-p:ContinuousIntegrationBuild=true", "-p:Deterministic=true",
           "-p:DebugType=none", "-p:DebugSymbols=false", f"-p:PathMap={ROOT}=/src",
           # CI hands the image version to MSBuild through the VERSION environment variable; say it here so a build anywhere
           # gives the same assemblies (the app's reference to Couchbox then names this image's version).
           f"-p:Version={image_version()}", "--nologo", "-v", "q", "-clp:ErrorsOnly"]
    subprocess.run(cmd, check=True, stdout=sys.stderr)


def stage_one(proj, out, tested_with, given=None, unpinned=False, require=False):
    src = read_source(proj)
    payload = payload_file(src, given or {}, unpinned)
    if src.get("payload") and payload is None:
        if require:
            raise SystemExit(f"{src['id']}: its payload is needed (--payload {src['id']}=PATH or ${src['payload']['env']})")
        print(f"skipping {src['id']}: no payload given", file=sys.stderr)
        return None
    build(proj)
    dll = proj / "bin" / "Release" / "net10.0" / src["assembly"]
    if not dll.is_file():
        raise SystemExit(f"{dll} was not built")
    dest = out / src["id"]
    if dest.exists():
        shutil.rmtree(dest)
    dest.mkdir(parents=True)
    shutil.copyfile(dll, dest / src["assembly"])
    manifest = {
        "format": 1,
        "id": src["id"],
        "name": src["name"],
        "version": src["version"],
        "compat": src["compat"],
        "testedWith": tested_with,
        "assembly": src["assembly"],
        "module": src["module"],
        "routes": src["routes"],
        "files": [{"name": src["assembly"], "sha256": sha256(dest / src["assembly"])}],
    }
    if payload is not None:
        name = src["payload"]["name"]
        shutil.copyfile(payload, dest / name)
        manifest["files"].append({"name": name, "sha256": sha256(dest / name)})
        for extra in src["payload"].get("extras", []):
            shutil.copyfile(payload.parent / extra["name"], dest / extra["name"])
            manifest["files"].append({"name": extra["name"], "sha256": sha256(dest / extra["name"])})
    if src.get("webRoutes"):
        manifest["webRoutes"] = src["webRoutes"]
    # Programs the piece needs installed besides itself (a standalone emulator): the helper installs them with the piece (see AppEmulator).
    if src.get("emulators"):
        manifest["emulators"] = src["emulators"]
    (dest / "app.json").write_text(json.dumps(manifest, indent=2, sort_keys=True) + "\n")
    return manifest, dest


def make_package(manifest, stage_dir, out):
    name = f"couchbox-app-{manifest['id']}-{manifest['version']}.tar.gz"
    path = out / name
    raw = io.BytesIO()
    with tarfile.open(fileobj=raw, mode="w", format=tarfile.USTAR_FORMAT) as tar:
        for member in sorted(p.name for p in stage_dir.iterdir()):
            info = tarfile.TarInfo(member)
            data = (stage_dir / member).read_bytes()
            info.size = len(data)
            info.mtime = 0
            info.mode = 0o644
            info.uid = info.gid = 0
            info.uname = info.gname = ""
            tar.addfile(info, io.BytesIO(data))
    with open(path, "wb") as f:
        with gzip.GzipFile(filename="", mode="wb", fileobj=f, mtime=0, compresslevel=9) as gz:
            gz.write(raw.getvalue())
    return {
        "id": manifest["id"],
        "version": manifest["version"],
        "compat": manifest["compat"],
        "testedWith": manifest["testedWith"],
        "file": name,
        "size": path.stat().st_size,
        "sha256": sha256(path),
    }


def main():
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("command", choices=["stage", "package", "list"])
    ap.add_argument("--out", required=True)
    ap.add_argument("--payload", action="append", default=[], metavar="ID=PATH", help="the file for an app that has a payload")
    ap.add_argument("--require-payloads", action="store_true", help="stop when an app's payload is not given instead of skipping the app")
    ap.add_argument("--unpinned-payloads", action="store_true", help="tests only: do not compare a payload with its pinned size and sha256")
    args = ap.parse_args()
    given = dict(item.split("=", 1) for item in args.payload if "=" in item)
    out = Path(args.out).resolve()
    if args.command == "list":
        for proj in APPS:
            s = read_source(proj)
            print(s["id"], s["version"])
        return
    out.mkdir(parents=True, exist_ok=True)
    tested = image_version()
    summary = []
    for proj in APPS:
        staged = stage_one(proj, out, tested, given, args.unpinned_payloads, args.require_payloads)
        if staged is None:
            continue
        manifest, stage_dir = staged
        if args.command == "package":
            summary.append(make_package(manifest, stage_dir, out))
    if args.command == "package":
        (out / "apps.json").write_text(json.dumps(summary, indent=2, sort_keys=True) + "\n")
        for s in summary:
            print(f"{s['file']} {s['size']} {s['sha256']}")


if __name__ == "__main__":
    main()
