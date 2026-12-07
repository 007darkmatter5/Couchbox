#!/usr/bin/env python3
"""Turn an mkosi directory rootfs into a raw disk image.

Every image has the same four partitions:

    1  boot FAT   ESP on the PC, BOOT on the Pi          512 MiB
    2  root A     ext4, label root-a, holds the system   3 GiB
    3  root B     ext4, empty until the first update     3 GiB
    4  data       ext4, LABEL couchbox-data              small; grown on first boot

The data partition is mounted at /var/lib/couchbox: keys, the browser
profile and the updater's state live there and survive updates.

PC images are GPT, with systemd-boot at the removable-media path
EFI/BOOT/BOOTX64.EFI so a UEFI PC boots a USB stick. Each slot has its
kernel and initramfs on the ESP (/a, /b) and a loader entry; the kernel
command line names the root by GPT partition UUID (root=PARTUUID=<uuid>).
Every partition has a fixed per-build UUID, so after "Install to this PC"
the stick and the internal disk (same labels, same names) stay apart.

Pi images are a plain DOS (MBR) table. Partition 1 is FAT32 type 0x0C,
which is the entry the Pi 4 and Pi 5 EEPROM look for. There is no
protective type 0xEE entry. Each slot has a folder on the FAT partition
(a/, b/) and config.txt's os_prefix names the one to boot; the kernel
command line names the root by MBR disk id (root=PARTUUID=<id>-02). The
root filesystem is the same for Pi 4 and Pi 5; the boot partition is not.

The rootfs also carries /usr/lib/couchbox/boot/<target>/: the files that make
up a slot's boot folder (or loader entry) for each target. The image build
and the on-device updater both read them, so a slot written by an update is
the same as the slot written here.
"""

from __future__ import annotations

import argparse
import os
import re
import shutil
import subprocess
import sys
import tempfile
import uuid
import zlib
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))
from check_boot import (  # noqa: E402
    MAX_IMAGE_BYTES,
    assert_pc,
    assert_pi_files,
    assert_pi_mbr,
    fat_offset,
    gpt_partitions,
)

SECTOR = 512
MIB = 1024 * 1024
START = 8192  # 4 MiB, the gap Raspberry Pi OS leaves in front of the boot partition
BOOT_BYTES = 512 * MIB  # two slots' kernels and initramfs fit with room to spare
SLOT_BYTES = 3 * 1024 * MIB
DATA_BYTES = 128 * MIB

# ahci.mobile_lpm_policy=1 keeps SATA links at max_performance (no ALPM/DIPM/DEVSLP); some UEFI
# firmware loses the SATA SSD after a warm reboot otherwise. The Pi cmdline below has no such
# option: the Pi has no AHCI controller.
PC_CMDLINE = (
    "root=PARTLABEL=root-@SLOT@ rootfstype=ext4 rootwait rw quiet loglevel=3 "
    "vt.global_cursor_default=0 systemd.show_status=false "
    "rd.systemd.show_status=false console=ttyS0,115200 panic=10 "
    "ahci.mobile_lpm_policy=1"
)
# The updater fills in @SLOT@ and @VERSION@ when it installs a slot. The template
# stays generic (root=PARTLABEL) so an older updater still writes a bootable entry;
# the slot helper then swaps in the PARTUUID of the disk it runs on, and the image
# build writes slot A's entry with its own fixed PARTUUID.
PC_ENTRY_TEMPLATE = (
    "title Couchbox\n"
    "sort-key couchbox\n"
    "version @VERSION@\n"
    "linux /@SLOT@/vmlinuz\n"
    "initrd /@SLOT@/initrd.img\n"
    f"options {PC_CMDLINE}\n"
)
PC_LOADER = "default couchbox-*\ntimeout 0\neditor no\n"

# @ROOT@ becomes PARTUUID=<disk id>-02 or -03. The disk id belongs to the
# card, so the updater reads it from the running kernel's command line.
PI_CMDLINE = (
    "console=tty0 root=@ROOT@ rootfstype=ext4 rootwait rw quiet "
    "loglevel=3 vt.global_cursor_default=0 systemd.show_status=false "
    "rd.systemd.show_status=false fsck.repair=yes panic=10"
)
PI4_CONFIG = """\
# Pi 4 boots this card from the SD slot. The EEPROM loads start4.elf.
arm_64bit=1
enable_uart=1
upstream_kernel=1
kernel=vmlinuz
initramfs initrd.img
device_tree=bcm2711-rpi-4-b.dtb
disable_overscan=1
hdmi_force_hotplug=1
"""
PI5_CONFIG = """\
# Pi 5 boots this card from the SD slot. Firmware lives in the EEPROM,
# which ignores start*.elf and refuses an empty config.txt. The kernel's
# Pi 5 device tree is on this partition (bcm2712d0 as well, when the
# kernel ships it) so the firmware can match the board.
# kernel= is required: the Pi 5 default name is kernel_2712.img.
arm_64bit=1
enable_uart=1
upstream_kernel=1
kernel=vmlinuz
initramfs initrd.img
disable_overscan=1
"""
OVERLAYS_README = "Couchbox: the firmware reads overlays from this folder when this file exists.\n"

PC_FSTAB = """\
# The root comes from the kernel command line (slot A or B), not from here.
# /boot and /var/lib/couchbox are not here either: couchbox-disk-generator mounts
# partitions 1 and 4 of the disk that holds /. Labels are not unique once a PC
# has been installed to (the stick and the internal disk share them).
"""
PI_FSTAB = """\
# The root comes from the kernel command line (slot A or B), not from here.
# /boot/firmware and /var/lib/couchbox are mounted by couchbox-disk-generator:
# partitions 1 and 4 of the card that holds /.
"""


def run(cmd: list[str], ok: tuple[int, ...] = (0,), **kwargs) -> None:
    print("+", " ".join(cmd), flush=True)
    result = subprocess.run(cmd, **kwargs)
    if result.returncode not in ok:
        raise SystemExit(f"{cmd[0]} failed with exit status {result.returncode}")


def find_rootfs(path: Path) -> Path:
    if (path / "etc/os-release").is_file():
        return path
    if not path.is_dir():
        raise SystemExit(f"rootfs not found: {path}")
    for child in sorted(path.iterdir()):
        if (child / "etc/os-release").is_file():
            return child
    raise SystemExit(f"no etc/os-release under {path}")


def find_one(root: Path, patterns: list[str], label: str) -> Path:
    for pattern in patterns:
        matches = sorted(root.glob(pattern))
        files = [match for match in matches if match.is_file()]
        if files:
            return files[-1]
    raise SystemExit(f"missing {label} under {root} (looked for {patterns})")


def read_version(root: Path) -> str:
    version_file = root / "usr/lib/couchbox/version"
    if not version_file.is_file():
        raise SystemExit(f"{version_file} is missing; rebuild the rootfs (REBUILD=1)")
    version = version_file.read_text().strip()
    parts = version.split(".")
    if len(parts) != 3 or not all(part.isdigit() for part in parts):
        raise SystemExit(f"{version_file} must hold MAJOR.MINOR.PATCH, found {version!r}")
    return version


def mbr_disk_id(kind: str, version: str) -> int:
    """A fixed, non-zero MBR disk signature for this build."""
    return zlib.crc32(f"couchbox-{kind}-{version}".encode()) | 0x01000000


def gpt_uuid(version: str, number: int) -> str:
    """Fixed GPT UUIDs for a PC build: 0 is the disk GUID, 1-4 the partitions."""
    return str(uuid.uuid5(uuid.NAMESPACE_URL, f"couchbox-pc-{version}-{number}"))


def kernel_pair(root: Path) -> tuple[Path, Path]:
    vmlinuz = find_one(root, ["boot/vmlinuz-*", "boot/vmlinuz"], "kernel")
    version = vmlinuz.name.removeprefix("vmlinuz-")
    initrd_name = "initrd.img" if version == "vmlinuz" else f"initrd.img-{version}"
    initrd = root / "boot" / initrd_name
    if not initrd.is_file():
        initrd = find_one(root, ["boot/initrd.img-*", "boot/initrd.img"], "initramfs")
    return vmlinuz, initrd


def fill(template: str, **values: str) -> str:
    for key, value in values.items():
        template = template.replace(f"@{key.upper()}@", value)
    return template


def pi_slot_files(kind: str, root: Path, dest: Path, root_param: str | None) -> str | None:
    """Everything in a Pi slot folder except the kernel and initramfs.

    These are the device tree(s), overlays/ (with its README) and cmdline.txt.
    With root_param=None cmdline.txt keeps its @ROOT@ placeholder, which is
    how it is staged into the rootfs for the on-device updater.
    Returns the name of the overlay that config.txt should load, if any.
    """
    dest.mkdir(parents=True, exist_ok=True)
    cmdline = PI_CMDLINE if root_param is None else PI_CMDLINE.replace("@ROOT@", root_param)
    # Debian's raspi-firmware can generate its own cmdline.txt. A CMA
    # setting there makes a Pi 4 unbootable, so refuse to build with one.
    rootfs_cmdline = root / "boot/firmware/cmdline.txt"
    if rootfs_cmdline.is_file() and "cma=" in rootfs_cmdline.read_text():
        raise SystemExit(f"{rootfs_cmdline} contains cma=; strip it in the image postinst")
    (dest / "cmdline.txt").write_text(cmdline + "\n")

    if kind == "pi4":
        dtb = find_one(
            root,
            ["usr/lib/linux-image-*/broadcom/bcm2711-rpi-4-b.dtb", "boot/firmware/bcm2711-rpi-4-b.dtb"],
            "bcm2711-rpi-4-b.dtb",
        )
        shutil.copy(dtb, dest / dtb.name)
        overlay = "vc4-kms-v3d.dtbo"
    elif kind == "pi5":
        copied = False
        for name in ("bcm2712-rpi-5-b.dtb", "bcm2712d0-rpi-5-b.dtb"):
            matches = [
                match
                for match in root.glob(f"usr/lib/linux-image-*/broadcom/{name}")
                if match.is_file()
            ]
            if not matches:
                matches = [match for match in root.glob(f"boot/firmware/{name}") if match.is_file()]
            if matches:
                shutil.copy(matches[-1], dest / name)
                copied = True
        if not copied:
            raise SystemExit("no Pi 5 device tree in the rootfs")
        overlay = "vc4-kms-v3d-pi5.dtbo"
    else:
        raise SystemExit(kind)

    overlays = [
        match
        for match in list(root.glob(f"usr/lib/linux-image-*/overlays/{overlay}"))
        + list(root.glob(f"boot/firmware/overlays/{overlay}"))
        if match.is_file()
    ]
    if not overlays:
        return None
    (dest / "overlays").mkdir()
    shutil.copy(overlays[-1], dest / "overlays" / overlay)
    (dest / "overlays/README").write_text(OVERLAYS_README)
    return overlay.removesuffix(".dtbo")


def stage_boot(kind: str, root: Path, dest: Path, version: str, disk_id: int) -> None:
    """Contents of the boot FAT partition, with slot A populated."""
    if dest.exists():
        shutil.rmtree(dest)
    dest.mkdir(parents=True)
    vmlinuz, initrd = kernel_pair(root)
    slot = dest / "a"
    slot.mkdir()
    shutil.copy(vmlinuz, slot / "vmlinuz")
    shutil.copy(initrd, slot / "initrd.img")

    if kind == "pc":
        efi = find_one(
            root,
            ["usr/lib/systemd/boot/efi/systemd-bootx64.efi"],
            "systemd-bootx64.efi",
        )
        (dest / "EFI/BOOT").mkdir(parents=True)
        (dest / "EFI/systemd").mkdir(parents=True)
        (dest / "loader/entries").mkdir(parents=True)
        shutil.copy(efi, dest / "EFI/BOOT/BOOTX64.EFI")
        shutil.copy(efi, dest / "EFI/systemd/systemd-bootx64.efi")
        (dest / "loader/loader.conf").write_text(PC_LOADER)
        entry = fill(PC_ENTRY_TEMPLATE, slot="a", version=version)
        entry = entry.replace("root=PARTLABEL=root-a", f"root=PARTUUID={gpt_uuid(version, 2)}")
        (dest / "loader/entries/couchbox-a.conf").write_text(entry)
        return

    if kind == "pi4":
        for name in ("start4.elf", "fixup4.dat"):
            src = find_one(
                root,
                [f"usr/lib/raspi-firmware/{name}", f"boot/firmware/{name}"],
                name,
            )
            shutil.copy(src, dest / name)
        config = PI4_CONFIG
    elif kind == "pi5":
        config = PI5_CONFIG
    else:
        raise SystemExit(kind)
    overlay = pi_slot_files(kind, root, slot, f"PARTUUID={disk_id:08x}-02")
    if overlay:
        config += f"dtoverlay={overlay}\n"
    (dest / "config.txt").write_text("os_prefix=a/\n" + config)
    (dest / "couchbox-target").write_text(kind + "\n")


def du_bytes(path: Path) -> int:
    total = 0
    for dirpath, dirnames, filenames in os.walk(path):
        for name in dirnames + filenames:
            item = Path(dirpath) / name
            if item.is_symlink() or not item.exists():
                continue
            total += item.stat().st_size
    return total


def align(value: int, boundary: int) -> int:
    return (value + boundary - 1) // boundary * boundary


def stage_root(kind: str, root: Path, publish: Path | None, fstab: str, dest: Path) -> None:
    if dest.exists():
        shutil.rmtree(dest)
    dest.mkdir(parents=True)
    run(["cp", "-a", f"{root}/.", str(dest)])
    if publish is not None:
        launcher = dest / "usr/lib/couchbox/launcher"
        if launcher.exists():
            shutil.rmtree(launcher)
        shutil.copytree(publish, launcher, symlinks=True)
        binary = launcher / "Couchbox.Launcher"
        if not binary.is_file():
            raise SystemExit(f"publish tree has no {binary.name}")
        binary.chmod(0o755)
        if os.geteuid() == 0:
            for dirpath, dirnames, filenames in os.walk(launcher):
                os.chown(dirpath, 0, 0)
                for name in filenames:
                    os.chown(Path(dirpath) / name, 0, 0)
    (dest / "etc/fstab").write_text(fstab)

    # What the on-device updater copies into a slot it installs.
    staged = dest / "usr/lib/couchbox/boot"
    if staged.exists():
        shutil.rmtree(staged)
    if kind == "pc":
        (staged / "pc").mkdir(parents=True)
        (staged / "pc/entry.conf.in").write_text(PC_ENTRY_TEMPLATE)
    else:
        # The Pi 4 and Pi 5 images share this root, so it carries both.
        for target in ("pi4", "pi5"):
            pi_slot_files(target, root, staged / target, None)
    # The boot partition is mounted over /boot on the PC and /boot/firmware
    # on the Pi. Leave the package's /boot contents on the rootfs as well;
    # the copy that firmware reads is the one on the FAT partition.


def make_fat(path: Path, label: str, source: Path, size: int) -> None:
    if path.exists():
        path.unlink()
    run(["truncate", "-s", str(size), str(path)])
    run(["mkfs.vfat", "-F", "32", "-n", label, str(path)])
    for item in sorted(source.iterdir()):
        run(["mcopy", "-s", "-i", str(path), str(item), "::"])


def make_ext4(path: Path, source: Path, label: str, slack: int) -> None:
    used = du_bytes(source)
    size = align(int(used * 1.30) + slack, 64 * MIB)
    if path.exists():
        path.unlink()
    run(["truncate", "-s", str(size), str(path)])
    run(["mkfs.ext4", "-F", "-L", label, "-d", str(source), str(path)])


def make_slot_image(payload: Path, slot: str, size: int, out: Path) -> None:
    """The update payload, grown to fill a slot, with its own UUID and label.

    The device does the same to a freshly written payload (e2fsck, resize2fs,
    tune2fs), so slot A of a new image and slot B after an update match.
    """
    if payload.stat().st_size > size:
        raise SystemExit(f"{payload} is larger than a {size}-byte slot")
    shutil.copyfile(payload, out)
    run(["truncate", "-s", str(size), str(out)])
    run(["e2fsck", "-fy", str(out)], ok=(0, 1))
    run(["resize2fs", str(out)])
    run(["tune2fs", "-U", "random", "-L", f"root-{slot}", str(out)])


DATA_INODE_RATIO = 65536


def make_data_image(out: Path, size: int) -> None:
    if out.exists():
        out.unlink()
    run(["truncate", "-s", str(size), str(out)])
    # Plain and empty. tmpfiles creates the directories on first boot.
    # One inode per 64 KiB (the default is 1 per 4 KiB at this size). grow-root
    # resizes this filesystem to the whole stick on first boot and resize2fs
    # keeps inodes-per-group, so the ratio carries over; ext4lazyinit then has
    # 16x less inode table to zero in the background while Chromium starts.
    # Block size pinned (4 KiB, like before) so the result does not depend on
    # the build host's mke2fs.conf, whose "small" type can pick 1 KiB.
    run(["mkfs.ext4", "-F", "-b", "4096", "-i", str(DATA_INODE_RATIO), "-L", "couchbox-data", str(out)])


def write_disk(
    path: Path,
    kind: str,
    disk_id: int,
    boot_img: Path,
    slot_img: Path,
    data_img: Path,
    version: str = "",
) -> None:
    sizes = [image.stat().st_size for image in (boot_img, slot_img, data_img)]
    if any(size % MIB for size in sizes):
        raise SystemExit("filesystem images must be a multiple of 1 MiB")
    boot_sectors, slot_sectors, data_sectors = (size // SECTOR for size in sizes)
    a_start = START + boot_sectors
    b_start = a_start + slot_sectors
    data_start = b_start + slot_sectors
    # GPT keeps a backup header after the last partition. 1 MiB is plenty.
    end_gap = 2048 if kind == "pc" else 0
    total = (data_start + data_sectors + end_gap) * SECTOR
    if total > MAX_IMAGE_BYTES:
        raise SystemExit(f"{path}: {total} bytes does not fit on a 16 GB card")
    if path.exists():
        path.unlink()
    run(["truncate", "-s", str(total), str(path)])
    if kind == "pc":
        linux = "0FC63DAF-8483-4772-8E79-3D69D8477DE4"
        u = [gpt_uuid(version, n) for n in range(5)]
        script = (
            f"label: gpt\nlabel-id: {u[0]}\nunit: sectors\n"
            f"start={START}, size={boot_sectors}, "
            f"type=C12A7328-F81F-11D2-BA4B-00A0C93EC93B, uuid={u[1]}, name=ESP\n"
            f"start={a_start}, size={slot_sectors}, type={linux}, uuid={u[2]}, name=root-a\n"
            f"start={b_start}, size={slot_sectors}, type={linux}, uuid={u[3]}, name=root-b\n"
            f"start={data_start}, size={data_sectors}, type={linux}, uuid={u[4]}, name=data\n"
        )
    else:
        script = (
            f"label: dos\nlabel-id: 0x{disk_id:08x}\nunit: sectors\n"
            f"start={START}, size={boot_sectors}, type=c, bootable\n"
            f"start={a_start}, size={slot_sectors}, type=83\n"
            f"start={b_start}, size={slot_sectors}, type=83\n"
            f"start={data_start}, size={data_sectors}, type=83\n"
        )
    subprocess.run(["sfdisk", "--wipe", "always", str(path)], input=script, text=True, check=True)
    # Slot B stays empty: the first update writes it.
    for image, start in ((boot_img, START), (slot_img, a_start), (data_img, data_start)):
        seek = start * SECTOR // MIB
        if start * SECTOR % MIB:
            raise SystemExit("partition offsets must be 1 MiB aligned")
        run(
            [
                "dd", f"if={image}", f"of={path}", "bs=1M", f"seek={seek}",
                "conv=notrunc,sparse", "status=none",
            ]
        )


def assemble(
    kind: str,
    rootfs: Path,
    publish: Path | None,
    output: Path,
    boot_bytes: int = BOOT_BYTES,
    slack: int = 384 * MIB,
    ext4: Path | None = None,
    save_ext4: Path | None = None,
    slot_bytes: int = SLOT_BYTES,
    data_bytes: int = DATA_BYTES,
    version: str | None = None,
) -> None:
    rootfs = find_rootfs(rootfs)
    root_version = read_version(rootfs)
    if version is not None and version != root_version:
        raise SystemExit(
            f"the rootfs is version {root_version} but ImageVersion is {version}; "
            "rebuild it with REBUILD=1"
        )
    disk_id = mbr_disk_id(kind, root_version)
    label = "ESP" if kind == "pc" else "BOOT"
    fstab = PC_FSTAB if kind == "pc" else PI_FSTAB
    with tempfile.TemporaryDirectory(prefix=f"couchbox-{kind}-") as tmp:
        work = Path(tmp)
        stage_boot(kind, rootfs, work / "boot", root_version, disk_id)
        make_fat(work / "boot.img", label, work / "boot", boot_bytes)
        if ext4 is None:
            stage_root(kind, rootfs, publish, fstab, work / "root")
            make_ext4(work / "payload.img", work / "root", "root", slack)
            payload = work / "payload.img"
            if save_ext4 is not None:
                save_ext4.parent.mkdir(parents=True, exist_ok=True)
                shutil.copyfile(payload, save_ext4)
        else:
            payload = ext4
        make_slot_image(payload, "a", slot_bytes, work / "slot-a.img")
        make_data_image(work / "data.img", data_bytes)
        output.parent.mkdir(parents=True, exist_ok=True)
        write_disk(
            output, kind, disk_id, work / "boot.img", work / "slot-a.img", work / "data.img",
            root_version,
        )
    if kind == "pc":
        assert_pc(output)
    else:
        assert_pi_files(output, kind)
    print(f"wrote {output} ({output.stat().st_size} bytes)")


# ---- self-test -------------------------------------------------------------


def expect_failure(label: str, needle: str, check, *args) -> None:
    try:
        check(*args)
    except SystemExit as error:
        if needle not in str(error):
            raise SystemExit(f"{label}: failed, but not for the expected reason ({needle!r}):\n{error}")
    else:
        raise SystemExit(f"{label} was accepted")


def fat_put(image: Path, offset: int, text: str, name: str, scratch: Path) -> None:
    source = scratch / "put.txt"
    source.write_text(text)
    run(["mcopy", "-o", "-i", f"{image}@@{offset}", str(source), f"::{name}"])


def fat_read(image: Path, offset: int, name: str) -> str:
    return subprocess.run(
        ["mcopy", "-i", f"{image}@@{offset}", f"::{name}", "-"],
        check=True,
        capture_output=True,
    ).stdout.decode()


def self_test() -> None:
    with tempfile.TemporaryDirectory(prefix="couchbox-selftest-") as tmp:
        work = Path(tmp)
        root = work / "rootfs"
        (root / "etc").mkdir(parents=True)
        (root / "etc/os-release").write_text("ID=couchbox\n")
        (root / "usr/lib/couchbox").mkdir(parents=True)
        (root / "usr/lib/couchbox/version").write_text("0.2.0\n")
        (root / "boot").mkdir()
        (root / "boot/vmlinuz-test").write_bytes(b"kernel")
        (root / "boot/initrd.img-test").write_bytes(b"initrd")
        (root / "usr/lib/systemd/boot/efi").mkdir(parents=True)
        (root / "usr/lib/systemd/boot/efi/systemd-bootx64.efi").write_bytes(b"efi")
        (root / "usr/lib/raspi-firmware").mkdir(parents=True)
        (root / "usr/lib/raspi-firmware/start4.elf").write_bytes(b"start4")
        (root / "usr/lib/raspi-firmware/fixup4.dat").write_bytes(b"fixup4")
        dtb = root / "usr/lib/linux-image-test/broadcom"
        dtb.mkdir(parents=True)
        (dtb / "bcm2711-rpi-4-b.dtb").write_bytes(b"pi4")
        (dtb / "bcm2712-rpi-5-b.dtb").write_bytes(b"pi5")
        (dtb / "bcm2712d0-rpi-5-b.dtb").write_bytes(b"pi5d0")
        overlays = root / "usr/lib/linux-image-test/overlays"
        overlays.mkdir()
        (overlays / "vc4-kms-v3d.dtbo").write_bytes(b"o4")
        (overlays / "vc4-kms-v3d-pi5.dtbo").write_bytes(b"o5")
        publish = work / "publish"
        publish.mkdir()
        (publish / "Couchbox.Launcher").write_text("#!/bin/sh\n")

        boot_bytes = 32 * MIB
        # The self-test root is tiny, but the payload is still rounded up to
        # 64 MiB, so a 128 MiB slot also proves the grow step.
        sizes = {"slack": 8 * MIB, "slot_bytes": 128 * MIB, "data_bytes": 16 * MIB}
        for kind in ("pc", "pi4", "pi5"):
            output = work / f"{kind}.img"
            assemble(kind, root, publish, output, boot_bytes, version="0.2.0", **sizes)

        # Pi 5 reuses the Pi 4 payload, as build.sh does.
        saved = work / "root-arm64.img"
        assemble("pi4", root, publish, work / "pi4b.img", boot_bytes, save_ext4=saved, **sizes)
        assemble("pi5", root, publish, work / "pi5b.img", boot_bytes, ext4=saved, **sizes)

        # A rootfs from another version must not be assembled.
        expect_failure(
            "stale rootfs", "REBUILD=1", assemble, "pc", root, publish, work / "stale.img", boot_bytes, 0, None, None,
            sizes["slot_bytes"], sizes["data_bytes"], "9.9.9",
        )

        # The rootfs carries the slot files for the on-device updater.
        stage = work / "stage"
        stage_root("pi4", root, publish, PI_FSTAB, stage)
        for target, dtb_name in (("pi4", "bcm2711-rpi-4-b.dtb"), ("pi5", "bcm2712-rpi-5-b.dtb")):
            staged = stage / "usr/lib/couchbox/boot" / target
            for name in ("cmdline.txt", dtb_name, "overlays/README"):
                if not (staged / name).is_file():
                    raise SystemExit(f"{staged}/{name} was not staged into the rootfs")
            if "root=@ROOT@" not in (staged / "cmdline.txt").read_text():
                raise SystemExit("the staged cmdline.txt must keep its @ROOT@ placeholder")
        if "LABEL=" in (stage / "etc/fstab").read_text():
            raise SystemExit("fstab must not name a label; labels clash after Install to this PC")
        generator = (
            Path(__file__).resolve().parent.parent
            / "image/mkosi.extra/usr/lib/systemd/system-generators/couchbox-disk-generator"
        )
        if not generator.is_file() or not os.access(generator, os.X_OK):
            raise SystemExit(f"{generator} must exist and be executable")
        if any(line.split()[1:2] == ["/"] for line in (stage / "etc/fstab").read_text().splitlines() if line.strip() and not line.startswith("#")):
            raise SystemExit("fstab must not mount / (both slots would clash)")
        stage_root("pc", root, publish, PC_FSTAB, stage)
        if not (stage / "usr/lib/couchbox/boot/pc/entry.conf.in").is_file():
            raise SystemExit("the PC boot entry template was not staged")

        # ---- Pi negative checks ----
        pi = work / "pi4.img"
        offset = fat_offset(assert_pi_mbr(pi))
        good_cmdline = fat_read(pi, offset, "a/cmdline.txt")
        good_config = fat_read(pi, offset, "config.txt")
        disk_id = f"{mbr_disk_id('pi4', '0.2.0'):08x}"

        def mutated(name: str) -> Path:
            copy = work / name
            shutil.copy(pi, copy)
            return copy

        cma = mutated("cma.img")
        fat_put(cma, offset, good_cmdline.strip() + " cma=64M\n", "a/cmdline.txt", work)
        expect_failure("cmdline.txt with cma=", "cma=", assert_pi_files, cma, "pi4")

        broken = mutated("zero.img")
        with broken.open("r+b") as handle:
            handle.write(b"\x00" * 512)
        try:
            assert_pi_files(broken, "pi4")
        except SystemExit as error:
            if "0x0C" not in str(error) and "zeros" not in str(error):
                raise
        else:
            raise SystemExit("all-zero MBR was accepted")

        hybrid = mutated("ee.img")
        with hybrid.open("r+b") as handle:
            data = bytearray(handle.read(512))
            # Keep the FAT entry and plant a protective GPT entry in slot 2.
            data[446 + 16 + 4] = 0xEE
            handle.seek(0)
            handle.write(data)
        expect_failure("protective MBR entry", "0xEE", assert_pi_files, hybrid, "pi4")

        no_prefix = mutated("noprefix.img")
        fat_put(no_prefix, offset, good_config.replace("os_prefix=a/\n", ""), "config.txt", work)
        expect_failure("config.txt without os_prefix", "os_prefix=a/", assert_pi_files, no_prefix, "pi4")

        wrong_root = mutated("wrongroot.img")
        fat_put(wrong_root, offset, good_cmdline.replace(f"{disk_id}-02", f"{disk_id}-03"), "a/cmdline.txt", work)
        expect_failure("wrong root PARTUUID", f"PARTUUID={disk_id}-02", assert_pi_files, wrong_root, "pi4")

        other_disk = mutated("otherdisk.img")
        fat_put(other_disk, offset, good_cmdline.replace(disk_id, "deadbeef"), "a/cmdline.txt", work)
        expect_failure("root PARTUUID of another disk", f"PARTUUID={disk_id}-02", assert_pi_files, other_disk, "pi4")

        include = mutated("include.img")
        fat_put(include, offset, good_config + "include other.txt\n", "config.txt", work)
        expect_failure("config.txt with include", "include", assert_pi_files, include, "pi4")

        follow = mutated("follow.img")
        fat_put(follow, offset, good_config.replace("initramfs initrd.img", "initramfs initrd.img followkernel"), "config.txt", work)
        expect_failure("followkernel", "initramfs", assert_pi_files, follow, "pi4")

        no_panic = mutated("nopanic.img")
        fat_put(no_panic, offset, good_cmdline.replace(" panic=10", ""), "a/cmdline.txt", work)
        expect_failure("cmdline without panic=10", "panic=10", assert_pi_files, no_panic, "pi4")

        no_console = mutated("noconsole.img")
        fat_put(no_console, offset, good_cmdline.replace("console=tty0 ", ""), "a/cmdline.txt", work)
        expect_failure("cmdline without console=tty0", "console=tty0", assert_pi_files, no_console, "pi4")

        no_readme = mutated("noreadme.img")
        run(["mdel", "-i", f"{no_readme}@@{offset}", "::a/overlays/README"])
        expect_failure("overlays without README", "README", assert_pi_files, no_readme, "pi4")

        wrong_target = mutated("wrongtarget.img")
        fat_put(wrong_target, offset, "pi5\n", "couchbox-target", work)
        expect_failure("wrong couchbox-target", "couchbox-target", assert_pi_files, wrong_target, "pi4")

        # A Pi 4 image must carry the Pi 4 firmware at the FAT root.
        no_start = mutated("nostart.img")
        run(["mdel", "-i", f"{no_start}@@{offset}", "::start4.elf"])
        expect_failure("Pi 4 without start4.elf", "start4.elf", assert_pi_files, no_start, "pi4")

        # ---- PC negative checks ----
        pc = work / "pc.img"
        esp = gpt_partitions(pc)[0]["start"] * 512
        good_entry = fat_read(pc, esp, "loader/entries/couchbox-a.conf")
        good_loader = fat_read(pc, esp, "loader/loader.conf")

        def pc_mutated(name: str) -> Path:
            copy = work / name
            shutil.copy(pc, copy)
            return copy

        a_uuid, b_uuid = gpt_uuid("0.2.0", 2), gpt_uuid("0.2.0", 3)
        if f"root=PARTUUID={a_uuid}" not in good_entry or "PARTLABEL" in good_entry:
            raise SystemExit("slot A's entry must name root=PARTUUID of partition 2")
        if [part["uuid"] for part in gpt_partitions(pc)] != [gpt_uuid("0.2.0", n) for n in (1, 2, 3, 4)]:
            raise SystemExit("the GPT partitions do not carry the fixed UUIDs")

        wrong_slot = pc_mutated("pc-wrongroot.img")
        fat_put(wrong_slot, esp, good_entry.replace(a_uuid, b_uuid), "loader/entries/couchbox-a.conf", work)
        expect_failure("PC entry with the wrong root", f"PARTUUID={a_uuid}", assert_pc, wrong_slot)

        by_name = pc_mutated("pc-partlabel.img")
        fat_put(by_name, esp, good_entry.replace(f"root=PARTUUID={a_uuid}", "root=PARTLABEL=root-a"), "loader/entries/couchbox-a.conf", work)
        expect_failure("PC entry with root=PARTLABEL", f"PARTUUID={a_uuid}", assert_pc, by_name)

        old_label = pc_mutated("pc-oldroot.img")
        fat_put(old_label, esp, good_entry.replace(f"root=PARTUUID={a_uuid}", "root=LABEL=root"), "loader/entries/couchbox-a.conf", work)
        expect_failure("PC entry with root=LABEL=root", f"PARTUUID={a_uuid}", assert_pc, old_label)

        no_default = pc_mutated("pc-nodefault.img")
        fat_put(no_default, esp, good_loader.replace("default couchbox-*\n", ""), "loader/loader.conf", work)
        expect_failure("loader.conf without default", "default couchbox-*", assert_pc, no_default)

        no_sort = pc_mutated("pc-nosort.img")
        fat_put(no_sort, esp, good_entry.replace("sort-key couchbox\n", ""), "loader/entries/couchbox-a.conf", work)
        expect_failure("PC entry without sort-key", "sort-key", assert_pc, no_sort)

        no_panic_pc = pc_mutated("pc-nopanic.img")
        fat_put(no_panic_pc, esp, good_entry.replace(" panic=10", ""), "loader/entries/couchbox-a.conf", work)
        expect_failure("PC entry without panic=10", "panic=10", assert_pc, no_panic_pc)

        no_kernel = pc_mutated("pc-nokernel.img")
        run(["mdel", "-i", f"{no_kernel}@@{esp}", "::a/vmlinuz"])
        expect_failure("PC without a/vmlinuz", "vmlinuz", assert_pc, no_kernel)
        # The data filesystem gets one inode per 64 KiB (see make_data_image).
        probe = work / "data-probe.img"
        make_data_image(probe, 128 * MIB)
        info = subprocess.run(["dumpe2fs", "-h", str(probe)], capture_output=True, text=True, check=True).stdout
        if not re.search(r"^Block size:\s+4096$", info, re.M):
            raise SystemExit("data image does not have 4096-byte blocks")
        count = int(re.search(r"^Inode count:\s+(\d+)", info, re.M).group(1))
        if count > 2 * (128 * MIB // DATA_INODE_RATIO):
            raise SystemExit(f"data image has {count} inodes, expected about {128 * MIB // DATA_INODE_RATIO}")
    print("assemble self-test ok")


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("kind", nargs="?", choices=("pc", "pi4", "pi5"))
    parser.add_argument("--rootfs", type=Path)
    parser.add_argument("--publish", type=Path)
    parser.add_argument("--output", type=Path)
    parser.add_argument("--version", help="ImageVersion; the rootfs must have been built for it")
    parser.add_argument("--boot-bytes", type=int, default=BOOT_BYTES)
    parser.add_argument("--ext4", type=Path, help="reuse this ext4 payload instead of building one")
    parser.add_argument("--save-ext4", type=Path, help="copy the built ext4 payload here")
    parser.add_argument("--self-test", action="store_true")
    args = parser.parse_args()
    if args.self_test:
        self_test()
        return
    if not args.kind or not args.rootfs or not args.output:
        parser.error("kind, --rootfs and --output are required")
    assemble(
        args.kind,
        args.rootfs,
        args.publish,
        args.output,
        args.boot_bytes,
        ext4=args.ext4,
        save_ext4=args.save_ext4,
        version=args.version,
    )


if __name__ == "__main__":
    main()
