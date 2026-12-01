#!/usr/bin/env python3
"""Check that a Couchbox disk image can be found by the firmware that boots it.

Pi 4 and Pi 5 EEPROM firmware read the DOS partition table in the first
512 bytes. The previous image was a GPT disk whose MBR was all zeros, so
the real Pi 4 never saw a boot partition. A protective type 0xEE entry in
the MBR also hangs the firmware shipped with Debian trixie's
raspi-firmware (seven blinks, kernel not found). Pi images therefore use
a plain DOS table, and the FAT boot partition is type 0x0C.

QEMU cannot exercise that EEPROM path. This check is what CI runs instead.
"""

from __future__ import annotations

import argparse
import subprocess
import sys
from pathlib import Path

FAT32_LBA = 0x0C
PROTECTIVE_GPT = 0xEE


def read_mbr(path: Path) -> bytes:
    with path.open("rb") as handle:
        data = handle.read(512)
    if len(data) < 512:
        raise SystemExit(f"{path}: shorter than an MBR")
    return data


def partition_entries(mbr: bytes) -> list[dict]:
    if mbr[510:512] != b"\x55\xaa":
        raise SystemExit("MBR signature 0x55AA is missing")
    entries = []
    for slot in range(4):
        raw = mbr[446 + 16 * slot : 446 + 16 * (slot + 1)]
        entries.append(
            {
                "slot": slot + 1,
                "status": raw[0],
                "type": raw[4],
                "start": int.from_bytes(raw[8:12], "little"),
                "sectors": int.from_bytes(raw[12:16], "little"),
                "raw": raw,
            }
        )
    return entries


def format_entries(entries: list[dict]) -> str:
    parts = []
    for entry in entries:
        parts.append(
            f"slot {entry['slot']}: type 0x{entry['type']:02X} "
            f"status 0x{entry['status']:02X} "
            f"start {entry['start']} sectors {entry['sectors']}"
        )
    return "\n".join(parts)


def assert_pi_mbr(path: Path) -> list[dict]:
    mbr = read_mbr(path)
    if mbr == b"\x00" * 512 or mbr[:510] == b"\x00" * 510:
        raise SystemExit(f"{path}: MBR is all zeros; the Pi EEPROM cannot see a boot partition")
    entries = partition_entries(mbr)
    fat = [
        entry
        for entry in entries
        if entry["type"] == FAT32_LBA and entry["start"] > 0 and entry["sectors"] > 0
    ]
    if not fat:
        raise SystemExit(
            f"{path}: no type 0x0C FAT boot entry in the MBR\n{format_entries(entries)}"
        )
    if any(entry["type"] == PROTECTIVE_GPT for entry in entries):
        raise SystemExit(
            f"{path}: MBR contains protective type 0xEE. "
            "The Pi 4 firmware in this image will not boot that table.\n"
            f"{format_entries(entries)}"
        )
    print(f"{path}: Pi MBR ok")
    print(format_entries(entries))
    return entries


def fat_offset(entries: list[dict]) -> int:
    fat = next(entry for entry in entries if entry["type"] == FAT32_LBA)
    return fat["start"] * 512


def mcopy_text(image: Path, offset: int, name: str) -> str:
    result = subprocess.run(
        ["mcopy", "-i", f"{image}@@{offset}", f"::{name}", "-"],
        check=False,
        capture_output=True,
    )
    if result.returncode != 0:
        raise SystemExit(
            f"{image}: {name} is not on the FAT boot partition\n{result.stderr.decode()}"
        )
    return result.stdout.decode()


def assert_names(image: Path, offset: int, names: list[str]) -> None:
    # mdir prints 8.3 names, so a text search misses cmdline.txt. Reading
    # each long name with mcopy is the check that matches what the firmware sees.
    for name in names:
        result = subprocess.run(
            ["mcopy", "-i", f"{image}@@{offset}", f"::{name}", "-"],
            check=False,
            capture_output=True,
        )
        if result.returncode != 0:
            raise SystemExit(
                f"{image}: {name} is not on the FAT boot partition\n{result.stderr.decode()}"
            )


def assert_pi_files(image: Path, kind: str) -> None:
    entries = assert_pi_mbr(image)
    offset = fat_offset(entries)
    common = ["config.txt", "cmdline.txt", "vmlinuz", "initrd.img"]
    if kind == "pi4":
        names = common + ["start4.elf", "fixup4.dat", "bcm2711-rpi-4-b.dtb"]
    elif kind == "pi5":
        names = common + ["bcm2712-rpi-5-b.dtb"]
    else:
        raise SystemExit(f"not a pi image: {kind}")
    assert_names(image, offset, names)
    config = mcopy_text(image, offset, "config.txt")
    if not config.strip():
        raise SystemExit(f"{image}: config.txt is empty")
    if "kernel=vmlinuz" not in config:
        raise SystemExit(f"{image}: config.txt does not set kernel=vmlinuz")
    if kind == "pi4" and "bcm2711-rpi-4-b.dtb" not in config:
        raise SystemExit(f"{image}: Pi 4 config.txt does not name bcm2711-rpi-4-b.dtb")
    cmdline = mcopy_text(image, offset, "cmdline.txt").strip()
    if "root=LABEL=root" not in cmdline or "\n" in cmdline:
        raise SystemExit(f"{image}: cmdline.txt must be one line with root=LABEL=root")
    if "cma=" in cmdline:
        raise SystemExit(f"{image}: cmdline.txt must not set cma= (unbootable on Pi 4)")
    print(f"{image}: {kind} boot files ok")


def assert_pc(image: Path) -> None:
    with image.open("rb") as handle:
        handle.seek(512)
        header = handle.read(8)
    if header != b"EFI PART":
        raise SystemExit(f"{image}: GPT header is missing at LBA 1")
    # The removable-media path is what a PC firmware uses for a USB stick.
    boot = subprocess.run(
        ["mcopy", "-i", f"{image}@@{8192 * 512}", "::/EFI/BOOT/BOOTX64.EFI", "-"],
        check=False,
        capture_output=True,
    )
    if boot.returncode != 0 or not boot.stdout:
        raise SystemExit(
            f"{image}: ESP is missing EFI/BOOT/BOOTX64.EFI\n{boot.stderr.decode()}"
        )
    print(f"{image}: PC UEFI ESP ok")


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("image", type=Path)
    parser.add_argument("--kind", required=True, choices=("pc", "pi4", "pi5"))
    args = parser.parse_args()
    if args.kind == "pc":
        assert_pc(args.image)
    else:
        assert_pi_files(args.image, args.kind)


if __name__ == "__main__":
    main()
