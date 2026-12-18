#!/usr/bin/env python3
"""Builds the RecompLauncher program that the Couchbox Recomps app installs from the Store. Python 3 standard library only.

  build --work DIR --out DIR [--license FILE] [--base-url URL] [--write-src FILE]

RecompLauncher (GPL-3.0, https://github.com/elripalda/RecompLauncher) is a Tauri/WebKitGTK program. Its .deb needs the system's WebKitGTK and
GTK, which the lean Couchbox image does not have, so the pinned AppImage (which carries them) is used: it is downloaded, checked against the pinned
sha256, unpacked with its own --appimage-extract (nothing of the program runs), and repacked as one reproducible .tar.gz of plain files
(links followed; no docs, and no icon whose name Couchbox's helper would refuse). The result is named for the "emulators" block of src/Couchbox.Apps.Recomps/app.src.json
(kind payload: Couchbox's helper checks every file's sha256 and unpacks only those). Nothing is uploaded: publishing the .tar.gz is a separate, human-approved step.

The same upstream bytes and the same script give the same .tar.gz (sorted members, fixed times and owners, gzip without a time stamp).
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
import urllib.request
from pathlib import Path

UPSTREAM_TAG = "v0.95.0-beta.2"
UPSTREAM_VERSION = "0.95.0-beta.2"
APPIMAGE = "RecompLauncher_0.95.0-beta.2_amd64.AppImage"
APPIMAGE_URL = f"https://github.com/elripalda/RecompLauncher/releases/download/{UPSTREAM_TAG}/{APPIMAGE}"
APPIMAGE_SHA256 = "d3a2832cf75132ac261bbf1475aa666fb6fd0cff6ead5b6fd4601e43d33de4b6"
SOURCE_URL = f"https://github.com/elripalda/RecompLauncher/tree/{UPSTREAM_TAG}"
EMULATOR_ID = "recomp-launcher"
NAME = re.compile(r"^[A-Za-z0-9._/-]{1,200}$")
SKIP_PREFIXES = ("usr/share/doc/", "usr/share/man/")
SKIP_NAMES = (".DirIcon",)
DEFAULT_BASE_URL = "https://github.com/007darkmatter5/Couchbox/releases/download/recomps-1.0"


def sha256(path):
    h = hashlib.sha256()
    with open(path, "rb") as f:
        for block in iter(lambda: f.read(1 << 20), b""):
            h.update(block)
    return h.hexdigest()


def fetch(work):
    work.mkdir(parents=True, exist_ok=True)
    target = work / APPIMAGE
    if not target.is_file() or sha256(target) != APPIMAGE_SHA256:
        with urllib.request.urlopen(APPIMAGE_URL, timeout=120) as r, open(target, "wb") as f:
            shutil.copyfileobj(r, f)
    if sha256(target) != APPIMAGE_SHA256:
        raise SystemExit("the downloaded AppImage is not the pinned one")
    target.chmod(0o755)
    return target


def extract(appimage, work):
    # --appimage-extract only unpacks the SquashFS (it does not run RecompLauncher). It writes squashfs-root in the current folder.
    box = work / "unpacked"
    if box.exists():
        shutil.rmtree(box)
    box.mkdir()
    subprocess.run([str(appimage), "--appimage-extract"], cwd=box, check=True, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
    return box / "squashfs-root"


def collect(root):
    """(relative name, real file path, executable) for every file kept, sorted by name. Links to files become plain files."""
    out = []
    for dirpath, dirnames, filenames in os.walk(root):
        dirnames.sort()
        for name in sorted(filenames):
            full = Path(dirpath) / name
            rel = full.relative_to(root).as_posix()
            if rel in SKIP_NAMES or rel.startswith(SKIP_PREFIXES) or (rel.startswith("usr/share/icons/") and not NAME.match(rel)):
                continue
            real = full.resolve()
            if not real.is_file() or root.resolve() not in real.parents:
                if full.is_symlink():
                    continue  # a link that goes nowhere or outside: not part of the program
                continue
            if not NAME.match(rel):
                raise SystemExit("a file name Couchbox's helper would refuse: " + rel)
            out.append((rel, real, os.access(real, os.X_OK)))
    return sorted(out)


def notice(license_text):
    return (
        "RecompLauncher " + UPSTREAM_VERSION + " (beta), GPL-3.0.\n"
        "Source code: " + SOURCE_URL + "\n"
        "This is the unmodified upstream AppImage's contents, repacked by Couchbox so the Store can install it.\n"
        "No game files are included. Every recomp needs its own game files from you.\n\n"
        "----- LICENSE -----\n" + license_text
    )


def pack(files, extra, out_path):
    raw = io.BytesIO()
    with tarfile.open(fileobj=raw, mode="w", format=tarfile.USTAR_FORMAT) as tar:
        for rel, data, executable in sorted(extra + [(r, p.read_bytes(), x) for r, p, x in files], key=lambda t: t[0]):
            info = tarfile.TarInfo(rel)
            info.size = len(data)
            info.mtime = 0
            info.mode = 0o755 if executable else 0o644
            info.uid = info.gid = 0
            info.uname = info.gname = ""
            tar.addfile(info, io.BytesIO(data))
    with open(out_path, "wb") as f:
        with gzip.GzipFile(filename="", mode="wb", fileobj=f, mtime=0, compresslevel=9) as gz:
            gz.write(raw.getvalue())


def build(a):
    work, out = Path(a.work).resolve(), Path(a.out).resolve()
    out.mkdir(parents=True, exist_ok=True)
    root = extract(fetch(work), work)
    files = collect(root)
    license_text = Path(a.license).read_text() if a.license else "See " + SOURCE_URL + "/LICENSE\n"
    extra = [("COUCHBOX-NOTICE.txt", notice(license_text).encode(), False)]
    name = f"{EMULATOR_ID}-{UPSTREAM_VERSION}-x86_64.tar.gz"
    path = out / name
    pack(files, extra, path)
    listing = [{"name": rel, "sha256": sha256(real), **({"executable": True} if x else {})} for rel, real, x in files]
    listing.append({"name": "COUCHBOX-NOTICE.txt", "sha256": hashlib.sha256(extra[0][1]).hexdigest()})
    listing.sort(key=lambda f: f["name"])
    unpacked = sum(real.stat().st_size for _, real, _ in files)
    block = {
        "id": EMULATOR_ID,
        "kind": "payload",
        "name": "RecompLauncher " + UPSTREAM_VERSION,
        "needBytes": max(unpacked * 3, 1_000_000_000),
        "payloads": [{
            "arch": "x86_64",
            "url": a.base_url.rstrip("/") + "/" + name,
            "size": path.stat().st_size,
            "sha256": sha256(path),
            "files": listing,
        }],
    }
    (out / "emulator-block.json").write_text(json.dumps(block, indent=2, sort_keys=True) + "\n")
    if a.write_src:
        src_path = Path(a.write_src)
        src = json.loads(src_path.read_text())
        src["emulators"] = [block]
        src_path.write_text(json.dumps(src, indent=2) + "\n")
    print(f"{name} {path.stat().st_size} {block['payloads'][0]['sha256']} files={len(listing)} unpacked={unpacked}")


def main():
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    sub = ap.add_subparsers(dest="command", required=True)
    b = sub.add_parser("build")
    b.add_argument("--work", required=True, help="an empty folder for the download and the unpacked files")
    b.add_argument("--out", required=True)
    b.add_argument("--license")
    b.add_argument("--base-url", default=DEFAULT_BASE_URL)
    b.add_argument("--write-src", help="put the emulators block into this app.src.json")
    a = ap.parse_args()
    if a.command == "build":
        build(a)


if __name__ == "__main__":
    main()
