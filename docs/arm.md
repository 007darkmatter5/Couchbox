# Couchbox on Raspberry Pi 4 and Pi 5

| | |
|---|---|
| **Status** | Draft. Design only. No image is built by this change. |
| **Date** | Nov 30, 2026. Mark's answers the same day are §1.1. |
| **Owner** | Mark R. Lalich ([@007darkmatter5](https://github.com/007darkmatter5)) |
| **Related** | [design.md](design.md) (the x86-64 appliance), [games.md](games.md) (the games library), [m2-testing.md](m2-testing.md) (how A/B updates work today), [Store design, PR #5](https://github.com/007darkmatter5/Couchbox/pull/5) (`docs/store.md` on `docs/store-design`) |
| **Boards** | Raspberry Pi 4 Model B first. Raspberry Pi 5 Model B after that. One image for both. |
| **Out of scope** | Pi 3, Pi Zero, Compute Modules, Pi 400, Pi 500. Those boards are untested. This doc does not edit `design.md` or `games.md`. |

The x86-64 image stays the GEEKOM IT15 image: Debian 13, systemd-boot, a UKI, two read-only root slots, and `/var`. A Pi is a second maintained release of the same appliance, from the same `vX.Y.Z` tag, with its own disk image and its own update files. The launcher, the settings, the share, and the games database stay the same programs. Work starts on the Pi 4 Mark already has. The Pi 5 boots the same image later. The Pi image is the basic system: no Plex tile and no Plex Media Server.

---

## 1. Decisions

These are the choices this doc makes. The reasons are in the sections below. The questions at the end are the ones that are still Mark's.

1. **Userspace is Debian 13 arm64**, from the same snapshot pin as the x86 image. The kernel, the boot firmware, and the device trees come from Raspberry Pi's own archive, pinned by version. Debian's generic arm64 kernel is not the Pi kernel.
2. **One image for both boards, as the end state.** The boot partition carries the Pi 4 kernel (4K pages, `kernel8.img`) and the Pi 5 kernel (16K pages, `kernel_2712.img`). The Pi firmware picks the file. The flash file is `couchbox-<version>-rpi.img.zst`.
3. **The Pi 4 is the first board.** Mark has a Pi 4 and a Pi 5. Milestones through the first Pi tag run on the Pi 4. The Pi 5 is the next board on that same image. It is not a gate for the tag.
4. **CI builds that image on a native arm64 GitHub runner.** `mkosi` can build arm64 on an x86 machine through QEMU user-mode, and that remains a developer fallback. The published image is built natively.
5. **One `./build.sh`.** `--arch arm64` selects the Pi image. The default stays x86-64.
6. **Both boards boot with the Pi firmware's tryboot / `autoboot.txt` A/B switch.** U-Boot is not the bootloader. Community UEFI (pftf on the Pi 4, the various Pi 5 ports) is not the bootloader.
7. **systemd-sysupdate still writes the inactive slot.** On the Pi it writes a root filesystem and a FAT boot partition. It does not write a UKI. Blessing a boot rewrites `autoboot.txt`. The Pi firmware gives one provisional boot, then returns to the previous slot unless that rewrite happened.
8. **The Pi 4's daily disk is the USB SSD already in that box.** The SD card is the first flash and the recovery installer. The EEPROM boot order tries USB before the SD card. The Pi 5's disk is not chosen yet.
9. **The Pi image is the basic system.** No Plex tile, no Plex HTPC download, no backup Plex Media Server. Both return later as optional Couchbox Store apps. That depends on the Store design in [PR #5](https://github.com/007darkmatter5/Couchbox/pull/5). This doc does not edit that PR. No Pi milestone is "Plex works."
10. **Games use a separate `config/cores.arm64.lock`.** Libretro's stable 1.20.0 tree has no aarch64 cores. A system the board cannot run stays in the grid, disabled, with the sentence "Not playable on this platform" and no Play button. The list is per board.
11. **The first tag that contains a Pi image waits for a proven rollback on the Pi 4.** A bad update has to boot back to the previous slot, on the real board, through tryboot / `autoboot.txt`. The Pi 5 is not part of that gate.

### 1.1 Resolved 30 Nov 2026

Mark answered the questions in the first draft. They are the decisions above, not still open.

| # | Question | Answer |
|---|---|---|
| 1 | Which boards are here, and which comes first? | Both a Pi 5 and a Pi 4 are here. Start with the Pi 4. One image still covers both at the end. |
| 2 | Pi 4 disk | A USB SSD and an SD card are already installed. Daily use is the USB SSD. The SD card is the first flash or the installer. |
| 3 | Plex on the Pi image | Basic system only. The TV player and the backup Plex Media Server are not built in. They become optional Store apps. |
| 4 | Systems that are too heavy | They stay visible and disabled, with "Not playable on this platform" and no Play button. |
| 5 | First tag with a Pi image | Only after a bad update has rolled back on real hardware. The Pi 4 is that hardware. |

---

## 2. Base

### 2.1 Debian userspace, Raspberry Pi kernel

Raspberry Pi OS 64-bit, release dated 30 Nov 2026, is Debian 13 (trixie) with Raspberry Pi's kernel 6.18, and the download page lists both the Pi 4 and the Pi 5. That is the combination that actually boots both boards today.

Debian's own Raspberry Pi cloud image is a different thing. The image `debian-13-raspi-arm64-20260826-2582` installs Debian's `linux-image-arm64` 6.12.105 and `raspi-firmware` 1.20240424, firmware from April 2024. A November 2026 test of Debian's backports kernels on a Pi 5 (PiRogue) found that 7.0.13 still reached userspace and 7.1.3 did not. The x86 image pins a still newer backports kernel (`7.3.4-1~bpo13+1` in `image/pins.env`). That pin is not a Pi 5 boot plan.

So the Pi image is:

| Piece | Source | Why |
|---|---|---|
| Userspace | Debian 13 arm64, snapshot `20261127T143920Z`, the same pin as x86 | One userspace, one package snapshot, `SOURCE_DATE_EPOCH` unchanged |
| Kernel | `linux-image-rpi-v8` and `linux-image-rpi-2712` from `archive.raspberrypi.com`, versions pinned in `pins.env` | These are the kernels Raspberry Pi OS boots. Both packages are installed into the one image |
| Boot firmware and DTBs | `raspi-firmware` from the same Raspberry Pi archive, pinned | Debian's package is the April 2024 firmware (`1.20240424`). Raspberry Pi OS tests the kernel and the firmware together, and that is the pair this image pins. |
| Mesa | The x86 pin (`26.1.6-1~bpo13+1`) when that version exists for arm64 in the snapshot. Otherwise the Mesa in the snapshot that still ships `v3d` and `v3dv`, and the chosen version is written into `pins.env` | 3D is Mesa. The kernel's `vc4` driver does display and HDMI |
| Everything else | The x86 package list, minus the Intel and AMD pieces below | cage, Chromium, RetroArch, BlueZ, iwd, PipeWire, Plymouth, systemd |

Packages the Pi image does not install: `intel-media-va-driver-non-free`, `firmware-intel-graphics`, `firmware-amd-graphics`, `intel-microcode`, `amd64-microcode`, `firmware-sof-signed`. The Pi image does install `firmware-brcm80211` (already on the x86 list) for the onboard Wi-Fi and Bluetooth.

`couchbox-render-mode` today treats `i915`, `xe`, `amdgpu`, `radeon`, `nvidia`, and `nouveau` as a full GPU. On a Pi the DRM driver is `vc4` (display) and `v3d` (3D). Both names join that list, so a Pi with a working KMS device is `full`. QEMU's virtio GPU stays `lite`.

Wi-Fi country is not baked in. Ethernet works without one. The first-run Wi-Fi step is where the country gets set, because the brcmfmac firmware wants a regulatory domain.

### 2.2 Page size, and why one image still works

Raspberry Pi's kernel docs: `kernel_2712.img` is built from `bcm2712_defconfig`, uses 16K pages, and is what the Pi 5 firmware loads when the file is present. `kernel8.img` is built from `bcm2711_defconfig`, uses 4K pages, runs on the Pi 4, and also runs on the Pi 5. On a Pi 5 the firmware prefers `kernel_2712.img` and falls back to `kernel8.img` only when the 16K file is absent. A `kernel=` line in `config.txt` overrides that.

Debian arm64 userspace is built for 4K pages. It runs on a 16K kernel except where a program assumes a 4K page (Chromium has hit this class of bug on the Pi 5 before; a libretro core can too). The image ships both kernels from the first build, so the end state is still one image. The Pi 4 boots `kernel8.img` (4K pages). That is the kernel A2 proves. The Pi 5's 16K kernel is checked when that board is brought up (A8). If couchbox-core or Chromium faults on 16K pages, the same image's `config.txt` gains `kernel=kernel8.img` under `[pi5]`, and the Pi 5 runs the 4K kernel. That is a performance step down, and it is still one image. Splitting into two flash images is the step after that fallback fails, and it is not the plan.

### 2.3 mkosi, and what is reproducible

`mkosi` 27.1 takes `Architecture=arm64`. The man page says a foreign architecture needs a registered user-mode emulator. On an x86 machine that is `qemu-user-static` with the `qemu-aarch64` binfmt. `mkosi` then runs the arm64 maintainer scripts under QEMU. The Debian `.deb` payloads themselves are the bytes from the snapshot either way. The parts that change under emulation are maintainer scripts (they see an emulated `uname`, and some of them fail) and anything this repo compiles: the .NET publish and the DKMS modules for `xpadneo` and `xone`.

The release build does not use that path. GitHub-hosted `ubuntu-24.04-arm` runners have been generally available for public repositories since 7 Aug 2025 (4 vCPU, 16 GB RAM, 14 GB SSD in GitHub's runner table) and for private repositories since 29 Jan 2026. The arm64 job runs there. `dotnet publish` then produces linux-arm64 binaries because the SDK is running on arm64. DKMS builds against the Pi kernel headers on the same runner.

A developer on an x86 machine can still pass `--arch arm64`. `build.sh` checks for `qemu-aarch64` binfmt and says, in one sentence, that this build is not the release build. The .NET publish on that path passes `-r linux-arm64` so the binary is not built by running the compiler under QEMU.

The published image stays reproducible for the same reasons as x86: the Debian snapshot, `SOURCE_DATE_EPOCH`, the pinned .NET SDK, and the pinned core archive hash. The Raspberry Pi packages are pinned by version next to those. A binfmt build is allowed to differ in timestamps inside DKMS modules. It is not uploaded as a release.

GitHub's runner table lists 14 GB of SSD for `ubuntu-24.04` and for `ubuntu-24.04-arm`. The disk image is a sparse file of about 18 GiB. The x86 job already builds that kind of image on the x86 runner. The arm64 job uses the same sparse file, deletes the mkosi work directory after the image exists, and compresses in place. If the arm64 runner runs out of disk, the job moves to a larger GitHub-hosted runner. It does not switch the release to a binfmt build to save space.

### 2.4 One script

`./build.sh` with no flag builds the x86-64 image, as it does today. `./build.sh --arch arm64` builds the Pi image. The script writes `image/mkosi.conf.d/50-arch.conf` the same way it already writes `50-version.conf`: `Architecture=arm64` or `Architecture=x86-64`. Package lists that differ live in mkosi drop-ins with a `[Match] Architecture=` section. There is no second build script and no copy of `mkosi.conf`.

The output names are in §3.5.

---

## 3. Boot and A/B updates

### 3.1 What the x86 box does

The x86 disk is GPT: a 1 GiB EFI system partition, root A, root B labeled `_empty` until an update, and `/var`. The kernel is a UKI. `systemd-sysupdate` writes `couchbox_<version>_<uuid>.root.gz` into the empty root slot and `couchbox_<version>.efi` onto the ESP with `TriesLeft=2`. `couchbox-update bless` runs `systemd-bless-boot good`, which renames that UKI using the EFI variable `LoaderBootCountPath`. That variable is set by an EFI boot loader. The Pi firmware does not set it. `systemd-bless-boot` on a Pi would have nothing to rename.

The payload is gzip because systemd 257's importer decompresses xz, gzip, and bzip2, and does not decompress zstd. The Pi payloads stay gzip for the same reason.

### 3.2 The three boot options

| | Pi firmware tryboot | U-Boot | Community UEFI |
|---|---|---|---|
| Pi 4 | Supported. `autoboot.txt` plus `tryboot_a_b=1` selects a whole boot partition for one boot. | Mainline U-Boot runs on the Pi 4. Boot counting would be U-Boot's counter, which systemd-sysupdate does not speak. | pftf/RPi4 is still publishing builds (v1.51 tracks EDK2 stable202602, March 2026). It is a UEFI firmware for the Pi 4. |
| Pi 5 | The same `autoboot.txt` mechanism. The Pi 5 bootloader treats a FAT partition with `config.txt` as bootable. | Mainline U-Boot runs on the Pi 5 too, and it is a second bootloader to pin and update. | pftf has no Pi 5 firmware. Pete Batard wrote in August 2025 that Pi 5 binaries appear there only after the platform is in EDK2, and that the pftf developers are not going to do that work. Community forks exist (`NumberOneGit/rpi5-uefi`, `greyltc/rpi5-uefi`). Their own table lists RP1 Ethernet and the fan as not working in firmware, and the fork's maintainer says they will not keep it going alone. |
| Display, CEC, HEVC | The downstream Pi kernel, the `vc4` KMS driver, HDMI-CEC, and the HEVC decoder all come up on the device tree this firmware boots. | Same kernel, if the boot script loads it. Extra code between the firmware and the kernel. | The UEFI display path is a framebuffer (GOP). KMS, V3D, and CEC want the Pi device tree and the Pi kernel. That is a different display stack from §4. |
| A/B switch | One file, `autoboot.txt`, on a partition the update does not replace. | U-Boot environment. A custom hook. | systemd-boot could work, and then the x86 bless path would work, on a board whose GPU path is the wrong one. |
| Verdict | **Use this on both boards.** | Leave it. | Leave it on both boards. A UEFI-only Pi 4 would fork the updater from the Pi 5. |

The choice is the same on both models: the Pi firmware. The Pi 4's UEFI port is real, and it is the wrong display stack for this appliance.

### 3.3 How tryboot maps onto sysupdate

Raspberry Pi's `autoboot.txt` example is the layout below. `tryboot_a_b=1` makes the one-shot tryboot flag pick a partition, and the firmware then loads that partition's normal `config.txt`. The flag is cleared before the kernel starts. `/proc/device-tree/chosen/bootloader/tryboot` is 1 on that boot. The values are 32-bit big-endian integers; `cat` does not show them.

A good boot is still the launcher-health signal the x86 image already uses. `couchbox-update bless` keeps the `fail-health` check. On a Pi it does not call `systemd-bless-boot`. It rewrites `autoboot.txt` so the slot that just booted becomes the `[all]` `boot_partition`, and the other slot becomes the `[tryboot]` partition. The file is written to a temporary name, synced, and renamed. The stock `systemd-bless-boot.service` stays masked, as it is on x86, so a boot that reached multi-user and then failed the launcher check is not marked good.

The reboot that starts the new slot has to pass the string `0 tryboot` through to the kernel. Raspberry Pi's documented command is `reboot "0 tryboot"`. `couchbox-update reboot` on x86 is `systemctl reboot`, which does not set that flag. After an apply, the Pi helper's reboot passes the flag. A later reboot, once bless has run, is an ordinary reboot. A3 checks that the new boot sees tryboot equal to 1. If logind swallows the argument, the helper calls the reboot syscall with that argument itself.

What the two boot counts mean:

| | x86-64 | Pi 4 and Pi 5 |
|---|---|---|
| Provisional boots | 2, counted in the UKI file name by systemd-boot | **1.** The firmware consumes tryboot before the kernel runs. There is no second try. |
| Healthy | `systemd-bless-boot good` renames the UKI | `autoboot.txt` is swapped |
| Crash or reboot before bless | The next boot consumes another try, then the old slot | The next boot is the old slot |
| Hang with no reboot | Sits there, on x86 too, until something reboots it | Same. Power-cycling comes back to the old slot, because tryboot is already gone. The Pi hardware watchdog is enabled (`RuntimeWatchdogSec`) so a kernel hang reboots into the old slot. A userspace hang that leaves systemd running does not trip that watchdog. The Pi image adds a timer: if the launcher has not blessed within 3 minutes, the box reboots once, which rolls back. |
| Pull the plug before the first reboot after apply | The new UKI is already the default entry | The old slot stays the default. The update is sitting in the inactive slot until Settings reboots with tryboot. |

That one-try behaviour is the firmware's. Faking a second try with a counter file is extra machinery, and this release does not add it.

Pi 4 revision 1.0 and 1.1 reset the power supply on reboot and store the tryboot flag in the EEPROM, so a write-protected EEPROM on those two revisions drops the flag. Later Pi 4 boards and the Pi 5 do not have that constraint. A3 uses a current Pi 4B, not a rev 1.0.

The EEPROM is the Pi's boot ROM update, stored on the board. The Pi 5 EEPROM has its own A/B slots for that bootloader. Couchbox updates do not write the EEPROM. A Pi 4 whose EEPROM is older than the 2020-09-14 default release does not boot a GPT disk (that release notes "Add support GPT and Hybrid MBR partition tables"). A board that fails A2 gets one EEPROM update from Raspberry Pi Imager, then the Couchbox image. Current boards already have this.

### 3.4 Partition layout

GPT, same as x86. The Pi 4 EEPROM has booted GPT since the 2020-09-14 default release, and it looks for an EFI system partition or a Microsoft basic-data partition when it hunts for FAT. The Pi 5 bootloader boots GPT. The three FAT partitions use the EFI system partition type so the bootloader accepts them. A2 is the test that a real Pi 4 and a real Pi 5 boot this table. The root type is the discoverable-partitions GUID for arm64 root (`B921B045-1DF0-41C3-AF44-4C6F280D3FAE`), which systemd-repart writes when `Architecture=arm64` and `Type=root`.

| # | Filesystem | Label | Size | What it is | Updated? |
|---|---|---|---|---|---|
| 1 | FAT | `autoboot` | 64 MiB | `autoboot.txt` only, plus the minimum file the bootloader needs to call the partition bootable (`config.txt` on a Pi 5, `start4.elf` on a Pi 4) | Never. Bless rewrites `autoboot.txt` in place. |
| 2 | FAT | `boot_<version>` of slot A | 512 MiB | Firmware files, both kernels, DTBs, overlays, `config.txt`, `cmdline.txt` with `root=PARTLABEL=couchbox_<version>` | Yes, when this slot is the inactive one |
| 3 | FAT | `_empty` until an update writes slot B's boot | 512 MiB | Same shape as partition 2, for the other slot | Yes, when this slot is the inactive one |
| 4 | ext4 | `couchbox_<version>` | 6 GiB | Root A, read-only | Yes, as a pair with its boot partition |
| 5 | ext4 | `_empty` | 6 GiB | Root B | Yes, as a pair with its boot partition |
| 6 | ext4 | `var` | 4 GiB, then grown | `/var` | Never |

`cmdline.txt` on each boot partition points at that slot's root label, the same `root=PARTLABEL=couchbox_<version>` string the x86 UKI uses. `/var` and `/home` are unchanged: `/home` is a symlink onto the data partition, and settings, saves, the Chromium profile, and the games cache survive an update.

The x86 ESP was 1 GiB because it holds UKIs. A Pi boot partition holds two kernels and the overlays. 512 MiB is the starting size. If the files do not fit, A2 raises it and the image grows with it. The bootloader looks for an EFI system partition or a Microsoft basic-data partition. All three FAT partitions start as the EFI type. If a board ignores partition 1 when three EFI partitions are present, partition 1 stays the EFI type and the two slot partitions become basic-data. A2 is the test of that table on a real Pi 4 and a real Pi 5.

The raw image is about 18 GiB (64 MiB + 512 MiB + 512 MiB + 6 + 6 + 4). A daily disk should be 64 GiB or larger so `/var` has room after it grows. The first-flash SD card can be 32 GiB and will have little `/var`.

```mermaid
flowchart TD
  ROM["EEPROM boot ROM"] --> P1["Partition 1: autoboot.txt"]
  P1 -->|"[all] boot_partition"| GOOD["Committed boot partition and its root"]
  P1 -->|"reboot 0 tryboot"| TRY["The other boot partition and its root"]
  TRY -->|"launcher healthy: rewrite autoboot.txt"| GOOD
  TRY -->|"reboot before bless, or the 3 minute timer"| GOOD
```

### 3.5 Artifact names, one image for both boards

One flash image covers both boards because both kernels and both DTBs sit in each slot's boot partition, and `config.txt` uses the Pi firmware's `[pi4]` and `[pi5]` filters. The running model comes from the device tree. `/etc/couchbox/board` contains `rpi` on every Pi and `x86_64` on the PC image. Games and the Plex help text read the model. The updater reads `board`, so a Pi and a PC never fetch each other's files.

Per-board flash images (`couchbox-<version>-pi4.img.zst` and `...-pi5.img.zst`) would double the build and create a wrong-file mistake for a small gain. The page-size fallback in §2.2 stays inside the one image. Two images become the plan only if that fallback is not enough, which is a later decision, after A2.

| File | Who uses it |
|---|---|
| `couchbox-<version>.img.zst` | x86-64 flash image. The name stays, so the existing flash notes stay true. |
| `couchbox-<version>-rpi.img.zst` | The Pi flash image, Pi 4 and Pi 5. |
| `couchbox_<version>_<uuid>.root.gz` | x86 root slot. Unchanged. |
| `couchbox_<version>.efi` | x86 UKI. Unchanged. |
| `couchbox_<version>_<uuid>.root-rpi.gz` | Pi root slot. |
| `couchbox_<version>_rpi.boot.gz` | Pi inactive boot partition (the FAT). |
| `SHA256SUMS` | One file for the whole tag. |

`update_check.py` on x86 requires a `couchbox_<version>_<uuid>.root.gz` and a `couchbox_<version>.efi` before it offers a version. `root-rpi.gz` does not match that pattern. The Pi check requires `root-rpi.gz` and `_rpi.boot.gz`, and it does not require the UKI. A tag that contains both sets is offered to both machines, and each machine downloads its own pair. A tag with only the x86 files is invisible to a Pi. A tag with only the Pi files is invisible to the PC.

`couchbox-update` writes its sysupdate definitions at apply time, in `/run/sysupdate.d`, which it already does. On `board=rpi` the root transfer matches `couchbox_@v_@u.root-rpi.gz` and `MatchPartitionType=root`. A second transfer matches `couchbox_@v_rpi.boot.gz` onto the inactive FAT partition. The inactive root and the inactive boot partition are both labeled `_empty`, so the boot transfer also sets `MatchPartitionType` to the FAT partition's GPT type. The root transfer never sees the FAT slot, and the boot transfer never sees the root slot. There is no transfer onto `/EFI/Linux`. `Verify=no` stays until M8 signs `SHA256SUMS`, same as x86.

---

## 4. Display and video

Both boards use the kernel's `vc4` driver for HDMI and KMS, and Mesa's `v3d` / `v3dv` for 3D. Raspberry Pi OS enables this with `dtoverlay=vc4-kms-v3d`. The Pi image does the same. cage and Chromium then have a real DRM device, which is what `full` render mode means. The launcher's lite path (no shadow, no blur) is for QEMU, not for a Pi that brought `vc4` up.

The default mode is 1080p60 on HDMI0. A 4K compositor on a Pi 4 makes the launcher itself expensive, and the TV scales 1080p. A 4K video can still be a KMS plane on top of that mode if a later player and cage pass a dmabuf through. That is not part of the Pi bring-up. HDR on the Pi 5's HDMI port is the same situation as HDR on the IT15: the port can carry it, and cage in v1 is not an HDR compositor. v1 does not promise HDR.

Vulkan exists (the Pi 5 product page says Vulkan 1.3, the Pi 4 product page says Vulkan 1.0). The launcher and RetroArch on a Pi use OpenGL ES through `v3d`. Vulkan is the fallback if a core fails on GL once, the same shape as the IT15's "Vulkan, then GL" line, reversed because V3DV is the less travelled RetroArch path.

### 4.1 What the silicon decodes

| | Pi 4 Model B | Pi 5 |
|---|---|---|
| 3D | VideoCore VI, Mesa `v3d` | VideoCore VII, Mesa `v3d` |
| H.264 decode | Hardware, up to 1080p60 (product page and the March 2024 datasheet) | **No hardware decoder.** Software only. |
| H.264 encode | Hardware, 1080p30 | **No hardware encoder.** Raspberry Pi's May 2026 note measures software libx264: 1080p30 in real time on a fraction of one Cortex-A76 core. |
| HEVC decode | Hardware, up to 4Kp60, stateless V4L2 | Hardware, 4Kp60, stateless V4L2. The Pi 5 product page lists this and does not list H.264. |
| AV1 / VP9 | No hardware decoder on the product page | No hardware decoder on the product page. A launch-day staff reply said software AV1 should manage 1080p and would not manage 4K. |

These limits apply to a Plex app if one is added later from the Store (§5). They are not acceptance tests for the Pi image. A 1080p H.264 file can be decoded in hardware on a Pi 4, and in software on a Pi 5. A 4K H.264 file is the wrong file for either board. A 4K HEVC file can use the hardware decoder only when the player talks to the stateless V4L2 device. Debian's `chromium` package is not Raspberry Pi's Chromium fork, and that fork is where the V4L2 decode patches live. Measuring that is part of the Store follow-up, not a Pi milestone.

Audio for the launcher is stereo PCM out of HDMI through PipeWire. Bitstream of TrueHD or DTS is not a claim for this image.

### 4.2 What a later Plex app would be able to play

| File | Pi 4 | Pi 5 |
|---|---|---|
| 1080p H.264, direct play | The hardware can do it, if the app uses that decoder. Software decode of 1080p will spin the fan. | Software decode. Realistic for one 1080p stream. |
| 4K H.264 | The hardware decoder stops at 1080p60. | No hardware decoder. Software 4K is not a living-room experience on either board. |
| 4K HEVC, direct play | Hardware can do 4Kp60, if the app uses the stateless decoder. | Same. |
| A file the app cannot direct-play | A backup server on the Pi will not transcode it into shape (§5.2). The house's primary server still can. | Same. |

---

## 5. Plex is not in the Pi image

Decided 30 Nov 2026. The Pi image is the basic system: the launcher, Games, Status, Settings, updates, CEC, and the pad. It does not install Plex HTPC, it does not download Plex Media Server, and the home row has no Plex tile. The x86 image is unchanged and still has that tile.

Plex comes back only as an optional app from the Couchbox Store. The Store design is draft [PR #5](https://github.com/007darkmatter5/Couchbox/pull/5), file `docs/store.md` on branch `docs/store-design`. This doc does not edit that PR. The dependency is:

- Store apps install onto `/var` and survive an A/B slot swap (Store design §3 and §4). A Pi Plex install has to live there. The read-only root stays free of Plex.
- Mark adds catalog entries himself, and the shipped catalog starts empty (Store design §5 and §12). There is no Plex entry until he adds one.
- The Store design, as written, keeps the Plex tile and Plex HTPC as built-in pieces and says they must not be Store duplicates (Store design §2, and the appendix note on RetroArch and Plex HTPC). That is true on the x86 image. It is not true on the Pi image, which has no Plex tile. A follow-up to the Store, after PR #5 is accepted, has to allow a Pi entry. That follow-up is not a slice in §9.
- The Store installs Flathub flatpaks. The helper refuses a ref that is not in the catalog. Plex's arm64 server package is a `.deb` from `repo.plex.tv`, which that helper does not install. How a Pi entry is packaged is open question 2.

Until that entry exists, the Pi launcher has no Plex tile. No milestone below is blocked on playback, hardware decode, or a backup server. Those are deferred with the Store app.

### 5.1 The client, when the Store app exists

The x86 image installs Plex HTPC with `flatpak install flathub tv.plex.PlexHTPC`. Flathub's appstream for that app, checked 30 Nov 2026, names the bundle `app/tv.plex.PlexHTPC/x86_64/stable` and the runtime `org.freedesktop.Platform/x86_64/23.08`. There is no arm64 ref in that response.

Plex staff confirmed it in 2026. On 16 June 2026, asked whether the Linux desktop apps exist for arm64, BigWheel wrote "it is not ARM 64" and that they did not know of an ETA. gbooker02 wrote the same day that an arm64 build is unlikely until a future generation of the desktop apps, and not soon. On 5 March 2026, asked for an aarch64 Flathub build for a Pi 5, gbooker02 wrote that it is possible with the current apps and not to hold one's breath. The March thread was closed on 12 June 2026 with no build.

So a Store entry cannot be that flatpak on a Pi. The button would fail. The Pi image does not offer "Download Plex HTPC" either.

### 5.2 Backup Plex Media Server, when a Store entry exists

Plex ships a 64-bit ARM server package. The current apt repo is `https://repo.plex.tv/deb/` with the `PlexSign.v2.key` key, and the arm64 deb installs on Debian. People run it on Pi 4 and Pi 5. The package is real. The Pi image does not install it.

Hardware transcoding is not. Plex's own support article, "Using Hardware-Accelerated Streaming", describes Intel Quick Sync and NVIDIA on Linux. It does not mention VideoCore. On 9 May 2026 a forum regular, answering a Pi 4 owner with a Plex Pass and no hardware-acceleration checkbox, wrote that Plex Media Server does not support hardware-accelerated transcoding on ARM devices, with Apple Silicon Macs as the exception they named. The same answer is in the April 2025 thread. A feature request exists. It is not a feature.

The Pi 5 makes that structural. Plex's usual transcode target is H.264, and the Pi 5 has no H.264 encoder. A future Plex that spoke V4L2 still could not hardware-encode the common case on a Pi 5. Software transcoding a video while the same box is the TV is the wrong job for these boards.

If a Store entry for the server is added later, it is direct-play only: hardware acceleration stays off, and the software transcode limit is set to zero. Status would say "Backup: direct play only". Other TVs that need a transcode do not get one from this box. The primary server remains the place that transcodes. The x86 image's Plex Pass probe and Quick Sync path stay on the PC. There is no Quick Sync on these boards.

Watch-history sync and tile-level failover in [design.md](design.md) §8.4 would apply only after that entry exists. They are not part of the basic Pi image.

---

## 6. Games

[games.md](games.md) is the games design: SMB share, cache on `/var`, libretro-thumbnails, one core per system, no emulator menu. This section only changes the core file, the video driver, and which systems are honest on each board. The grid, the PIN, and the cache rules stay.

### 6.1 cores.lock per architecture

`config/cores.lock` is the x86_64 stable set, RetroArch 1.20.0, from `https://buildbot.libretro.com/stable/1.20.0/linux/x86_64/RetroArch_cores.7z`. That stable directory, checked 30 Nov 2026, contains `x86` and `x86_64` and nothing else.

aarch64 cores are published as nightlies at `https://buildbot.libretro.com/nightly/linux/aarch64/`. The Pi image uses `config/cores.arm64.lock`, same key format, different URL. The pin is a dated file, for example `2026-11-29_RetroArch_cores.7z`, plus its sha256. The pin is never the `latest` directory, because that directory changes every day. `scripts/fetch-cores.sh` learns `--arch` and reads the matching file. CI fails if the URL is gone. It does not slide forward to a newer nightly. A vanished file is a manual re-pin.

Debian's `libretro-*` packages are a third set of versions with no relationship to either lock file. The image does not use them.

The hash is filled in when A5 pins a file. This doc does not invent one.

### 6.2 Which systems, per board

These are starting defaults, not measurements. A5 plays a short list on each board and moves a row if the board disagrees. The core names are the ones in [games.md](games.md) §8. The video driver on both Pis is `gl`. Internal resolution is 1×. The IT15's 2× for PS1 and PSP is not the Pi default. PS1 at 2× on a Pi 5 is an A5 experiment.

"On this board" means Play is offered and no badge. "May run slowly" is the badge from games.md, and Play is offered. "Not playable on this platform" is a disabled row, decided 30 Nov 2026. The game stays in the grid. The tile can be highlighted so the sentence can be read. That sentence is the exact string "Not playable on this platform", and there is no Play button. Activate does nothing. A folder the scanner does not know is still Unsorted.

The lists live beside the system table, one per board (`config/games/boards/pi4.toml` and `config/games/boards/pi5.toml`). The running model comes from the device tree. A5 checks the Pi 4 list on the Pi 4. The Pi 5 list ships in the same image and is checked when that board is brought up.

| System | Pi 4 | Pi 5 |
|---|---|---|
| NES, SNES, GB, GBC, GBA, Master System, Game Gear, Genesis, Sega CD, 32X, PC Engine, PC Engine CD, Neo Geo, Atari 2600 / 7800 / Lynx, and the other small systems in games.md | On this board | On this board |
| Arcade (FinalBurn Neo) | On this board. A5 checks a CPS3 game. | On this board |
| PlayStation | On this board, 1× | On this board, 1× |
| DOS (DOSBox-Pure, typical zip games) | On this board | On this board |
| Nintendo DS | May run slowly | On this board |
| Nintendo 64 | May run slowly | On this board, 1× |
| PSP | May run slowly | On this board, 1× |
| Saturn | May run slowly | May run slowly |
| Dreamcast | May run slowly | May run slowly |
| MAME (a folder actually named `mame`) | May run slowly | May run slowly |
| GameCube | Not playable on this platform | May run slowly. Lighter games only. |
| Wii | Not playable on this platform | Not playable on this platform |
| PlayStation 2 | Not playable on this platform | Not playable on this platform |
| 3DS | Not playable on this platform | Not playable on this platform |

Lite mode on a Pi that has no `vc4` device uses the games.md lite rule: cartridge systems can launch on GL, and N64, disc systems, arcade, and DOS say "This box has no graphics chip for that system." A Pi that reached `full` does not take that path.

The cache ceiling in games.md is 100 GiB, and the cache never eats the last 8 GiB of `/var`. The Pi board default lowers the ceiling to 32 GiB. The PIN page can raise it. On the Pi 4 that ceiling applies to the USB SSD, which is where `/var` lives after install. A 32 GB SD card does not have the room, which is one reason the card is not the daily disk.

---

## 7. CEC, controllers, storage, power

### 7.1 CEC

The Pi 4 datasheet says both micro-HDMI ports support CEC. The Pi 5 has the same two micro-HDMI ports and the same kernel CEC device. The driver is part of `vc4` and shows up as `/dev/cec0` (HDMI0) and `/dev/cec1` (HDMI1). libcec and the kernel CEC API both work. No Pulse-Eight dongle.

The living-room cable goes in the micro-HDMI jack next to the USB-C power jack. A2 checks that this jack is the one that creates `/dev/cec0`, and the docs for flashing say "this jack" only after that check. The other jack is left unused in v1.

The input path is the pluggable CEC source [design.md](design.md) §6 already describes. On a Pi it binds to `/dev/cec0` instead of the USB adapter. The IT15 image is unchanged and still needs the adapter, in M9. A Pi image can ship the CEC source in A5, because the hardware is on the board. TV power and input switching are part of that source, and A5 includes "the Pi turns the TV on and selects its HDMI input" as a pass/fail, not as a hope.

### 7.2 Controllers

The pad path is the x86 path: `xpad` for wired Xbox controllers, BlueZ for Bluetooth, `xpadneo` for Xbox-over-Bluetooth rumble, `xone` best-effort for the Xbox Wireless Adapter. The root is read-only, so DKMS runs at image build time, as it already must on x86. The Pi image has two kernel packages installed, and the modules are built for both, because one image has to boot either board.

Onboard Bluetooth is the CYW43455, with `firmware-brcm80211`. Pairing stays on Settings → Controllers. A Bluetooth pad and a wired pad are both in A5. The adapter firmware for `xone` is still downloaded on the box, not shipped.

### 7.3 Storage on the Pi 4

Decided 30 Nov 2026. Mark's Pi 4 already has a USB SSD and an SD card installed. Daily use runs from the USB SSD. The SD card is the first flash and the recovery installer. The Pi 5's disk is not chosen (open question 1).

`/var` is the only partition written every day: journal, Chromium profile, games cache, saves, and art. The two roots are read-only. After install, `/var` is on the SSD. An SD card that held `/var` every day would be the wear problem, so the card does not stay the daily disk.

The Couchbox GPT layout from §3.4 (autoboot, two boot slots, two roots, `/var`) lives on the SSD. tryboot and systemd-sysupdate run on that disk. The SD card is not an A/B slot, and an update does not write it. systemd-repart grows `/var` on whichever disk actually booted, as on x86. journald on the Pi image is capped (`SystemMaxUse=256M`).

The EEPROM setting `BOOT_ORDER` is a 32-bit value. Each nibble is a boot mode, tried from the low nibble upward. `0x1` is the SD card, `0x4` is USB mass storage, `0xf` starts the list again. A Pi 4 that still has the SD-first order (`0xf41`: SD, then USB) will boot the card whenever the card is inserted, and the SSD will never be the daily disk. The install sets `BOOT_ORDER=0xf14`: USB, then SD, then start again. That write happens once. Later Couchbox updates do not touch the EEPROM.

USB mass storage boot, and GPT boot, have been in the Pi 4 default EEPROM since the 2020-09-14 release. If this board's EEPROM is older than that, or USB is missing from `BOOT_ORDER`, the installer stops and names Raspberry Pi Imager as the one-time bootloader update. A Pi 4 rev 1.0 or 1.1 with a write-protected EEPROM cannot store the boot-order change, and cannot store the tryboot flag either (§3.3). A3 records the EEPROM version on Mark's board.

Two ways onto the SSD:

1. **From the SD card.** This is the path for the board that already has both disks in it. Write `couchbox-<version>-rpi.img.zst` to the SD card with Raspberry Pi Imager or `dd`. Boot it. The first screen sees the USB SSD and offers "Install Couchbox onto the USB disk. This erases that disk." Confirming writes the same image to the SSD, grows `/var` there, sets `BOOT_ORDER=0xf14`, and reboots. The next boot comes from the SSD. The SD card stays inserted. If the SSD is missing, the firmware falls through to the card. The card boots the installer and says the USB disk is not available. It does not quietly become the daily system again.
2. **Straight to the SSD**, from another computer, with the same boot order set before the first power-on (Imager can write the EEPROM, or the SD installer can set the order without copying). The card can then be blank, or it can hold a second copy for recovery.

A3 is done when both disks are inserted, a power-on lands on the SSD, and `/var` is that disk's data partition. Removing the SSD still boots the installer from the card.

A USB SSD can be slow to appear. `USB_MSD_DISCOVER_TIMEOUT` is how long the bootloader waits for a USB disk before it tries the next mode. The documented default is 20 seconds, and the minimum is 5. If the firmware gives up and boots the card while the SSD is plugged in, A3 raises that one value and records the number that made the SSD win. The daily rule stays: both disks in, the SSD boots.

A USB SSD draws from the Pi 4's 5V rail, and so does the card. If the firmware sets an undervoltage bit, Status shows it. The fix is the official 15W supply or a powered enclosure, not a software change. A3 records whether this enclosure needs its own power.

This release does not put `/var` on a second disk from the OS slots. One daily disk, the SSD, the same shape as the x86 image.

### 7.4 The Pi 5 disk, and power

The Pi 5 can boot an SD card, a USB SSD, or an NVMe drive on the official M.2 HAT (EEPROM boot mode `0x6`). None of those is chosen. The image build does not wait. The milestone that boots the Pi 5 does (§9, A8).

The Pi 4 board Mark already runs is the one A2 uses, with the supply that is already on it. The official 15W USB-C supply (5.1V at 3A) is the fallback if A3 sees undervoltage. The Pi 5's official 27W supply and Active Cooler matter when that board is brought up, especially if its disk is an NVMe HAT. They are not part of the Pi 4 shopping list. The image does not overclock. Status shows CPU temperature. A throttle looks like a game that was fine and then is not. A6's evening on the Pi 4 is where that shows up.

---

## 8. CI and the release

### 8.1 Matrix

| Job | Runner | What it does |
|---|---|---|
| Unit tests | `ubuntu-24.04` (the existing job) | `dotnet test` and the scripts. These are architecture-neutral. |
| x86 image | `ubuntu-24.04` | Unchanged: build, QEMU, screenshot, update-and-rollback. |
| arm64 image | `ubuntu-24.04-arm` | `./build.sh --arch arm64`. Uploads `couchbox-<version>-rpi.img.zst`, the `root-rpi` and `boot` payloads, and `SHA256SUMS`. |
| arm64 userspace boot | `ubuntu-24.04-arm` | Boots a **virt** image, not the Pi image. See §8.2. |
| Release | both runners, one tag | §8.3. |

`image.yml` grows the arm64 jobs. A failure in the arm64 build fails the workflow. It does not get skipped as experimental once A2 has booted the Pi 4. Before that, the job can be `continue-on-error` for the first PRs that only add the script switch. The release workflow never uses `continue-on-error`.

### 8.2 What QEMU can test

`qemu-system-aarch64 -M virt` boots a generic arm64 UEFI machine (AAVMF, virtio disk, virtio GPU). It does not run the Pi EEPROM, does not read `autoboot.txt`, and has no `vc4`, no V3D, no HDMI-CEC, no RP1, and no HEVC decoder. The Pi kernel in the release image is the wrong kernel for `-M virt`.

QEMU's `raspi4b` machine is not a substitute. The QEMU docs list it as a Cortex-A72 with 2 GiB of RAM. The source for that machine disables the PCIe, RNG, thermal, and GENET Ethernet nodes in the device tree. QEMU has no Pi 5 machine: the BCM2712 SoC entry is empty, and those models are not created. tryboot cannot be exercised there.

So CI builds a third image, profile `virt`, from the same arm64 userspace and the same couchbox payload, with Debian's `linux-image-arm64` and systemd-boot. That image is booted with `-M virt`. It proves the launcher comes up, lite render mode is selected (virtio), the health endpoint answers, and the update checker ignores an x86-only `SHA256SUMS`. It is a CI artifact. It is not in the GitHub release.

The tryboot rewrite is a unit test of the `autoboot.txt` writer: given "slot B just booted and the launcher is healthy", the file on disk swaps, and a failed health check leaves the file alone. The reboot into that slot is A4, on the Pi 4's USB SSD. HDMI is A2. CEC is A5. Video decode is deferred with the Store Plex app (§5).

The x86 update-and-rollback QEMU job stays the test of systemd-sysupdate itself.

### 8.3 One tag, both releases

The tag stays `vX.Y.Z`. The release workflow keeps `--prerelease` and `--latest=false`, and it still refuses `v0.1.0-m1-test`. It builds the x86 image and the Pi image, then publishes one release whose assets are the union of the table in §3.5. One `SHA256SUMS` covers every file. The notes say which file is the PC stick and which file is the Pi stick.

A Pi never selects a release by the word "Latest", and neither does the PC. Both keep using the releases API, pre-releases included, which `update_check.py` already does. The new code on the Pi is the filename filter, not a second update channel.

Decided 30 Nov 2026. The first tag that contains a Pi image is A7, and only after A4 has rolled a bad update back on the Pi 4. The Pi 5 is not part of that gate. Until A7, x86 releases keep shipping without Pi assets, and a Pi that someone flashed by hand sees no update. A later tag may carry the same image after the Pi 5 rollback in A8. The asset names do not change between those tags.

---

## 9. Milestones

No slice here is a release by itself. A7 is the first tag that may contain a Pi image, and only after A4. The Pi 4 is the board for A2 through A7. The Pi 5 is A8. Plex is not a slice. It waits on the Store ([PR #5](https://github.com/007darkmatter5/Couchbox/pull/5)) and on open question 2.

| Slice | Done when | What Mark provides |
|---|---|---|
| **A1** | This doc, including §1.1, is accepted. | The Pi 4 he already has, with its USB SSD and SD card. A micro-HDMI cable and a TV. The Pi 5 stays on the shelf. |
| **A2** | `./build.sh --arch arm64` produces the image. The Pi 4 boots it from the SD card to the cage + Chromium launcher. `render-mode` is `full`. `getconf PAGESIZE` is 4096. The home row has Games, Status, and Settings, and no Plex tile. The virt QEMU job is green. HDMI0 is identified. RAM on this board is recorded. | The Pi 4 and the SD card. |
| **A3** | The installer copies the image onto the USB SSD, sets `BOOT_ORDER=0xf14`, and a reboot with both disks inserted lands on the SSD. `/var` is the SSD. Pulling the SSD boots the installer from the card. The EEPROM version and any USB discovery wait are written down. | The same Pi 4, both disks, the supply already on it. |
| **A4** | On that SSD: Settings → Update now installs a newer pre-release, the first reboot is a tryboot boot, bless swaps `autoboot.txt`, and a build with `fail-health` comes back to the previous version on its own. A Pi does not offer an x86-only release. An x86 box does not offer a Pi file. | The Pi 4, on the network. |
| **A5** | `config/cores.arm64.lock` is pinned. On the Pi 4, an "On this board" row starts and leaves with the pad. A "May run slowly" row still has Play. A disabled row shows "Not playable on this platform" and has no Play button. CEC from the TV remote moves the launcher. | The Xbox pad he already has. A TV with CEC on. A small ROM set on the existing share. |
| **A6** | The Pi 4, running from the USB SSD, plays a cached game with the share unplugged, stays up for an evening, and does not thermal-throttle into a slideshow. journald stays inside its cap. | The disks already in the Pi 4. |
| **A7** | One `vX.Y.Z` pre-release contains the x86 image, the Pi image, and one `SHA256SUMS`. It is published only after A4. It is not marked Latest. The Pi 4 updates to it from the previous pre-release and ignores the x86 files. | Nothing new, if A4 passed. A5 and A6 can follow the tag. They do not gate it. |
| **A8** | After open question 1 is answered: the Pi 5 boots the same image from the chosen disk to the launcher. `getconf PAGESIZE` is recorded. If the 16K kernel faults couchbox-core or Chromium, `[pi5]` switches to `kernel8.img` and this slice is re-run. Rollback, the same test as A4, is required before a Pi 5 is offered updates. It is not required for the A7 tag. | The Pi 5, and the disk from question 1. |

### 9.1 What is already on the bench

- **Pi 4**, with a USB SSD and an SD card installed. RAM was not stated. A2 records it. 1 GB and 2 GB are too small for this Chromium. If that is the board, A2 stops there and says so.
- **Pi 5**, on the shelf. Its disk is open question 1. No M.2 HAT is assumed.
- A micro-HDMI cable, a TV, and the Xbox pad from the IT15. One pad is enough while one board is on.

No second mini PC. The IT15 remains the x86 reference. Nothing in this list is a new purchase for the Pi 4 slices.

---

## 10. Risks

| Risk | What it does | What we do |
|---|---|---|
| 16K pages fault Chromium or .NET on the Pi 5 | The faster board cannot use its default kernel | A8 switches that board to `kernel8.img` inside the same image. The Pi 4 is already on the 4K kernel. |
| The Store has no arm64 Plex package | The Pi never grows a Plex tile | Accepted for this image. Deferred to the Store follow-up and open question 2. The flatpak button is not on the Pi. |
| A future PMS entry is used like the IT15's transcoder | Other TVs buffer, and the Pi gets hot | The basic image has no PMS. A later entry is direct-play only (§5.2). |
| GPT or USB boot fails on an old Pi 4 EEPROM | The board does not start, or it always boots the SD card | One EEPROM update from Raspberry Pi Imager, then stop touching the EEPROM except for the one `BOOT_ORDER` write |
| Boot order left at SD-first | The card becomes the daily disk and `/var` wears it out | A3 requires both disks inserted and the SSD booting |
| tryboot's one shot is less forgiving than the x86 two tries | A single failed boot rolls back | Documented in §3.3. The 3 minute timer makes a sick-but-running userspace roll back too. A7 waits until A4 has seen that on the Pi 4. |
| `ubuntu-24.04-arm` runs out of disk | The image job fails | Sparse image, delete intermediates, then a larger runner. Release builds stay native. |
| Libretro deletes the pinned nightly | The arm64 build cannot fetch cores | CI fails. A human re-pins. The URL is not `latest`. |
| Scope | A second architecture that never quite ships | A2 is a boot on the Pi 4. If that fails, A3 does not start. The Pi 5 does not block the first tag. |

---

## 11. Sources

Checked 30 Nov 2026 unless the page itself is dated.

**Debian and Raspberry Pi OS**

- Raspberry Pi OS 64-bit download, dated 30 Nov 2026: Debian 13, kernel 6.18, Pi 4 and Pi 5 on the compatible list. <https://www.raspberrypi.com/software/operating-systems/>
- Debian cloud image `debian-13-raspi-arm64-20260826-2582`: `linux-image-arm64` 6.12.105 and `raspi-firmware` 1.20240424+ds-6. <https://cloud-image-finder.debian.net/i/debian-13-raspi-arm64-20260826-2582>
- Pi 5 with Debian's backports kernel, November 2026: last good `7.0.13+1~bpo13+1`, first bad `7.1.3+1~bpo13+1`. <https://github.com/PiRogueToolSuite/pirogue-images/issues/9>

**Build**

- mkosi `Architecture=` and the user-mode emulator requirement. <https://github.com/systemd/mkosi/blob/main/mkosi/resources/man/mkosi.1.md>
- GitHub-hosted arm64 runners for public repositories, 7 Aug 2025. <https://github.blog/changelog/2025-08-07-arm64-hosted-runners-for-public-repositories-are-now-generally-available/>
- Runner sizes, including `ubuntu-24.04-arm` at 4 vCPU, 16 GB RAM, 14 GB SSD. <https://docs.github.com/en/actions/reference/runners/github-hosted-runners>

**Boot**

- `autoboot.txt`, `tryboot_a_b`, the partition example, and `/proc/device-tree/chosen/bootloader/tryboot`. <https://github.com/raspberrypi/documentation/blob/master/documentation/asciidoc/computers/config_txt/autoboot.adoc>
- tryboot is one-shot and is cleared before the kernel starts. Pi 4 rev 1.0 and 1.1 store that flag in the EEPROM. <https://github.com/raspberrypi/documentation/blob/master/documentation/asciidoc/computers/raspberry-pi/bootflow-eeprom.adoc>
- `systemd-bless-boot` uses the EFI variable `LoaderBootCountPath`. <https://www.freedesktop.org/software/systemd/man/latest/systemd-bless-boot.service.html>
- Pi 4 EEPROM default release 2020-09-14: GPT, hybrid MBR, and USB mass-storage boot. <https://github.com/raspberrypi/rpi-eeprom/blob/master/firmware-2711/release-notes.md>
- `BOOT_ORDER` nibbles, low nibble first. `0xf41` is SD then USB (the default when the setting is empty). `0xf14` is USB then SD. `USB_MSD_DISCOVER_TIMEOUT` defaults to 20 seconds. <https://www.raspberrypi.com/documentation/computers/raspberry-pi.html#BOOT_ORDER>
- Arm64 root partition type GUID. <https://uapi-group.org/specifications/specs/discoverable_partitions_specification/>
- pftf has no plan to bring up Pi 5 UEFI. <https://github.com/pftf/RPi4/issues/243>
- A community Pi 5 UEFI port and its firmware device table. <https://github.com/greyltc/rpi5-uefi>
- QEMU's Raspberry Pi models, and what `raspi4b` implements. <https://www.qemu.org/docs/master/system/arm/raspi.html>

**Kernels, codecs, pages**

- `kernel_2712.img` is 16K pages and is preferred on the Pi 5. `kernel8.img` is 4K pages and also runs there. <https://github.com/raspberrypi/documentation/blob/master/documentation/asciidoc/computers/linux_kernel/building.adoc>
- Pi 5 product page: VideoCore VII, Vulkan 1.3, 4Kp60 HEVC decoder. No H.264 decoder in the spec. <https://www.raspberrypi.com/products/raspberry-pi-5/>
- Pi 5 launch: HEVC decode in hardware, H.264 decode is not in the Pi 5, no encode hardware. <https://www.raspberrypi.com/news/introducing-raspberry-pi-5/> and <https://www.raspberrypi.com/news/optimising-raspberry-pi-5s-software-environment/>
- H.264 encoding on the Pi 5 is software libx264. White paper, build date 5 May 2026. <https://pip-assets.raspberrypi.com/categories/685-app-notes-guides-whitepapers/documents/RP-010033-WP-1-H.264%20encoding%20performance%20on%20Raspberry%20Pi%205_series%20computers.pdf>
- Pi 4 product page: H.265 4Kp60 decode, H.264 1080p60 decode and 1080p30 encode, Vulkan 1.0. <https://www.raspberrypi.com/products/raspberry-pi-4-model-b/specifications/>
- Pi 4 datasheet, March 2024: the same codec limits, and CEC on both micro-HDMI ports. <https://pip-assets.raspberrypi.com/categories/545-raspberry-pi-4-model-b/documents/RP-008341-DS-1-raspberry-pi-4-datasheet.pdf>

**Plex**

- Flathub appstream for `tv.plex.PlexHTPC`: bundle `app/tv.plex.PlexHTPC/x86_64/stable`. <https://flathub.org/api/v2/appstream/tv.plex.PlexHTPC>
- Plex staff, 16 June 2026: the Linux desktop apps are not arm64, no ETA. <https://forums.plex.tv/t/no-plex-media-player-for-ubuntu-with-arm64/939730>
- Plex staff, 5 March 2026: an aarch64 HTPC build is possible and not something to wait on. <https://forums.plex.tv/t/plex-htpc-build-for-aarch64-on-flathub/936876>
- Plex, "Using Hardware-Accelerated Streaming": Intel Quick Sync and NVIDIA on Linux. <https://support.plex.tv/articles/115002178853-using-hardware-accelerated-streaming/>
- Plex forum, 9 May 2026: no hardware transcoding on ARM PMS, Apple Silicon excepted. <https://forums.plex.tv/t/hw-acceleration-on-pi-4/938657>

**Cores and QEMU, again**

- Libretro stable 1.20.0 Linux directory: `x86` and `x86_64` only. <https://buildbot.libretro.com/stable/1.20.0/linux/>
- Libretro aarch64 nightlies. <https://buildbot.libretro.com/nightly/linux/aarch64/>

The games rows in §6.2 are expectations from the SoCs above. They are not timings from a Couchbox image. A5 replaces them with what the boards did.

---

## 12. Open questions

The five questions from the first draft are decided in §1.1. Two are still open. Each is one choice. The recommendation is the first option.

1. **What disk does the Pi 5 use when A8 starts?** The Pi 4's USB SSD and SD card do not answer this. The Pi 5 is on the shelf, and nothing is chosen for it yet.
   - The official M.2 HAT+ and an NVMe SSD. The SD card is only for the first flash, same job the Pi 4's card has.
   - A USB SSD, the same daily-disk pattern as the Pi 4.
   - The SD card is the Pi 5's daily disk.
   - Decide after A4 has rolled back on the Pi 4, and leave A8 blocked until then.

2. **How does a Pi Plex entry get installed from the Store, once [PR #5](https://github.com/007darkmatter5/Couchbox/pull/5) exists?** The Store helper installs Flathub flatpaks. Plex HTPC has no arm64 flatpak (§5.1). Plex Media Server's arm64 build is a `.deb`, and it cannot hardware-transcode (§5.2). This does not block A2 through A7.
   - A Store web-app link to Plex Web for the player (the wishlist already in the Store design), and no Plex Media Server on the Pi.
   - That same web-app link, plus a second install kind in the Store helper for the PMS `.deb`, direct-play only.
   - No Pi Plex entry until Plex publishes an arm64 flatpak of the player. No PMS on the Pi.
   - Mark adds Kodi from Flathub, with the PM4K add-on, as the player. No PMS on the Pi.
