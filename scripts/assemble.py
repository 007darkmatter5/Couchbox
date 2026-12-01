#!/usr/bin/env python3
"""Turn an mkosi directory rootfs into a raw disk image.

PC images are GPT: a FAT32 ESP plus one ext4 root, with systemd-boot at
the removable-media path EFI/BOOT/BOOTX64.EFI so a UEFI PC boots a USB stick.

Pi images are a plain DOS (MBR) table. Partition 1 is FAT32 type 0x0C,
which is the entry the Pi 4 and Pi 5 EEPROM look for. There is no
protective type 0xEE entry. Partition 2 is the ext4 root. The root
filesystem is the same for Pi 4 and Pi 5; the boot partition is not.
"""

from __future__ import annotations

import argparse
import os
import shutil
import subprocess
import sys
import tempfile
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))
from check_boot import assert_pc, assert_pi_files, assert_pi_mbr, fat_offset  # noqa: E402

SECTOR = 512
START = 8192  # 4 MiB, the gap Raspberry Pi OS leaves in front of the boot partition
BOOT_BYTES = 256 * 1024 * 1024
MAX_IMAGE_BYTES = 14_000_000_000  # marketed 16 GB cards are smaller than 16 GiB

PC_CMDLINE = (
    "root=LABEL=root rootfstype=ext4 rootwait rw quiet loglevel=3 "
    "vt.global_cursor_default=0 systemd.show_status=false "
    "rd.systemd.show_status=false console=ttyS0,115200"
)
PI_CMDLINE = (
    "console=tty0 root=LABEL=root rootfstype=ext4 rootwait rw quiet "
    "loglevel=3 vt.global_cursor_default=0 systemd.show_status=false "
    "rd.systemd.show_status=false fsck.repair=yes"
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

PC_FSTAB = """\
LABEL=root /     ext4 defaults 0 1
LABEL=ESP  /boot vfat defaults,umask=0077,nofail 0 2
"""
PI_FSTAB = """\
LABEL=root /              ext4 defaults 0 1
LABEL=BOOT /boot/firmware vfat defaults,nofail 0 2
"""


def run(cmd: list[str], **kwargs) -> None:
    print("+", " ".join(cmd), flush=True)
    subprocess.check_call(cmd, **kwargs)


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


def kernel_pair(root: Path) -> tuple[Path, Path]:
    vmlinuz = find_one(root, ["boot/vmlinuz-*", "boot/vmlinuz"], "kernel")
    version = vmlinuz.name.removeprefix("vmlinuz-")
    initrd_name = "initrd.img" if version == "vmlinuz" else f"initrd.img-{version}"
    initrd = root / "boot" / initrd_name
    if not initrd.is_file():
        initrd = find_one(root, ["boot/initrd.img-*", "boot/initrd.img"], "initramfs")
    return vmlinuz, initrd


def stage_boot(kind: str, root: Path, dest: Path) -> None:
    if dest.exists():
        shutil.rmtree(dest)
    dest.mkdir(parents=True)
    vmlinuz, initrd = kernel_pair(root)
    shutil.copy(vmlinuz, dest / "vmlinuz")
    shutil.copy(initrd, dest / "initrd.img")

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
        (dest / "loader/loader.conf").write_text(
            "default couchbox.conf\ntimeout 0\neditor no\n"
        )
        (dest / "loader/entries/couchbox.conf").write_text(
            "title Couchbox\nlinux /vmlinuz\ninitrd /initrd.img\n"
            f"options {PC_CMDLINE}\n"
        )
        return

    # Debian's raspi-firmware can generate its own cmdline.txt. A CMA
    # setting there makes a Pi 4 unbootable, so refuse to build with one.
    rootfs_cmdline = root / "boot/firmware/cmdline.txt"
    if rootfs_cmdline.is_file() and "cma=" in rootfs_cmdline.read_text():
        raise SystemExit(f"{rootfs_cmdline} contains cma=; strip it in the image postinst")
    (dest / "cmdline.txt").write_text(PI_CMDLINE + "\n")
    if kind == "pi4":
        for name in ("start4.elf", "fixup4.dat"):
            src = find_one(
                root,
                [f"usr/lib/raspi-firmware/{name}", f"boot/firmware/{name}"],
                name,
            )
            shutil.copy(src, dest / name)
        dtb = find_one(
            root,
            ["usr/lib/linux-image-*/broadcom/bcm2711-rpi-4-b.dtb", "boot/firmware/bcm2711-rpi-4-b.dtb"],
            "bcm2711-rpi-4-b.dtb",
        )
        shutil.copy(dtb, dest / dtb.name)
        config = PI4_CONFIG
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
        config = PI5_CONFIG
        overlay = "vc4-kms-v3d-pi5.dtbo"
    else:
        raise SystemExit(kind)

    overlays = [
        match
        for match in list(root.glob(f"usr/lib/linux-image-*/overlays/{overlay}"))
        + list(root.glob(f"boot/firmware/overlays/{overlay}"))
        if match.is_file()
    ]
    if overlays:
        (dest / "overlays").mkdir()
        shutil.copy(overlays[-1], dest / "overlays" / overlay)
        config += f"dtoverlay={overlay.removesuffix('.dtbo')}\n"
    (dest / "config.txt").write_text(config)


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


def stage_root(root: Path, publish: Path | None, fstab: str, dest: Path) -> None:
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
    size = align(int(used * 1.30) + slack, 64 * 1024 * 1024)
    if path.exists():
        path.unlink()
    run(["truncate", "-s", str(size), str(path)])
    run(["mkfs.ext4", "-F", "-L", label, "-d", str(source), str(path)])


def write_disk(path: Path, kind: str, boot_img: Path, root_img: Path) -> None:
    boot_size = boot_img.stat().st_size
    root_size = root_img.stat().st_size
    if boot_size % SECTOR or root_size % SECTOR:
        raise SystemExit("filesystem images must be a multiple of 512 bytes")
    boot_sectors = boot_size // SECTOR
    root_start = START + boot_sectors
    root_sectors = root_size // SECTOR
    # GPT keeps a backup header after the last partition. 1 MiB is plenty.
    end_gap = 2048 if kind == "pc" else 0
    total = (root_start + root_sectors + end_gap) * SECTOR
    if total > MAX_IMAGE_BYTES:
        raise SystemExit(f"{path}: {total} bytes does not fit on a 16 GB card")
    if path.exists():
        path.unlink()
    run(["truncate", "-s", str(total), str(path)])
    if kind == "pc":
        script = (
            "label: gpt\nunit: sectors\n"
            f"start={START}, size={boot_sectors}, "
            "type=C12A7328-F81F-11D2-BA4B-00A0C93EC93B, name=ESP\n"
            f"start={root_start}, size={root_sectors}, "
            "type=0FC63DAF-8483-4772-8E79-3D69D8477DE4, name=root\n"
        )
    else:
        script = (
            "label: dos\nunit: sectors\n"
            f"start={START}, size={boot_sectors}, type=c, bootable\n"
            f"start={root_start}, size={root_sectors}, type=83\n"
        )
    subprocess.run(["sfdisk", "--wipe", "always", str(path)], input=script, text=True, check=True)
    boot_seek = START * SECTOR // (1024 * 1024)
    root_seek = root_start * SECTOR // (1024 * 1024)
    if START * SECTOR % (1024 * 1024) or root_start * SECTOR % (1024 * 1024):
        raise SystemExit("partition offsets must be 1 MiB aligned")
    run(["dd", f"if={boot_img}", f"of={path}", "bs=1M", f"seek={boot_seek}", "conv=notrunc", "status=none"])
    run(["dd", f"if={root_img}", f"of={path}", "bs=1M", f"seek={root_seek}", "conv=notrunc", "status=none"])


def assemble(
    kind: str,
    rootfs: Path,
    publish: Path | None,
    output: Path,
    boot_bytes: int,
    slack: int = 384 * 1024 * 1024,
    ext4: Path | None = None,
    save_ext4: Path | None = None,
) -> None:
    rootfs = find_rootfs(rootfs)
    label = "ESP" if kind == "pc" else "BOOT"
    fstab = PC_FSTAB if kind == "pc" else PI_FSTAB
    with tempfile.TemporaryDirectory(prefix=f"couchbox-{kind}-") as tmp:
        work = Path(tmp)
        stage_boot(kind, rootfs, work / "boot")
        make_fat(work / "boot.img", label, work / "boot", boot_bytes)
        if ext4 is None:
            stage_root(rootfs, publish, fstab, work / "root")
            make_ext4(work / "root.img", work / "root", "root", slack)
            root_img = work / "root.img"
            if save_ext4 is not None:
                save_ext4.parent.mkdir(parents=True, exist_ok=True)
                shutil.copyfile(root_img, save_ext4)
        else:
            root_img = ext4
        output.parent.mkdir(parents=True, exist_ok=True)
        write_disk(output, kind, work / "boot.img", root_img)
    if kind == "pc":
        assert_pc(output)
    else:
        assert_pi_files(output, kind)
    print(f"wrote {output} ({output.stat().st_size} bytes)")


def self_test() -> None:
    with tempfile.TemporaryDirectory(prefix="couchbox-selftest-") as tmp:
        work = Path(tmp)
        root = work / "rootfs"
        (root / "etc").mkdir(parents=True)
        (root / "etc/os-release").write_text("ID=couchbox\n")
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
        publish = work / "publish"
        publish.mkdir()
        (publish / "Couchbox.Launcher").write_text("#!/bin/sh\n")
        boot_bytes = 32 * 1024 * 1024
        for kind in ("pc", "pi4", "pi5"):
            output = work / f"{kind}.img"
            # The self-test root is tiny. Skip the 384 MiB slack by shrinking
            # after mkfs would be more code; a 32 MiB boot + the normal slack
            # is still only a few hundred megabytes and proves the table.
            assemble(kind, root, publish, output, boot_bytes, slack=8 * 1024 * 1024)

        cma = work / "cma.img"
        shutil.copy(work / "pi4.img", cma)
        bad = work / "cmdline.txt"
        bad.write_text(PI_CMDLINE + " cma=64M\n")
        fat = fat_offset(assert_pi_mbr(cma))
        run(["mcopy", "-o", "-i", f"{cma}@@{fat}", str(bad), "::cmdline.txt"])
        try:
            assert_pi_files(cma, "pi4")
        except SystemExit as error:
            if "cma=" not in str(error):
                raise
        else:
            raise SystemExit("cmdline.txt with cma= was accepted")

        broken = work / "zero.img"
        shutil.copy(work / "pi4.img", broken)
        with broken.open("r+b") as handle:
            handle.write(b"\x00" * 512)
        try:
            assert_pi_files(broken, "pi4")
        except SystemExit as error:
            if "0x0C" not in str(error) and "zeros" not in str(error):
                raise
        else:
            raise SystemExit("all-zero MBR was accepted")

        hybrid = work / "ee.img"
        shutil.copy(work / "pi4.img", hybrid)
        with hybrid.open("r+b") as handle:
            data = bytearray(handle.read(512))
            # Keep the FAT entry and plant a protective GPT entry in slot 2.
            data[446 + 16 + 4] = 0xEE
            handle.seek(0)
            handle.write(data)
        try:
            assert_pi_files(hybrid, "pi4")
        except SystemExit as error:
            if "0xEE" not in str(error):
                raise
        else:
            raise SystemExit("protective MBR entry was accepted")
    print("assemble self-test ok")


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("kind", nargs="?", choices=("pc", "pi4", "pi5"))
    parser.add_argument("--rootfs", type=Path)
    parser.add_argument("--publish", type=Path)
    parser.add_argument("--output", type=Path)
    parser.add_argument("--boot-bytes", type=int, default=BOOT_BYTES)
    parser.add_argument("--ext4", type=Path, help="reuse this ext4 root image")
    parser.add_argument("--save-ext4", type=Path, help="copy the built ext4 root image here")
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
    )


if __name__ == "__main__":
    main()
