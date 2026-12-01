# Couchbox

A small restart. The box boots straight into a full-screen tile launcher. There are two tiles, **Status** and **Settings**. Each opens an empty page with that title. Back, Esc, or the controller's B button returns to the tiles.

Nothing else is in this image. No updates, games, Plex, store, PIN, on-screen keyboard, themes, or HDMI-CEC.

## What you can drive it with

- Keyboard: arrow keys, Enter, Esc
- Xbox-style controller: d-pad or left stick, A to select, B to go back

## Stack

Debian 13 (trixie), built with mkosi. The launcher is ASP.NET Core, Blazor, and MudBlazor. It runs in Chromium, which cage shows full screen. There is no desktop, login, or console on the display.

## Images

`./build.sh` builds three images from that one script:

| File | Machine | Boot |
|---|---|---|
| `out/couchbox-pc.img.xz` | x86_64 UEFI PC, including a GEEKOM IT15 | USB |
| `out/couchbox-pi4.img.xz` | Raspberry Pi 4 | SD card |
| `out/couchbox-pi5.img.xz` | Raspberry Pi 5 | SD card |

Each image is one FAT boot partition plus one ext4 root. There is no A/B layout. On first boot the root partition grows to fill the card or stick. The image itself fits on a 16 GB card.

The Pi disks use a DOS partition table. The boot partition is FAT32, type `0x0C`. The Pi 4 EEPROM looks at that MBR. A GPT disk with an empty MBR, or a protective type `0xEE` entry, is not a boot disk to that firmware. `scripts/check_boot.py` fails the build when a Pi image has no type `0x0C` entry. QEMU can boot the PC image. It cannot prove the Pi EEPROM path, which is why the MBR check exists.

Pi 4 and Pi 5 do not share a boot partition. The Pi 4 image carries `start4.elf`, `fixup4.dat`, and `bcm2711-rpi-4-b.dtb`. The Pi 5 image carries the Pi 5 device trees and a non-empty `config.txt`. The Pi 5 firmware is in the EEPROM and does not use `start4.elf`.

## Build

The host needs the .NET 10 SDK, mkosi 27, and the usual disk tools. `scripts/ci-host-setup.sh` installs them on Ubuntu.

```bash
./build.sh          # all three
./build.sh pc       # x86_64 UEFI only
./build.sh pi       # Pi 4 and Pi 5
```

GitHub Actions runs the same script, uploads each `.img.xz`, and uploads `SHA256SUMS`. The PC job also boots the image in QEMU.

Hashes for a local build are in `out/SHA256SUMS`.

## Flash

Use Raspberry Pi Imager.

1. Choose the device, or skip it.
2. **Choose OS** → **Use custom**.
3. Pick the `.img.xz` itself. Imager decompresses it. Do not unpack it first.
4. Choose the SD card (Pi) or USB stick (PC) and write. This erases that disk.

Then:

- PC: plug the stick into a USB port and boot it with UEFI. The stick is the system disk.
- Pi 4 or Pi 5: put the card in the SD slot and power on. Boot from SD. Leave the EEPROM boot order alone.

The screen should show the two tiles. Status and Settings are empty pages. Esc or B comes back.
