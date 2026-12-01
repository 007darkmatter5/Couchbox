# Testing the Pi 4 image

This is the first arm64 image. It is the basic system: launcher, Games, Status, Settings, and updates. There is no Plex tile and no Plex Media Server. Nothing has been tagged. Download the file from the draft pull request's build artifacts, not from a release.

## What this image can prove here

GitHub's arm64 runner builds the disk and boots its userspace under QEMU's generic `virt` machine. That boot reaches couchbox-core and Chromium. On that runner the Blazor picture does not finish painting, so the job does not produce a launcher screenshot. A boot of the same userspace under a Debian kernel logged `couchbox-launcher: blazor home focus=games`, and DevTools showed the page titled Couchbox at `/launcher`. The virt machine does not load the Pi firmware, so it cannot prove tryboot, the USB install, HDMI, CEC, or the V3D graphics.

## Flash the SD card

1. On the pull request, open the **image-arm64** job and download the artifact `couchbox-0.4.0-rpi`. Inside it is `couchbox-0.4.0-rpi.img.zst`.
2. Check the hash against `SHA256SUMS` in that same artifact.
3. Decompress: `zstd -d couchbox-0.4.0-rpi.img.zst`
4. Write `couchbox-0.4.0-rpi.img` to the SD card with Raspberry Pi Imager (use "Use custom"), or with `dd` of the whole image. This erases the card.
5. Leave the USB SSD plugged in. Power the Pi 4 from the supply already on it. Use the micro-HDMI jack next to the USB-C power jack.

## What you should see

The card boots to the Couchbox launcher. The tiles are Games, Status, and Settings. There is no Plex tile.

Because the USB SSD is attached, the first screen is **Install Couchbox onto the USB disk**. Confirming copies the card onto the SSD and sets the bootloader order to USB, then the SD card (`BOOT_ORDER=0xf14`). The Pi restarts. With both disks still in, the next boot comes from the SSD. The card stays in as the installer if the SSD is missing.

If the SSD is not attached, you get the three tiles straight away.

## What is not proven until you do it

A bad update rolling back, on this Pi, through tryboot. That is the gate before any tag includes this image. Settings → System → Update now is in the image, and the update files are named `couchbox_<version>_*.root-rpi.gz` and `couchbox_<version>_rpi.boot.gz` so a PC ignores them. There is no tag yet, so the Pi will not find an update to install. The rollback test is the next slice, on the hardware, before a release.
