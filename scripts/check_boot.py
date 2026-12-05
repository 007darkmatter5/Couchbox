#!/usr/bin/env python3
"""Check that a Couchbox disk image can be found by the firmware that boots it.

Pi 4 and Pi 5 EEPROM firmware read the DOS partition table in the first
512 bytes. The previous image was a GPT disk whose MBR was all zeros, so
the real Pi 4 never saw a boot partition. A protective type 0xEE entry in
the MBR also hangs the firmware shipped with Debian trixie's
raspi-firmware (seven blinks, kernel not found). Pi images therefore use
a plain DOS table, and the FAT boot partition is type 0x0C.

Since 0.2.0 every image has two system slots (A and B) and a data
partition: boot FAT, root A, root B, data. The Pi firmware is pointed at a
slot's folder on the FAT partition with os_prefix; the PC boots a slot
through systemd-boot entries. This check covers both.

QEMU cannot exercise the Pi EEPROM path. This check is what CI runs instead.
"""

from __future__ import annotations

import argparse
import re
import subprocess
import uuid
from pathlib import Path

FAT32_LBA = 0x0C
LINUX = 0x83
PROTECTIVE_GPT = 0xEE
BOOTABLE = 0x80

ESP_GUID = uuid.UUID("C12A7328-F81F-11D2-BA4B-00A0C93EC93B")
LINUX_GUID = uuid.UUID("0FC63DAF-8483-4772-8E79-3D69D8477DE4")
PC_PARTITIONS = ["ESP", "root-a", "root-b", "data"]

MAX_IMAGE_BYTES = 14_000_000_000  # marketed 16 GB cards are smaller than 16 GiB

QUIET_FLAGS = [
    "quiet",
    "loglevel=3",
    "vt.global_cursor_default=0",
    "systemd.show_status=false",
    "rd.systemd.show_status=false",
    "panic=10",
    "rootwait",
]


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


def mbr_disk_id(path: Path) -> str:
    """The 32-bit disk signature, as the kernel prints it in root=PARTUUID=."""
    mbr = read_mbr(path)
    return f"{int.from_bytes(mbr[440:444], 'little'):08x}"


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


def assert_pi_layout(path: Path, entries: list[dict]) -> None:
    """Boot FAT first and bootable, then root A, root B and data, all Linux."""
    boot, a, b, data = entries
    if boot["type"] != FAT32_LBA or boot["status"] != BOOTABLE:
        raise SystemExit(f"{path}: partition 1 must be a bootable type 0x0C FAT partition")
    for name, entry in (("root A", a), ("root B", b), ("data", data)):
        if entry["type"] != LINUX or entry["sectors"] == 0:
            raise SystemExit(
                f"{path}: {name} (partition {entry['slot']}) must be a type 0x83 partition\n"
                f"{format_entries(entries)}"
            )
    if a["sectors"] != b["sectors"]:
        raise SystemExit(f"{path}: the two system slots must be the same size")
    ends = [entry["start"] + entry["sectors"] for entry in entries]
    starts = [entry["start"] for entry in entries]
    if any(ends[i] > starts[i + 1] for i in range(3)):
        raise SystemExit(f"{path}: partitions overlap or are out of order")
    size = path.stat().st_size
    if size > MAX_IMAGE_BYTES:
        raise SystemExit(f"{path}: {size} bytes does not fit on a 16 GB card")


def fat_offset(entries: list[dict]) -> int:
    fat = next(entry for entry in entries if entry["type"] == FAT32_LBA)
    return fat["start"] * 512


def mcopy_bytes(image: Path, offset: int, name: str) -> bytes:
    result = subprocess.run(
        ["mcopy", "-i", f"{image}@@{offset}", f"::{name}", "-"],
        check=False,
        capture_output=True,
    )
    if result.returncode != 0:
        raise SystemExit(
            f"{image}: {name} is not on the FAT boot partition\n{result.stderr.decode()}"
        )
    return result.stdout


def mcopy_text(image: Path, offset: int, name: str) -> str:
    return mcopy_bytes(image, offset, name).decode()


def assert_names(image: Path, offset: int, names: list[str]) -> None:
    # mdir prints 8.3 names, so a text search misses cmdline.txt. Reading
    # each long name with mcopy is the check that matches what the firmware sees.
    for name in names:
        mcopy_bytes(image, offset, name)


def assert_cmdline(image: Path, cmdline: str, root: str, console: str | None) -> None:
    if "cma=" in cmdline:
        raise SystemExit(f"{image}: cmdline must not set cma= (unbootable on Pi 4)")
    if "\n" in cmdline or not cmdline:
        raise SystemExit(f"{image}: cmdline must be exactly one line")
    words = cmdline.split()
    if f"root={root}" not in words:
        raise SystemExit(f"{image}: cmdline must contain root={root}\n{cmdline}")
    if console is not None and console not in words:
        raise SystemExit(f"{image}: cmdline must contain {console}\n{cmdline}")
    for flag in QUIET_FLAGS:
        if flag not in words:
            raise SystemExit(f"{image}: cmdline is missing {flag}\n{cmdline}")


def assert_pi_files(image: Path, kind: str) -> None:
    entries = assert_pi_mbr(image)
    assert_pi_layout(image, entries)
    offset = fat_offset(entries)
    disk_id = mbr_disk_id(image)
    if disk_id == "00000000":
        raise SystemExit(f"{image}: the MBR has no disk id, so root=PARTUUID cannot work")

    if kind == "pi4":
        firmware = ["start4.elf", "fixup4.dat"]
        dtbs = ["bcm2711-rpi-4-b.dtb"]
    elif kind == "pi5":
        firmware = []
        dtbs = ["bcm2712-rpi-5-b.dtb"]
    else:
        raise SystemExit(f"not a pi image: {kind}")

    assert_names(image, offset, ["config.txt", "couchbox-target"] + firmware)
    if mcopy_text(image, offset, "couchbox-target").strip() != kind:
        raise SystemExit(f"{image}: couchbox-target must say {kind}")

    config = mcopy_text(image, offset, "config.txt")
    if not config.strip():
        raise SystemExit(f"{image}: config.txt is empty")
    lines = [line.strip() for line in config.splitlines()]
    if sum(1 for line in lines if line.startswith("os_prefix=")) != 1 or "os_prefix=a/" not in lines:
        raise SystemExit(f"{image}: config.txt must set os_prefix=a/ exactly once")
    if "kernel=vmlinuz" not in lines:
        raise SystemExit(f"{image}: config.txt does not set kernel=vmlinuz")
    if "initramfs initrd.img" not in lines:
        raise SystemExit(f"{image}: config.txt must say 'initramfs initrd.img'")
    if any("followkernel" in line for line in lines):
        raise SystemExit(f"{image}: config.txt must not use followkernel")
    if any(line.startswith("include") for line in lines):
        raise SystemExit(f"{image}: config.txt must not use include (the Pi 5 EEPROM ignores it)")
    if kind == "pi4" and "device_tree=bcm2711-rpi-4-b.dtb" not in lines:
        raise SystemExit(f"{image}: Pi 4 config.txt does not name bcm2711-rpi-4-b.dtb")

    # Slot A's folder, which os_prefix points the firmware at.
    assert_names(image, offset, ["a/vmlinuz", "a/initrd.img", "a/cmdline.txt"])
    assert_names(image, offset, [f"a/{dtb}" for dtb in dtbs])
    if any(line.startswith("dtoverlay=") for line in lines):
        # Without a README the firmware ignores the prefix for overlays.
        assert_names(image, offset, ["a/overlays/README"])
    cmdline = mcopy_text(image, offset, "a/cmdline.txt").strip()
    assert_cmdline(image, cmdline, f"PARTUUID={disk_id}-02", "console=tty0")
    print(f"{image}: {kind} boot files ok")


def gpt_partitions(image: Path) -> list[dict]:
    with image.open("rb") as handle:
        handle.seek(512)
        header = handle.read(92)
        if header[:8] != b"EFI PART":
            raise SystemExit(f"{image}: GPT header is missing at LBA 1")
        backup = int.from_bytes(header[32:40], "little")
        first_entry_lba = int.from_bytes(header[72:80], "little")
        count = int.from_bytes(header[80:84], "little")
        size = int.from_bytes(header[84:88], "little")
        handle.seek(first_entry_lba * 512)
        table = handle.read(count * size)
    last_lba = image.stat().st_size // 512 - 1
    if backup != last_lba:
        raise SystemExit(f"{image}: the backup GPT header is not at the end of the image")
    parts = []
    for i in range(count):
        raw = table[i * size : (i + 1) * size]
        type_guid = uuid.UUID(bytes_le=raw[:16])
        if type_guid.int == 0:
            continue
        parts.append(
            {
                "type": type_guid,
                "start": int.from_bytes(raw[32:40], "little"),
                "end": int.from_bytes(raw[40:48], "little"),
                "uuid": str(uuid.UUID(bytes_le=raw[16:32])),
                "name": raw[56:128].decode("utf-16-le").rstrip("\x00"),
            }
        )
    return parts


def assert_pc(image: Path) -> None:
    parts = gpt_partitions(image)
    names = [part["name"] for part in parts]
    if names != PC_PARTITIONS:
        raise SystemExit(f"{image}: GPT partitions must be {PC_PARTITIONS}, found {names}")
    if parts[0]["type"] != ESP_GUID:
        raise SystemExit(f"{image}: the first partition must be an EFI System Partition")
    if any(part["type"] != LINUX_GUID for part in parts[1:]):
        raise SystemExit(f"{image}: root-a, root-b and data must be Linux filesystem partitions")
    sizes = {part["name"]: part["end"] - part["start"] + 1 for part in parts}
    if sizes["root-a"] != sizes["root-b"]:
        raise SystemExit(f"{image}: the two system slots must be the same size")
    if image.stat().st_size > MAX_IMAGE_BYTES:
        raise SystemExit(f"{image}: {image.stat().st_size} bytes does not fit on a 16 GB card")

    offset = parts[0]["start"] * 512
    # The removable-media path is what a PC firmware uses for a USB stick.
    boot = mcopy_bytes(image, offset, "EFI/BOOT/BOOTX64.EFI")
    if not boot:
        raise SystemExit(f"{image}: ESP is missing EFI/BOOT/BOOTX64.EFI")

    loader = [line.strip() for line in mcopy_text(image, offset, "loader/loader.conf").splitlines()]
    for wanted in ("default couchbox-*", "timeout 0", "editor no"):
        if wanted not in loader:
            raise SystemExit(f"{image}: loader.conf must contain '{wanted}'")

    assert_names(image, offset, ["a/vmlinuz", "a/initrd.img"])
    entry = mcopy_text(image, offset, "loader/entries/couchbox-a.conf")
    fields: dict[str, str] = {}
    for line in entry.splitlines():
        key, _, value = line.strip().partition(" ")
        fields[key] = value.strip()
    if fields.get("linux") != "/a/vmlinuz" or fields.get("initrd") != "/a/initrd.img":
        raise SystemExit(f"{image}: couchbox-a.conf must boot /a/vmlinuz and /a/initrd.img")
    if fields.get("sort-key") != "couchbox":
        raise SystemExit(f"{image}: couchbox-a.conf must have 'sort-key couchbox'")
    if not re.fullmatch(r"\d+\.\d+\.\d+", fields.get("version", "")):
        raise SystemExit(f"{image}: couchbox-a.conf needs a 'version X.Y.Z' line")
    # By GPT partition UUID, never by name or label: after "Install to this PC"
    # two disks carry the same names. The UUID must be the one in this image.
    assert_cmdline(image, fields.get("options", ""), f"PARTUUID={parts[1]['uuid']}", None)
    if "ahci.mobile_lpm_policy=1" not in fields.get("options", "").split():
        raise SystemExit(f"{image}: couchbox-a.conf must carry ahci.mobile_lpm_policy=1")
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
