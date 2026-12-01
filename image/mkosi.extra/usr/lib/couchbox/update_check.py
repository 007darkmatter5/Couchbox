#!/usr/bin/env python3
"""Find a newer Couchbox release and print one JSON object.

A file /var/lib/couchbox/update-base-url (used by the QEMU update test) names
a directory that already contains SHA256SUMS. Otherwise the GitHub releases
API is used, including pre-releases. /releases/latest is not used: it skips
pre-releases, and the test builds are pre-releases.
"""

from __future__ import annotations

import json
import os
import re
import sys
import urllib.error
import urllib.request
from pathlib import Path

REPO = "007darkmatter5/Couchbox"
ROOT_RE = re.compile(r"^couchbox_(\d+\.\d+\.\d+)_[0-9a-fA-F-]{36}\.root\.gz$")
EFI_RE = re.compile(r"^couchbox_(\d+\.\d+\.\d+)\.efi$")
RPI_ROOT_RE = re.compile(r"^couchbox_(\d+\.\d+\.\d+)_[0-9a-fA-F-]{36}\.root-rpi\.gz$")
RPI_BOOT_RE = re.compile(r"^couchbox_(\d+\.\d+\.\d+)_rpi\.boot\.gz$")
# v0.2.3 and v0.2.3-m2-test both count. The version used for ordering is the
# numeric part. Pre-releases stay in the list because we read /releases, not /latest.
TAG_RE = re.compile(r"^v(\d+\.\d+\.\d+)(?:-.*)?$")
OFFER = Path("/run/couchbox/update-offer")
BASE_FILE = Path("/var/lib/couchbox/update-base-url")


def version_key(version: str) -> tuple[int, ...]:
    return tuple(int(part) for part in version.split("."))


def filename_of(line: str) -> str | None:
    text = line.strip()
    if not text or text.startswith("#"):
        return None
    parts = text.split(None, 1)
    if len(parts) != 2 or len(parts[0]) != 64:
        return None
    name = parts[1]
    if name.startswith("*"):
        name = name[1:]
    return name.split("/")[-1]


def board_id() -> str:
    path = Path("/etc/couchbox/board")
    if path.exists():
        text = path.read_text().strip()
        if text:
            return text
    return "x86_64"


def versions_in_sums(text: str, board: str = "x86_64") -> set[str]:
    roots: set[str] = set()
    partners: set[str] = set()
    root_re = RPI_ROOT_RE if board == "rpi4" else ROOT_RE
    partner_re = RPI_BOOT_RE if board == "rpi4" else EFI_RE
    for line in text.splitlines():
        name = filename_of(line)
        if not name:
            continue
        root = root_re.match(name)
        partner = partner_re.match(name)
        if root:
            roots.add(root.group(1))
        if partner:
            partners.add(partner.group(1))
    return roots & partners


def best_newer(current: str, versions: set[str] | list[str]) -> str | None:
    newer = [version for version in versions if version_key(version) > version_key(current)]
    if not newer:
        return None
    return max(newer, key=version_key)


def current_version() -> str:
    path = Path("/etc/os-release")
    if path.exists():
        for line in path.read_text().splitlines():
            if line.startswith("IMAGE_VERSION="):
                return line.split("=", 1)[1].strip().strip('"')
    return "0"


def fetch(url: str) -> bytes:
    request = urllib.request.Request(
        url,
        headers={
            "Accept": "application/vnd.github+json",
            "User-Agent": "couchbox-update",
        },
    )
    with urllib.request.urlopen(request, timeout=60) as response:
        return response.read()


def from_directory(base: str) -> tuple[str | None, str]:
    url = base.rstrip("/") + "/"
    text = fetch(url + "SHA256SUMS").decode()
    return best_newer(current_version(), versions_in_sums(text, board_id())), url


def from_github(current: str) -> tuple[str | None, str | None]:
    payload = json.loads(
        fetch(f"https://api.github.com/repos/{REPO}/releases?per_page=30").decode()
    )
    found: dict[str, str] = {}
    for release in payload:
        if release.get("draft"):
            continue
        tag = str(release.get("tag_name") or "")
        match = TAG_RE.match(tag)
        if not match:
            continue
        version = match.group(1)
        names = {str(asset.get("name") or "") for asset in release.get("assets") or []}
        if "SHA256SUMS" not in names:
            continue
        root_re = RPI_ROOT_RE if board_id() == "rpi4" else ROOT_RE
        if not any(root_re.match(name) and root_re.match(name).group(1) == version for name in names):
            continue
        if board_id() == "rpi4":
            if f"couchbox_{version}_rpi.boot.gz" not in names:
                continue
        elif f"couchbox_{version}.efi" not in names:
            continue
        found[version] = f"https://github.com/{REPO}/releases/download/{tag}/"
    best = best_newer(current, found)
    if best is None:
        return None, None
    return best, found[best]


CHECK_FAILED = "The update check did not finish. Try again."


def report_failure(current: str | None, exc: BaseException) -> None:
    print(f"couchbox-update: {exc}", file=sys.stderr)
    emit(current or "", None, None, CHECK_FAILED)


def emit(current: str, available: str | None, url: str | None, message: str) -> None:
    if available and url:
        OFFER.parent.mkdir(parents=True, exist_ok=True)
        OFFER.write_text(f"version={available}\nurl={url}\n")
    elif OFFER.exists():
        OFFER.unlink()
    print(json.dumps({"current": current, "available": available, "url": url, "message": message}))


def main() -> None:
    current = current_version()
    try:
        if BASE_FILE.exists():
            base = BASE_FILE.read_text().strip()
            if not base:
                raise RuntimeError(f"{BASE_FILE} is empty")
            available, url = from_directory(base)
        else:
            available, url = from_github(current)
    except (OSError, urllib.error.URLError, json.JSONDecodeError, RuntimeError, TimeoutError) as exc:
        report_failure(current, exc)
        return
    if available is None:
        emit(current, None, None, f"Version {current} is the newest one this box can see.")
        return
    emit(current, available, url, f"Version {available} is available.")


if __name__ == "__main__":
    try:
        main()
    except Exception as exc:  # noqa: BLE001 - the UI must always get JSON
        print(f"couchbox-update: {exc}", file=sys.stderr)
        print(json.dumps({"current": None, "available": None, "url": None, "message": CHECK_FAILED}))
        sys.exit(0)
