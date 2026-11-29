# Testing the M2 image

M2 is the generic x86-64 image from M1, plus A/B updates. The GEEKOM IT15 is
still just the first real machine. Nothing in the image is pinned to that model.

Mark's Unraid VM already boots `v0.1.0-m1-test` to the launcher, and Plex Web
opens. That disk **cannot** install this update in place. The M1 image has one
system partition. M2 needs two system slots and a data partition, and
systemd-sysupdate will only write a slot that already exists. Flash the M2
image once. After that, Settings → System → Update now is the path, on the VM
and on a real box.

## What changed on disk

| Partition | What it is | Survives an update? |
|---|---|---|
| ESP | bootloader and the UKI | the new UKI is added; the old one stays until it is no longer needed |
| OS slot | read-only Debian system, label `couchbox_<version>` | no, the inactive slot is replaced |
| empty slot | same size, label `_empty`, waiting for the next update | this is the slot the update writes |
| data | `/var`, grown to fill the rest of the disk | yes: settings, SSH keys, Chromium profile |

`/home` points at `/var/home`. The system partition is mounted read-only.

The raw image is about 17 GiB (1 + 6 + 6 + 4). Give the Unraid virtual disk
**32 GiB or more** so the data partition has room to grow and an update has
somewhere to put the download. A USB SSD for a real box should be that size
too.

## One reflash

1. Download the M2 image (`couchbox-0.2.3.img.zst`) and `SHA256SUMS` from the
   build artifacts, or from a release once one is published. Do not reuse the
   `v0.1.0-m1-test` files.
2. Decompress: `zstd -d couchbox-0.2.3.img.zst`
3. Check `SHA256SUMS` (the line for the `.img.zst`, and the `.img` line after
   you decompress).
4. Write the image the same way as M1: `dd`, Etcher, or Rufus in DD mode.
   On Unraid, replace the VM's virtual disk with one at least 32 GiB and
   write the image to it, or attach the image as the boot disk. Firmware: UEFI,
   Secure Boot off.
5. Boot. You should see the tiles. The footer says `Launcher 0.2.3`.
   Settings is labeled System, not Placeholder. Check for updates needs DNS;
   the box should resolve names after boot (the image waits to start
   systemd-resolved until the data partition is mounted).
   Settings → System shows the same version.

The internal disk of a real PC is still untouched if you boot from USB. The
one-time boot menu is the same as M1 (F7 on the IT15, Del for setup).

## Update now

The box does not install updates overnight. That stays a later milestone.

1. The box needs a network path to GitHub (or, in the QEMU test, to the
   machine serving the files).
2. Open **Settings**. The System section shows the running version.
3. **Check for updates**. The check uses the GitHub releases API and includes
   pre-releases, because the test builds are pre-releases. It does not use
   `/releases/latest`, which would skip them.
4. If a newer `vX.Y.Z` release has the slot image (`couchbox_<version>_*.root.gz`),
   the UKI, and `SHA256SUMS`, the screen names that version and shows **Update now**.
   The slot file is gzip because the systemd in this image does not decompress zstd.
5. The install downloads the inactive-slot image and the UKI, checks them
   against `SHA256SUMS`, and writes the empty slot. This takes several minutes.
   Then **Reboot**.
6. The new system should come up and the version on the tiles and in Settings
   should be the new one. Anything that lived on the data partition is still
   there.

`couch` is not allowed to run arbitrary root commands. couchbox-core calls
`couchbox-update`, and sudo allows only `apply`, `bless`, and `reboot`.

Signing `SHA256SUMS` (a `SHA256SUMS.gpg` file) is not done yet. The hashes are
checked. A signature that would catch a swapped checksum file is a later
milestone, along with dm-verity on the slots. `xone` cannot build a kernel
module at runtime anymore, because the system partition is read-only.

## If the new version is bad

The new UKI is allowed **two** boots. Once the launcher has been up for a few
seconds, the box marks that boot good and the new version stays.

If the launcher never reports healthy, the machine reboots itself through the
two tries and then systemd-boot selects the previous slot. You do not need a
keyboard for that. The data partition is not rolled back; it was never
replaced.

## Home, including from an iPad on VNC

cage shows one full-screen window. It cannot draw a button on top of Plex Web,
so there are two Home buttons that do the same thing:

- On the launcher (the tiles, Settings, Status, Games) the page itself draws a
  gold **Home** button in the bottom-right corner. Touch or click it. It is
  large enough for a finger.
- On Plex Web, a small Chromium extension (id `cdlfigadpmpeflpkjclknmapajjdkfja`)
  inserts the same button into the page. The extension's background script
  calls `http://127.0.0.1:8080/api/home`, which closes Plex and returns to the
  tiles. Chromium is started with `--disable-extensions-except` pointed at
  this extension, so it is the only one loaded. A wildcard extension blocklist
  in policy cannot be used: current Chromium then refuses the unpacked
  extension and covers the screen with an error dialog.
- Plex HTPC is a separate program and does not load the extension. Back+Start
  held on a controller, or F12 on a keyboard, still goes Home. VNC from an
  iPad has neither of those, so use Plex Web when you need the on-screen button.

## What CI checks, and what you check

GitHub Actions boots the image under QEMU and saves a screenshot. A second job
builds this version and the next patch with a failing health check, boots
the first, updates, and confirms the version comes back after the bad boot
fails its health check. The Status API must return the hardware report.

That does not replace a boot on the Unraid VM or the IT15. After the reflash,
the useful report is: the tiles show 0.2.3, Settings can see a newer release
when one exists, Plex Web still opens, and the Home button is visible over
Plex Web from the iPad.
