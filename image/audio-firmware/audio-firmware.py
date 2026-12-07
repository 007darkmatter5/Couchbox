#!/usr/bin/env python3
"""Couchbox sound firmware: work out, install-check and verify what a PC image needs.

Standard library only (Python 3.10+). It never needs kmod or modinfo on the host: it reads the
.modinfo section of the kernel modules in the image root itself.

  plan   --root ROOT --profiles FILE [--contents FILE ...] [--offline] [--json FILE]
         Which kernel modules drive the audio PCI IDs of every board profile, which firmware files
         they (and the profile) need, and which Debian packages own those files.
  verify --root ROOT --profiles FILE
         After the packages are installed: every needed file really exists in ROOT (symlinks are
         followed inside ROOT), is not empty, and every generic package is installed.

Where a file name comes from ("source" in the plan):
  modinfo   a MODULE_FIRMWARE() tag of a matched module or of a module it depends on
  sof-rule  SOF platform modules declare nothing; they only carry the plain strings
            "intel/sof-ipc4/<plat>" and "sof-<plat>.ri", which are joined to
            intel/sof-ipc4/<plat>/sof-<plat>.ri
  require   the board profile names it (the topology is declared by no module at all)

Exit status: 0 good, 1 a profile need could not be met, 2 usage error.
"""
from __future__ import annotations

import argparse
import fnmatch
import gzip
import hashlib
import json
import lzma
import os
import re
import shutil
import struct
import subprocess
import sys
import time
import urllib.request

FORMAT = "couchbox-audio-profiles/1"
FW_PREFIXES = ("usr/lib/firmware/", "lib/firmware/")
# Where audio drivers live in a kernel tree. Dependencies are looked up in the whole tree by name.
AUDIO_DIRS = ("kernel/sound", "kernel/drivers/soundwire")
DEFAULT_MIRROR = "http://deb.debian.org/debian"
SOF_DIR_RE = re.compile(rb"(?<![\x20-\x7e])intel/sof-ipc4/([A-Za-z0-9_-]+)\x00")
SOF_FILE_RE = re.compile(rb"(?<![\x20-\x7e])sof-([A-Za-z0-9_-]+)\.ri\x00")


class Fail(Exception):
    """A profile need cannot be met. The message is printed as is."""


# ---------------------------------------------------------------- profiles

def load_profiles(path):
    try:
        with open(path, encoding="utf-8") as fh:
            data = json.load(fh)
    except (OSError, ValueError) as err:
        raise Fail(f"cannot read profiles {path}: {err}")
    if data.get("format") != FORMAT:
        raise Fail(f"{path}: format must be {FORMAT!r}, got {data.get('format')!r}")
    profiles = data.get("profiles")
    generic = data.get("generic")
    if not isinstance(profiles, list) or not isinstance(generic, list):
        raise Fail(f"{path}: needs a 'profiles' list and a 'generic' list")
    for p in profiles:
        if not p.get("id") or not p.get("pci"):
            raise Fail(f"{path}: every profile needs an id and a pci list")
        for pid in p["pci"]:
            if not re.fullmatch(r"[0-9a-fA-F]{4}:[0-9a-fA-F]{4}", pid):
                raise Fail(f"{path}: profile {p['id']}: bad PCI id {pid!r} (want vvvv:dddd)")
    for g in generic:
        if not g.get("id") or not g.get("packages"):
            raise Fail(f"{path}: every generic family needs an id and packages")
    return data


def norm_fw(name):
    """A firmware name relative to the firmware directory: no leading slash, no usr/lib/firmware."""
    name = name.strip().lstrip("/")
    for pre in FW_PREFIXES:
        if name.startswith(pre):
            name = name[len(pre):]
    return name


# ---------------------------------------------------------------- kernel modules

def mod_name(filename):
    base = re.sub(r"\.ko(\.(xz|zst|gz))?$", "", os.path.basename(filename))
    return base.replace("-", "_")


def read_module_bytes(path):
    if path.endswith(".ko"):
        with open(path, "rb") as fh:
            return fh.read()
    if path.endswith(".ko.xz"):
        with lzma.open(path, "rb") as fh:
            return fh.read()
    if path.endswith(".ko.gz"):
        with gzip.open(path, "rb") as fh:
            return fh.read()
    if path.endswith(".ko.zst"):
        zstd = shutil.which("zstd")
        if not zstd:
            raise Fail(f"{path} is zstd-compressed but the zstd program is not installed on this machine")
        res = subprocess.run([zstd, "-dc", "--", path], capture_output=True)
        if res.returncode != 0:
            raise Fail(f"zstd could not read {path}: {res.stderr.decode(errors='replace').strip()}")
        return res.stdout
    raise Fail(f"unknown module file type: {path}")


def elf_section(data, wanted):
    """Bytes of the named section of a little-endian ELF64 file, or None."""
    if data[:4] != b"\x7fELF" or len(data) < 64 or data[4] != 2 or data[5] != 1:
        raise Fail("not a little-endian 64-bit ELF module")
    shoff, = struct.unpack_from("<Q", data, 0x28)
    shentsize, shnum, shstrndx = struct.unpack_from("<HHH", data, 0x3A)
    if shoff == 0 or shnum == 0:
        return None
    heads = []
    for i in range(shnum):
        off = shoff + i * shentsize
        name, _type, _flags, _addr, offset, size = struct.unpack_from("<IIQQQQ", data, off)
        heads.append((name, offset, size))
    stroff, strsize = heads[shstrndx][1], heads[shstrndx][2]
    strtab = data[stroff:stroff + strsize]
    for name, offset, size in heads:
        end = strtab.find(b"\x00", name)
        if strtab[name:end] == wanted.encode():
            return data[offset:offset + size]
    return None


class Module:
    def __init__(self, path):
        self.path = path
        self.name = mod_name(path)
        self.data = read_module_bytes(path)
        sec = elf_section(self.data, ".modinfo") or b""
        self.info = {}
        for item in sec.split(b"\x00"):
            if b"=" not in item:
                continue
            key, _, val = item.decode("utf-8", "replace").partition("=")
            self.info.setdefault(key, []).append(val)
        self.aliases = self.info.get("alias", [])
        self.firmware = [norm_fw(f) for f in self.info.get("firmware", [])]
        deps = []
        for d in self.info.get("depends", []):
            deps += [x.strip().replace("-", "_") for x in d.split(",") if x.strip()]
        self.depends = deps

    def sof_files(self):
        """(platform, path) pairs from the plain SOF strings of this module."""
        dirs = {m.decode() for m in SOF_DIR_RE.findall(self.data)}
        files = {m.decode() for m in SOF_FILE_RE.findall(self.data)}
        return [(p, f"intel/sof-ipc4/{p}/sof-{p}.ri") for p in sorted(dirs & files)]


class KernelTree:
    """The modules under ROOT/usr/lib/modules/*/. Audio modules are parsed; others only by name."""

    def __init__(self, root):
        self.root = root
        self.by_name = {}
        self.audio = {}
        self._cache = {}
        base = os.path.join(root, "usr", "lib", "modules")
        if not os.path.isdir(base):
            raise Fail(f"no kernel modules in {root}: {base} does not exist")
        for ver in sorted(os.listdir(base)):
            top = os.path.join(base, ver)
            if not os.path.isdir(os.path.join(top, "kernel")):
                continue
            for dirpath, _dirs, files in os.walk(top):
                for f in files:
                    if re.search(r"\.ko(\.(xz|zst|gz))?$", f):
                        self.by_name.setdefault(mod_name(f), os.path.join(dirpath, f))
            for sub in AUDIO_DIRS:
                for dirpath, _dirs, files in os.walk(os.path.join(top, sub)):
                    for f in files:
                        if re.search(r"\.ko(\.(xz|zst|gz))?$", f):
                            self.audio.setdefault(mod_name(f), os.path.join(dirpath, f))
        if not self.audio:
            raise Fail(f"no sound modules found under {base}/*/kernel/sound")

    def module(self, name):
        if name not in self._cache:
            path = self.by_name.get(name) or self.audio.get(name)
            self._cache[name] = Module(path) if path else None
        return self._cache[name]

    def audio_modules(self):
        return [self.module(n) for n in sorted(self.audio)]

    def closure(self, names):
        seen, todo = [], list(names)
        while todo:
            n = todo.pop(0)
            if n in seen:
                continue
            m = self.module(n)
            if m is None:
                continue
            seen.append(n)
            todo += m.depends
        return seen

    def match_pci(self, pci_id, classes, specific_only=False):
        """Audio modules whose PCI alias table has this vendor:device (any listed class).
        specific_only: skip class-wide aliases such as pci:v00008086d*...bc04sc03 (the generic HDA match)."""
        ven, dev = (x.lower() for x in pci_id.split(":"))
        found = []
        for m in self.audio_modules():
            hit = False
            for alias in m.aliases:
                if not alias.startswith("pci:"):
                    continue
                if specific_only and not alias.lower().startswith(f"pci:v0000{ven}d0000{dev}"):
                    continue
                for cls in classes:
                    probe = f"pci:v0000{ven}d0000{dev}sv00000000sd00000000bc{cls[:2]}sc{cls[2:4]}i00"
                    if fnmatch.fnmatchcase(probe, alias.lower()):
                        hit = True
                        break
                if hit:
                    break
            if hit:
                found.append(m.name)
        return found


# ---------------------------------------------------------------- reading files inside ROOT

def resolve_in_root(root, rel):
    """Follow symlinks inside ROOT (absolute links are relative to ROOT, '..' stops at ROOT).
    Returns the real host path, or None if the path is missing or a link dangles or loops."""
    root = os.path.abspath(root)
    parts = [p for p in rel.split("/") if p]
    cur = []  # components below root
    budget = 64
    while parts:
        part = parts.pop(0)
        if part == ".":
            continue
        if part == "..":
            if cur:
                cur.pop()
            continue
        host = os.path.join(root, *cur, part)
        if os.path.islink(host):
            budget -= 1
            if budget < 0:
                return None
            target = os.readlink(host)
            if target.startswith("/"):
                cur = []
            parts = [p for p in target.split("/") if p] + parts
            continue
        if not os.path.lexists(host):
            return None
        cur.append(part)
    return os.path.join(root, *cur)


def file_state(root, rel):
    """('ok', real, size) / ('missing', ...) / ('empty', ...) for a firmware path under /usr/lib/firmware."""
    real = resolve_in_root(root, "usr/lib/firmware/" + rel)
    if real is None:
        return "missing", None, 0
    if not os.path.isfile(real):
        return "missing", real, 0
    size = os.path.getsize(real)
    return ("ok" if size > 0 else "empty"), real, size


def installed_packages(root):
    status = os.path.join(root, "var", "lib", "dpkg", "status")
    got = set()
    try:
        with open(status, encoding="utf-8", errors="replace") as fh:
            text = fh.read()
    except OSError:
        return got
    for block in text.split("\n\n"):
        name = state = None
        for line in block.splitlines():
            if line.startswith("Package: "):
                name = line[9:].strip()
            elif line.startswith("Status: "):
                state = line[8:].strip()
        if name and state and state.endswith(" installed") and "not-installed" not in state:
            got.add(name)
    return got


# ---------------------------------------------------------------- derive what a profile needs

def sof_platforms_needed(profile):
    plats = list(profile.get("sof_platforms") or [])
    for r in profile.get("require", []):
        m = re.match(r"intel/sof-ipc4/([^/]+)/", norm_fw(r))
        if m:
            plats.append(m.group(1))
    return set(plats)


def derive(tree, profile):
    """-> (matched module names, [file dicts]). A file dict has path, sources, needed."""
    classes = profile.get("pci_class") or ["0403", "0401"]
    matched = []
    for pci in profile["pci"]:
        mods = tree.match_pci(pci, classes)
        if not mods:
            raise Fail(f"profile {profile['id']}: PCI ID {pci} matches no sound module in this kernel "
                       f"(looked in {', '.join(AUDIO_DIRS)})")
        if not tree.match_pci(pci, classes, specific_only=True) and not profile.get("allow_class_only"):
            raise Fail(f"profile {profile['id']}: PCI ID {pci} is only matched by class-wide aliases "
                       f"({', '.join(mods)}), never by its own ID: a typo in the ID? "
                       f"(set \"allow_class_only\": true in the profile if that is really intended)")
        for m in mods:
            if m not in matched:
                matched.append(m)
    closure = tree.closure(matched)
    files = {}

    def add(path, source, needed):
        e = files.setdefault(path, {"path": path, "sources": [], "needed": False})
        if source not in e["sources"]:
            e["sources"].append(source)
        e["needed"] = e["needed"] or needed

    for name in closure:
        for fw in tree.module(name).firmware:
            add(fw, f"modinfo:{name}", True)
    plats = sof_platforms_needed(profile)
    for name in closure:
        for plat, path in tree.module(name).sof_files():
            add(path, f"sof-rule:{name}", (not plats) or plat in plats)
    for r in profile.get("require", []):
        add(norm_fw(r), "require", True)
    return matched, [files[k] for k in sorted(files)]


# ---------------------------------------------------------------- Debian Contents

class Contents:
    """firmware path -> packages, from Debian Contents indexes (only firmware lines are kept)."""

    def __init__(self):
        self.map = {}
        self.sources = []

    def load_stream(self, fh, label):
        n = 0
        for raw in fh:
            line = raw.decode("utf-8", "replace").rstrip("\n")
            if not line.startswith(FW_PREFIXES):
                continue
            path, _, pkgs = line.rpartition(" ")
            path = path.strip()
            if not pkgs or not path:
                continue
            rel = norm_fw(path)
            for entry in pkgs.split(","):
                pkg = entry.rsplit("/", 1)[-1]
                if pkg and pkg not in self.map.setdefault(rel, []):
                    self.map[rel].append(pkg)
            n += 1
        self.sources.append(f"{label} ({n} firmware paths)")

    def load_file(self, path):
        opener = gzip.open if path.endswith(".gz") else open
        with opener(path, "rb") as fh:
            self.load_stream(fh, os.path.basename(path))

    def lookup(self, rel, hints):
        """-> (packages, how). Exact path first; else the owner of a parent path (a directory symlink)."""
        pkgs = self.map.get(rel)
        how = "contents"
        if not pkgs:
            parts = rel.split("/")
            for i in range(len(parts) - 1, 0, -1):
                pkgs = self.map.get("/".join(parts[:i]))
                if pkgs:
                    how = "contents-prefix:" + "/".join(parts[:i])
                    break
        if not pkgs:
            return [], None
        pick = [p for p in pkgs if p in hints] or sorted(pkgs)[:1]
        return pick, how


def download(url, tries=4, timeout=90):
    last = None
    for attempt in range(1, tries + 1):
        try:
            req = urllib.request.Request(url, headers={"User-Agent": "couchbox-image-build"})
            with urllib.request.urlopen(req, timeout=timeout) as resp:
                return resp.read()
        except Exception as err:  # network, HTTP, timeout: all the same to us
            last = err
            print(f"  download {url}: attempt {attempt}/{tries} failed: {err}", file=sys.stderr)
            if attempt < tries:
                time.sleep(min(5 * attempt, 20))
    raise Fail(f"could not download {url}: {last}")


def fetch_contents(contents, mirror, release, arch, components):
    import io
    wanted = [(c, a) for c in components for a in ("all", arch)]
    for comp, a in wanted:
        url = f"{mirror.rstrip('/')}/dists/{release}/{comp}/Contents-{a}.gz"
        blob = download(url)
        with gzip.open(io.BytesIO(blob), "rb") as fh:
            contents.load_stream(fh, url)


def deb_arch(architecture):
    return {"x86-64": "amd64", "x86_64": "amd64", "arm64": "arm64", "aarch64": "arm64"}.get(architecture, architecture)


# ---------------------------------------------------------------- plan

def cmd_plan(args):
    data = load_profiles(args.profiles)
    tree = KernelTree(args.root)
    warnings = []
    contents = Contents()
    state = "none"
    if args.contents:
        for c in args.contents:
            contents.load_file(c)
        state = "files"
    elif not args.offline:
        arch = deb_arch(args.arch)
        try:
            fetch_contents(contents, args.mirror, args.release, arch, args.components.split(","))
            state = "downloaded"
        except Fail as err:
            warnings.append(f"{err}; falling back to the profile package hints and the generic families")
            print(f"WARNING: {warnings[-1]}", file=sys.stderr)
            contents = Contents()
            state = "unavailable"
    else:
        state = "offline"
    have_contents = state in ("files", "downloaded")

    packages = set()
    out_profiles = []
    problems = []
    for prof in data["profiles"]:
        hints = list(prof.get("packages", []))
        packages.update(hints)
        matched, files = derive(tree, prof)
        for f in files:
            state_, real, size = file_state(args.root, f["path"])
            f["in_root"] = state_ == "ok"
            pkgs, how = contents.lookup(f["path"], hints) if have_contents else ([], None)
            f["package"] = pkgs[0] if pkgs else None
            f["owner_from"] = how
            if f["package"] is None and not f["in_root"] and f["needed"]:
                if have_contents:
                    problems.append(f"profile {prof['id']}: {f['path']} ({', '.join(f['sources'])}) has no owning "
                                    f"Debian package in the Contents index and is not in the image")
                else:
                    f["owner_from"] = "unchecked (no Contents index): relying on package hints and verify"
            if f["needed"] and f["package"] and not f["in_root"]:
                packages.add(f["package"])
        out_profiles.append({"id": prof["id"], "name": prof.get("name", ""), "pci": prof["pci"],
                             "modules": matched, "packages": hints, "files": files})
    generic = []
    for g in data["generic"]:
        packages.update(g["packages"])
        generic.append({"id": g["id"], "packages": list(g["packages"])})

    plan = {"format": "couchbox-audio-plan/1", "contents": state, "contents_sources": contents.sources,
            "profiles": out_profiles, "generic": generic, "packages": sorted(packages), "warnings": warnings}

    print(f"Sound firmware plan (Contents index: {state})")
    for p in out_profiles:
        print(f"\nprofile {p['id']}: {p['name']}")
        print(f"  PCI IDs: {', '.join(p['pci'])}")
        print(f"  kernel modules: {', '.join(p['modules'])}")
        for f in p["files"]:
            tag = "needed" if f["needed"] else "optional"
            owner = f["package"] or "-"
            extra = f" via {f['owner_from']}" if f["owner_from"] and f["owner_from"] != "contents" else ""
            here = " [already in image]" if f["in_root"] else ""
            print(f"  {tag:8} {f['path']}\n           from {', '.join(f['sources'])}; package {owner}{extra}{here}")
    print("\ngeneric families (every x86-64 PC image):")
    for g in generic:
        print(f"  {g['id']}: {', '.join(g['packages'])}")
    print("\npackages to install: " + " ".join(plan["packages"]))
    if args.json:
        with open(args.json, "w", encoding="utf-8") as fh:
            json.dump(plan, fh, indent=2)
            fh.write("\n")
    if problems:
        raise Fail("\n".join(problems))
    return 0


# ---------------------------------------------------------------- verify

def cmd_verify(args):
    data = load_profiles(args.profiles)
    tree = KernelTree(args.root)
    installed = installed_packages(args.root)
    errors = []
    warnings = []
    print("Sound firmware manifest (paths relative to /usr/lib/firmware):")
    needed_seen = set()
    for prof in data["profiles"]:
        try:
            _matched, files = derive(tree, prof)
        except Fail as err:
            errors.append(str(err))
            continue
        for f in files:
            state, real, size = file_state(args.root, f["path"])
            if not f["needed"]:
                continue
            needed_seen.add(f["path"])
            if state == "ok":
                with open(real, "rb") as fh:
                    digest = hashlib.sha256(fh.read()).hexdigest()
                rel_real = os.path.relpath(real, args.root)
                print(f"  ok      {prof['id']}: {f['path']} -> /{rel_real} {size} bytes sha256 {digest}")
            elif state == "empty":
                print(f"  EMPTY   {prof['id']}: {f['path']}")
                errors.append(f"profile {prof['id']}: {f['path']} exists but is empty")
            else:
                print(f"  MISSING {prof['id']}: {f['path']}")
                errors.append(f"profile {prof['id']}: {f['path']} is missing from the image "
                              f"(or a symbolic link to it is dangling)")
        for pkg in prof.get("packages", []):
            if pkg not in installed:
                errors.append(f"profile {prof['id']}: package {pkg} is not installed")
    for g in data["generic"]:
        for pkg in g["packages"]:
            if pkg in installed:
                print(f"  package {pkg} installed ({g['id']})")
            else:
                errors.append(f"generic family {g['id']}: package {pkg} is not installed")
    # Best effort: firmware that any sound module declares.
    declared = set()
    for m in tree.audio_modules():
        declared.update(m.firmware)
    gone = sorted(p for p in declared - needed_seen if file_state(args.root, p)[0] != "ok")
    if gone:
        shown = ", ".join(gone[:10]) + (", ..." if len(gone) > 10 else "")
        warnings.append(f"{len(gone)} firmware file(s) declared by sound modules are not in the image "
                        f"(not fatal; most belong to old cards): {shown}")
    for w in warnings:
        print(f"WARNING: {w}")
    if errors:
        for e in errors:
            print(f"ERROR: {e}", file=sys.stderr)
        raise Fail(f"sound firmware check failed: {len(errors)} problem(s)")
    print("Sound firmware check passed.")
    return 0


def main(argv=None):
    ap = argparse.ArgumentParser(description=__doc__.split("\n")[0])
    sub = ap.add_subparsers(dest="cmd", required=True)
    pl = sub.add_parser("plan")
    vf = sub.add_parser("verify")
    for p in (pl, vf):
        p.add_argument("--root", required=True)
        p.add_argument("--profiles", required=True)
    pl.add_argument("--contents", action="append", help="a Contents(.gz) file instead of downloading (repeatable)")
    pl.add_argument("--offline", action="store_true", help="no Contents index: use package hints only")
    pl.add_argument("--json", help="write the machine-readable plan here")
    pl.add_argument("--mirror", default=os.environ.get("COUCHBOX_AUDIO_MIRROR", DEFAULT_MIRROR))
    pl.add_argument("--release", default=os.environ.get("RELEASE") or "trixie")
    pl.add_argument("--arch", default=os.environ.get("ARCHITECTURE") or "x86-64")
    pl.add_argument("--components", default="non-free-firmware")
    args = ap.parse_args(argv)
    try:
        return cmd_plan(args) if args.cmd == "plan" else cmd_verify(args)
    except Fail as err:
        print(f"audio-firmware: {err}", file=sys.stderr)
        return 1


if __name__ == "__main__":
    sys.exit(main())
