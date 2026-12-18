#!/usr/bin/env python3
"""Builds the Couchbox app pieces (Retro Games, Plex Player) and their signed-list entries. Python 3 standard library + dotnet.

  stage   --out DIR                 build each app and write DIR/ID/ (the app's .dll and app.json); the image no longer carries these
  package --out DIR                 the same, then DIR/couchbox-app-ID-VERSION.tar.gz for each app and DIR/apps.json
                                    (id, version, compat, testedWith, size, sha256 of each package), for the Store list
  list    --out DIR                 print what would be built (id, version) without building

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


def build(proj):
    cmd = ["dotnet", "build", str(proj), "-c", "Release", "-p:ContinuousIntegrationBuild=true", "-p:Deterministic=true",
           "-p:DebugType=none", "-p:DebugSymbols=false", f"-p:PathMap={ROOT}=/src",
           # CI hands the image version to MSBuild through the VERSION environment variable; say it here so a build anywhere
           # gives the same assemblies (the app's reference to Couchbox then names this image's version).
           f"-p:Version={image_version()}", "--nologo", "-v", "q", "-clp:ErrorsOnly"]
    subprocess.run(cmd, check=True, stdout=sys.stderr)


def stage_one(proj, out, tested_with):
    src = read_source(proj)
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
    args = ap.parse_args()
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
        manifest, stage_dir = stage_one(proj, out, tested)
        if args.command == "package":
            summary.append(make_package(manifest, stage_dir, out))
    if args.command == "package":
        (out / "apps.json").write_text(json.dumps(summary, indent=2, sort_keys=True) + "\n")
        for s in summary:
            print(f"{s['file']} {s['size']} {s['sha256']}")


if __name__ == "__main__":
    main()
