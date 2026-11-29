# Testing the M1 image

This is the first bootable Couchbox image. It is a **generic x86-64 UEFI** disk for a
typical Intel or AMD mini PC, not a build that only boots on one model. The
GEEKOM IT15 is the first machine we want a report from. The same image is what
you would boot on another mini PC.

It runs from a USB drive and does not install itself onto the internal disk.
Use the one-time boot menu so the firmware keeps its usual boot order.

The M2 image uses a different disk layout (two system slots and a data partition).
A machine or VM that was flashed with this M1 image cannot take an in-place update.
It needs one reflash onto the M2 image. After that, updates are in Settings.
See [m2-testing.md](m2-testing.md).

What you should see: a dark splash, then four tiles (Plex, Games, Status,
Settings). Games and Settings are placeholders. Status is the hardware report.
The report says which video path the box picked: **Quick Sync** on Intel,
**VA-API** on AMD, or a **software fallback**.

## What you need

- A UEFI PC with HDMI, and a keyboard. A mouse and an Xbox-style controller are
  optional but worth trying. On the IT15, use the HDMI port.
- A USB SSD (or a USB stick of at least 16 GB). Everything on that drive will
  be erased.
- The image file `couchbox-0.1.0-m1.img`, and its `.sha256` file.

The image is a raw disk image, not an ISO. GitHub Actions attaches a compressed
copy, `couchbox-0.1.0-m1.img.zst`, to the workflow run. That is a build
artifact, not a GitHub Release.

## Get the image

On the pull request, open the **Image** check, then the workflow run, and
download the `couchbox-0.1.0-m1` artifact. Decompress it:

- Linux: `zstd -d couchbox-0.1.0-m1.img.zst`
- macOS: `brew install zstd`, then the same command
- Windows: install zstd (`winget install --id Facebook.Zstd`), then
  `zstd -d couchbox-0.1.0-m1.img.zst` in a terminal

Check the file before flashing:

```bash
sha256sum -c couchbox-0.1.0-m1.img.sha256
```

On Windows, `Get-FileHash couchbox-0.1.0-m1.img -Algorithm SHA256` and compare
it with the hash in the `.sha256` file.

To build it yourself on Debian or Ubuntu instead of downloading it:

```bash
./build.sh
```

The script installs the build tools it needs. The first build downloads Debian
and takes a while. To put your SSH key on the image, add
`--ssh-keys-url https://github.com/YOUR_NAME.keys` (a public keys URL, not a
private key). The public image from CI has no keys and no machine profile.

You only need a hardware profile if a specific machine misbehaves. The IT15
profile is optional:

```bash
./build.sh --profile geekom-it15
```

Leave that off for the first boot. The generic image is the one we want tested.

## Flash it

Plug in only the USB drive you intend to erase. Unplug other USB disks.

**Linux.** Check the device name before and after you plug the drive in:

```bash
lsblk
```

The new disk is the target. It must not be the internal drive. Then:

```bash
sudo dd if=couchbox-0.1.0-m1.img of=/dev/sdX bs=4M status=progress conv=fsync
```

Replace `sdX` with the USB disk, the whole disk, not a partition like `sdX1`.

**Windows.** Open Balena Etcher, pick the `.img`, pick the USB drive, and
flash. Rufus also works if you choose **DD mode** when it asks. Do not use ISO
mode.

**macOS.** `diskutil list`, then `diskutil unmountDisk /dev/diskN`, then
`sudo dd if=couchbox-0.1.0-m1.img of=/dev/rdiskN bs=4m`. Use the whole disk.

## Boot from the USB drive

The internal disk is not written by this image. There is no installer. Couchbox
runs from the USB drive. Use the one-time menu so you do not change the normal
boot order.

Secure Boot will refuse this image, because it is not signed with a key the
firmware already trusts. Turn Secure Boot off before the USB boot. That is a
firmware setting. It does not rewrite the internal disk. Turn it back on later
from the same screen if you want.

### On the GEEKOM IT15

GEEKOM's own Linux guide says turning Secure Boot off does not affect Windows.

1. Plug the USB drive into the IT15. Leave the internal SSD alone.
2. Restart and press **Del** until the BIOS setup opens. On the Security or
   Boot tab, set **Secure Boot** to **Disabled**. Press **F4** to save and exit.
3. Restart and press **F7** until the boot device menu opens. Choose the USB
   drive. Do not choose the internal disk.
4. If F7 does nothing, press **Del** for setup and look for a boot menu. Other
   machines use Esc, F11, or F12. GEEKOM's help pages say this model uses F7.

### On another mini PC

The menu key depends on the firmware. Power on and tap Esc, F2, F7, F10, F11,
F12, or Del until either a boot menu or setup appears. In setup, find Secure
Boot and turn it off, save, then open the one-time boot menu and pick the USB
drive. Do not change the permanent boot order unless you mean to.

The Couchbox boot menu waits about five seconds. Let it continue. The first
boot also expands the system partition to fill the USB drive.

## What to check

1. The splash is a dark screen (a spinner and the word Couchbox, if the theme
   loads). Then the four tiles. You should not get a desktop or a login prompt.
2. Keyboard: arrows move the highlight, Enter opens a tile, Esc goes back,
   F12 returns to the tiles from a subpage.
3. Mouse: the pointer appears when you move it, clicks a tile, and hides again
   after a few seconds.
4. Controller, if you have one: D-pad moves, A opens, B goes back. A wired pad
   should show up on its own. A Bluetooth pad has to be paired first (see
   below). The Guide button, or holding B and Start for about two seconds,
   returns to the tiles. From inside Plex, Guide or F12 should close Plex and
   show the tiles again.
5. **Status** opens the hardware report. Read the summary. **Video path**
   should say Quick Sync on an Intel GPU, VA-API on an AMD GPU, or software
   fallback when hardware decode is not available. Also check HDMI audio,
   controllers, network, kernel, Mesa, and whether a CEC adapter is present.
   Press **Save report** once. The same text is written to disk.
6. **Plex** asks to download Plex HTPC (needs a network; it is not in the
   image) or to open Plex Web. Either path is useful. Note whether HTPC starts,
   whether a controller works inside it, and whether video plays. 4K HEVC and
   audio passthrough can only be judged on a TV.
7. **Games** and **Settings** should say they are placeholders.

Ethernet is the easy network. The report's ping line says whether the box
reached 1.1.1.1. Wi-Fi can be joined later from SSH with `iwctl`; there is no
on-screen Wi-Fi setup in this image. The image includes common Intel, Realtek,
Atheros, Broadcom, and MediaTek Wi-Fi firmware so a typical mini PC can at
least see the adapter.

### Bluetooth controller

From SSH, as `admin`:

```bash
bluetoothctl
power on
scan on
pair XX:XX:XX:XX:XX:XX
trust XX:XX:XX:XX:XX:XX
connect XX:XX:XX:XX:XX:XX
```

Put the pad in pairing mode first. Then open Status again and see if it is listed.

### Xbox Wireless Adapter

This is best-effort and not built into the image. The adapter also needs
Microsoft's firmware, which the image is not allowed to ship. Over SSH:

```bash
sudo couchbox-xone-setup
sudo couchbox-xone-setup --firmware
```

If the build fails, use Bluetooth. That is the recommended connection.

### If the IT15 screen stays black

Do not start with a special image. If the generic image never shows a picture,
rebuild once with the optional profile and boot that:

```bash
./build.sh --profile geekom-it15
```

That profile forces the Arc iGPU onto the `i915` driver. To try `xe` for a
single boot instead, at the five-second boot menu press **e** and add:

```text
xe.force_probe=7d51 i915.force_probe=!7d51
```

Open Status again and write down the GPU driver line and the video path.
`profiles/geekom-it15/README.md` has the same note.

## Send the report back

The report is plain text and is the same shape on every machine. It includes
the machine's local addresses. That is expected. Do not paste it into a public
GitHub issue if you would rather keep those addresses private; send the file
directly instead.

On the running system the newest copy is:

```text
/var/lib/couchbox/diagnostics/latest.txt
```

A copy is also placed on the USB drive's EFI partition as
`couchbox-diagnostics.txt`. Shut down, plug the USB drive into your other
computer, and open the small FAT partition. That works even when SSH was not
set up.

If you built with your GitHub keys:

```bash
scp admin@couchbox.local:/var/lib/couchbox/diagnostics/latest.txt .
```

The hostname is `couchbox`. SSH accepts keys only. There is no password.
`admin` can use sudo. The `couch` user runs the launcher and has no shell.

## If it does not boot

- Secure Boot is still on. The firmware will complain and skip the USB drive.
- The USB drive was not the disk you selected in the boot menu.
- You get a picture but no tiles. Wait a minute. If it stays on a black screen,
  the GPU driver did not come up. On the IT15, try the profile above.
- You get tiles but no report file. Open Status and press Save report, or run
  `sudo couchbox-diag` over SSH.

Power off, unplug the USB drive, and the machine boots the way it did before.
Turning Secure Boot back on is the only firmware change this test asks for.
