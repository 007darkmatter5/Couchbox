# Couchbox on Raspberry Pi 4 and Pi 5

| | |
|---|---|
| **Status** | Draft. Design only. No image is built by this change. |
| **Date** | Nov 30, 2026 |
| **Owner** | Mark R. Lalich ([@007darkmatter5](https://github.com/007darkmatter5)) |
| **Related** | [design.md](design.md) (the x86-64 appliance), [games.md](games.md) (the games library), [m2-testing.md](m2-testing.md) (how A/B updates work today) |
| **Boards** | Raspberry Pi 5 Model B and Raspberry Pi 4 Model B, one image for both |
| **Out of scope** | Pi 3, Pi Zero, Compute Modules, Pi 400, Pi 500. Those boards are untested. This doc does not edit `design.md` or `games.md`. |

The x86-64 image stays the GEEKOM IT15 image: Debian 13, systemd-boot, a UKI, two read-only root slots, and `/var`. A Pi is a second maintained release of the same appliance, from the same `vX.Y.Z` tag, with its own disk image and its own update files. The launcher, the settings, the share, and the games database stay the same programs.

---

## 1. Decisions

These are the choices this doc makes. The reasons are in the sections below. The questions at the end are the ones that are still Mark's.

1. **Userspace is Debian 13 arm64**, from the same snapshot pin as the x86 image. The kernel, the boot firmware, and the device trees come from Raspberry Pi's own archive, pinned by version. Debian's generic arm64 kernel is not the Pi kernel.
2. **One image for both boards.** The boot partition carries the Pi 4 kernel (4K pages, `kernel8.img`) and the Pi 5 kernel (16K pages, `kernel_2712.img`). The Pi firmware picks the file. The flash file is `couchbox-<version>-rpi.img.zst`.
3. **CI builds that image on a native arm64 GitHub runner.** `mkosi` can build arm64 on an x86 machine through QEMU user-mode, and that remains a developer fallback. The published image is built natively.
4. **One `./build.sh`.** `--arch arm64` selects the Pi image. The default stays x86-64.
5. **Both boards boot with the Pi firmware's tryboot / `autoboot.txt` A/B switch.** U-Boot is not the bootloader. Community UEFI (pftf on the Pi 4, the various Pi 5 ports) is not the bootloader.
6. **systemd-sysupdate still writes the inactive slot.** On the Pi it writes a root filesystem and a FAT boot partition. It does not write a UKI. Blessing a boot rewrites `autoboot.txt`. The Pi firmware gives one provisional boot, then returns to the previous slot unless that rewrite happened.
7. **The Plex tile on a Pi opens Plex Web.** The Flathub app this repo installs, `tv.plex.PlexHTPC`, is an x86_64 flatpak. Plex staff said in 2026 that there is no arm64 build and no date for one.
8. **Backup Plex Media Server is supported as an arm64 package, and it does not hardware-transcode on a Pi.** The role ships off. If someone turns it on, the server is direct-play only.
9. **Games use a separate `config/cores.arm64.lock`.** Libretro's stable 1.20.0 tree has no aarch64 cores. Heavy systems are marked per board. PlayStation 2, Wii, and 3DS are not offered on either Pi.
10. **The reference disk is not an SD card.** Pi 5 uses the official M.2 HAT and an NVMe drive. Pi 4 uses a USB 3 SSD. An SD card is for the first flash only.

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

Debian arm64 userspace is built for 4K pages. It runs on a 16K kernel except where a program assumes a 4K page (Chromium has hit this class of bug on the Pi 5 before; a libretro core can too). The image ships both kernels. A2 boots couchbox-core and Chromium on the Pi 5's 16K kernel. If either faults, the same image's `config.txt` gains `kernel=kernel8.img` under `[pi5]`, and the Pi 5 runs the 4K kernel. That is a performance step down, and it is still one image. Splitting into two flash images is the step after that fallback fails, and it is not the plan.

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

The default mode is 1080p60 on HDMI0. A 4K compositor on a Pi 4 makes the launcher itself expensive, and the TV scales 1080p. A 4K video can still be a KMS plane on top of that mode if the player and cage pass a dmabuf through. Whether Chromium under cage actually does that is an A4 measurement, not a promise. HDR on the Pi 5's HDMI port is the same situation as HDR on the IT15: the port can carry it, and cage in v1 is not an HDR compositor. v1 does not promise HDR.

Vulkan exists (the Pi 5 product page says Vulkan 1.3, the Pi 4 product page says Vulkan 1.0). The launcher and RetroArch on a Pi use OpenGL ES through `v3d`. Vulkan is the fallback if a core fails on GL once, the same shape as the IT15's "Vulkan, then GL" line, reversed because V3DV is the less travelled RetroArch path.

### 4.1 What the silicon decodes

| | Pi 4 Model B | Pi 5 |
|---|---|---|
| 3D | VideoCore VI, Mesa `v3d` | VideoCore VII, Mesa `v3d` |
| H.264 decode | Hardware, up to 1080p60 (product page and the March 2024 datasheet) | **No hardware decoder.** Software only. |
| H.264 encode | Hardware, 1080p30 | **No hardware encoder.** Raspberry Pi's May 2026 note measures software libx264: 1080p30 in real time on a fraction of one Cortex-A76 core. |
| HEVC decode | Hardware, up to 4Kp60, stateless V4L2 | Hardware, 4Kp60, stateless V4L2. The Pi 5 product page lists this and does not list H.264. |
| AV1 / VP9 | No hardware decoder on the product page | No hardware decoder on the product page. A launch-day staff reply said software AV1 should manage 1080p and would not manage 4K. |

The Pi 5's missing H.264 decoder is the constraint on Plex. A 1080p H.264 file can direct-play in software on the Pi 5's Cortex-A76 cores. A 4K H.264 file is the wrong file for this board. A 4K HEVC file can direct-play only when the player talks to the stateless V4L2 decoder. Debian's `chromium` package is not Raspberry Pi's Chromium fork, and that fork is where the V4L2 decode patches live. A4 plays the same three files on both boards, in the Chromium this image actually ships, and writes down which ones used the hardware decoder. If Debian's Chromium does none of it, the next candidate is the Chromium package from the Raspberry Pi archive, pinned, and only for the Pi image. The launcher UI does not need that package. Video does.

Audio in v1 is stereo PCM out of HDMI through PipeWire. Bitstream of TrueHD, DTS, and the rest is an A4 note, not a feature this doc claims.

### 4.2 What that means for the Plex client

| File | Pi 4 | Pi 5 |
|---|---|---|
| 1080p H.264, direct play | The hardware can do it. A4 has to show the client using that decoder. Software decode of 1080p is the backup, and it will spin the fan. | Software decode. Realistic for one 1080p stream. This is the bar for "Plex works" on a Pi 5 if HEVC stays unhooked. |
| 4K H.264 | The hardware decoder stops at 1080p60. Software 4K is not a living-room experience. | No hardware decoder, and software 4K is not a living-room experience. |
| 4K HEVC, direct play | Hardware can do 4Kp60. Only counts if A4's player uses the stateless decoder. | Same. This is the file a Pi 5 is good at, and only with that decoder wired up. |
| A file the client cannot direct-play | The backup server on the Pi will not transcode it into shape. See §5.2. The primary server, if it is the Windows box, still can. | Same. |

The on-screen sentence when a file will not play is the same shape as the other Couchbox errors: "This Pi can't play that file directly, and it doesn't transcode." No codec names on the TV.

---

## 5. Plex

### 5.1 The client

The image installs Plex HTPC with `flatpak install flathub tv.plex.PlexHTPC`. Flathub's appstream for that app, checked 30 Nov 2026, names the bundle `app/tv.plex.PlexHTPC/x86_64/stable` and the runtime `org.freedesktop.Platform/x86_64/23.08`. There is no arm64 ref in that response.

Plex staff confirmed it in 2026. On 16 June 2026, asked whether the Linux desktop apps exist for arm64, BigWheel wrote "it is not ARM 64" and that they did not know of an ETA. gbooker02 wrote the same day that an arm64 build is unlikely until a future generation of the desktop apps, and not soon. On 5 March 2026, asked for an aarch64 Flathub build for a Pi 5, gbooker02 wrote that it is possible with the current apps and not to hold one's breath. The March thread was closed on 12 June 2026 with no build.

So the Pi image does not offer "Download Plex HTPC". The button would fail. The Plex tile opens Plex Web in the kiosk Chromium, which is already the x86 fallback (`https://app.plex.tv/desktop`). That is the client until Plex publishes an arm64 HTPC build. When they do, the tile can grow the flatpak path back, behind the same "HTPC, else Web" switch the x86 image has.

Kodi plus the PM4K add-on is the other program people use as a Plex client on a Pi, and it does know the Pi's decoders. It is a second UI, it is not Plex's app, and it is not the default. It is one of the open questions, as a fallback if A4 shows that Plex Web cannot drive the HEVC decoder.

### 5.2 Backup Plex Media Server

Plex ships a 64-bit ARM server package. The current apt repo is `https://repo.plex.tv/deb/` with the `PlexSign.v2.key` key, and the arm64 deb installs on Debian. People run it on Pi 4 and Pi 5. The package is real.

Hardware transcoding is not. Plex's own support article, "Using Hardware-Accelerated Streaming", describes Intel Quick Sync and NVIDIA on Linux. It does not mention VideoCore. On 9 May 2026 a forum regular, answering a Pi 4 owner with a Plex Pass and no hardware-acceleration checkbox, wrote that Plex Media Server does not support hardware-accelerated transcoding on ARM devices, with Apple Silicon Macs as the exception they named. The same answer is in the April 2025 thread. A feature request exists. It is not a feature.

The Pi 5 makes that structural. Plex's usual transcode target is H.264, and the Pi 5 has no H.264 encoder. A future Plex that spoke V4L2 still could not hardware-encode the common case on a Pi 5. Software transcoding a video while the same box is trying to be the TV is the wrong job for these boards.

**The backup PMS role is off by default on a Pi.** The package can be installed, the same way the x86 image downloads PMS rather than bundling it (Plex's license, [design.md](design.md) §14). Turning it on is a Settings switch, behind the PIN, and the server then runs direct-play only: hardware acceleration stays off, and the software transcode limit is set to zero. Status says "Backup: direct play only". Other TVs that need a transcode do not get one from this box. The primary server remains the place that transcodes.

The x86 behaviour (Plex Pass probe, Quick Sync when the probe works) is unchanged on the PC image. The probe on a Pi does not look for VA-API. There is no Quick Sync on these boards.

Watch-history sync, health checks, and the tile-level failover in [design.md](design.md) §8.4 still apply when the backup is on. Cloned-identity failover ([design.md](design.md) §9) needs a Linux primary with the same paths. A Pi can be that standby only in direct-play mode, and only if Mark turns the role on. It is a poor standby for a house whose clients transcode. The recommendation is to leave it off and let the Pi be the client.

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

"On this board" means Play is offered and no badge. "May run slowly" is the badge from games.md, and Play is offered. "Not on this board" is the 3DS pattern already in games.md: the game stays in the grid, the line says it will not play here, and there is no Play button. A folder the scanner does not know is still Unsorted.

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
| GameCube | Not on this board | May run slowly. Lighter games only. |
| Wii | Not on this board | Not on this board |
| PlayStation 2 | Not on this board | Not on this board |
| 3DS | Not on this board | Not on this board |

Lite mode on a Pi that has no `vc4` device uses the games.md lite rule: cartridge systems can launch on GL, and N64, disc systems, arcade, and DOS say "This box has no graphics chip for that system." A Pi that reached `full` does not take that path.

The cache ceiling in games.md is 100 GiB, and the cache never eats the last 8 GiB of `/var`. The Pi board default lowers the ceiling to 32 GiB. The PIN page can raise it. A 256 GB NVMe has the room. A 32 GB SD card does not, which is one reason the SD card is not the daily disk.

---

## 7. CEC, controllers, storage, power

### 7.1 CEC

The Pi 4 datasheet says both micro-HDMI ports support CEC. The Pi 5 has the same two micro-HDMI ports and the same kernel CEC device. The driver is part of `vc4` and shows up as `/dev/cec0` (HDMI0) and `/dev/cec1` (HDMI1). libcec and the kernel CEC API both work. No Pulse-Eight dongle.

The living-room cable goes in the micro-HDMI jack next to the USB-C power jack. A2 checks that this jack is the one that creates `/dev/cec0`, and the docs for flashing say "this jack" only after that check. The other jack is left unused in v1.

The input path is the pluggable CEC source [design.md](design.md) §6 already describes. On a Pi it binds to `/dev/cec0` instead of the USB adapter. The IT15 image is unchanged and still needs the adapter, in M9. A Pi image can ship the CEC source in A5, because the hardware is on the board. TV power and input switching are part of that source, and A5 includes "the Pi turns the TV on and selects its HDMI input" as a pass/fail, not as a hope.

### 7.2 Controllers

The pad path is the x86 path: `xpad` for wired Xbox controllers, BlueZ for Bluetooth, `xpadneo` for Xbox-over-Bluetooth rumble, `xone` best-effort for the Xbox Wireless Adapter. The root is read-only, so DKMS runs at image build time, as it already must on x86. The Pi image has two kernel packages installed, and the modules are built for both, because one image has to boot either board.

Onboard Bluetooth is the CYW43455, with `firmware-brcm80211`. Pairing stays on Settings → Controllers. A Bluetooth pad and a wired pad are both in A5. The adapter firmware for `xone` is still downloaded on the box, not shipped.

### 7.3 Storage

`/var` is the only partition that is written every day: journal, Chromium profile, games cache, saves, art, and PMS metadata if the role is on. The two roots are read-only, so they are not the wear problem. An SD card that holds `/var` is the wear problem.

| Board | Daily disk | Bring-up only |
|---|---|---|
| Pi 5 | Official M.2 HAT+ and an NVMe SSD, 256 GB or larger. The Pi 5 exposes a PCIe link for that HAT. Boot order includes NVMe. | A 32 GB SD card, to prove the image boots before the HAT is on |
| Pi 4 | USB 3 SSD in a UASP enclosure, 128 GB or larger. The Pi 4 has no NVMe slot. | A 32 GB SD card |

The image is the same file on either disk. `dd` or Raspberry Pi Imager writes it. systemd-repart grows `/var` to fill the disk, as on x86. journald on the Pi image is capped (`SystemMaxUse=256M`) so a log flood cannot eat the card during bring-up.

A USB SSD on a Pi 4 can brown out a weak supply. If the firmware sets an undervoltage bit, the fix is the official Pi 4 supply or a powered enclosure, and Status can show that bit. A2 records whether the reference enclosure needs its own power.

This release does not split `/var` onto a second disk. One disk, like the x86 image.

### 7.4 Power and heat

The Pi 5 reference supply is the official 27W USB-C supply (5V at 5A). A 3A phone charger makes the Pi 5 limit USB current, which is a bad match for an NVMe HAT and a controller dongle. The Pi 4 reference supply is the official 15W USB-C supply (5.1V at 3A). They are different supplies. Borrowing the Pi 5 supply for a short Pi 4 test is fine. Leaving the Pi 5 on the Pi 4 supply is not the reference setup.

The Pi 5 reference cooler is the official Active Cooler on the board's fan header. The Pi 4 reference is a case with a fan. The image does not overclock. Status already plans to show CPU temperature. A throttle looks like a game that was fine and then is not. A5's long session is how that gets noticed.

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

`image.yml` grows the arm64 jobs. A failure in the arm64 build fails the workflow. It does not get skipped as experimental once A2 has booted a real board. Before that, the job can be `continue-on-error` for the first PRs that only add the script switch. The release workflow never uses `continue-on-error`.

### 8.2 What QEMU can test

`qemu-system-aarch64 -M virt` boots a generic arm64 UEFI machine (AAVMF, virtio disk, virtio GPU). It does not run the Pi EEPROM, does not read `autoboot.txt`, and has no `vc4`, no V3D, no HDMI-CEC, no RP1, and no HEVC decoder. The Pi kernel in the release image is the wrong kernel for `-M virt`.

QEMU's `raspi4b` machine is not a substitute. The QEMU docs list it as a Cortex-A72 with 2 GiB of RAM. The source for that machine disables the PCIe, RNG, thermal, and GENET Ethernet nodes in the device tree. QEMU has no Pi 5 machine: the BCM2712 SoC entry is empty, and those models are not created. tryboot cannot be exercised there.

So CI builds a third image, profile `virt`, from the same arm64 userspace and the same couchbox payload, with Debian's `linux-image-arm64` and systemd-boot. That image is booted with `-M virt`. It proves the launcher comes up, lite render mode is selected (virtio), the health endpoint answers, and the update checker ignores an x86-only `SHA256SUMS`. It is a CI artifact. It is not in the GitHub release.

The tryboot rewrite is a unit test of the `autoboot.txt` writer: given "slot B just booted and the launcher is healthy", the file on disk swaps, and a failed health check leaves the file alone. The reboot into that slot, the watchdog, HDMI, CEC, V3D, and video decode are A3 and A4, on the hardware.

The x86 update-and-rollback QEMU job stays the test of systemd-sysupdate itself.

### 8.3 One tag, both releases

The tag stays `vX.Y.Z`. The release workflow keeps `--prerelease` and `--latest=false`, and it still refuses `v0.1.0-m1-test`. It builds the x86 image and the Pi image, then publishes one release whose assets are the union of the table in §3.5. One `SHA256SUMS` covers every file. The notes say which file is the PC stick and which file is the Pi stick.

A Pi never selects a release by the word "Latest", and neither does the PC. Both keep using the releases API, pre-releases included, which `update_check.py` already does. The new code on the Pi is the filename filter, not a second update channel.

The first tag that contains a Pi image is after A3 has rolled back a bad update on both a Pi 5 and a Pi 4. Until that tag, x86 releases keep shipping without Pi assets, and a Pi that someone flashed by hand sees no update. That sequencing is open question 6.

---

## 9. Milestones

No slice here is a release by itself. A3 is the first point a Pi image is allowed into a tag. Hardware Mark does not already have is called out on the slice that needs it.

| Slice | Done when | What Mark provides |
|---|---|---|
| **A1** | This doc is accepted, and the parts below are on the bench. | The shopping list in §9.1. |
| **A2** | `./build.sh --arch arm64` on the arm64 runner produces the image. A Pi 5 and a Pi 4 each boot it to the cage + Chromium launcher, `render-mode` is `full`, and `getconf PAGESIZE` is recorded (16384 on the Pi 5, 4096 on the Pi 4). couchbox-core is running on the 16K kernel. If it faults, the `[pi5]` kernel line is switched to `kernel8.img` and A2 is re-run before A3. The virt QEMU job is green. HDMI0 is identified. | Both boards, both supplies, the NVMe HAT on the Pi 5, a USB SSD on the Pi 4, one micro-HDMI cable, a TV. An SD card is enough for the first boot of each board. |
| **A3** | Settings → Update now installs a newer pre-release on each board, the first reboot is a tryboot boot, bless swaps `autoboot.txt`, and a build with `fail-health` comes back to the previous version on its own. A Pi does not offer an x86-only release. An x86 box does not offer a Pi file. | The same boards, on the network, pointed at a pre-release tag. |
| **A4** | The same three Plex Web files (1080p H.264, 4K H.264, 4K HEVC) are tried on both boards. The result is a filled-in copy of the table in §4.2, including whether the hardware decoder was used. The backup PMS role is off by default. Turning it on shows "Backup: direct play only" and a transcode request does not start. | A Plex account, the house server, and one file of each kind. The IT15 is not required. |
| **A5** | `config/cores.arm64.lock` is pinned. The "On this board" rows for both boards start and leave with the pad. One "May run slowly" row and one "Not on this board" row show the right sentence. CEC from the TV remote moves the launcher and, if the TV allows it, the Pi wakes the TV. | The Xbox pad he already has. A TV with CEC turned on. A small ROM set on the existing share, plus a BIOS file he already uses for a system that needs one. |
| **A6** | A Pi 5 on NVMe and a Pi 4 on the USB SSD play a cached game with the share unplugged, stay up for an evening, and do not thermal-throttle into a slideshow. journald stays inside its cap. | The daily disks from A1, in their enclosures, with the fans fitted. |
| **A7** | One `vX.Y.Z` pre-release contains both images and one `SHA256SUMS`. Each board updates to it from the previous pre-release and ignores the other architecture's files. The tag is not marked Latest. | Nothing new, if A1 through A6 passed. |

### 9.1 Shopping list

Buy these if they are not already on the shelf. RAM is the reference size, not a minimum the silicon enforces, except where a size is called out as too small.

- **Raspberry Pi 5 Model B, 8 GB.** 4 GB is tight once Chromium and a cache are both in memory. 16 GB is worth it only if the backup PMS role is turned on and the cache ceiling is raised. 8 GB is the reference.
- **Raspberry Pi 4 Model B, 4 GB or 8 GB.** 1 GB and 2 GB are too small for this Chromium. The 4 GB board is the one A2 must pass. 8 GB is the more comfortable buy if the price is close.
- **Official Raspberry Pi 27W USB-C supply**, for the Pi 5.
- **Official Raspberry Pi 15W USB-C supply**, for the Pi 4.
- **Official Raspberry Pi Active Cooler**, for the Pi 5.
- **A fan case for the Pi 4.**
- **Official Raspberry Pi M.2 HAT+** (or the current official NVMe HAT if the name has changed by the time of the order) and a **256 GB or larger NVMe** SSD.
- **A USB 3 SSD, 128 GB or larger**, and a UASP enclosure, for the Pi 4.
- **Two micro-HDMI to HDMI cables.**
- **Two 32 GB microSD cards**, for the first flash only.
- A TV with CEC, and the Xbox pad from the IT15. A second pad only if both boards will be on at once.

No second mini PC. The IT15 remains the x86 reference.

---

## 10. Risks

| Risk | What it does | What we do |
|---|---|---|
| 16K pages fault Chromium or .NET on the Pi 5 | The reference kernel on the faster board is unusable | A2 switches that board to `kernel8.img` inside the same image |
| Debian Chromium never uses the HEVC decoder | 4K HEVC falls back to software and stutters on both boards | A4 records it. The Pi Chromium package is the next candidate. Plex Web at 1080p H.264 is still the client. |
| Plex never ships an arm64 HTPC | The Pi tile stays on Plex Web | Accepted. The flatpak button is hidden, not broken. |
| Someone turns the backup PMS on and expects the IT15's transcode behaviour | Other TVs buffer, and the Pi gets hot | The role is off. The on state is direct-play only, and Status says so. |
| GPT boot fails on a Pi 4 with an old EEPROM | The board does not start | One EEPROM update from Raspberry Pi Imager, then stop touching the EEPROM |
| tryboot's one shot is less forgiving than the x86 two tries | A single failed boot rolls back | Documented in §3.3. The 3 minute timer makes a sick-but-running userspace roll back too. |
| `ubuntu-24.04-arm` runs out of disk | The image job fails | Sparse image, delete intermediates, then a larger runner. Release builds stay native. |
| Libretro deletes the pinned nightly | The arm64 build cannot fetch cores | CI fails. A human re-pins. The URL is not `latest`. |
| SD card as a daily disk anyway | `/var` wears the card out, and the cache does not fit | The reference disks are NVMe and USB SSD. The image still boots from SD for A2. |
| Scope | A second architecture that never quite ships | A2 is a boot on both boards. If that fails, A3 does not start. |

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
- Pi 4 EEPROM default release 2020-09-14: GPT and hybrid MBR. <https://github.com/raspberrypi/rpi-eeprom/blob/master/firmware-2711/release-notes.md>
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

Each one is a single choice. The recommendation is the first option.

1. **Which boards are already on the shelf?**
   - Neither. Buy the §9.1 list, Pi 5 at 8 GB and Pi 4 at 4 GB or 8 GB.
   - A Pi 5 is here. Reply with its RAM, and buy the Pi 4, the Pi 4 supply, the fan case, and the USB SSD.
   - A Pi 4 is here. Reply with its RAM, and buy the Pi 5, the 27W supply, the Active Cooler, the M.2 HAT, and the NVMe.
   - Both are here. Reply with both RAM sizes and what disk is plugged into each.

2. **What is the Pi 5's daily disk for the reference setup?**
   - The official M.2 HAT+ and a 256 GB or larger NVMe. The SD card is only for the first boot.
   - A USB SSD on both boards, and no HAT in this release.
   - An endurance-rated SD card is an acceptable daily disk, with the 32 GiB cache ceiling left as it is.
   - A disk is already attached. Reply with the model.

3. **What should the backup Plex Media Server do on a Pi?**
   - Installed, off, and direct-play only if it is turned on. Status says so.
   - Not installed on the Pi image at all. The Pi is a client only.
   - Installed and on, direct-play only, so other TVs can switch to it when the primary is down.
   - Installed and on, with software transcoding left enabled.

4. **What has to be true before the Pi Plex tile is called done?**
   - Plex Web direct-plays 1080p H.264 on both boards. 4K HEVC is recorded in A4 and can slip to a later slice.
   - 4K HEVC direct play, through the hardware decoder, works on both boards before the tile is done.
   - The Pi release waits until Plex publishes an arm64 Plex HTPC build.
   - If Plex Web cannot use the hardware decoder, Kodi with the PM4K add-on becomes a second player, off by default.

5. **How should a system that is too heavy for the board appear?**
   - "Not on this board" and no Play button for the rows marked that way in §6.2. "May run slowly" stays visible and can be played.
   - Every system that is on the share stays playable, with a badge, including PlayStation 2 on a Pi 4.
   - Heavy systems are hidden from the filter until the PIN page shows them.

6. **When does the first tag contain a Pi image?**
   - After A3 has rolled back a bad update on a Pi 5 and on a Pi 4. Until then, x86 tags ship without Pi files, and a Pi sees no update.
   - The next x86 pre-release waits until both images are in the same tag.
   - A Pi image can be attached to a tag as soon as A2 boots, before rollback works, marked in the notes as "boots, do not update yet".
