#!/usr/bin/env python3
"""Cut the OS slot and UKI out of a built disk image for systemd-sysupdate.

Writes out/couchbox-<version>.update/ next to the image:
  couchbox_<version>_<uuid>.root.zst
  couchbox_<version>.efi
  SHA256SUMS
and out/SHA256SUMS, which also lists the full disk image.
"""

from __future__ import annotations

import hashlib
import os
import re
import shutil
import subprocess
import sys
import tempfile
import uuid
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))
from gpt_parts import partitions


def sha256(path: Path) -> str:
    digest = hashlib.sha256()
    with path.open("rb") as handle:
        for chunk in iter(lambda: handle.read(1024 * 1024), b""):
            digest.update(chunk)
    return digest.hexdigest()


def sums_line(digest: str, name: str) -> str:
    return f"{digest}  {name}\n"


def extract_uki(image: Path, parts: list[dict[str, int | str]], dest: Path, version: str) -> Path:
    wanted = f"couchbox_{version}.efi"
    for part in parts:
        spec = f"{image}@@{part['start']}"
        try:
            listing = subprocess.run(
                ["mdir", "-i", spec, "-b", "::/EFI/Linux"],
                check=False,
                capture_output=True,
                text=True,
            )
        except FileNotFoundError as exc:
            raise SystemExit("mtools (mdir) is required to read the ESP") from exc
        if listing.returncode != 0:
            continue
        names = [line.strip() for line in listing.stdout.splitlines() if line.strip().endswith(".efi")]
        if not names:
            continue
        chosen = next((name for name in names if name.endswith("/" + wanted) or name.endswith(wanted)), names[0])
        target = dest / wanted
        copy = subprocess.run(
            ["mcopy", "-i", spec, "-n", chosen, str(target)],
            check=False,
            capture_output=True,
            text=True,
        )
        if copy.returncode != 0:
            raise SystemExit(f"mcopy failed: {copy.stderr}")
        blob = target.read_bytes()
        labels = re.findall(rb"root=PARTLABEL=(\S+)", blob)
        expected = f"couchbox_{version}".encode()
        if expected not in labels:
            raise SystemExit(
                f"UKI command line labels are {labels!r}; expected {expected!r}. "
                "The image would not boot this slot."
            )
        if b"force_probe" in blob:
            raise SystemExit("UKI command line contains force_probe; the image must stay generic.")
        return target
    raise SystemExit("Could not find a UKI on the ESP.")


def prepare_slot(image: Path, part: dict[str, int | str], version: str) -> None:
    # mkosi's seed makes every version's ext4 UUID identical. Two slots on one
    # disk then fail to mount. Derive a stable UUID from the version instead.
    fs_uuid = uuid.uuid5(uuid.UUID("3c8b1e2a-7d44-4f1a-9c0e-5b6a7c8d9e0f"), f"couchbox-root-{version}")
    loop = subprocess.check_output(
        [
            "losetup",
            "-f",
            "--show",
            "-o",
            str(part["start"]),
            "--sizelimit",
            str(part["size"]),
            str(image),
        ],
        text=True,
    ).strip()
    mount = Path(tempfile.mkdtemp(prefix="couchbox-slot-"))
    try:
        subprocess.check_call(["tune2fs", "-U", str(fs_uuid), loop])
        subprocess.check_call(["mount", "-o", "ro", loop, str(mount)])
        release = (mount / "etc/os-release").read_text()
        match = re.search(r'^IMAGE_VERSION="?([^"\n]+)"?', release, re.M)
        if not match or match.group(1) != version:
            found = match.group(1) if match else "(missing)"
            raise SystemExit(f"IMAGE_VERSION is {found}, expected {version}")
        if not (mount / "usr/lib/systemd/systemd-sysupdate").exists():
            raise SystemExit("systemd-sysupdate is not in the image (package systemd-container).")
        if not (mount / "usr/lib/couchbox/couchbox-update").exists():
            raise SystemExit("couchbox-update helper is missing from the image.")
        fail = mount / "usr/lib/couchbox/fail-health"
        expect_fail = os.environ.get("COUCHBOX_FAIL_HEALTH", "0") == "1"
        if expect_fail and not fail.exists():
            raise SystemExit("COUCHBOX_FAIL_HEALTH=1 but fail-health was not baked in.")
        if not expect_fail and fail.exists():
            raise SystemExit("fail-health is in a normal image; rollback tests would never bless.")
        if not (mount / "home").is_symlink():
            raise SystemExit("/home should be a symlink onto the data partition.")
    finally:
        subprocess.run(["umount", str(mount)], check=False)
        mount.rmdir()
        subprocess.run(["losetup", "-d", loop], check=False)


def compress_partition(image: Path, part: dict[str, int | str], dest: Path) -> None:
    # systemd 257's importer decompresses xz, gzip, and bzip2. It does not
    # decompress zstd, so the slot payload is gzip.
    with dest.open("wb") as output:
        proc = subprocess.Popen(["gzip", "-1", "-c"], stdin=subprocess.PIPE, stdout=output)
        assert proc.stdin is not None
        subprocess.run(
            [
                "dd",
                f"if={image}",
                "bs=4M",
                "iflag=skip_bytes,count_bytes,fullblock",
                f"skip={part['start']}",
                f"count={part['size']}",
                "status=none",
            ],
            check=True,
            stdout=proc.stdin,
        )
        proc.stdin.close()
        if proc.wait() != 0:
            raise SystemExit("gzip failed while packing the OS slot")


def main() -> None:
    image = Path(sys.argv[1]).resolve()
    version = sys.argv[2]
    parts = partitions(image)
    names = [str(part["name"]) for part in parts]
    slot_name = f"couchbox_{version}"
    if names.count(slot_name) != 1 or "_empty" not in names or "var" not in names:
        raise SystemExit(f"Unexpected partition names: {names}")
    slot = next(part for part in parts if part["name"] == slot_name)
    prepare_slot(image, slot, version)
    out_dir = image.parent / f"couchbox-{version}.update"
    if out_dir.exists():
        shutil.rmtree(out_dir)
    out_dir.mkdir(parents=True)
    slot_id = str(uuid.uuid4())
    pi = "autoboot" in names
    root_name = f"couchbox_{version}_{slot_id}.root-rpi.gz" if pi else f"couchbox_{version}_{slot_id}.root.gz"
    packed = out_dir / root_name
    print(f"==> Packing {slot_name} ({slot['size']} bytes) as {packed.name}", flush=True)
    compress_partition(image, slot, packed)
    lines = [sums_line(sha256(packed), packed.name)]
    if pi:
        boot_name = f"boot_{version}"
        boots = [part for part in parts if part["name"] == boot_name]
        if len(boots) != 1:
            raise SystemExit(f"Expected one {boot_name} partition. Found: {names}")
        boot = out_dir / f"couchbox_{version}_rpi.boot.gz"
        print(f"==> Packing {boot_name} as {boot.name}", flush=True)
        compress_partition(image, boots[0], boot)
        lines.append(sums_line(sha256(boot), boot.name))
    else:
        uki = extract_uki(image, parts, out_dir, version)
        lines.append(sums_line(sha256(uki), uki.name))
    (out_dir / "SHA256SUMS").write_text("".join(lines))
    full = list(lines)
    full.append(sums_line(sha256(image), image.name))
    zst = image.parent / f"{image.name}.zst"
    if zst.exists():
        full.append(sums_line(sha256(zst), zst.name))
    (image.parent / "SHA256SUMS").write_text("".join(full))
    (image.parent / f"couchbox-{version}.slot-uuid").write_text(slot_id + "\n")
    print(f"==> Update artifacts: {out_dir}")


if __name__ == "__main__":
    main()
