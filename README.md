# Couchbox

A small restart. The box boots straight into a full-screen tile launcher. The Home screen has these tiles, in this order: **Store**, **Retro Games** (once it has been installed from the Store, PCs only) and **Settings**, which is always last. Settings is a grid whose first tile is **Status** (the hardware report); then come Updates, Network, Help improve Couchbox, Parental PIN, and Install to this PC when it is offered. Settings asks for a parental PIN first, and that covers Status too. Back, Esc, or the controller's B button goes back one level (Updates or Network, then the Settings grid, then the tiles; Status goes back to the Settings grid).

Nothing else is in this image. No Plex, themes, or HDMI-CEC control (the hardware report only says whether a CEC adapter is present). (The only on-screen keyboard is the small one used by Settings > Network.)

## What you can drive it with

- Keyboard: arrow keys, Enter, Esc
- Mouse: move to show the pointer, left click to select, right click for Back, middle click for Home, wheel to scroll (change these under Settings > Controls)
- Xbox-style controller: d-pad or left stick, A to select, B to go back

Everywhere in Settings the arrows (or the d-pad) move the highlight, Enter (or A) presses the highlighted button, and Esc (or B) goes back. On Settings > Updates the two buttons are **Check for updates** and **Update now**. Everything also works with a mouse.

## Status: the hardware report

Open Settings, then the Status tile (the first one, behind the parental PIN), and the TV shows the hardware readiness report as plain text. It starts with a short summary, then the details behind it:

- GPU vendor and driver, and an honest video path: Intel Quick Sync on a PC that has a working VA-API driver, "no VA-API" on a Raspberry Pi (vc4/v3d), "virtual GPU" in QEMU, or "software fallback" when nothing hardware-assisted is available. The PC image includes `vainfo` and the Intel VA-API driver (`intel-media-va-driver-non-free`, which also makes the PC image use Debian's non-free repository) so Quick Sync can be tested; the Pi image does not. If either is missing, the report says that instead of guessing.
- HDMI audio, **TV sound** (0.6.15: one plain sentence, see "Sound firmware (PCs)" below), game controllers, network (default route, reachability, DNS), kernel, Mesa (only if the package is there) and an HDMI-CEC adapter.
- A Details section with the raw output: DRM cards, kernel command line, loaded modules, sound cards, input devices, addresses and routes, resolver status, USB devices, and the package versions that are installed.

Two buttons sit under the report: **Refresh report** (highlighted when the page opens) and **What this box can run**. Left and Right always move almost a page, whichever button is highlighted. Down on Refresh report moves the highlight to the second button (it does not scroll); Up on the second button moves it back. Up on Refresh report and Down on the second button scroll a comfortable chunk. Enter or A presses the highlighted button. Esc or B goes back to the tiles. On Refresh report the page says "Collecting a new hardware report.", keeps working while it waits, then shows the new text. If the box can't make one, it says so in plain words and keeps showing the old report.

A TV remote and an Xbox controller have no Tab key, so they use the arrows as above (d-pad or left stick, A to select, B to go back). Tab and Shift+Tab also move between the two buttons on a keyboard, but they are never required.

**What this box can run** (`/status/can-run`) only reads the report that is already on disk; it never asks for a new one. It says, in plain words, what the hardware should handle for Plex (hardware transcoding, from the report's Video path) and which game systems should run, might run, or are too heavy, by kind of machine (Intel PC, Raspberry Pi 4, Raspberry Pi 5, virtual machine; AMD and other PC graphics use the Intel PC games list). It shows no percentage and nothing is installed. If there is no report, or it can't tell the machine, it says so and tells you to press Refresh report on Status. Up and Down scroll, Left and Right move a page, Esc or B returns to Status.

Opening the page only reads the file that is already on disk; it never runs the collector. (An older version started the collector through `sudo` when the page opened. On a box with no DNS, sudo's name lookup never finished and the page sat on "Collecting" with the report sitting right there.)

### Where the files are

- `/var/lib/couchbox/diagnostics/latest.txt` and a timestamped copy, `couchbox-diag-<UTC time>.txt`, on the data partition. The directory is `0755` and the files `0644`, owned by root, readable by everyone. The newest 20 timestamped copies are kept.
- One more copy at the top of the boot partition, `couchbox-diagnostics.txt`: `/boot/firmware/` on a Pi (`LABEL=BOOT`) and `/boot/` on a PC (`LABEL=ESP`), so the report can be read by plugging the stick or card into another computer. It is a single file; the `a/` and `b/` slot folders, loader and kernels are not touched. If the boot partition is missing or read-only, the footer of the report says so and the data-partition copies are still written.
- `couchbox-diag-boot.service` writes a report about 8 seconds after boot, once the data partition is mounted and udev has run.

### Privilege

The launcher (user `couch`) never gets root and never uses `sudo`. Refresh report writes `/run/couchbox/diag-request`. `couchbox-diag.path` sees it and starts `couchbox-diag.service`, a oneshot that runs `/usr/lib/couchbox/couchbox-diag` as root; the contents of the request file are never used. The collector says what it is doing in `/run/couchbox-diag/status` (`state=running|done|failed` and the time), and the page checks that file and `latest.txt` once a second without blocking. Every outside command in the collector has a time limit, and the service has its own, so a collect cannot hang.

### What is never in it

Wi-Fi passwords. The collector does not read `/var/lib/couchbox/network` (saved networks and `connections.json`), iwd profiles, `/etc/shadow` or anything of that kind. Network details come from `ip -br link`, `ip -br addr`, `ip route` and `resolvectl status`. As a last guard, any output line that looks like a secret is replaced with "(line hidden: it looked like a secret)".

### Trying it by hand

On a running box: `systemctl start couchbox-diag.service` (as root) collects a new report, or run `/usr/lib/couchbox/couchbox-diag` and it prints the file paths it wrote.

## Network

Settings > Network shows one card per wired and Wi-Fi connection (virtual interfaces are skipped): its state (Connected, Not connected, Connecting…, No cable), the Wi-Fi network name, IP address, subnet mask, gateway, DNS servers, and whether it is set to Automatic or Manual. A box with no Wi-Fi adapter says "This Couchbox has no Wi-Fi."

- **Choose a Wi-Fi network** scans, lists networks with signal (four bars and Strong/Good/Fair/Weak) and whether they need a password. Pick one; a network that needs a password opens the on-screen keyboard. Progress and errors are plain: "Connecting…", "Connected", "Wrong password, try again.", "Couldn't connect." **Forget this network** removes the current one. Saved networks reconnect after reboots and updates.
- **Change settings** chooses **Automatic** or **Manual** per connection. Manual takes IP address, subnet mask (like 255.255.255.0), gateway, DNS 1 and optional DNS 2. Mistakes are explained next to the field (bad address, bad mask, gateway on another network, reserved address).
- **Safety net.** A Manual change is on trial for 60 seconds with a **Keep these settings** button. The page counts down ("Going back to the old settings in 42 s. Press Keep these settings to keep the new ones."), and the button is highlighted so Enter or A keeps them. If it is not pressed in time, the previous settings come back by themselves, whether or not the new ones seem to work, and Network says "Keep these settings wasn't pressed in time, so Couchbox went back to the old settings." This is done by the root service (and also at boot if the power went out during a trial), not by the page. Automatic is always one press away.
- **On-screen keyboard.** Arrows move over keys, Enter types, Esc closes it and the field keeps its old value, Done applies. Letters (with Shift), digits, a symbols page, Space, Backspace and Show/Hide for passwords; a numeric one for the address fields. A physical keyboard also types while it is open.

### How it works

- **Stack.** systemd-networkd keeps doing addresses, gateway and DNS for wired and Wi-Fi alike. `iwd` (with `EnableNetworkConfiguration=false`) only signs in to Wi-Fi. The shipped `20-wired.network` and `25-wireless.network` are the Automatic defaults. A Manual connection is a generated `/run/systemd/network/10-couchbox-<interface>.network`, which sorts first.
- **Privilege split.** The launcher (user `couch`) never gets root. `couchbox-netd.socket` creates `/run/couchbox-net/net.sock` (root, group `couch`, 0660) and starts `couchbox-netd.service`, which is this same binary: `Couchbox.Launcher --netd serve`, as root. It speaks one JSON line per request and only knows `status`, `scan`, `connect`, `forget`, `set` and `confirm`; everything is validated again there. Passwords are written to a root-only iwd profile file, never put on a command line and never logged. Status comes from `ip -j`, `resolvectl dns` and iwd's D-Bus objects (via `busctl --json=short`).
- **Persistence.** `/var/lib/couchbox/network/connections.json` (per-connection Automatic/Manual values) and `/var/lib/couchbox/network/iwd/` (iwd's saved networks, via `STATE_DIRECTORY`) are on the data partition, root-only, and survive A/B updates. `couchbox-net-apply.service` runs before networkd at every boot (`Couchbox.Launcher --netd apply`): it creates those directories on a first boot, puts back an unconfirmed trial, and writes the networkd files.
- **Revert.** `pending.json` records the previous settings while a change is on trial. The service checks every 2 seconds; after 60 seconds without "Keep" it restores the previous settings. There is no reachability check; only the button keeps a change.
- **Firmware.** Pi 4/5 get `firmware-brcm80211` (brcmfmac43455), the PC gets `firmware-iwlwifi` (and, since 0.6.15, sound firmware, see "Sound firmware (PCs)"), and `wireless-regdb` is installed everywhere. `mkosi.postinst.chroot` fails the build if the key files are missing.

### Trying the Network page without hardware

Run the launcher with `COUCHBOX_NET_MOCK=1` (or `COUCHBOX_NET_MOCK=nowifi` for a box with no Wi-Fi adapter) and it uses an in-process fake with one wired and one Wi-Fi connection:

```bash
COUCHBOX_NET_MOCK=1 dotnet run --project src/Couchbox.Launcher
```

In the fake, a Manual change goes back after 60 seconds unless you press Keep, the Wi-Fi password `wrongpass` is refused, "Hallway" never connects and "Corp (work)" is a network type Couchbox can't join.

## Help improve Couchbox (opt-in)

Settings has a third entry, **Help improve Couchbox**. It explains, in plain words, what this box sends, and lets the person choose **No thanks**, **Share anonymously** or, once sharing is on, **Stop sharing**. The default is off. **If sharing is off or was never answered, the box makes no connection for this at all.**

- **What is sent.** Check-in (`POST /v1/heartbeat`), exactly these fields: `installId` (the random 32-character ID), `version` (x.y.z), `machine` (`pc`, `pi4`, `pi5` or `unknown`), `video` (`quick_sync` if the Status report's Video path starts with Intel Quick Sync, otherwise `software`), `sentAt` (UTC). A crash report (`POST /v1/crash`) has those five plus `reason` (`launcher_crash`, `updater_crash`, `update_failed` or `rolled_back`), `process`, `excerpt` (at most 8 KB), and, only when known, `exitCode`, `signal`, and (for `update_failed` and `rolled_back` only) `fromVersion` and `toVersion`. Never sent: Wi-Fi names or passwords, IP addresses, Plex server names, ROM or game titles, or the Status hardware report. The excerpt is the end of the service's journal with secret-looking lines hidden, addresses (IPv4, IPv6, MAC) replaced by `[address]` and Wi-Fi name lines dropped.
- **Where.** `https://couchbox-intake.lv426.cloud`, over HTTPS, with a 10 second timeout. The only code that opens a connection for this is `Share/ShareSender.cs`.
- **When.** A first check-in within about 30 seconds of pressing **Share anonymously**, then once a day (a box that already said yes on 0.4.2 starts after it updates, with no new question). Crash reports are sent when they are first seen: the launcher ending badly (systemd `ExecStopPost` runs `Couchbox.Launcher --report-exit launcher` as root), the updater ending badly (signal, core dump, watchdog, timeout or an unhandled exception, which exits 70; a failed check or "up to date" is not a crash), an update that was started and did not finish, and an update that did not stick (reported once, as the rollback only). Limits on the box: at most 4 check-ins in 24 hours and 3 crash posts an hour.
- **The queue.** `/var/lib/couchbox/share/queue/` (mode 0700, made when first needed), one JSON file per item, written atomically with mode 0600: at most one pending check-in and 20 crash reports (the oldest is dropped when full). Crash reports older than 14 days are dropped unsent. Network errors, 5xx and 429 are retried with a back-off from 5 minutes up to 6 hours (a longer `Retry-After` wins). A 400, 413 or 415 drops the item. `send-state.json` beside it holds the last good check-in time and the back-off.
- **Turning it off.** **Stop sharing** is checked before every send, so sending stops right away: nothing more is queued and the queue is not flushed. There is no delete request; nothing is deleted on the server. Crash reports are kept 90 days there, and a box's check-ins until it has not been seen for 180 days.

- **Where it lives.** `/var/lib/couchbox/share/choice.json` on the data partition (so updates keep it). The folder is created by tmpfiles (`couch`, mode 0700); the launcher writes the file itself (mode 0600) with `sharing`, `installId` and `changedAt`. The random install ID is made only the first time someone says yes, is kept when they turn sharing off, and is never shown. A missing or unreadable file means "not asked yet" and off. If the file cannot be written, the choice is kept until restart.
- **First-boot ask.** If no choice is stored, the launcher shows this screen before the tiles (a redirect of the first page load of `/`). Once a choice is stored, boot goes straight to the tiles, including after an update. Network and Updates stay reachable from Settings.
- **Keys.** On the first ask, **No thanks** is highlighted, and Esc or B also means No thanks (it stores off and goes on to the tiles). With a choice already stored, Esc or B only leaves.

## Temporary boot debug (0.4.5)

The 0.4.2 to 0.4.4 PC images showed a stuck white screen on a GEEKOM IT15 (Intel Arc, Arrow Lake-H) while QEMU worked. 0.4.5 added temporary aids. The temporary upload of the boot logs to the dashboard was removed in 0.6.14; the boot logs on the boot partition and the software graphics stay.

- **Software graphics, always.** cage and Chromium now use software rendering on every machine, not only under QEMU. To try the GPU again, add `couchbox.gpu=1` to the kernel command line, or create the file `/var/lib/couchbox/couchbox-gpu-on` on the data partition. What was chosen is written to `/run/couchbox/graphics` and the journal.
- **Boot logs on the boot partition.** `couchbox-bootlog.service` saves a scrubbed text snapshot (at most 30000 bytes) three times per boot (about 15 s, 20 s after the kiosk starts, and 60 s after that) to the top of the boot (FAT) partition: `couchbox-bootlog.txt` (newest), `couchbox-bootlog-prev.txt` (the one before, same boot) and `couchbox-bootlog-prevboot.txt` (the last one of the previous boot). Each write is synced to the disk before it is renamed into place, so pulling the power cannot lose both the old and the new copy. Copies also go to `/var/lib/couchbox/diagnostics/bootlog-<stage>.txt`. The scrubbing is the same as for crash reports (Wi-Fi name lines dropped, secret-looking lines hidden, addresses replaced by `[address]`); serial numbers and the machine UUID are never read.

**Reading the boot partition on Windows.** The boot partition gets no drive letter. Open 7-Zip File Manager as administrator, go to `\\.\PhysicalDrive<N>` (N is the stick's disk number in Disk Management), and open the partition entry named like `0.ESP.img`. The `couchbox-bootlog*.txt` files and `couchbox-diagnostics.txt` are at its top.

## Startup splash (0.4.6)

Chromium starts slowly from the USB stick, and on software graphics the TV used to show plain white or black for about 2 minutes (3+ on the first boot). Now a Couchbox logo screen shows from the moment cage is up: the logo, "Starting up, this can take a couple of minutes", and a slow progress bar that eases towards about 90 % and never reaches 100 % by itself. After about 4 minutes the text becomes "Still starting. This is taking longer than usual. Please wait."

- **Two layers.** First a native splash: `kiosk-session` starts `foot` (a tiny Wayland terminal, software renderer) fullscreen, running `/usr/lib/couchbox/couchbox-splash`, which draws the logo, text and bar with terminal text. The font size comes from the screen height (height / 22 pixels, 1080 when unknown), so it is large on 1080p and 4K. Then Chromium starts at once on `/usr/lib/couchbox/splash/index.html`, which looks the same, polls `http://127.0.0.1:8080/health` every second and switches to the launcher when it answers. Its clock continues from the native splash: the URL carries `?s=`, the wall-clock start of the splash in epoch seconds, and the page works out the elapsed time from it on every tick (if that is missing or nonsense, it counts from the page load). foot stays alive behind Chromium, so the splash shows again if Chromium crashes.
- **No GPU, no disk.** Both layers need no GPU and write nothing to disk, so pulling the power during the splash is harmless. If foot is missing or dies, the kiosk carries on without it.
- **Where the texts live.** The constants at the top of `image/mkosi.extra/usr/lib/couchbox/couchbox-splash` (native) and the top of the script in `splash/index.html` (page): the two messages, the 240 s limit and the bar timing. Change both together.
- **Test hooks.** `COUCHBOX_SPLASH_NOW`, `COUCHBOX_SPLASH_ONCE`, `COUCHBOX_SPLASH_COLS`, `COUCHBOX_SPLASH_ROWS`, `COUCHBOX_DRM_DIR`, `COUCHBOX_FOOT`, `COUCHBOX_SPLASH` and `COUCHBOX_UPTIME_FILE` are for the tests only.

## Update progress (0.4.7)

On a slow USB stick, Settings > Updates > Update now used to sit at "Downloading… 99%" for minutes, then fall back to "Checking…". The update now shows each phase, in order:

| Phase | Text |
| --- | --- |
| Downloading | `Downloading… N%` (real share of the compressed download; 100 once the last byte is read) |
| Saving | `Saving the update… this can take several minutes. Please don't unplug.` (plus `(N min)` after the first minute) |
| Verifying | `Verifying…` |
| Finishing | `Finishing the install… please don't unplug.` |
| Restarting | `Restarting to finish` |

- **Saving percent.** CI adds one comment line per update payload to `SHA256SUMS.txt`, from `xz --robot --list`: `# uncompressed-size couchbox-0.4.7-pc-update.ext4.xz 1234567890`. The updater polls the written-sectors counter of the slot's partition (`/sys/class/block/<name>/stat`, field 7) every second, takes a baseline when the install starts, and shows `(sectors now - baseline) * 512 / size` as 0 to 99 until the write and its final sync are done, then 100. This follows the real device writes, whatever the page cache does. A bar under the message shows Downloading and Saving percents. If the line is missing (older releases, hand-made feeds) the size is unknown: no percent and no bar, only the text with elapsed minutes. Old updaters and `sha256sum -c` ignore the comment lines.
- **Stalled.** If the write counter has not moved for 60 s, status.json carries `stalledSeconds` and the text becomes `Still saving… the USB stick is slow. Please don't unplug.` (plus `(N min)`).
- **Always fresh.** The updater re-stamps status.json every 3 s from the start of the download until Restarting or a failure, so the screen never falls back to "Checking…" (it does so after 90 s without a stamp).
- **Compatibility.** New states are `saving`, `verifying` and `finishing` and the new fields are `elapsedSeconds` and `stalledSeconds`. `installing` still reads as before. A 0.4.6 launcher that reads a new state shows nothing (idle) instead of a message.

## Parental PIN (0.5.0)

All of Settings is behind a 4-digit PIN.

- **Once per visit.** Opening Settings from the tiles asks for the PIN. After that the Settings menu and every page in it (Updates, Network, Help improve Couchbox, Parental PIN, Install to this PC) are open until you go back to the tiles (Back, Esc or B from the Settings menu, or Home). Next visit asks again. Ten minutes with no key press also locks it. A reload of the launcher starts a new visit.
- **First entry.** A box with no PIN shows "Set a parental PIN", then asks for it twice. Backing out of that screen goes to the tiles and sets nothing; Settings stays closed.
- **Wrong tries.** 5 wrong tries lock the pad for 1 minute, and each further round of 5 doubles the wait.
- **Change it.** Settings > Parental PIN: current PIN, new PIN, new PIN again. (Plex Home profile PINs are separate.)
- **Updates keep running.** The PIN only guards the screens. Automatic overnight updates and the boot-time update check run whatever the PIN is.
- **Where it lives.** The PIN is kept (as a salted hash, never the digits) in `/var/lib/couchbox/pin` on the data partition. It survives updates, and Install to this PC copies it to the internal disk.

### Forgot the PIN?

No keyboard and no Linux needed:

1. Write a fresh Couchbox USB stick on a Windows PC, the same way as for the first install.
2. Boot the box from that stick. It has no PIN, and asks you to set one when you open Settings.
3. If the box runs from the stick, that is all. If the box is installed on its internal disk, open Settings > Install to this PC on that stick and install again. The internal disk is made from the stick, so it gets the stick's new PIN and the old one is gone. This also resets Wi-Fi and the other settings on the internal disk.

## Network folders (0.5.1)

Settings > Network folders lets the box use a folder on your NAS or another computer, such as a UNAS-Pro with Movies, TV Shows, Music and ROMs. Apps will pick from this list later; this release only adds, tests and removes the folders.

- **Where.** It sits right after Network in Settings, so it is behind the parental PIN like the rest. The PIN is asked once per visit, not again here.
- **Adding one.** One question per screen: the kind of folder (Windows or NAS folder, or Linux NAS folder), a name, the server, the folder on the server, a user name and password (Windows or NAS folders only), and whether apps may only read or may change files (Read only is the default; changing files asks a second time). Then Couchbox tries the folder and says "Connected. I can see N folders." or one plain sentence about what is wrong. If the NAS is simply off tonight, "Save it anyway, I'll check later" keeps it, and the card says Offline until it works. Back goes one question back.
- **Starting points.** "Add a Games folder" (named Games, for ROMs) and "Add a Media folder" (named Media, for movies, shows and music) only fill in the name, a hint and Read only. You still choose the kind, server and folder, can change the name, and can use a starting point more than once.
- **Each folder shows** its name, Online, Offline, Checking or Wrong password, and Read only or Can change files, with Test connection and Remove. Removing a folder here never touches anything on the NAS.
- **A NAS that is off never slows the box.** Folders are only connected when something opens them, and let go again after 10 minutes unused. Nothing in the startup waits for the network or the NAS, and a program that opens a folder while the NAS is off gets an error after about 12 seconds. The Settings page only reads a small status file that is refreshed every 30 seconds; it never opens the folder itself.
- **No waiting for "online".** Folders are mounted on demand when opened and never wait for the network to be "online", so an unused or unplugged adapter cannot stop a folder from opening. A folder that can't be reached just fails fast and tries again the next time it is opened.
- **Passwords are never shown.** The password field shows dots and has no Show button. Passwords are kept in a file only the system can read (`/var/lib/couchbox/mounts/creds`), never put on a command line, never logged, and never in the Status report, the Help improve Couchbox report, crash excerpts or the boot log. Neither are server or folder names.
- **Updates keep them.** The list lives on the data partition, so A/B updates and rollbacks keep it. **Install to this PC** copies the list and the passwords to the internal disk, so the first boot there already sees the NAS. (The folders themselves are not copied, only the list.)
- **Under the hood.** Like Network, the page talks to a small root service (`Couchbox.Launcher --mountd serve`, socket `/run/couchbox-mounts/mounts.sock`, group `couch`) that checks everything again. At every boot `couchbox-mounts-apply.service` writes one `.mount` and one `.automount` unit per folder into `/run/systemd/system`, after the data partition and once the splash is up, and before nothing. SMB uses `vers=3.1.1` and then 3.0 (never SMB1); NFS tries version 4 and then 3 (3 with `nolock`, so no `rpcbind` runs at boot). Read-only folders are mounted `ro,soft`; changeable ones `rw,hard`. Files on SMB folders belong to the `couchshare` group.

### Find on my network (0.6.4)

On the Network folders page, "Find on my network" searches the local network for file servers (Bonjour/mDNS, WS-Discovery and NetBIOS, about four seconds, then only machines that answer on port 445 are shown), lists a server's folders with `smbclient` (asking for a user name and password only if the server wants one), and carries on with the usual questions from "what is this folder for" to Test. "Enter address instead" is the old way of typing an address. The password goes to the root service only, in a 0600 file for `smbclient -A`, never on a command line or in the journal.

Picking a share now opens it: a list titled with the path (for example "Media > Games") with "Use this folder" first and the folders inside it. Enter goes down a level, Back goes up one (and from the top of the share back to the share list), and "Use this folder" at any level fills in the folder as `Media/Games` (mounted as `//server/Media/Games`). Hidden and system folders and names ending in `$` are left out, and a list is cut at 500 with a note. The computer page does the same with links. Folders added with **Add a Games folder** start as "Can change files" (saves and settings live next to the games); Media and plain folders start as Read only, and you can change it before saving. On a saved folder, "Change to Can change files" / "Change to Read only" switches it without removing it (the first asks to confirm), on the TV and in the computer page's folder list.

## Bluetooth (0.6.17)

Settings > Bluetooth pairs and forgets controllers, keyboards, mice, remotes, headphones and speakers, using only a remote, keyboard or gamepad.

- **Where.** Right after Network folders in Settings, so it is behind the parental PIN like the rest. The PIN is asked once, on the way into Settings, and never again inside Bluetooth (Add a device, pairing, Forget and Cancel do not ask).
- **Add a device.** Put the device in pairing mode, choose **Add a device**, and pick it when it shows up. A keyboard may show a number to type on it; some devices ask "Does the device show this number?" (Yes or No). The box looks for at most two minutes. Cancel, Back, Home or leaving the page ends pairing mode at once, and the box is never visible to other devices outside this screen.
- **Forget.** Choose a device on the list, then Forget or Keep.
- **No addresses.** The page shows names and the kind in plain words, never a Bluetooth address.
- **No Bluetooth.** If the box has no radio, or it isn't ready, the page says so and points out that wired controllers and USB receivers still work.
- **Under the hood.** Like Network folders, the page talks to a small root service (`Couchbox.Launcher --btd serve`, socket `/run/couchbox-bt/bt.sock`, group `couch`) that talks to BlueZ. To try the page without a radio, start the launcher with `COUCHBOX_BT_MOCK=1` (fake paired devices and scripted nearby ones: a keyboard that wants a typed number, headphones, a remote, a speaker that asks to confirm a number, and a pad that fails) or `COUCHBOX_BT_MOCK=noradio`.

### Xbox Wireless Controller pairing (0.6.35)

An Xbox Wireless Controller (Bluetooth LE, Series and One S style) paired, went quiet for a moment, and BlueZ dropped the link ("Connection Timeout 0x08", about half a second later), so the page said "Couldn't pair." BlueZ's LE defaults ask for a 30-50 ms connection interval and a 420 ms supervision timeout. `image/mkosi.extra/etc/bluetooth/main.conf` now has (written for Debian trixie's BlueZ, 5.82; the keys exist since BlueZ 5.50, `Privacy = device` in a later 5.x):

- `[General]`: `Privacy = device`, `JustWorksRepairing = always` (Xbox pads re-pair with Just Works after a reset or a firmware update; the box is only pairable while **Add a device** is open, at most 120 seconds, so this is safe), `FastConnectable = true`, `ControllerMode = dual`. The existing `Name`, `DiscoverableTimeout = 0` and `PairableTimeout = 0` are unchanged: nothing is ever discoverable or pairable by default.
- `[LE]`: `MinConnectionInterval = 7`, `MaxConnectionInterval = 9` (units of 1.25 ms: 8.75-11.25 ms), `ConnectionLatency = 0`, `ConnectionSupervisionTimeout = 200` (units of 10 ms: 2 seconds, so a pad that pauses after pairing keeps its link).
- **Delivery on update.** `/etc/bluetooth/main.conf` is part of the root filesystem that an update writes whole into the other slot; the data partition holds only `/var/lib/couchbox`, and `/boot` (or `/boot/firmware`) is the only other mount (`couchbox-disk-generator`). Nothing overlays `/etc`, so the first boot of the new slot starts `bluetoothd` with the new file and no restart hook is needed.
- **What the helper logs.** When a Pair or Connect call fails, `couchbox-btd` writes one journal line with BlueZ's error name and message, for example `couchbox-bt: pair failed: org.bluez.Error.AuthenticationFailed: Authentication Failed` or `couchbox-bt: connect failed: org.bluez.Error.ConnectionAttemptFailed: Page Timeout`. The message is one line, control characters are removed, it is cut at 200 characters, and any Bluetooth address in it is replaced by `[address]`. Device names, addresses, codes and PINs are never logged. (BlueZ 5.73+ also has a `Disconnected` signal with a reason; it is not logged yet.)

### Pairings survive updates (0.6.35)

BlueZ keeps pairings in `/var/lib/bluetooth`, which sits on the A/B root slot and so used to start empty after every update. Since 0.6.35 the real directory is `/var/lib/couchbox/bluetooth` on the data partition (root only, mode 0700), bind-mounted onto `/var/lib/bluetooth` by `couchbox-bt-state.service` before `bluetooth.service` starts (`/usr/lib/couchbox/couchbox-bt-state`). On the first 0.6.35 boot, when that directory does not exist yet, the pairings are copied in from the other slot (the previous version), which is mounted read-only and never written to. If anything fails the box starts with no pairings and boots normally. "Install to this PC" copies the pairings to the internal disk, and no report or log ever contains the keys or a Bluetooth address.

### Bluetooth sound can lag in games

Bluetooth headphones and speakers add a delay between what happens on screen and what you hear, which is easy to notice when playing. For games, a cable or the TV speakers is better. The page says this on the list when headphones or a speaker are paired, and again right after pairing one. Sound over Bluetooth is not set up on this box yet, so pairing headphones or a speaker does not mean sound will come out of them; the page says so instead of claiming it works.

## Store and Games (0.6.0)

The home screen has a third tile, **Store**. It holds one thing for now, **Retro Games** (called Games before 0.6.25), which lets you play NES and SNES games from a tile. Retro Games is for PCs only in this release: on a Raspberry Pi the Store says "Not for this box" and "Retro Games works on PCs for now." NES and SNES games kept in a `.zip` or `.7z` play as they are, with no unpacking by you (0.6.22): one game per archive, so a zip or 7z with several games, or none, is left out of the list.

### Installing and removing

- Open Store, pick Retro Games, press **Install**. It asks for the parental PIN every time (and again for Remove). Then one progress bar with one word on it (Downloading, Checking, Installing, Setting up). You can leave the screen: the install carries on, and coming back shows how far it has got. When it is done the page says "Retro Games is ready." and Home gets a **Retro Games** tile.
- If anything goes wrong (the network drops, a download does not match what was tested, the disk is full), nothing is kept: the page says "Couldn't finish installing Retro Games. Nothing on your box changed. Try again." The box also says so up front when there is no network ("Can't install right now. This needs a network connection.") or not enough room ("Not enough room. Retro Games needs about 3 GB free.").
- **Remove** asks "Remove Retro Games from this box? Your game files are not touched." (Keep is highlighted), then the PIN. It takes the tile away and deletes what Games installed. It keeps your saved games, so installing it again finds them.
- While it installs, the box counts as in use, so the overnight update does not restart it halfway.

### What it downloads, and where it lives

About 1 GB is downloaded and about 3 GB of room is needed. Two things come from the internet, both pinned to the exact versions that were tested and checked before they are used:

- the emulator, RetroArch 1.22.2 from Flathub, at one tested commit (never a general update);
- the NES and SNES emulator files (`fceumm` and `snes9x`) from libretro's 1.22.2 release, checked by size and SHA-256.

Everything is on the data partition, so OS updates keep it. `/var/lib/couchbox/apps/` holds the Flatpak installation (`flatpak/`), `games/cores/` (the emulator files), `games/saves/` (saved games, owned by the launcher user, mode 0700) and `installed.json` (what is installed, written last, so the tile only shows once everything is in place). **Install to this PC does not copy any of it**; install Games again from the Store on the new disk. The list of what the Store can install is a plain catalog in the image (`/usr/lib/couchbox/store/catalog.json`), and a newer signed list can arrive from the internet (see Store feed, below).

### Store feed (0.6.9)

The Store list can grow without a new OS image. The catalog (`store/catalog.json`, schema `"version": 1` plus a `"serial"` counter) is wrapped in a signed envelope, `couchbox-store-feed.json`: `{"format":"couchbox-store-feed/1","keyId","catalog" (base64 of the exact catalog bytes),"signature" (base64 DER ECDSA P-256 / SHA-256)}`. The signed message is `couchbox-store-feed/1\n` followed by the catalog bytes. Public keys ship in the image (`/usr/lib/couchbox/store/keys/ID.pub.pem`; the file name is the key id: the first 16 hex of the sha256 of the DER public key). Only those keys are trusted.

- **Two lists, the higher serial wins (anti-rollback).** The image carries the **built-in catalog**, a plain `catalog.json` (serial 1 now). **It has no signature on purpose: it is part of the read-only image, which is as trusted as the code that reads it.** Only what arrives from the network has to be signed. The last accepted online list is kept on the data partition (`/var/lib/couchbox/store/feed/last-good.json`, with `state.json` saying how the last try went). Every reader (the launcher and the root helper) checks that file's signature every time it loads it; one that does not verify is ignored. The box uses whichever has the higher serial, so an older feed can never replace a newer list; a tie goes to the built-in one, so an OS update with a newer built-in list is never held back by an old feed. The image build stops if the built-in catalog or every public key is missing, and CI fails if the built-in serial is above the one in `store/catalog.json`.
- **Finding it.** No GitHub API and no rate limit: with serial N in use, the box asks for `https://github.com/007darkmatter5/Couchbox/releases/download/store-feed-{N+1}/couchbox-store-feed.json`. A 404 means up to date; a 200 is taken only if the signature is valid and the inner serial is exactly N+1; then it tries N+2 (at most 10 steps). Only https, 15 s per request, 1 MiB at most. Only the root helper (`couchbox-appsd`) fetches, when the Store page opens (at most once a minute, in the background) and after each update check. The launcher never waits for the network.
- **Fallback.** Offline, a bad signature, a wrong or old serial, or a damaged file all keep the list the box has; the Store page then shows one line, "Couldn't refresh the Store list. Showing the last good one."
- **Unknown fields are ignored; unknown kinds are hidden.** Known kinds: `flatpak` (Games only) and `system` (needs Couchbox 0.6.9 or newer). A box that does not know a kind simply does not show that entry and shows the rest; a new kind needs an OS update, a new app of a known kind does not.
- **The `system` kind** installs a background service from a pinned `.tar.gz` per CPU (size and sha256 checked, only the listed files unpacked, each hashed) under `/var/lib/couchbox/apps/system/ID/app`, with its own `state/` (kept across updates, deleted on Remove). The helper writes the systemd unit itself (never from the feed) into `/run/systemd/system/couchbox-app-ID.service`, and `couchbox-system-apps.service` writes and starts the units again at every boot after re-checking the files' hashes. A failed install or a unit that does not stay running puts everything back. No Home tile and no Open button.
- **Test-only overrides** in a root-owned `/var/lib/couchbox/store/store.conf` (KEY=VALUE lines):
  - `FeedBase=http(s)://...` replaces the download address (an http base also allows http payload URLs).
  - `TestKeysDir=/absolute/dir` (**test only, for the VM walkthrough**) adds public keys from that directory to the shipped ones, for the helper, the updater and the launcher alike. It is honoured **only when `FeedBase` is set in the same file**, and only if the directory and each key file are owned by root and not writable by group or others; otherwise it is skipped silently (one line in the `couchbox-appsd` log says so). Never use it on a box you care about: whoever holds such a key can publish a list to that box.
- **Later, not in this version:** per-app firewall rules (they come with the Tailscale work), and Tailscale itself.

#### How to add an app to the feed

Nothing here needs a Linux machine or the private key: the signing is done by the **Store feed** workflow in GitHub.

1. **Edit `store/catalog.json`** (add an entry to `"apps"`). You do not need to touch `"serial"`: the workflow sets the next one itself.
2. **Fill in the entry.** Fields every entry has: `id` (lowercase letters, digits and `-`, up to 31 characters, unique, never reused for something else), `name` and `short` (what the tile and page say), `kind`, `architectures` (`x86_64` and/or `aarch64`), `size` (text shown to the user, installed size), `download` (text, download size), `needBytes` (free space required on the data partition, a number), `note` (optional line on the app's page).

   **Worked example: Tailscale (0.6.11).** The real entry is in `store/catalog.json` (and in the image's built-in `catalog.json`; the two list the same apps). It is a `system` app with a payload for each CPU: the official static tarballs from `pkgs.tailscale.com`, pinned by exact URL, size and sha256, with `prefix` set to the folder inside the tarball and only the two files the service needs (`tailscale`, the command-line tool the Store helper uses, and `tailscaled`, the daemon) listed and hashed. Its `service` is `"exec": "tailscaled"` with the arguments `--state={state}/tailscaled.state`, `--statedir={state}`, `--socket={run}/tailscaled.sock`, `--tun=tailscale0`, `--port=41641`; `{state}` is on the data partition, so a login survives an OS update. To get the hashes: download the tarball, `sha256sum` it, unpack it and `sha256sum` each listed file; then `python3 scripts/store-feed.py check store/catalog.json`. A new Tailscale version is only a pin bump (new URL, sizes and hashes, and `system.version`); never add anything that runs `tailscale update`.

   A **system** app (a background service), in general:

   ```json
   {
     "id": "example",
     "name": "Example service",
     "short": "Does a useful thing in the background",
     "kind": "system",
     "architectures": ["x86_64", "aarch64"],
     "size": "20 MB",
     "download": "8 MB",
     "needBytes": 40000000,
     "note": "Runs quietly; nothing to open.",
     "system": {
       "version": "1.4.2",
       "payloads": [
         {
           "arch": "x86_64",
           "url": "https://example.org/releases/example-1.4.2-linux-amd64.tar.gz",
           "size": 8123456,
           "sha256": "<64 lowercase hex of the .tar.gz>",
           "prefix": "example-1.4.2/",
           "files": [
             { "name": "bin/example", "sha256": "<64 hex of that file>", "executable": true },
             { "name": "share/default.conf", "sha256": "<64 hex of that file>" }
           ]
         }
       ],
       "service": { "exec": "bin/example", "args": ["--state={state}/data", "--socket={run}/example.sock"] }
     }
   }
   ```

   - `system.version`: the version label (starts with a digit). `payloads`: one per CPU (`arch`), at most 4, each arch once, and an entry must have a payload for each CPU it lists.
   - `url`: **https**, a `.tar.gz` or `.tgz`, a link that does not change. `size` and `sha256`: of the downloaded file itself, exactly.
   - `prefix` (optional): the folder inside the archive that holds the files, ending in `/`; it is stripped. `files`: the **only** files that get unpacked (1 to 64), each by path relative to the prefix, with the sha256 of the unpacked file; `"executable": true` makes it runnable. Nothing else in the archive is unpacked.
   - `service.exec`: must be one of the files marked executable. `service.args`: up to 16; `{state}` (the app's kept data folder), `{run}` (its runtime folder) and `{app}` (where the files are) are filled in by the box. Only the characters `A-Za-z0-9._,:=/@+-` are allowed otherwise. The box writes the systemd unit itself; the feed cannot add anything to it.

   A **flatpak** app (today only Games has the extra pieces the box knows how to handle):

   ```json
   {
     "id": "games", "name": "Retro Games", "short": "Play your NES and SNES games", "kind": "flatpak",
     "architectures": ["x86_64"], "size": "3 GB", "download": "1 GB", "needBytes": 3000000000, "note": "...",
     "flatpak": { "ref": "app/org.libretro.RetroArch/x86_64/stable", "appId": "org.libretro.RetroArch",
                  "remote": "flathub", "commit": "<64 hex: the exact Flathub commit tested>", "version": "1.22.2" },
     "cores": { "url": "https://.../RetroArch_cores.7z", "size": 274237400, "sha256": "<64 hex>",
                "prefix": "folder/inside/the/archive/",
                "files": [ { "name": "fceumm_libretro.so", "sha256": "<64 hex>" } ] },
     "systems": [ { "id": "nes", "name": "NES", "extensions": [".nes"], "core": "fceumm_libretro.so" } ]
   }
   ```

   `flatpak.ref` must start with `app/<appId>/`; `commit` pins the exact build (never a moving branch). `cores` is the pinned archive of emulator files (https, size, sha256, the listed `.so` files with their own sha256). Each `systems[].core` must be one of those files.
3. **Get the sha256 and size of a payload:** `curl -L -o payload.tar.gz URL`, then `sha256sum payload.tar.gz` and `stat -c %s payload.tar.gz` (on Windows: `Get-FileHash -Algorithm SHA256 payload.tar.gz` and the file's size in bytes). For each file listed in `files`, unpack the archive and hash that file the same way.
4. **Check it.** `python3 scripts/store-feed.py check store/catalog.json` (the same rules the box applies). `python3 scripts/store-feed.py pins store/catalog.json` downloads every pinned file and compares size and sha256; or just tick **check_pins** when you run the workflow in step 6.
5. **Open a pull request.** CI runs `check` on both catalogs and the tool tests. When it is green, merge.
6. **Run the signing workflow:** GitHub > Actions > **Store feed** > Run workflow, with `purpose = draft-release` (leave `catalog = store/catalog.json`, `key = primary`; tick `check_pins` the first time). It works out the next serial, signs, verifies against the shipped keys, and creates a **draft** pre-release `store-feed-N` with the one file. The run's summary shows N, the key id, the sha256 and the draft's link. The workflow never makes anything live.
7. **Verify the draft:** open the draft release, check that it has one asset, `couchbox-store-feed.json`, and that its sha256 is the one in the summary (the workflow already compares it with GitHub's own digest). Optionally download it and run `python3 scripts/store-feed.py verify couchbox-store-feed.json --keys image/mkosi.extra/usr/lib/couchbox/store/keys --serial N`.
8. **Get the owner's OK**, then the maintainer makes it public: `python3 scripts/store-feed.py publish-live couchbox-store-feed.json --repo 007darkmatter5/Couchbox --i-have-marks-ok` (undrafts it, downloads the public URL, checks sha256 and signature again).
9. **Confirm a box picks it up:** open the Store on a box (it checks in the background), then reopen the page; the new entry appears, and `/var/lib/couchbox/store/feed/state.json` says `ok` with serial N.

Good to know:

- **Updating a pin** (a new version of a payload): change `url`, `size`, `sha256` and the file hashes (and `version` / `commit`), run `check` and `pins`, and go through the same steps. A box that already installed the old version is not changed until the user updates it in the Store.
- **Removing an app:** delete its entry and publish a new serial. Boxes stop listing it; an app already installed stays installed until the user removes it.
- **Never publish an entry whose kind boxes in the field cannot install.** A box that does not know the kind hides the entry, so the list still works, but nobody can install it, and you only learn that later. `system` needs 0.6.9 or newer; check what is out there before using a kind, and ship a new kind in an OS update first. The same goes for new fields a kind needs.
- Serials only go up. The workflow takes `1 + max(` highest `store-feed-N` release including drafts, the catalog's serial, the built-in catalog's serial `)`, so nobody edits the number by hand, and the tool refuses to create a release that is not above every existing one.
- **No gaps.** A box on serial 6 asks for 7, then 8, and stops at the first 404. So never delete a *published* `store-feed-N` that is followed by a higher one: boxes behind it would never get past it. Deleting an unwanted **draft** is fine when it is the highest one (the next run reuses its number); delete it before running again.

Signing keys, the rotation and the one-time setup are described under **Signing keys** below. `store-feed-N` tags are not `vX.Y.Z`, so the OS updater never sees them.

#### Signing keys

- The **production private key** exists only as the GitHub Actions secret **`STORE_FEED_SIGNING_KEY`** (PEM, ECDSA P-256). The **spare** is **`STORE_FEED_SPARE_KEY`**. Neither is in the repository or on any box. The workflow writes the key to a temporary file with mode 600, never prints it, and deletes it at the end.
- Their **public halves** are in `image/mkosi.extra/usr/lib/couchbox/store/keys/`: `f1b627a48c114313.pub.pem` (primary) and `c821ec6f9b9031bb.pub.pem` (the spare slot, for rotation). The file name is the key id. The image build stops if no `*.pub.pem` named by 16 hex digits is there.
- **One-time setup:** in GitHub, open the repository > **Settings** > **Secrets and variables** > **Actions** > **New repository secret**, name `STORE_FEED_SIGNING_KEY`, paste the whole PEM (including the `-----BEGIN ... PRIVATE KEY-----` lines), save. Do the same for `STORE_FEED_SPARE_KEY`.
- **Rotation** (primary lost or suspected, or just routine): (1) the spare's public key is already in the images, so a box on any recent version trusts it. Run the workflow with `key = spare` for new feeds. (2) Ship a new public key in an OS update (add its `ID.pub.pem` to the keys folder; keep the spare's), and wait until boxes have it. (3) Only then replace the secret `STORE_FEED_SIGNING_KEY` with the new private key, and move the old public key out in a later OS update. Never switch to a key that the boxes in the field do not carry yet: they would refuse every feed signed with it.
- Changing which keys boxes trust always needs an OS update; a feed cannot add or remove keys.

### Putting games on the box

- **Easiest:** Settings > Network folders > **Add a Games folder**, and point it at the folder on your NAS that holds your NES and SNES files. Only the **ROMs folder** inside it is searched (0.6.22): if there is exactly one folder named ROMs in your Games folder, Couchbox picks it by itself; otherwise the Games page asks you to choose, with the **ROMs folder** chip at the end of the Games bar or the **Choose ROMs folder** button (0.6.30; it can make a ROMs folder for you when the network folder can change files) or on the computer page, **Games**.
- **Or** put the files in `/var/lib/couchbox/games` on the box itself.

The Games page looks again every time it opens (down four folders, hidden files and folders skipped, at most 10,000 entries and 20 seconds per folder, never freezing the screen). `.nes` is NES; `.sfc` and `.smc` are SNES, in any letter case. Tiles show a cleaned-up title ("Super Mario World (USA).sfc" becomes "Super Mario World") and the system, sorted by title. If there is no Games folder, the page says "Add a Games folder in Settings, Network folders." with a button; if the folder is off, "Your Games folder is offline right now."; if it has no games, "No NES or SNES games in your Games folder yet."

### Games: box art and search (0.6.20)

Each tile shows the game's box art on top, with the title and system under it. Until a picture is found (or if there is none) the tile shows the title on a dark card with a green bar naming the system. Pictures fill in by themselves while you look; nothing waits for them.

**Search and systems.** Above the games there is a bar: **Search**, then **All**, then one button per system you have games for (today NES and SNES). With the remote or a controller, press Up from the top row of games to reach the bar, Left and Right to move along it, Down to go back to the games. Pick a system to show only its games (the picked one stays lit). Pick **Search** to open the on-screen keyboard; the games narrow down as you type (any part of the title; capitals and extra spaces don't matter). **Done** or **Back** closes the keyboard and keeps what you typed. With a real keyboard you can just start typing on the Games page. A line above the games says what is applied, for example `Search "zel" · SNES · 3 games`. **Back** clears the search and the system choice first (the first game is highlighted); press Back again to go Home. **Home** always goes Home. With a mouse, click Search, a system button or a game.

**Your own pictures.** For a game file such as `Games/SNES/Super Mario World (USA).sfc`, Couchbox looks for a picture with the same name (`.png`, `.jpg` or `.jpeg`), in this order:

1. Next to the game: `Games/SNES/Super Mario World (USA).png`
2. In a `boxart` folder beside the game: `Games/SNES/boxart/Super Mario World (USA).png`
3. Common layouts from other programs, if you already have them: `images/<name>-image.png` or `images/<name>.png` (EmulationStation, RetroPie), `media/box2dfront/<name>.png` (Batocera, Skraper), `covers/<name>.png`

If it finds none, Couchbox looks the picture up online (libretro's public box art) and saves it as `boxart/<name>.png` beside the game. If that folder can't be written (a read-only share, or the share is off), it saves it on the box instead, in `/var/lib/couchbox/apps/games/art/`. **Couchbox only ever adds new picture files. It never replaces or deletes a picture you put there.** To change a picture, put yours next to the game (that one always wins) or in place of the one in `boxart/`. The folders `boxart`, `images`, `media`, `covers` and `downloaded_images` are not searched for games, and neither are hidden files and folders.

**ScreenScraper (optional).** Retro Games > Settings > **Box art** (behind the parental PIN, see "Retro Games settings (0.6.35)" below) can store your own free ScreenScraper developer ID and password (and, if you like, your user name and password) so Couchbox can ask ScreenScraper about games the other places don't know. Each household enters its own; nothing is built into Couchbox. Passwords are never shown again after saving (the page says "Saved"), the file is readable only by the launcher user, and nothing logs them. **Remove login** deletes it. The page is behind the Settings PIN, and the web settings site does not have it.

### Playing

Pick a tile and the game fills the screen; the launcher shows "Playing <title>" behind it and ignores the keyboard and pad. **Home, Guide (the Xbox button), Esc or Back ends the game** and returns to the Games page with the same tile highlighted (a key press that ended the game is not also treated as Back). On a keyboard or TV remote: arrows are the D-pad, Enter is A, Backspace is B, `a` is Y, `s` is X, Space is Start, Tab is Select, `q` is L and `w` is R. Controllers work as they are. The emulator's own menus and hotkeys are switched off, so nothing on screen is about the emulator. Saved games (the in-game save) go to `/var/lib/couchbox/apps/games/saves`, never next to your game files, which the game can only read. Only one game runs at a time.

### Home background and version (0.6.21)

**Your own Home background.** Pick a picture for the Home screen (the tiles). It fills the screen with a subtle dark veil over it so the tiles and text stay readable. Two ways to set it:

- **On the TV:** Settings > **Background** > **Choose a picture**, then browse your network folders with the remote or controller (only folders and PNG or JPG pictures are shown; **Back** goes up a folder). The picture is copied onto the box, so it keeps working when the folder is off.
- **From a computer:** the web settings site has a **Background** page: choose a picture and press **Use this picture**.

**Reset to default** (on the TV page and on the web page) goes back to the plain background. Pictures can be PNG or JPG, up to 12 MB (and up to 40 megapixels). Big pictures are made smaller (to fit a 1920 x 1080 screen) and phone photos are turned the right way up. The picture lives in `/var/lib/couchbox/look/` on the data partition, so updates keep it.

**Name and version.** The "Couchbox" name is now small at the bottom right of Home, with the installed version next to it (for example "Couchbox 0.6.21").

### Under the hood

Like Network folders, the Store talks to a small root service, `Couchbox.Launcher --appsd serve` (socket `/run/couchbox-apps/apps.sock`, group `couch`, started by `couchbox-appsd.socket` the first time the Store asks, so it never delays boot). It only knows `status`, `install` and `remove`, only accepts the id `games` from the built-in catalog, and runs one job at a time. All its scratch files are on the data partition (`/var/lib/couchbox/apps/.staging`), thrown away on failure and when the service starts. Its journal lines are step names and exit codes only. The launcher never logs a game name, path or folder, and the emulator's own output is discarded, because crash reports are cut from the journal. The game runs as the launcher user inside the kiosk session with `flatpak run --installation=couchbox --nofilesystem=host` and read-only access to just the game's folder and the emulator files, its settings file (`/run/couchbox/games/retroarch.cfg`, written fresh into RAM before each game) and a read-write saves folder.

## Tailscale (0.6.11)

An optional Store app (kind `system`, built into the list for PCs and Pis alike) that lets you reach this box from your own devices, away from home, with no port forwarding. Installing it does not join anything: it stays off until you sign in on the TV.

- **Install:** Store, **Tailscale**, **Install** (PIN, like Games). Then **Open** (also **Settings, Tailscale**, which appears only while it is installed). There is no Home tile. Remove asks first, then the PIN, signs the box out of Tailscale as well as it can, and deletes everything the app kept.
- **Sign in** (PIN): the TV shows a large QR code and the same address in big type (`login.tailscale.com/a/...`). Scan it with a phone, or type the address, and sign in to Tailscale there. The page moves on by itself when it is done (**Done** looks again; **Cancel** stops it). If it did not work: "That didn't work. Try again."
- **The card:** "Signed in as ...", **Turn off / Turn on** (off keeps the login), the device name, the MagicDNS name first and the `100.x` number as a backup, **Reach this page over Tailscale** (off by default), and **Sign out** (asks first: Keep it / Sign out). "Needs you to sign in again." when the key has expired; "Can't reach your Tailscale network right now." when it is up but offline. Every change asks for the parental PIN.
- **What it opens on the tailnet, and nothing else:** web settings on port 80, only while **Reach this page over Tailscale** is on (the home Web settings switch alone never opens it), and Diagnostic mode's SSH on port 22, only while Diagnostic mode is on. Signing in to web settings over Tailscale is exactly the same as at home (username and password; with no account yet, the PIN and the TV code first, shown on the TV's Web settings page whenever the page is open). Never an exit node, subnet routes, Tailscale SSH or Tailscale's DNS, and never auto-update.
- **How:** everything runs as root in `Couchbox.Launcher --appsd serve` (`tailscale` is never run by the launcher user), with fixed arguments and time limits. The daemon is `couchbox-app-tailscale.service` (state in `/var/lib/couchbox/apps/system/tailscale/state`, payload next to it, socket `/run/couchbox-app-tailscale/tailscaled.sock`). Sign-in runs as the transient unit `couchbox-tailscale-signin` (10 minutes at most) writing its output under `/run/couchbox-app-tailscale/`; only an address matching `https://login.tailscale.com/a/...` and a `data:image/png;base64,` picture under 200 KB are shown. The flags are `up --reset --hostname=<box name> --accept-dns=false --accept-routes=false --advertise-exit-node=false --advertise-routes= --exit-node= --ssh=false --netfilter-mode=off --shields-up=false` (`--json --qr` for the sign-in); auto-update is switched off with `tailscale set --auto-update=false --update-check=false` because 1.106.4's `up` has no such flag.
- **Firewall:** a second nft table, `couchbox_tailnet` (`/usr/lib/couchbox/tailscale/tailnet-firewall.nft`, priority -20), decides everything that arrives on `tailscale0`: replies, ping and the ports in its `open_ports` set are accepted, everything else is refused. `/usr/lib/couchbox/couchbox-tailnet-firewall` fills the set (80 when Tailscale is installed and the web switch is on, 22 when Diagnostic mode is on) at boot, after install, remove, sign out and the web switch, and whenever `couchbox-remote` turns Diagnostic mode on or off. The home table (`couchbox_web`) no longer matches `tailscale0` at all, so the home rules cannot open the tailnet.
- **The web door** runs when home Web settings is on or the Tailscale web switch is on. A request from `100.64.0.0/10` or `fd7a:115c:a1e0::/48` is admitted only while the Tailscale switch is on; a home address only while the home switch is on. Turning the Tailscale switch off, signing out or removing the app closes the tailnet door and ends every sign-in.

## Diagnostic mode (0.6.6)

Remote help is off by default. In Settings (behind the parental PIN), **Diagnostic mode** can be turned on for 2, 12 or 24 hours; while it is on, the Couchbox maintainer can SSH into the box over your home network, with a key only (no passwords, one fixed public key in `/usr/lib/couchbox/remote/authorized_keys`, account `cbxadmin`). Every screen shows a bar with the time left, and the page shows the box's address. It turns itself off when the time runs out (or with Turn off now), which also ends any open session. A restart keeps it on only while time is left. Nothing about it is sent to the dashboard.

## Web settings (0.6.8)

Accounts were added in 0.6.10 (see below). A small settings page for a computer on your home network, so you can use a real keyboard and mouse (network folder sign-ins are the main reason). It is **off by default** and only runs while you want it.

1. On the TV: Settings (behind the parental PIN), **Web settings**, **Turn on**. The screen shows the addresses and, until the box has a web account, a six-digit one-time code.
2. On your computer, open `http://couchbox.local` (or the number shown on the TV, such as `http://192.168.1.50`).
3. **First visit (no accounts yet, 0.6.10):** sign in with your parental PIN and the code from the TV (it lasts 5 minutes, works once, and a new one appears after it is used). That sign-in can do only one thing: make the first account (username, password, password again). Every other page sends you to that form until it is done; then you land on Status, signed in as that account.
4. **Every later visit:** username and password only. No PIN and no code. Once any account exists, the PIN and code no longer sign in (the sign-in page shows only the username and password form) and the TV stops showing a code.

**Accounts** are made and managed on the TV, behind the parental PIN: Settings, **Web settings**, **Accounts** (works whether web settings are on or off). Add an account (username, password, password again; typed with the on-screen keyboard, shown as dots), change a password, or remove an account (it asks first). Removing an account or changing its password signs that account out on every computer. There can be up to 8 accounts. Usernames are 1-32 letters, digits, dots, dashes or underscores (not case sensitive); passwords are 8-128 characters of anything. The web has no other account management, and no way to see or recover a password: a forgotten one is changed on the TV. If an account already exists (made on the TV), the first web visit just asks for username and password.

Passwords are kept only as a salted slow hash (PBKDF2-SHA256, 600,000 rounds) in `/var/lib/couchbox/websettings/accounts.json` (mode 0600, owned by the launcher user). They are never logged, and the file is not part of any status, dashboard, crash, debug or diagnostics output. **Lockout:** 5 wrong passwords in a row lock that account for 1 minute, doubling for each further lockout up to 60 minutes (kept across restarts); a right password resets it. A name that does not exist is treated the same way and gets the same answers, so a reply never says whether a username exists. On top of that, 20 wrong password sign-ins within 15 minutes (any names) refuse all password sign-ins for 15 minutes (memory only).

**If the accounts file can't be read** (damaged), the box does not go back to the PIN and code sign-in; nobody can sign in on the web. On the TV the Accounts page says "The web accounts can't be read." with a **Start over** button. It asks first, then renames the file to `accounts.json.broken-<UTC time>` (it is never deleted), and the box has no accounts again, so the next web visit uses the PIN and code to make a new first account.

Updating from 0.6.9 needs nothing: there is no accounts file, so the first visit uses the PIN and code.

You can see the box's status (version and whether each network folder is online), add and remove network folders (Find on my network, or type an address), check for updates and Update now (it asks first, because it restarts the box), and change the parental PIN. A computer sign-in ends after 30 minutes with no activity, on a restart, when you turn the page off, and when the PIN is changed. On the first visit, wrong PINs use the same lockout as the TV; the code has its own limit of five tries, and after three codes are used up that way within 15 minutes the page refuses every sign-in for 15 minutes (memory only).

It is for the home network only: the page answers only 127.x, 10.x, 172.16-31.x, 192.168.x and the matching home IPv6 addresses, both in the program and in a firewall table (`couchbox_web`, `/usr/lib/couchbox/websettings/web-firewall.nft`) that refuses everything else with a reset. It is plain HTTP (a trusted https certificate is not possible for `couchbox.local`), so **turn it off when you are done**, especially with guests on your Wi-Fi. Turning it off closes the port and ends every sign-in. The TV itself still uses only `http://127.0.0.1:8080`, and the kiosk browser lock is unchanged. The box answers to `couchbox.local` through systemd-resolved's mDNS; if a computer does not find the name, use the number. If two Couchboxes are on one network the name may become e.g. `couchbox2.local`; the TV shows the name to use, and the number always works.

## Update fix (0.6.1)

The `couch` and `couchshare` user and group IDs are now pinned (988 and 989) and the launcher's folders on the data partition get their ownership repaired at every boot. This fixes boxes updated from 0.5.0, where old files kept the previous `couch` ID and the kiosk showed `ERR_EMPTY_RESPONSE` forever.

## Browser lock (0.6.2)

The kiosk browser can only show the launcher (`http://127.0.0.1:8080/`, also `localhost:8080`) and the startup splash. A Chromium managed policy, `/etc/chromium/policies/managed/couchbox.json`, blocks every other address (the web, `chrome://`, `view-source:`, other `file://` paths), turns off DevTools, Incognito, guest mode, printing, downloads, search, sign-in and sync. The browser Home key (many remotes have one) goes to the launcher Home, never to a web page, and so does a new tab. Internal `chrome://` pages are blocked too (Ctrl+J, history, settings, and similar).

The policy also allows `ws://127.0.0.1:8080/` and `ws://localhost:8080/` (0.6.5), so the launcher's WebSocket reconnects can never be blocked.

A page cannot stop Ctrl+T or Ctrl+N, so `wwwroot/js/lock.js` lets only one launcher page hold the Web Lock `couchbox-main`; an extra tab or window that cannot get it within about 2 seconds hides itself and closes.

## Remote control (0.6.18)

The NVIDIA Shield remote drives the launcher the way a Roku remote does. It is a **Bluetooth HID** device (pair it under Settings > Bluetooth), not CEC: there is no HDMI-CEC control in the image, so a TV's own remote does nothing here. The path is kernel (evdev) > libinput > cage > Chromium > the page's `keydown`, handled in `wwwroot/js/input.js` and `Focus/KeyMap.cs`.

| Button | Key the page sees | Action |
|---|---|---|
| Up / Down / Left / Right | `ArrowUp` ... `ArrowRight` | Move (held keys repeat) |
| OK | `Enter` (after the hwdb remap) | Select |
| Back | `BrowserBack` | Back one level, exactly like Esc or B |
| Home | `BrowserHome` | Back to the tiles (presses Back until Home; a page that keeps Back, such as an install in progress, keeps you where you are) |
| Menu (if the remote has one) | `ContextMenu` (after the hwdb remap) | Open Settings; inside Settings, back to the Settings list. The PIN is asked when coming from the tiles, not again inside Settings |
| Controller Start (Menu, +) | gamepad button 9 | Open Settings (PIN once per visit); inside Settings, back to the Settings list |
| Controller Guide (Home, Xbox, PS) | gamepad button 16 | Back to the tiles, like Home |
| Voice / search | `BrowserSearch` | Swallowed: does nothing |
| Volume, play/pause, rewind, fast forward, Netflix, power | | Nothing yet |

Back, Home, OK and Menu ignore key repeat, so a held button never skips several levels. Forward, refresh, stop and favorites keys are swallowed too, so Chromium cannot act on them. During a game the launcher ignores input; the game's own end keys (Back, Home, Esc, F12, the Guide button) still end it.

Controller Start and Guide only work for pads Chromium reports with the standard mapping. The 8BitDo Pro 2 in X mode over Bluetooth shows up as `045e:02e0`. Its physical Start is raw button 7 (`BTN_TR`), which Chromium reports as standard button 9, and its Guide is `KEY_MENU` (raw 10), standard button 16. 0.6.18 wrongly dropped button 9 for that ID; 0.6.19 maps it: physical Start opens Settings and Guide goes Home. A per-controller table (`Controls/PadTable.cs`) turns the button number into a logical button.

## Mouse and controller buttons (0.6.19)

**Settings > Controls** (after Bluetooth, behind the parental PIN, asked once per visit) has two pages, **Mouse buttons** and **Controller buttons**. Each row shows a button and its action. Select (Enter, A, or a left click) steps the action: Select, Back, Home, Settings, Nothing. Left and Right step it back and forward. **Reset to defaults** puts that page's buttons back. A change that would leave a device with no button set to Back and none set to Select is refused ("Keep at least one button for Back or Select."), so there is always a way out. The maps are saved in `/var/lib/couchbox/controls/controls.json` on the data partition and survive updates. The Shield remote cannot be remapped.

| Mouse | Default | Controller | Default |
|---|---|---|---|
| Left click | Select (highlights and presses the button under the pointer) | A | Select |
| Right click | Back | B | Back |
| Middle click (wheel press) | Home | X, Y, LB, RB, Back / View | Nothing |
| Side Back button | Back | Start (Menu, +) | Settings |
| Side Forward button | Nothing | Guide | Home |
| Wheel | Scrolls the scroll box under the pointer | D-pad, left stick | Move only (cannot be remapped) |

**Pointer.** The page draws its own small arrow; the system pointer stays hidden (`cursor: none`). It is hidden until the mouse moves, hides again after 3 seconds without mouse movement, and hides at once when any keyboard, remote or controller button is pressed. There is no right-click menu, no text selection and no drag ghost, and hovering does not grow buttons (the highlight is a ring only). It works the same on pc, pi4 and pi5. **0.6.44: the system pointer.** CSS only reaches Chromium's own pointer, over elements that do not set their own (`button`, `a`, `input` and scrollbars have their own `cursor` in Chromium's stylesheet, so one rule on `html, body` and a few classes was not enough). cage, the compositor, draws its own pointer (the Adwaita arrow) whenever the client under it has not hidden it: before the first mouse move, over the splash (foot), on any page that is not the launcher, and over Plex (an X11 app under Xwayland) and Retro Games. Nothing could hide that one. Now (1) `*, *::before, *::after { cursor: none !important }` in `app.css`, and (2) the system pointer is made invisible at the source: the image has a pointer theme `couchbox-blank` (`/usr/share/icons/couchbox-blank`, one 1x1 transparent Xcursor file that every pointer name links to, made by `mkosi.postinst.chroot`), `XCURSOR_THEME=couchbox-blank` is set by `couchbox-kiosk.service` and `/usr/lib/couchbox/kiosk` (cage, Xwayland, foot and Chromium read it) and the `default` theme inherits it (flatpak apps). The page-drawn arrow is the only pointer, so "hidden at boot, shown on a mouse move, hidden after 3 s or on any remote, controller or keyboard input" holds everywhere.

**Controller picture.** The Controller buttons page shows a picture of a generic controller, drawn by Couchbox. A button lights up while it is held on the real controller, the D-pad included.

**8BitDo Pro 2 (X mode, Bluetooth, `045e:02e0`).** Raw button order from the kernel: raw 0..9 = BTN 304..313, raw 10 = `KEY_MENU`. That is raw 0 A, 1 B, 2 X, 3 Y, 4 LB, 5 RB, 6 Back/View, **7 Start** (`BTN_TR`), 8 left stick click, 9 right stick click (`BTN_TR2`), 10 Guide (`KEY_MENU`). Chromium's Xbox One S Bluetooth mapper and SDL's Linux mapping both put Start at raw 7 and the right bumper at raw 5, and Chromium reports raw 7 as standard button 9. 0.6.18 read `BTN_TR` as the right bumper and dropped button 9 for this ID, so Start did nothing. 0.6.19 removes that drop: physical Start opens Settings.

**Why a remap.** The remote's OK button is the HID Menu Pick usage (0x0c0041) and its Menu button is usage 0x0c0040. The kernel turns them into `KEY_SELECT` and `KEY_MENU`, which Chromium has no DOM key for, so the page never sees them. `image/mkosi.extra/usr/lib/udev/hwdb.d/61-couchbox-remote.hwdb` remaps them (OK to Enter, Menu to `KEY_COMPOSE`, which Chromium reports as `ContextMenu`) for the Shield remotes (Bluetooth vendor 0955, products 7212, 7213, 7217). Any other Bluetooth remote gets only the OK remap. CoreELEC and LibreELEC do the same. `mkosi.postinst.chroot` runs `systemd-hwdb update` and the build fails if it does.

**Untested on real hardware until someone tries it.** Assumptions: the 2019 remote declares a Menu key but no physical button may send it; OK works only if the hwdb remap is applied to the paired remote (a remote paired before the update may need a reconnect); the key names Chromium gives for Back (`BrowserBack`) and Home (`BrowserHome`) come from research, not from a test on a Shield remote.

## SATA power and restarts (0.6.3)

Some UEFI firmware cannot find a SATA SSD after a warm reboot when Linux left the link in a low-power state (Debian's kernel defaults to `med_power_with_dipm`). The kernel flushes a SATA disk on reboot but only stops it on power off. Couchbox keeps SATA at full power, on every PC and without any per-model list:

- Kernel command line `ahci.mobile_lpm_policy=1` (PC entries only; the Pi has no AHCI) and a udev rule, `60-couchbox-sata-lpm.rules`, that sets `max_performance` on every SCSI/SATA host, including hotplugged ones.
- A systemd shutdown hook (`couchbox-sata.shutdown`, reboot only) runs `/usr/lib/couchbox/sata-quiesce`: it sets `max_performance` again, then flushes and stops (STANDBY IMMEDIATE, as on power off) every internal ATA disk that is not mounted read-write. USB, NVMe, SD and virtual disks are never touched. It is bounded to 20 seconds and never fails the reboot. It needs `sg3-utils`, now in the image.
- Install to this PC sets `max_performance` with plain file writes just before it restarts, because the USB stick may already be pulled.

Limits: the update that first installs 0.6.3 still restarts under the old system, so that one restart is not covered. A kernel panic (`panic=10`) or a watchdog reset cannot run the hook; they rely on the command line and udev rule alone.

## Boot speed on USB sticks (0.4.9)

Booting from a slow USB stick was slow because Chromium and the system read about 500 MB from it while other things wrote to it at the same moment. Five small changes take that load off the stick:

1. **Fewer inodes on the data partition.** The data filesystem is made with one inode per 64 KiB instead of one per 4 KiB. On first boot it is grown to the whole stick, and a filesystem with millions of inodes had the kernel zeroing hundreds of MB of inode tables in the background while Chromium started. Now there is 16 times less of that. (Installing to a disk is unchanged.)
2. **Quiet Chromium, profile in RAM.** Chromium no longer does background networking, component updates (they downloaded about 100 MB into the profile in the first minutes), sync, crash reporting, pings or phishing checks. Its profile, config and cache live in `/run/couchbox` (RAM), so **nothing of the browser is kept between boots**. The launcher needs no browser-side storage. The old `/var/lib/couchbox/chromium` folder is simply no longer used and is left alone.
3. **Prefetch after the splash, USB sticks only.** `couchbox-prefetch` starts as soon as the splash is on screen, so it can never make the splash later. Only when the disk holding the system is a USB disk, raises the read-ahead to 4 MB and reads Chromium and its biggest libraries once, in order, so they are in memory when Chromium asks for them. It stops after at most 120 s, nothing waits for it, and it never fails the boot. **Boots from an internal disk (including a Couchbox installed to a disk) and in virtual machines skip it** and do nothing. The result is one line in `/run/couchbox-prefetch/status`.
4. **Logs are written after the launcher shows.** The boot log snapshots are still taken at the same moments, but they are only written to the stick once the launcher has shown its first page (it leaves `/run/couchbox/page-shown`), or at 4 minutes of uptime at the latest, so a white screen still gets logged. The hardware report made at boot waits the same way. Refresh report in Status is still immediate.
5. **More in the boot log.** A new "storage" section lists the system disk and how it is connected, the USB speed, read-ahead, I/O pressure, the prefetch result, when the page was shown, and which tasks were stuck waiting for the disk.

## Sound firmware (PCs) (0.6.15)

A new Intel PC such as the GEEKOM IT15 (Core Ultra 5 225H, "Arrow Lake", audio `8086:7728`) has no sound until the kernel can load Sound Open Firmware (SOF). Before 0.6.15 the PC image shipped none, so the kernel log said `sof-audio-pci-intel-mtl ...: firmware: failed to load intel/sof-ipc4/arl/sof-arl.ri (-2)`, `/proc/asound/cards` said "no soundcards", and the TV had no sound.

- **What the PC image now installs.** From Debian trixie `non-free-firmware`: `firmware-sof-signed` (Intel SOF, including the `sof-arl.ri` firmware and the `sof-hda-generic.tplg` topology), `firmware-intel-sound` (older Intel audio), `firmware-cirrus` and `firmware-misc-nonfree` (amplifier firmware, TAS2xxx among others). About 57 MB, so every x86-64 PC image gets sound firmware even for a board that has no profile. No initramfs change: the sound modules are not in the initramfs, so the drivers load from the real root and find the files there.
- **How it is chosen.** `image/mkosi.prepare` (x86-64 only) runs after mkosi has installed the packages. It runs `image/audio-firmware/audio-firmware.py plan`, which reads `image/audio-firmware/profiles.json`: for each board profile it finds the kernel modules whose PCI alias table lists the board's audio ID (it reads the `.modinfo` of the modules in the image, no host `modinfo` needed), collects the files they declare, adds the SOF names, adds the profile's `require` list and asks Debian's `Contents` indexes for the package that owns each file (a directory symlink such as `intel/sof-ace-tplg` is found through its own entry). It installs those packages plus the generic families with `mkosi-install`, then `verify` checks the finished root: every needed file exists after following symbolic links inside the image (a dangling link, a missing file or an empty file fails the build) and every package is installed. A profile whose PCI ID matches no kernel module, or a needed file that no package owns and the image does not already have, fails the build. If the Contents download fails after its retries, the build falls back to the packages named in the profiles and the generic families, and `verify` is still fatal. The result is written to `/etc/couchbox/audio-firmware.txt` in the image and shown in the report's Sound block.
- **The honest caveat.** SOF platform modules declare no `MODULE_FIRMWARE` (`modinfo -F firmware snd-sof-pci-intel-mtl` is empty, like `snd-hda-intel` and almost every modern audio module). The firmware names are only plain strings in the module (`intel/sof-ipc4/arl` and `sof-arl.ri`), so the tool joins them into `intel/sof-ipc4/arl/sof-arl.ri`, and no module names the topology at all. That is why a profile has a `require` list. The platforms a board really needs come from the `intel/sof-ipc4/<platform>/` paths in `require`; other platforms in the same module are installed with the package but checked only as optional.
- **Add a board.** Read its audio ID (`lspci -nn | grep -i audio`), copy the `geekom-it15` entry in `image/audio-firmware/profiles.json`, change `id`, `name`, `pci`, `require` (the firmware and topology the kernel log asks for) and `packages` (a hint). `python3 scripts/test_audio_firmware.py` runs the offline tests; CI runs `verify` on the built PC root.
- **Pi images are untouched.** `image/mkosi.prepare` does nothing for arm64, and CI fails the Pi job if the Pi root contains `intel/sof-ipc4`, `intel/sof-ace-tplg` or `firmware-sof-signed`.
- **What this does not do.** It makes the sound *card* exist. It does not choose which output (HDMI or analog) apps use (0.6.16 does: see "Sound output (TV sound by default)" below), and there is no Bluetooth or PipeWire here. Status now says, in plain words, whether the TV has sound: "TV sound: ready.", "...ready, but no HDMI output was found on this sound card.", "...not ready. The sound firmware for this PC is missing.", "...not ready. The sound hardware did not start.", or "...no sound hardware found on this box." The Sound block under Details lists the audio devices and their drivers, the cards and the kernel log lines (with file names) for support, and the boot run writes one journal line (`couchbox-diag: TV sound ready`). Because SOF probes in the background, the boot report waits up to 10 seconds for the card, only when audio hardware exists, no card is listed and the log shows no firmware failure.

## Sound output (TV sound by default) (0.6.16)

0.6.15 made the sound card exist. 0.6.16 makes apps use the right output without anyone opening a mixer: **TV sound by default**.

- **Why plain ALSA and not PipeWire.** Nothing in the image needs a sound server today. Chromium (which runs every app, as user `couch`, who is in group `audio`) uses ALSA's `default` device when there is no sound server, so the only job is to say what `default` is. That is a few bytes of ALSA config chosen by a small root helper. The cost is `alsa-utils` (about 7 MB installed with `WithRecommends=no`: `alsa-utils` 2.7 MB, `libfftw3-single3` 2.4 MB, `libsamplerate0` 1.5 MB, `libatopology2t64` 0.1 MB; `libasound2t64`, `kmod` and ncurses are already in the image) and no daemon, where PipeWire plus WirePlumber would be tens of MB and a process that must be up before the first video. When Bluetooth audio arrives (`design-bluetooth.md`, section 6.3), PipeWire/WirePlumber (or bluez-alsa) can replace the picker; the Status page, the test button and the report line only read the files below, so they carry over.
- **What is installed (all images: PC, Pi 4, Pi 5).** `alsa-utils` (`aplay` for the test, `amixer` for the picker; its `alsa-restore` service gives analog cards sane starting mixer levels), `/etc/asound.conf` (one `@hooks` block that loads `/run/couchbox-sound/asound.conf` with `errors false`, so a missing file is fine), `/usr/lib/couchbox/couchbox-sound`, `/usr/share/couchbox/chime.wav` (made by `scripts/make_chime.py`: three rising notes, C5 E5 G5, 2.5 s, 48 kHz 16-bit mono, peak -12 dBFS, deterministic, byte-for-byte checked by `scripts/test_make_chime.py`), the units `couchbox-sound-pick.service`, `couchbox-sound-test.path` and `couchbox-sound-test.service`, and the udev rule `61-couchbox-sound.rules`.
- **How the output is chosen (`couchbox-sound pick`).** It looks at every ALSA card and every playback PCM and picks one, in this order:
  1. an HDMI/DisplayPort output with a **connected** monitor. Connected means the card's Jack control (`HDMI/DP,pcm=N Jack` on PCs, `HDMI Jack` on the Pi) is on, or the PCM's `ELD` control (the monitor's own description) is not empty, or, for the Pi's `vc4-hdmi` cards, `/sys/class/drm/card*-HDMI-A-1|2/status` says `connected` (`vc4hdmi0` is HDMI-A-1, `vc4hdmi1` is HDMI-A-2). Several connected: one with a readable monitor name first, then the lowest card and device;
  2. otherwise any other HDMI/DisplayPort output (lowest first);
  3. otherwise an analog output (a playback PCM that is not HDMI/DisplayPort; names with Deepbuffer, Echo, Loopback or Dummy are skipped; a name with Analog, Headphones or Speaker goes first);
  4. otherwise nothing (`state=none`: ALSA keeps its own default and Status says "No sound output found").

  The ELD cannot say which PCM a pin is on (the HDA HDMI driver hands pins to PCMs 3, 4 and 5 as it likes, which is why the GEEKOM's TV shows up in `eld#2.4` but plays on PCM 4 only because the controls say so), so the helper reads the **per-PCM controls** with `amixer -c CARD cget`, never the `eld#C.N` files. It parses the ELD bytes by the CEA-861 layout (name length in byte 4, connection type in byte 5 bits 3:2 where 1 is DisplayPort, the name from byte 20) and accepts `0x1f` or `1f`, wrapped lines and the empty forms. The kernel note `no PCM in topology for HDMI converter 3` is harmless and is not treated as an error.
- **What is written.** All in `/run/couchbox-sound` (root-owned, world-readable, every file replaced atomically): `asound.conf` (`pcm.!default { type plug slave.pcm "hw:CARD=<id>,DEV=<n>" }` and `ctl.!default { type hw card "<id>" }`, or one comment line when nothing was found), `output` (`state`, `card`, `card_index`, `device`, `kind`, `connected`, `monitor`, `label`, `reason`, `candidates`, `at`; `label` is the family-friendly line, `reason` and `candidates` are for support), `candidates.tsv` and `test-status`. Labels: "TV (S90F) over HDMI", "TV over HDMI", "Screen (NAME) over DisplayPort", "HDMI port 2 (no TV detected)", "Analog audio", "Headphones", "No sound output found".
- **When it runs.** Once at boot (`couchbox-sound-pick.service`, `After=local-fs.target sound.target systemd-udev-trigger.service`, a 2 second sleep so the ELD has settled; it is ordered before nothing and never holds the boot, the splash or the launcher), and again when a sound card appears or goes or a screen is plugged in or out (the udev rule starts the same unit for `sound` card events and for `drm` hotplug changes; the 2 second sleep is the debounce). `pick` always exits 0, every outside command has a time limit (a hung `amixer` is asked once, then skipped), and a lock serialises runs.
- **Status > Play test sound.** A third button between Refresh report and What this box can run. Select drops `/run/couchbox/sound-request`; `couchbox-sound-test.path` starts the root `couchbox-sound test`, which picks again, writes `state=running` first, plays the chime with `aplay` on `plughw:CARD=<id>,DEV=<n>` (the chosen device, with rate and channel conversion), and always ends in `done` or `failed` (a trap covers a killed run). If the chosen output does not play, the next ones are tried in order (an HDMI port with no monitor is not a fallback; at most three tries) and the message names both: "Played on Analog audio. TV (S90F) over HDMI didn't respond." A sound already in use gives "Another program is using the sound right now. Try again in a moment." The page shows "Playing a short test sound on TV (S90F) over HDMI...", then the helper's sentence, in the one message line above the report; no request within 10 s says "The test sound didn't start", no result in 30 s says "taking too long". A press while a test plays says "The test sound is still playing." Refresh report and the test never run at the same time: a press while the other one is busy says so and changes nothing. With three buttons the report box is shorter (34% of the screen height) and the buttons a little tighter, so the message, the report and all three buttons fit a 1280x800 and a 1920x1080 screen without scrolling the page. No PIN: Status is not behind Settings.
- **In the hardware report.** Summary: `Sound output: <label>` right after `TV sound:` ("no sound output chosen" when the picker has not run). The Sound block lists the contents of `/run/couchbox-sound/output`.
### Sound output picker and per-app sound (0.6.44)

Still plain ALSA (no PipeWire, WirePlumber or Pulse is installed; the brief's "sink" is an ALSA device here, and an app's "stream" is the ALSA device it opens). Nothing is added between an app and the device: no dmix, buffering or plugin for games, so the analog and USB paths keep their latency.

- **Settings > Sound output** (new tile after Bluetooth, behind the PIN like every Settings page). The first row is *Automatic* (the old behavior: the TV over HDMI first), then every output the helper finds by a plain name: `TV (HDMI)`, `HDMI port N`, `Screen (DisplayPort)`, `Headphone jack`, and USB interfaces by their own name (`Scarlett 8i6 USB`); two outputs with the same name get a number. Select picks one; it is saved at once in `/var/lib/couchbox/sound/choice` (`default=CARD:DEVICE`, the launcher user's file, kept across updates), `couchbox-sound-choice.path` starts the root pick, and ALSA's default moves within about 3 seconds. No choice file means nothing changed for an existing box.
- **The list.** `couchbox-sound pick` now also writes `/run/couchbox-sound/outputs.tsv` (id, name, card, device, kind, connected; fields separated by 0x1f). The existing udev rule runs a pick when a sound card is added or removed, so a USB interface plugged in or out appears in the page (it re-reads every 2 seconds) without a restart.
- **Unplugged or back.** (A removal starts the pick through a udev `RUN` rule, because systemd ignores `SYSTEMD_WANTS` on remove events; the pick looks again until the cards settle, `COUCHBOX_SOUND_SETTLE=3`.) If the chosen output is not there, the pick falls back to the automatic order and says so in `output` (`choice_state=missing`); the next pick, run by udev when the card returns, takes the choice up again (`choice_state=ok`). Only an exact `default=CARD:DEVICE` line is used; a link or anything else is ignored.
- **Per app.** Plex settings and Retro Games settings (each reached from the app's own Store page, so only when the app is installed, behind the PIN) have a row *Send sound to: Use box default / <outputs>*; Select or Left/Right steps through them, saved at once in the same file (`app.plex=`, `app.games=`). `AppSound.Device(appId)` is the shared mechanism: when an app starts, its own output if it is there, else the box default. Retro Games gets it as RetroArch's `audio_device` (`plughw:`); Plex through its `asoundrc` (stereo dmix, no passthrough, as in 0.6.42; HDMI keeps exactly the 0.6.42 setup, an analog output asks for stereo 48 kHz 16 bit, a USB interface for the format, channel count and rate its `stream0` lists). A change takes effect the next time the app starts; "Test game sound" plays on the game's own output.
- **Not done.** A running app is not moved when a device is unplugged under it (ALSA has no way to do that; the next start falls back).

- **Limits.** One program at a time on the HDMI port (no mixing: `default` is a plain `plug` on the hardware device, there is no `dmix`); no volume control in the launcher yet (the TV's remote does that; analog mixer levels come from `alsa-restore`); no Bluetooth; no switching during playback (a running app keeps the output it opened until it reopens the device).

## Stack

Debian 13 (trixie), built with mkosi. The launcher is ASP.NET Core, Blazor, and MudBlazor. It runs in Chromium, which cage shows full screen. There is no desktop, login, or console on the display.

## Images

`./build.sh` builds three images from that one script. The version in the name comes from `ImageVersion` in `image/mkosi.conf`:

| File | Machine | Boot |
|---|---|---|
| `out/couchbox-<ver>-pc.img.xz` | x86_64 UEFI PC, including a GEEKOM IT15 | USB |
| `out/couchbox-<ver>-pi4.img.xz` | Raspberry Pi 4 | SD card |
| `out/couchbox-<ver>-pi5.img.xz` | Raspberry Pi 5 | SD card |

Each target also gets an update payload, `out/couchbox-<ver>-<target>-update.ext4.xz` (the xz-compressed ext4 root filesystem). The Pi 4 and Pi 5 payloads are the same file under two names, because those two images share one root. `out/SHA256SUMS` lists every image and payload that was built.

### Disk layout (0.2.0 and later)

Every image has the same four partitions:

| # | What | Size |
|---|---|---|
| 1 | Boot FAT (ESP on the PC, `BOOT` on the Pi) | 512 MiB |
| 2 | System slot A, ext4, label `root-a` | 3 GiB |
| 3 | System slot B, ext4, label `root-b`, empty in a new image | 3 GiB |
| 4 | Data, ext4, label `couchbox-data`, mounted at `/var/lib/couchbox` | small, grown to fill the card on first boot |

The data partition holds the launcher's keys, the Chromium profile and the updater's state, so they survive updates. Nothing is chosen by label or partition name, because after "Install to this PC" the stick and the internal disk carry the same ones (labels are kept only for people). The PC root is chosen by GPT PARTUUID, and `/boot` (or `/boot/firmware`) and the data partition are partitions 1 and 4 of the disk that holds the root: `couchbox-disk-generator` writes those mounts at boot. `/` and those mounts are not in `/etc/fstab`; the kernel command line chooses the slot. 0.2.0 changed the disk layout, so coming from 0.1.x needs **one reflash**. After that, updates are in place.

The Pi disks use a DOS partition table. The boot partition is FAT32, type `0x0C`. The Pi 4 EEPROM looks at that MBR. A GPT disk with an empty MBR, or a protective type `0xEE` entry, is not a boot disk to that firmware. `scripts/check_boot.py` fails the build when a Pi image has no type `0x0C` entry, and it checks the rest of the layout described below. QEMU can boot the PC image. It cannot prove the Pi EEPROM path, which is why the MBR check exists.

Pi 4 and Pi 5 do not share a boot partition. The Pi 4 image carries `start4.elf` and `fixup4.dat`. Both carry their device trees in the slot folder. The Pi 5 firmware is in the EEPROM and does not use `start4.elf`.

## Updates

Updates are in place and A/B. A new version is installed into the slot that is not running, the box restarts into it, and if the new version does not come up healthy the box goes back to the previous slot by itself. A bad update does not leave a dead box.

### What the person sees

Settings → Updates shows the version and two buttons that are always available:

- **Check for updates** looks for a newer version ("Checking…", then "Up to date" or "Version 0.2.1 is ready").
- **Update now** looks, downloads ("Downloading… 42%"), installs ("Installing…") and restarts ("Restarting to finish").

If an update did not work, Settings says so in plain words: "The last update didn't work, so Couchbox went back to version 0.2.0." If the box can't reach the internet it says "Couldn't check right now. Try again later."

A check can never sit on "Checking…" for long (0.6.5): the launcher gives up after 50 seconds and says "Couldn't check right now", and a "Checking…" with no live updater behind it expires after 60 seconds. A failed check writes one `couchbox-update: check failed: …` line to the journal.

The release list is fetched with an ETag cache (`feed-cache.json`; the launcher's in `/run/couchbox`, the root updater's own in `/run/couchbox-update`, never read from the launcher's folder). A "not modified" answer reuses the cached list (less to download), but unauthenticated callers still have every request, "not modified" included, counted against GitHub's 60 requests an hour per address, so the cache does not save budget; it keeps Settings working when GitHub rate-limits us. If GitHub still says it is busy, Settings says "GitHub is busy right now. Try again in N minutes." and the last good list is used when there is one.

Every night at about 3 AM America/Chicago (plus a random delay of up to 45 minutes) the box checks and installs by itself. It restarts only if it installed something, and it skips the night if the keyboard or a controller was used in the last 30 minutes. A version that already failed is not retried by the overnight job (Update now may still try it).

### Where updates come from

GitHub releases of `007darkmatter5/Couchbox`, read unauthenticated from `https://api.github.com/repos/007darkmatter5/Couchbox/releases`. Pre-releases count; drafts do not. Only plain tags `vX.Y.Z` are considered, and only versions strictly newer than the running one (compared as numbers, so 0.10.0 is newer than 0.9.0).

A release must carry, for the target it updates:

- `couchbox-<ver>-<target>-update.ext4.xz`
- `SHA256SUMS.txt`, lines `<sha256>  <file name>` covering every image and payload, plus one `# uncompressed-size <payload> <bytes>` comment line per update payload (see Update progress)

The device downloads `SHA256SUMS.txt` over HTTPS from the same release and checks the payload against it before the new slot can be booted. The payload is streamed through SHA-256 straight into `xz -dc` and the slot's partition; it is never stored as a file.

### What's new notes (0.6.23)

When Check for updates says "Version X is ready", Settings > Updates on the TV and the `/updates` web page show a short, plain "What's new" list. If several versions were skipped, each newer version's notes are shown, newest first (at most 5 versions, at most 12 bullets each). No notes means nothing extra and no error. Update now keeps its PIN gating exactly as before.

Where the notes of a version come from (first match wins):

1. The GitHub release body: a heading line `## What's new` (`### What's new` and the curly apostrophe also work, any capitals), then bullet lines starting with `- ` or `* `, until the next heading or the end. An indented line under a bullet continues it.
2. Otherwise the file `whats-new/X.Y.Z.md` in the repository (a plain list of `- ` bullets; blank lines and `#` lines are ignored). The update-list workflow reads it from the checkout.

Each bullet is cleaned (markdown removed, spaces collapsed, empty ones dropped, cut at 200 characters with an ellipsis). `whats-new/README.md` explains the convention in plain words.

The update list gets an optional `notes` field per release (`"notes": ["bullet", ...]`, 1 to 12 strings of at most 200 characters), only when the version has at least one bullet. `scripts/update-list.py build` takes `--notes-dir` (default `whats-new`) and `check` rejects a bad `notes`. The format stays `couchbox-updates/1`: older boxes ignore the field. The launcher never drops a release because of bad notes; it just ignores the bad parts.

Limits, honestly: notes only appear when the box is already running 0.6.23 or later, so the 0.6.22 to 0.6.23 update itself shows none. The old GitHub API fallback path shows no notes either; the update list is the only source.

## Game sound and leaving a game (0.6.24)

Why games were silent: RetroArch asks ALSA for its "default" device, and inside the flatpak sandbox "default" is PulseAudio. Couchbox runs no Pulse or PipeWire server, and the host's `/etc/asound.conf` (the TV or HDMI pick of `couchbox-sound`) is not visible in the sandbox, so opening the device failed. Now the launcher reads `/run/couchbox-sound/output` (strict, size-capped, never throws) and gives RetroArch an explicit `audio_device`; `/dev/snd` is visible in the sandbox and the launcher user is in the `audio` group.

Device rules (`GameAudio`), only when `state=ok`:

- Raspberry Pi vc4 HDMI card (`vc4hdmi0`, `vc4-hdmi-1`, ...): `sysdefault:CARD=<card>`. alsa-lib's `vc4-hdmi.conf` converts to the IEC958 form vc4 needs; plughw cannot, and "default" would be Pulse.
- Any other card (PC HDA/SOF HDMI, analog, USB): `plughw:CARD=<card>,DEV=<device>`.
- Card must match `[A-Za-z0-9_-]{1,32}`, device `0` to `99`. No file, `state=none` or anything odd: no `audio_device` line (RetroArch's old behaviour). The config also always sets `audio_enable`, `audio_mute_enable = false` and `audio_sync`.

Retro Games > Settings (the **Settings** button at the end of the Retro Games bar; only while the Games app is installed, behind the parental PIN; moved out of the main Settings in 0.6.35, see "Retro Games settings (0.6.35)" below):

- Leave a game: Start + Select (default), LB + RB, or your own two buttons. Saved in the Games app's `config/leave-game.json`.
- Record your own buttons: hold two pad buttons together for 2 seconds (up to 15 seconds to start). Codes `0x100` to `0x2ff`, two different ones on one device. While recording the page keeps every launcher command; only Esc on a keyboard or remote cancels.
- Test game sound: plays the chime through the same `setpriv` + `flatpak run` sandbox and ALSA device a game uses (python3 and libasound from the RetroArch runtime, 15 second limit).

Holding the two buttons for 2 seconds ends the game, on the pad that has them (a tap never does; letting go of either cancels; it fires once until both are let go). The Guide/Xbox button, Home, F12, Esc and Back still end a game at once. The launcher reads `/dev/input` without grabbing it. Codes per device, first match wins:

| Device | Start + Select | LB + RB |
| --- | --- | --- |
| Has `BTN_START` (0x13b) and `BTN_SELECT` (0x13a) | 0x13b + 0x13a | `BTN_TL` 0x136 + `BTN_TR` 0x137 |
| Vendor 045e, product 02e0 (Xbox One S Bluetooth; the 8BitDo Pro 2 shows up as this) | 0x137 (Start) + 0x136 (View) | 0x134 + 0x135 |
| Has `BTN_BASE3` (0x128) and `BTN_BASE4` (0x129) (generic joystick-class pads, USB SNES pads) | 0x129 + 0x128 | `BTN_TOP2` 0x124 + `BTN_PINKIE` 0x125 |
| Anything else | not offered (custom still works) | not offered |

Devices with no key in `0x100` to `0x2ff` (keyboards, remotes, mice) never take part. RetroArch's own menu and hotkey combos stay off (`input_menu_toggle_gamepad_combo = 0`, hotkeys gated behind a key nobody has).

## Retro Games, list view, Controllers page (0.6.25)

- **Renamed (what people read only).** The Games app is now **Retro Games**: the Home tile, the page titles, Retro Games > Settings, the computer page's menu link and headings, the Store listing (`name` in both copies of `catalog.json`) and the install/remove sentences. Not renamed: the app id `games`, the route `/games`, paths, Flatpak and package names, `installed.json` keys, file names. The network folder role is still **Games folder** ("Add a Games folder", "Games (ROMs)"): that is the folder, not the app. Nothing keys on the display name (the Store, `installed.json` and the helper all use the id), so existing installs keep working; a newer online Store list that still says "Games" simply shows the old name until it is updated.
- **View chip.** The Games bar is now Search, All, one chip per system, then **View: Tiles** / **View: List** (the last chip, so the others keep their places). Press it to switch; the highlighted game stays highlighted. In the list each row is a title with the system smaller; Up and Down move, Left and Right do nothing, Up from the first row goes to the bar, Select starts the game, and the highlighted game's box art (or the title card) with its system and title shows on the right. Search and the system chip work in both views. The choice is saved in the Games app's `config/games-view.json` (`{"view":"list"}`; strict, tiles if missing or odd, written through a temp file and a rename, mode 0600) and restored the next time Games opens.
- **What each choice does.** Settings > Controls > Controller buttons and Mouse buttons, and Retro Games > Settings, have a read-only list of what a button can be set to (Select, Back, Home, Settings, Nothing, and Leave a game on the pad page and the Games page). It comes from one place (`Controls/ControlCommands.cs`) that is built from the real actions, and it is not a focus stop, so the rows keep their keys.
- **Controllers page on the computer.** Signed in, `/controllers` shows the same list and lets you change what the TV lets you change: Leave a game (Start + Select, LB + RB, or your own buttons once recorded on the TV; only while Retro Games is installed), the nine controller buttons and the five mouse buttons, each form with its own Save (and Reset to defaults for the buttons). It writes the same stores the TV uses, so the TV has it at once, keeps the same way-out rule (keep at least one button for Back or Select) and refuses any unknown word without saving anything. No scripts or inline styles.
- **Update progress.** The blue status bar is the progress bar: on the computer page it fills from the left as the update downloads (width classes `.fill-0` to `.fill-100` in the style sheet, since inline styles are not allowed), and on the TV the bar's label is the whole message. No second percent.

## Settings tile grid (0.6.26)

- **TV.** Settings is a grid of 4 columns x 2 rows of tiles (a line picture above the label), one per entry, in the same order with the same ids. More than 8 entries go on further pages: "Page 1 of 2" sits under the grid with Previous and Next arrows. Focus is still one absolute `MenuIndex` into `Menu`, so the page is just `MenuIndex / 8` and every Back from a sub-page lands on the right page with the same tile highlighted. The sizes live in `Focus/SettingsGrid.cs`. `.settings-buttons` and `.setting-button` are untouched (the sub-pages use them).
- **Keys.** Left and Right move within the row; past the last column Right turns to the next page (first column of the same row), and Left from the first column goes back a page (last column). Up and Down move between the two rows and stop at the edges. New `NavCommand.PagePrevious` / `PageNext`: Page Up / Page Down, the remote's Channel Up / Down, and LB / RB on a pad only while that button is set to Nothing (a saved action always wins; `GamepadMap.FromButton`). Every screen other than the Settings grid drops these two commands before any page sees them, and games never use `GamepadMap`.
- **Computer.** Signed in, `/` and sign-in now open `/settings`: a grid of tiles (picture, name and one plain line), 6 per page (`?page=N`, whole numbers only, clamped, junk means page 1) with Previous / Next links that are plain text at the ends. The header is just Couchbox, Settings, Signed in as and Sign out. Every page has "Back to Settings", which returns to the page that has its tile (`/settings?page=P&from=ID#tile-ID`) and marks that tile. Still no inline styles or scripts.

## Rotating backgrounds (0.6.27)

- **Off by default.** Settings, Background (TV) and the Background page (computer) get a "Rotating backgrounds" switch. Off, everything is as before: the single picture, or the plain look, and the service makes no network calls and no timers that call out. On, Home shows a different picture every so often with a small credit in the bottom left corner (the version mark stays bottom right). The single picture is never overwritten: rotation has its own folder, and turning it off goes straight back to the single picture.
- **Sources** (each its own switch): NASA Image Library (Space, and your own word; no key; only JPEG originals that are at least 1920 wide and landscape; the 1920 wide ~large.jpg is used when listed, the ~orig.jpg only when there is no large one and its size is known and at most 12 MB), Wikimedia Commons featured pictures with quality images as a fallback (no key; the 2560 wide thumbnail, landscape, at least 1920 wide; credit is the artist, licence and "Wikimedia Commons"), Unsplash and Pexels (need your own free key; hotlinked from their picture hosts and kept only in the local stash; Unsplash is told "download" only when a picture is really shown on Home, never when it is prefetched), and your own pictures (a pictures folder on an online network folder; its direct subfolders are the themes, the ticked ones are used, png and jpg only). Defaults when first turned on: NASA and Wikimedia. Themes: Space, Nature, Cities, Mountains, Ocean, Animals, Forests, Deserts (default Space, Nature, Mountains) and one optional word of up to 40 letters, digits, spaces and hyphens.
- **How often:** every 15 minutes, every hour (default), every 6 hours, once a day, or each time Couchbox starts (once per start, no timer). The time of the last change is kept, so a restart does not reset the clock. A look about once a minute (every few seconds while the stash fills).
- **Where things live** (data partition, survives updates): `/var/lib/couchbox/look/rotation.json` (the choices, 0600), `/var/lib/couchbox/look/keys.json` (the two keys, folder 0700, file 0600, written through a temp file and a rename, owner couch), `/var/lib/couchbox/look/rotation/` (the stash, 0700, with `index.json` 0600). Keys are typed on the computer only (password box, never filled in, never sent back: the page shows only a mask such as the last four characters), are never logged and never part of any text the program prints. A new key gets one quick check call: refused keys are not saved; a network failure keeps the key. No key ships with Couchbox. Removing a key switches its source off.
- **The stash.** Every picture goes through the same checks and resizing as a chosen picture (`BackgroundImage.Process`) and is saved as a small file. At most 50 pictures and 300 MB, oldest first, never the one on screen. Nothing is downloaded or copied while the data partition has less than 1 GB free (or less than 10% free, whichever is more). Up to 5 unseen pictures are fetched ahead, so a change never waits on the internet and with the internet down the Home picture keeps changing among the stashed ones. With nothing stashed and nothing reachable, Home keeps the single picture and the settings say "Waiting for pictures".
- **Being polite.** Each source has a least gap between calls, a most per hour, and rests 30 minutes (doubling up to 6 hours) after a 429, 403, 5xx or network error. Every request has a 20 second limit, JSON is limited to 2 MB and pictures to 12 MB. https only, and only to these hosts (redirects too): images-api.nasa.gov, images-assets.nasa.gov, commons.wikimedia.org, upload.wikimedia.org, thumb.wikimedia.org, api.unsplash.com, images.unsplash.com, api.pexels.com, images.pexels.com. Every request carries `User-Agent: Couchbox/<version> (https://github.com/007darkmatter5/Couchbox)`. Unsplash: at most 10 searches an hour, 30 calls an hour with the "shown" pings.
- **Code.** `Look/Rotation/`: `RotationSettings` (+ store), `RotationKeys`, `RotationHttp` (+ `SourceGate`, `RotationLimits`), one class per source (`NasaSource`, `WikimediaSource`, `UnsplashSource`, `PexelsSource`, `FolderSource`), `RotationCache`, `RotationEngine` (the timing and shuffle, no timer of its own), `RotationService` (the hosted loop) and `RotationControl` (the one place the TV and the web page change things).

## Games library (0.6.28)

- **Where.** TV: Retro Games > Games library chip (moved from Settings in 0.6.30; behind the PIN, only while Games is installed). Computer: the Games library tile (right after Background) and `/games-library`, behind the web sign-in. Both call the same `GameTidyService` through one shared `TidyJobs` object, so a run started on one shows its progress on the other.
- **What it does.** Tidy up my library files the games of the chosen ROMs folder under one of three styles, after a preview and a yes. Nothing is deleted. Every run is logged on the box and the last 10 can be undone, newest first. Saves and saved box art follow the game's new name; a `.7z` becomes a `.zip` and the original goes to Needs attention; arcade zips go to the arcade folder with their names kept. Needs attention lists the rest with a reason and the actions that fit. Import files new games dropped in the `Import` folder.
- **Runs never stop by leaving a page.** A look at the games can be cancelled (nothing has changed yet). A tidy-up, import, undo or "Finish it" runs on its own task in the service with no cancel: Back or Home on the TV, or closing the browser, leave it going, and coming back shows its progress or what it ended with. The computer's page shows progress with a plain meta refresh every 2 seconds, like the Updates page, and a bar made from the `.fill-N` classes.
- **The box's own folder.** `/var/lib/couchbox/games` is owned by root on a real box, so it can't be tidied. It is left out of a preview and a run (one line, "The games on the box itself can't be tidied.", only when it has games in it). A read-only network Games folder still blocks Apply with the read-only sentence.
- **Computer forms.** `/games-library` (main, and it turns into the progress, preview, confirm and result pages by itself), `/games-library/needs`, `/games-library/identify`, `/games-library/undo`. Every POST has the antiforgery token; there is no script and no inline style. The preview list is a plain GET form (`?q=` and `?group=`).
- **Diagnostic mode banner.** The banner is now positioned with a z-index above the stage, so a Home background picture (fixed inside the stage) no longer paints over it.

## Graphics (0.6.29)

- **Automatic.** The kiosk script picks the renderer at every start, first match wins: `couchbox.gpu=0` on the kernel command line (software, `cmdline-off`); the file `/var/lib/couchbox/couchbox-gpu-off` (software, `flagfile-off`); a remembered GPU failure for this image version (software, `fallback`); `couchbox.gpu=1` (GPU, `cmdline`); `/var/lib/couchbox/couchbox-gpu-on` (GPU, `flagfile`); an Intel card (driver `i915` or `xe`, read from `/sys/class/drm/cardN/device/driver`) (GPU, `auto`); anything else, including AMD, Raspberry Pi, virtual machines and no card (software, `auto`).
- **The line.** `/run/couchbox/graphics` and the journal: `renderer=gpu reason=auto driver=i915 virt=none`, `renderer=software reason=auto driver=virtio_gpu virt=kvm`, and after a failure `renderer=software reason=fallback driver=i915 virt=none failed=page`.
- **Safe fallback.** On the GPU path cage runs in its own process group. If the launcher's first page (`/run/couchbox/page-shown`) is not there 180 s after cage started (`failed=page`), if cage exits before the page (`failed=cage-exit`), or if cage exits a second time after the page (`failed=cage-crashloop`, counted in `/run/couchbox/gpu-exits`), the whole group is stopped (TERM, KILL after 5 s), the failure is written to `/var/lib/couchbox/graphics/gpu-failed` (`version=`, `failed=`, `time=`) and the kiosk script starts itself again, which now lands on software. The memory only counts for the image version it was written on, so an update tries the GPU again. To forget it by hand, delete that file.
- **Games.** Games get `LIBGL_ALWAYS_SOFTWARE=1` only when the line says `renderer=software`. A game that crashes at once on the GPU is not retried in software by itself.

### Releasing

CI builds and uploads artifacts only. To release: build (or take the CI artifacts of) all three targets, create a release tagged `vX.Y.Z` (pre-release is fine), and upload

```
couchbox-X.Y.Z-pc.img.xz           couchbox-X.Y.Z-pc-update.ext4.xz
couchbox-X.Y.Z-pi4.img.xz          couchbox-X.Y.Z-pi4-update.ext4.xz
couchbox-X.Y.Z-pi5.img.xz          couchbox-X.Y.Z-pi5-update.ext4.xz
SHA256SUMS.txt
```

`SHA256SUMS.txt` is the `SHA256SUMS.txt` artifact of the CI `checksums` job (all six files, bare names). Bump `ImageVersion` in `image/mkosi.conf` first: the box compares against the version baked into the image. A root filesystem has to fit in a 3 GiB slot.

**The update list (0.6.13).** Boxes no longer ask GitHub's REST API for the newest version (anonymous callers get only 60 requests an hour per public IP, shared by the whole house, and that once blocked Update now). They download one small file, `updates.json` (format `couchbox-updates/1`), from the fixed release `update-list`: `https://github.com/007darkmatter5/Couchbox/releases/download/update-list/updates.json`. Release downloads are not counted against the API limit. The list names every `vX.Y.Z` release, each target's payload (url, size, sha256) and the sha256 of `SHA256SUMS.txt`. The installer holds the download to those pins and to the `SHA256SUMS.txt` line: all of them must agree or nothing is installed.

- **Nothing to do when you release.** `.github/workflows/update-list.yml` regenerates and republishes the list whenever a `vX.Y.Z` release is published, edited, deleted, unpublished or turned into a pre-release or release (other tags are ignored). Upload `SHA256SUMS.txt` and the payloads to the release as before; the list picks up the release once `SHA256SUMS.txt` is there, so edit the release (or run the workflow) after the last upload if the first run came too early.
- **By hand** (also how to backfill): Actions > Update list > Run workflow, or locally with `GITHUB_TOKEN` set: `python3 scripts/update-list.py build --repo 007darkmatter5/Couchbox --out updates.json --prev <the published file, if you have it>`, then `python3 scripts/update-list.py check updates.json`, then `python3 scripts/update-list.py publish updates.json --repo 007darkmatter5/Couchbox`. `build` cross-checks every sha256 against the SHA256SUMS file and GitHub's asset digest and size, and writes nothing if anything disagrees.
- **Signing.** If the `STORE_FEED_SIGNING_KEY` Actions secret exists, the workflow signs the list with it (`update-list.py sign`, the same keys as the Store feed, signed message prefix `couchbox-updates/1\n`), and the published `updates.json` is then the signed envelope (`couchbox-updates-signed/1`). Boxes accept both a plain list and an envelope at that URL; a signed list whose signature does not verify is rejected. Unsigned lists are accepted until a later release sets `UpdateList.RequireSignature` to true.
- **Never delete, rename or retag the `update-list` release.** Only its `updates.json` asset is replaced (for a few seconds the file is missing; boxes use the list they saved). Older boxes (0.6.12 and before) ignore it, because its tag is not `vX.Y.Z`.
- **Box order.** The list (each address in order), then the list the box saved last time (the screen says so: "Couldn't reach the update list, so this uses the one saved on Dec 6."), then the old GitHub API only if neither exists. A list with a lower serial than the saved one is ignored. The root updater keeps its saved list in `/var/lib/couchbox/update/update-list-cache.json` (persistent, root-owned, mode 0644, so it survives the reboot after every update) and refreshes it on every successful check of Update now or the overnight job, and also (list only, never the GitHub API, best effort, 20 s a try) when the overnight job skips because someone is using the box, and once at each boot from its own unit `couchbox-update-list.service` (0.6.14: it waits for `network-online.target` but is ordered after `multi-user.target` and before nothing, so it can never delay the boot; it retries after 5, 10, 20, 40 and then 60 seconds for about 10 minutes; a list that arrives but is unusable or older is not retried; `systemd-networkd-wait-online` is enabled with `--any --timeout=30` for it, and a box with no network just tries again at the next boot); it reads and writes only that file. The launcher keeps its own copy in `/run/couchbox/update-list-cache.json` (lost at reboot) and, when that is older or missing, reads the root copy read-only, but only if it is a regular file owned by root that group and others cannot write. The launcher never writes the root copy, and the root updater never reads the launcher's. The date on the screen is in the box's local time zone.

### How it works

- **Privilege split.** The launcher runs as `couch` and never gets root. "Check for updates" runs inside the launcher. "Update now" writes `/run/couchbox/update-request`; a systemd path unit (`couchbox-update.path`) starts `couchbox-update.service`, which runs the same binary as root: `Couchbox.Launcher --updater now`. The overnight timer (`couchbox-update.timer`) runs `--updater auto`. Progress is published as `/run/couchbox-update/status.json`, which the Settings screen polls. The contents of the request file are never used.
- **Slot helper.** `/usr/lib/couchbox/slot` does the disk work: which slot is running, which device is the other one, and, after the payload is verified, `e2fsck`, `resize2fs`, a fresh filesystem UUID (`tune2fs -U random`), and installing the slot's boot files.
- **Version.** `/usr/lib/couchbox/version`, written at build time from `ImageVersion`.
- **State.** `/var/lib/couchbox/update/state.json` (root-owned, on the data partition) records the pending update, the last result and versions that failed. At boot, if a pending update's slot is not the one that booted, it is recorded as rolled back and its version is not retried overnight.
- **Health.** `couchbox-health.service` waits for the launcher's `http://127.0.0.1:8080/health` (5 minutes by default). On success the new slot is kept. On failure, if the version is on trial, the box restarts; a slot that is already kept never causes a restart loop.

### PC (systemd-boot boot counting)

The ESP holds `/a/vmlinuz`, `/a/initrd.img` (and `/b/...`) and one loader entry per slot, `couchbox-a.conf` / `couchbox-b.conf`, with `sort-key couchbox` and a `version` line. `loader.conf` has `default couchbox-*`, `timeout 0`, `editor no`. The root is chosen by GPT partition UUID: `root=PARTUUID=<uuid>`. Each build gives its four partitions fixed UUIDs, and the updater writes the slot's UUID on the disk it runs from into the entry (the rootfs template stays `root=PARTLABEL=root-@SLOT@`, so an older updater still writes a bootable entry). At boot, `couchbox-fix-entries.service` rewrites any such by-name entry the same way (`slot fix-entries`).

An update writes the other slot's kernel and initramfs to the ESP and a new entry named `couchbox-<slot>+3.conf`. systemd-boot tries it up to three times and sorts it last if all three fail, so the old slot boots. `systemd-bless-boot` renames the entry to plain `couchbox-<slot>.conf` once `boot-complete.target` is reached, and `couchbox-health` is ordered before that target and required by it. A hang or panic reboots (`panic=10` on the command line, `RuntimeWatchdogSec=60`) and burns a try.

### Pi 4 and Pi 5 (firmware `os_prefix`)

The Pi `tryboot` flag cannot be set from Debian's mainline kernel, so it is not used. Instead the FAT partition has a folder per slot, `a/` and `b/`, each with `vmlinuz`, `initrd.img`, `cmdline.txt` (that slot's `root=PARTUUID=<disk id>-02` or `-03`), the device tree(s) and `overlays/` (with a `README`, without which the firmware ignores the prefix for overlays). Firmware blobs stay at the FAT root. `config.txt` is the same settings as before plus one line, `os_prefix=a/` (or `b/`). It deliberately does not use `include`; the Pi 5 boots from EEPROM, which does not support it. `couchbox-target` on the FAT partition says `pi4` or `pi5`.

An update writes the other slot's folder, then a trial file `couchbox-trial` (`slot=b tries=3 fallback=a`), then switches `config.txt` (write a temporary file, flush, rename, flush the directory). Early in each boot `couchbox-trial.service` counts a try; on the last one it points `config.txt` back at the old slot first, so a failure on that boot returns to the old slot on the next reboot. When the health check passes, `config.txt` is switched to the new slot for good and the trial file is deleted. If the health check fails on a trial boot the box restarts. The hardware watchdog (`bcm2835_wdt`) and `panic=10` make hangs and panics restart too.

**Limit on the Pi:** rollback is done by Linux. A new kernel that cannot even reach early userspace (it hangs before the first service runs, with no watchdog yet) cannot be rolled back on the Pi, because without `tryboot` nothing outside Linux counts the try. A panic is covered by `panic=10`, a hang after systemd starts by the watchdog.

### Testing an update without a public release

If the root-owned file `/var/lib/couchbox/update/update.conf` exists it overrides the defaults. It is `KEY=VALUE` lines (`#` comments allowed):

```
ListUrl=http://10.0.2.2:8000/updates.json
# or, the old way (turns the list off): FeedUrl=http://10.0.2.2:8000/releases.json
HealthTimeoutSec=60
```

- `ListUrl`: a full URL of an update list (`couchbox-updates/1`, plain or signed). It may be given more than once; the addresses are tried in order and replace the built-in one. Plain `http://` is accepted only from this file; the built-in list and its downloads are HTTPS only. `ListUrl` entries and the saved list also work with `FeedUrl` set: the list is tried first and `FeedUrl` is the fallback.
- `FeedUrl`: a URL that returns JSON in the same shape as the GitHub releases API (`tag_name`, `draft`, `prerelease`, `assets[].name`, `assets[].browser_download_url`). With no `ListUrl`, it also turns the update list off (the 0.6.12 behaviour, so old test setups keep working). Plain `http://` is accepted only from this file; the default feed and its downloads are HTTPS only.
- `HealthTimeoutSec`: how long a new version gets to answer `/health` (default 300, allowed 1–3600). A small value makes a rollback test quick.

For an end-to-end test in QEMU, serve an update list (or an API-shaped feed) and the release files from the host, write `update.conf` into the data partition, and press **Update now**. To test a rollback, serve a payload whose launcher does not start and set a short `HealthTimeoutSec`.

## Install to this PC

**Settings > Install to this PC** copies Couchbox from the USB stick onto the computer's own disk, so the stick can come out. It is remote and Xbox controller only, and it is the only way to start it (no first-boot offer).

- **When it shows.** Only on a PC that booted from a USB or removable disk and has at least one internal disk of 8 GiB or more. On a Pi, on a PC already running from its internal disk, or when the only other disks are USB, the menu has its usual three entries. The disk Couchbox is running from is never offered.
- **What it does.** It **erases the whole chosen disk** (no dual boot, nothing is kept) and writes a fresh GPT with the same four partitions as the image: ESP, `root-a`, `root-b`, data. The running system is copied into both slots, systemd-boot goes on the new ESP, and the firmware boot order puts the new `Couchbox` entry first. Wi-Fi, the Help improve Couchbox choice, the launcher keys and the Chromium profile come along; update state starts fresh.
- **The warnings.** One internal disk skips the picker. Two screens ask first, with **Cancel** and then **Don't install** highlighted; Esc or B never installs. The first names what is on the disk (Windows, an existing Couchbox, other files), from partition types only. Once **Erase and install** is pressed, no key cancels.
- **Afterwards.** The success screen says to remove the stick and press OK, which restarts the box. Pulling the stick restarts the box right away; OK restarts it if the stick is still in. The stick is untouched and stays a working recovery disk; if the install fails, or power is lost, it still boots and the next try starts over.
- **How it works.** The launcher writes `/run/couchbox/install-request` (two lines, `disk=<by-id name>` and `size=<bytes>`). `couchbox-install.path` starts `couchbox-install.service`, which runs `Couchbox.Launcher --installer run` as root. It deletes the request, looks the disk up again with `lsblk` and refuses anything that is not eligible right now, takes the updater's lock, then runs `/usr/lib/couchbox/install-disk`, which refuses once more before it touches the disk. Progress is `/run/couchbox-install/status.json`; OK writes `/run/couchbox/install-reboot-request`. The installer itself waits for that file after the install is done, then restarts the machine, directly if the stick is gone, and it restarts the machine by itself the moment the stick disappears. The unit only Wants its mounts, so losing the stick does not stop it, and the process locks its memory with `mlockall`.

### Install to this PC: boot entry and install log (0.4.8)

On a PC with two disks the install could finish and the box still boot the old system: nothing made the firmware start the new disk by default (a VM hides this, because its firmware lists every disk).

- **What is done.** After the new disk's boot partition is written, `/usr/lib/couchbox/install-bootentry <disk> 1` deletes the old firmware entries labelled exactly `Couchbox` (nothing else, so Bazzite, Fedora, Windows and Ubuntu entries stay), creates a new `Couchbox` entry for `\EFI\BOOT\BOOTX64.EFI` on that boot partition and puts it first in the boot order, with every other entry after it. It then reads the firmware's list back and checks that the entry is there, active, names that disk's boot partition and is first. It prints `BOOTENTRY ok` or `BOOTENTRY failed <reason>`. A failure does not fail the install: the disk is fine and starts when chosen by hand. The success screen then says "Couchbox is on this computer, but it may not start by itself."
- **If the old system starts.** Turn the computer off, turn it on again and press F7 (or F12, or Esc) as it starts, then choose the disk you picked for Couchbox. It starts from there.
- **The install log.** `install-disk` writes one line per step (`step <name>: ok` or `step <name>: FAILED (rc=N) <last error line>`), with the date, the Couchbox version, the disk's model and size, its partition table and the firmware's boot list before and after. No serial numbers, no Wi-Fi or network data. At most 60000 bytes (the end is kept). It is copied, best effort and also after a failure, to three places:
  - `/var/log/couchbox-install.log` on the installed system (in both root slots);
  - `diagnostics/install.log` on the installed disk's data partition (`/var/lib/couchbox/diagnostics/install.log` once it runs);
  - `/var/lib/couchbox/diagnostics/install.log` on the USB stick's data partition.
- **Reading it.** On Couchbox: open the files above. On Windows, open 7-Zip File Manager as administrator, type `\\.\PhysicalDrive<N>` in its address bar (N is the disk's number in Disk Management), open the partition image for the data partition (or a root partition) and find `diagnostics\install.log` (or `var\log\couchbox-install.log`).
- **Boot log install section.** The boot-log snapshots get an "install log" section right after the header: the last 3500 bytes of that log, scrubbed like the rest, or `(none)`.

## Build

The host needs the .NET 10 SDK, mkosi 27, and the usual disk tools. `scripts/ci-host-setup.sh` installs them on Ubuntu.

```bash
./build.sh          # all three
./build.sh pc       # x86_64 UEFI only
./build.sh pi       # Pi 4 and Pi 5
```

GitHub Actions runs the same script, uploads each `.img.xz` and update payload, and uploads `SHA256SUMS.txt`. The PC job also boots the image in QEMU and waits for the health check to report healthy. CI does not create releases.

Hashes for a local build are in `out/SHA256SUMS`. A cached root filesystem or Pi root from an older version is not reused; `REBUILD=1` forces a full rebuild.

## Flash

Use Raspberry Pi Imager.

1. Choose the device, or skip it.
2. **Choose OS** → **Use custom**.
3. Pick the `.img.xz` itself. Imager decompresses it. Do not unpack it first.
4. Choose the SD card (Pi) or USB stick (PC) and write. This erases that disk.

Then:

- PC: plug the stick into a USB port and boot it with UEFI. The stick is the system disk.
- Pi 4 or Pi 5: put the card in the SD slot and power on. Boot from SD. Leave the EEPROM boot order alone.

The screen should show the two tiles. Esc or B comes back from a page.

## ROMs folder and Games library live in Retro Games (0.6.30)

- **Moved.** The ROMs folder pick is no longer a Settings tile (it is app-specific, and Settings is for general Couchbox settings). Games library moved too (it tidies game files, so it is Retro Games only as well). Both are part of Retro Games and still ask for the same parental PIN as Settings (the pad shows first when the PIN is locked). Settings has two tiles fewer; its other tiles keep their order.
- **Where it is.** With games showing, the Games bar is Search, All, one chip per system, **View**, **ROMs folder**, then **Games library** (the last two chips). From the tiles or list press Up to the bar, then Right to the end, and Enter. With no games: the "Choose your ROMs folder" / "Couldn't find your ROMs folder" prompt keeps its **Choose ROMs folder** button; when a Games folder answers but has no games, a **ROMs folder** button shows too; both of those pages also get a **Games library** button below. With no Games folder the page keeps **Add a Games folder**, and an offline folder shows no button (there is nothing to browse).
- **The picker.** The same screen as before (`/games/roms-folder`, was `/settings/roms-folder`), titled "ROMs folder". Back goes up one folder at a time, then to Retro Games, which looks again at once (the new pick's games appear) with the highlight on the ROMs folder chip or button. Home goes Home. Esc on the PIN pad also returns to Retro Games. The pick is still saved in the same file; the computer page (Retro Games, Choose ROMs folder) is unchanged.
- **Games library.** Same screens and same files as 0.6.28 (`/games/library` on the TV, was `/settings/games-library`). Back from its main screen (its sub-screens step back first) returns to Retro Games with the **Games library** chip or button highlighted, and Retro Games looks again at once; Home goes Home. The computer pages (`/games-library`, behind the web sign-in) are unchanged.

## Controller map in Retro Games (0.6.31)

- **Where.** Retro Games bar: Search, All, one chip per system, **Controls** (a gear; label "Controller map" for screen readers), View, ROMs folder, Games library. It opens `/games/controller-map`. No PIN. Back or Esc returns to Retro Games with the gear highlighted; Home goes Home. Only in the bar (the pages with no games have no bar, and Controls needs no games).
- **What it does.** A chip per system (NES, SNES, and since 0.6.38 Arcade where Retro Games has arcade; the one filtered in Retro Games is picked first) and a drawn pad with a spot for every button you can set: NES A, B, Select, Start; SNES A, B, X, Y, L, R, Select, Start; Arcade Button 1 to 6, Coin, Start (see "Arcade in the Controller map (0.6.38)"). The D-pad is drawn but always the d-pad / left stick. A list beside it says what each spot reads, like "A: right button (Xbox B)". Enter or a click on a spot waits for the next controller button (10 seconds; Back on the remote cancels; "Nothing pressed." after 10 seconds). That press is taken by this page only: pad B does not go Back, Start does not open Settings; the Guide button still goes Home. If the button already belonged to another spot of the same system, the two swap. **Reset NES / Reset SNES / Reset Arcade** puts that system back at once. With no controller it says "No controller found. Plug one in or turn it on, and it shows up here."; a controller the browser has not seen yet (or whose browser mapping is not "standard") says to press a button on it first.
- **Per controller (0.6.33).** A row above the system chips lists every controller the box sees (read from `/proc/bus/input/devices`: a device with a key in BTN_JOYSTICK..BTN_THUMBR or BTN_TRIGGER_HAPPY; keyboards, mice, tablets and CEC remotes have none). Pick one, then map its buttons for NES, for SNES and (0.6.38) for Arcade. Controllers with a saved map that are away are dimmed ("not connected"; still viewable and resettable); paired Bluetooth controllers that are off are dimmed with "Turn it on to set its buttons." (not selectable). A controller with no RetroArch profile says games do not know it yet. Identity is vendor id, product id and exact name; two identical controllers are one entry that share one map. Capture accepts only presses from the Gamepad whose id carries the picked controller's vendor and product ids.
- **Stored.** `/var/lib/couchbox/apps/games/config/controller-map.json` (0600), version 2: `{"version":2,"controllers":[{"vendor":"045e","product":"028e","name":"Microsoft X-Box 360 pad","maps":{"snes":{"a":"bottom","b":"right",...}}}]}` (only consoles that differ from the standard layout; at most 16 controllers; place names bottom, right, left, top, lb, rb, lt, rt, back, start, l3, r3). The 0.6.31/0.6.32 file (`{"maps":{...}}`, one map per console for player 1) is kept as it is until a controller is connected, then given to the first one (lowest event number) and the file is rewritten as version 2.
- **Applied.** RetroArch picks a joypad profile per device (name and ids) in whatever port it lands. Before every game `ControllerAutoconfig.Prepare` clears `<RunDir>/autoconfig` and, if a controller has a non-standard map for the game's console, writes `<RunDir>/autoconfig/<system>/udev/`: a symlink (to `/app/share/libretro/autoconfig/udev/<file>`, inside the flatpak) for every stock profile except those that fit a mapped or connected controller, plus one generated `couchbox-N.cfg` per such controller (the stock profile with its button bindings permuted by the map; exact name and ids, no alternatives, no labels), so no other file can tie. The config then has `joypad_autoconfig_dir` pointing there (else the stock folder), `auto_remaps_enable = "false"` (the 0.6.31 core remaps are gone and `<RunDir>/remaps` is deleted) and, in Diagnostic mode only, `notification_show_autoconfig = "true"`. The keyboard and the remote's player 1 keys are not affected. Couchbox's own buttons (Settings > Controls) and the leave-a-game buttons are separate and not affected.

## Known non-standard controllers (0.6.36)

Some pads reach Chromium with no "standard" mapping (raw numbers, D-pad and triggers as axes), which the launcher would otherwise only use for A, B and the stick. The first is the small Microsoft "Xbox Wireless Controller" (Bluetooth LE, `045e:0b4f`). `couchboxInput.KNOWN_NONSTANDARD` in `wwwroot/js/input.js` lists, per `vvvv:pppp`, where every standard button 0..16 and axis 0..3 comes from; `standardView` turns such a pad into the standard layout (a pad that already reports "standard" is never translated), and the page, Settings > Controls and Retro Games > Controls then see standard numbers. Games: RetroArch's stock profile for that name is wrong for this pad, so `StockProfiles.BuiltIn` (Apps/ControllerAutoconfig.cs) ships a profile that fits only its ids. While such a pad is connected, `ControllerAutoconfig.Prepare` gives every game the Couchbox autoconfig folder (stock files as links, the built-in file as a real file). To add a pad: one entry in each table, plus tests.

## Arcade in the Controller map (0.6.38)

Arcade is a third system in the Controller map, next to NES and SNES. Same screen, same keys, same rules; only the picture and the buttons are new.

- **The chip.** **Arcade** comes after SNES. The chips come from `GameLibrary.ChipSystems` (the cartridge systems, then Arcade only when the Games app's catalog entry has the `arcade` object), so the chip is only there where Retro Games has arcade, which is the PC image (Retro Games is PC only; the Pi images are unchanged). When the Games page has the Arcade chip picked, Controls opens on Arcade. A box without arcade shows only NES and SNES, as before.
- **The picture.** A drawn arcade control panel (`wwwroot/img/pads/arcade.svg`, made for Couchbox, no logos): a ball-top joystick on the left (drawn, never set), six round buttons in two Capcom/MAME style rows (top row 1, 2, 3, bottom row 4, 5, 6) and the small **Coin** and **Start** buttons at the bottom left. The glow filter is `arcade-glow`. The spots' centres are in `ControllerPads.Arcade`, so the arrow keys move across a row (1 to 2 to 3), down from 1 to 4, and left to Coin and Start.
- **Defaults** (what the controller's RetroArch profile gives, as for NES and SNES, so a default map writes no file of its own):

  | Arcade | Xbox-style button | RetroPad id (before the core remap) |
  |---|---|---|
  | Button 1 | bottom (Xbox A) | 0 |
  | Button 2 | right (Xbox B) | 8 |
  | Button 3 | left (Xbox X) | 1 |
  | Button 4 | top (Xbox Y) | 9 |
  | Button 5 | LB | 10 |
  | Button 6 | RB | 11 |
  | Coin | Back/View | 2 |
  | Start | Start/Menu | 3 |

- **The MAME 2010 core and the remap.** The core (`libretro/mame2010-libretro`, `src/osd/retro/retromain.c`, checked at 16a9093) reads RetroPad A as Button 1, B as Button 2, X as Button 3, Y as Button 4, L as Button 5, R as Button 6, L2 as Button 7, L3 as Button 8, R3 as Button 9, R2 as Turbo, Select as Insert Coin, Start as Start, and the d-pad as the joystick. Couchbox's fixed core remap (`ArcadeLaunch.ButtonTargets`, unchanged) turns what the controller's profile gives into those: pad b to core A, a to B, y to X, x to Y; l, r, select and start stay. So the Controller map's Arcade buttons are the ids in the table (profile side) and the remap does the rest; `ArcadeMapPadTests` ties every button's id through `ButtonTargets` to the core's id. The map changes the profile (which controller button gives which RetroPad id); it never touches the remap file, the core options or MAME's `default.cfg`.
- **The joystick.** The d-pad and the left stick are the joystick and cannot be changed here ("The d-pad and the left stick always move around.").
- **Per controller, saved, reset.** Each controller has its own Arcade map, 10 seconds to press, a button already used by another Arcade button swaps with it, **Reset Arcade** puts the defaults back. Stored in `controller-map.json` (still version 2) under the system id `"arcade"` with the button ids `b1` to `b6`, `coin`, `start`; the default map has no entry. Files from 0.6.31 and later (with or without an arcade entry) load as they are.
- **In a game.** `ControllerAutoconfig.Prepare` (unchanged) finds the pad by the game's system id: an arcade game's id is `arcade`, so with a saved Arcade map it writes `<RunDir>/autoconfig/arcade/udev/` (stock profiles plus `couchbox-N.cfg`, headed `# Couchbox Arcade map`, display name `... (Couchbox Arcade map)`) and `joypad_autoconfig_dir` points there. NES and SNES games never see an Arcade map and the reverse.
- **PC only.** Nothing here is architecture specific (no package, no image change); the chip is simply absent where the catalog has no arcade.
- **Adding another system later.** Add a `SystemPad` to `ControllerPads` and to `ControllerPads.All` (its `SystemId` must be the id games of that system have, its buttons' `RetroId`s the ids the profile gives them, X/Y their centres in the picture), a picture in `wwwroot/img/pads/` plus the inline defs and per-button art in `ControllerPadArt` (focus art uses `#8eb6ff`; a unique glow filter id), make sure the system is in the chips the page is given, and add the same tests as `ArcadeMapTests`. Nothing else iterates systems by name.

## Tile artwork (0.6.41)

- **What changed.** Every Home tile is a picture with the label on a dark scrim at the bottom, instead of a flat grey box. The focused tile keeps the bright ring and full brightness; the other tiles are dimmed by a dark overlay (a pseudo-element, no CSS filter) and every tile has one plain drop shadow so it stands out from a custom Home picture. Tile size, the row layout, `.tile` / `.focused`, `@key`, `@ref` and the DOM focus logic are as before.
- **Where the art lives.** The four built-in tiles have hand-drawn, original 640x360 SVGs in `wwwroot/img/tiles/` (`store.svg`, `plex.svg`, `games.svg`, `settings.svg`): gradients and flat shapes only (no text, filter, script, raster or external reference), served like `wwwroot/img/pads/`. The label is HTML on top of the picture (`TileArt.razor` draws the picture, `Home.razor` the label).
- **How a tile id is resolved.** `TileArtResolver.Resolve`: a built-in id uses `/img/tiles/<id>.svg`; any other id uses the `tile` hints of its catalog app (a gradient built from the accent plus the inline icon); with no usable hint it gets a generic app-grid tile whose colour comes from a hash of the id, so the same app always looks the same. All of it is inline SVG: nothing is downloaded.
- **Tile hints in the catalog.** An app may carry `"tile": { "accent": "#rrggbb", "icon": "play" }`. `icon` is one of `play`, `film`, `gamepad`, `music`, `photo`, `home`, `globe`, `folder`, `star`, `bolt`. A hint that is missing or invalid (accent not `#` and six hex digits, icon not in the list) is ignored on its own; the app is always still listed. Unknown fields are ignored as before, and the serial and signature handling is unchanged.
- **Adding a built-in tile later.** Add a `wwwroot/img/tiles/<id>.svg` and its id to `TileArtResolver.BuiltInIds`; the tests check every listed file.
- **Tests.** `TileArtTests.cs` (the SVG files, the resolver, catalog parsing, Home markup) and `TileArtReleaseTests.cs`.

## Player 1 is the controller you hold (0.6.40)

- **The bug.** RetroArch gives port 1 to the first controller its udev driver finds, ordered by sysfs path, so a USB pad (`/devices/pci...`) comes before a Bluetooth one (`/devices/virtual/misc/uhid/...`). With a Logitech F310 on USB and an Xbox Wireless Controller over Bluetooth, a game started with the Xbox pad had it as player 2 ("[Autoconf] Xbox Wireless Controller configured in port 2."); a one-player game ignored its D-pad and buttons. The launcher's own leave-game combo (`EvdevGameInput`, reads every pad) still worked, which hid it.
- **The fix.** `LastPad` (a singleton) remembers the Chromium gamepad id of every pad button that reaches `MainLayout.OnPadButton`, used by the launcher or not. `GamePlayer.LaunchAsync` turns it into a `PlayerOnePad` (ids read with `PadTable.ParseId`, four lower-case hex digits each) and `RetroArchConfig.Write` adds two lines to `retroarch.cfg`: `input_player1_device_reservation_type = "1"` (PREFERRED: a pad that is not there never blocks the others) and `input_player1_reserved_device = "045e:0b4f Xbox Wireless Controller"`. RetroArch matches `vvvv:pppp ` first (the text after the space is ignored and is only there to read), else the exact device name, and swaps that pad into port 1 and the pad that was there to the freed port (`reallocate_port_if_needed`, RetroArch 1.22.2, `tasks/task_autodetect.c`). Nothing else changes: the keyboard player 1 keys, the leave-game combo, the per-system maps, the profiles and the arcade remap are as before.
- **Maps follow the pad.** RetroArch's autoconfig is per device (name and ids), not per port, so a pad moved to port 1 keeps its profile: the built-in `Couchbox Xbox Wireless Controller 045e-0b4f.cfg`, or its `couchbox-N.cfg` (`(Couchbox NES map)`, `(Couchbox SNES map)`, `(Couchbox Arcade map)`).
- **Fallbacks.** No pad pressed since the launcher started (a game started with the TV remote): nothing is written and RetroArch picks as before. An id with no ids in it writes the exact name only when it is safe to write between quotes (`ControllerKey.NameIsSafe`); an id that is neither writes nothing.
- **See it.** The launcher log has one line per game: `couchbox-games: player 1 is the controller that started the game (045e:0b4f)`, or `couchbox-games: no controller pressed yet; RetroArch picks player 1` (or `... the last controller could not be identified; ...`). With Diagnostic mode on, RetroArch's own log shows `[Autoconf] Device "..." (045e:0b4f) is reserved for player 1, updating.` and `[Autoconf] ... configured in port 1.`.
- **Tests.** `PlayerOnePadTests.cs`: `LastPadTests`, `PlayerOneConfigTests` and `PlayerOnePortTests`, which models RetroArch 1.22.2's port assignment (sysfs order, first come first served, the PREFERRED swap, the profile match) over the files `ControllerAutoconfig.Prepare` really wrote.

## Updates inside an app (0.6.37)

An installed Store app can show its own updates from its own settings, behind the parental PIN. Main Settings stays for general Couchbox settings only.

- **Where.** Retro Games settings has a last row, **Updates**, whose value is "Up to date" or the reason an update waits ("Updates: new arcade emulator"). Pressing it opens **Retro Games updates** (`/apps/games/updates`).
- **The screen.** It is generic: `AppUpdatePageModel` (`Apps/AppUpdatePageModel.cs`) and `Components/Pages/AppUpdatesScreen.razor` take only an app id, so another app (Plex later) opens it the same way with `LauncherNavigation.OpenAppUpdates(id)` from its own settings. The title is "<App name> updates" (the name comes from the Store list). It says "Up to date" or "Update available: new arcade emulator". When something is pending it offers **Update**, which sends the same install request as the Store's Update button and shows "Updating… 40%", then "Up to date". When nothing is pending the one button is **Back**, so something is always highlighted. It waits (says so) when another apps job runs, and refuses plainly while a game is playing or Couchbox is updating. Failures say "Couldn't update. Check the network and try again.", "Not enough room to update. Free some space and try again." or "Couldn't update. Try again." The pending state is read again when the page opens and after each job.
- **PIN and not installed.** The screen is behind the same PIN session as Retro Games settings and Box art (`LauncherNavigation.NeedsPin`) and is reached only from the app's settings. `/apps/games/updates` goes Home while Retro Games is not installed (`GamesInstalledCheck`), so on a Pi the update UI never appears.
- **Back and Home.** Back or Esc returns to Retro Games settings with the Updates row highlighted (like Box art); Home goes Home; the Guide button behaves as on the other app settings pages (Home). The PIN pad's Esc goes back to Retro Games.

## Retro Games settings (0.6.35)

Main Settings holds general Couchbox settings only. App settings live inside the app, still behind the parental PIN, and are not there at all when the app is not installed.

- **Where.** Retro Games has a **Settings** button at the end of its bar (after Games library). On the pages without a bar (the ROMs folder prompt, the folder-missing prompt, a Games folder with no games) it is a button under **Games library**, so Box art logins can be entered before the first scan. It asks for the PIN, then opens **Retro Games settings** (`/games/settings`): Leave a game, Record your own buttons, Test game sound (same behaviour as before, same "How to leave a game" card) and a **Box art** row that opens Box art (`/games/box-art`, the ScreenScraper login page, unchanged).
- **Back and Home.** Back or Esc from Retro Games settings returns to Retro Games with the Settings button highlighted; from Box art (outside its Remove question, which keeps Back) it returns to Retro Games settings with the Box art row highlighted. The PIN pad's Esc goes back to Retro Games like on ROMs folder. Home from any of them goes Home, and Home or Retro Games locks the PIN again, as before.
- **Not installed.** `/games/settings` and `/games/box-art` go to Home while Retro Games is not installed (`LauncherNavigation.GamesInstalledCheck`, set by the layout). The old `/settings/games` and `/settings/box-art` are gone (unknown addresses are Home). The main Settings grid has 11 tiles (Tailscale and Install to this PC may follow) and never shows Retro Games or Box art. The Controls page lost its third button, Leave a game (it opened the old page); the pad page still lists the combo.

## Automatic app updates (0.6.35)

An installed Store app used to get new pieces only when someone pressed Store > Retro Games > Update. That is how a box got an OS update with a new arcade emulator and no arcade core. Now the launcher does it by itself.

- **What is pending.** One function, `AppUpdates.Pending(catalog, installed, arch)` (`Apps/AppUpdates.cs`), decides which installed apps need an update: the list in use names a core file that the app's install record lacks, by name or checksum. It gives the app id, its name and a short reason: "new arcade emulator" when the missing file is the arcade core, else "new emulator files". The Store's Update button (`NeedsUpdate`), the Updates screens and the automatic updater all use it. It is empty on a Pi (Retro Games is not offered there), so nothing happens and nothing is logged on a Pi.
- **When it runs.** `AutoAppUpdater` (a hosted service in the launcher) does two things. (1) One check 2 minutes after the launcher starts, which is also the first start after an OS update (that can bring new app parts); while something is busy it looks again every minute, and it stops looking when the nightly window opens. (2) After that, routine checks run only in a **nightly window from 02:50 to 03:50 America/Chicago local time, every night** (`OvernightWindow`; if the zone is not known it uses the box's own time zone; the window is worked out in the zone so daylight saving changes cost no night, and a 02:50 that does not exist opens at the equivalent moment). The window opens 10 minutes before the OS timer's earliest 03:00 start, so pending apps go before the OS update (the OS job may start up to 03:45). There is no daytime cycle any more. It runs the same install request as the Store's Update button, without the PIN (it only completes an app that is already installed). One update runs at a time. A game started while an automatic update runs is handled as it is for the Store's Update: it starts if the cores are in place, otherwise it says it did not start.
- **Idle rules.** The start check never runs while a Retro Games game is playing, an OS update (or a check) runs, an apps job is already running, or the remote or a pad was used in the last 2 minutes. In the nightly window the rules are the same as the overnight OS update's: no game, no OS update or check, no apps job, and no remote or pad input in the last 30 minutes (`UpdaterCli.Quiet`, the same `/run/couchbox/last-input` stamp). While busy it looks again every minute until the window closes, then waits for the next night. Nothing pending means sleeping until the next night. It never interrupts a game or someone using the box.
- **Failures.** Offline, no room or a job that fails is logged and retried at the next nightly window (or the next launcher start), never in a loop; nothing is shown on screen and nothing is thrown into the launcher.
- **The OS job waits for apps (0.6.37).** The root overnight job (`--updater auto` only, never `now`) asks the apps helper over its socket (root may use it; read only) whether an apps job is running. If so it logs `couchbox-update: waiting for an app update to finish` and polls, up to 45 minutes, before it checks or installs; if the wait runs out it skips that night. If the helper cannot be reached it carries on as before.
- **Log lines** (journal, no paths): `couchbox-apps: auto update games started (new arcade emulator)`, `... done`, `... failed: offline` (also `space`, `failed`, `job`, `timeout`, `lost`, or an exception name), `... deferred (busy: game)` (also `update`, `apps`, `input`; once per busy period), `couchbox-apps: next overnight app check 2026-12-12 02:50 (America/Chicago)` (once each time it starts waiting for a window) and `couchbox-apps: overnight window closed; games still pending (busy: input)`. The overnight OS job adds `couchbox-update: waiting for an app update to finish`.

**Updates screens.** Settings > Updates (TV) and the `/updates` web page list apps with an update under the Couchbox status, one line each, like "Games: new arcade emulator". When all is current the status says "Couchbox and your apps are up to date." (a box with no app installed still says "Up to date"). **Update now** updates the apps first (progress "Updating Games… 40%" from the apps job), then asks the root updater for the Couchbox update as before (it looks even when nothing is known, and restarts only if it installs something). If the last check said Couchbox is up to date and only apps are pending, only the apps are updated: no request, no restart (the web confirm page says "The box does not restart."). An app that fails to update does not hold back the Couchbox update. The TV screen keeps its PIN and the web page its sign-in and CSRF token; the automatic update needs neither.

## Plex (0.6.39)

A Store app for watching your own Plex server on the TV: **Plex** is the Plex HTPC flatpak from Flathub (`tv.plex.PlexHTPC`, pinned to a tested commit like Retro Games). PC only: on a Pi it is not listed, has no tile and logs nothing. About 770 MB to download (Plex 750 MB plus the 14 MB Intel video driver below), about 1.5 GB installed.

- **Install and sign in.** Store > Plex > Install (asks for the PIN). The first start shows Plex's own code and QR (plex.tv/link); sign in once and play from your server. Home then has a **Plex** tile between Store and Retro Games (only while installed).
- **Where it lives.** Plex runs as the launcher user, with `HOME=/var/lib/couchbox/apps/plex-player/home` on the data partition. Plex's data (sign-in, settings, logs) is under `.var/app/tv.plex.PlexHTPC` there, so it survives restarts and A/B OS updates. The command is `flatpak run --installation=couchbox --command=/app/bin/plex-bin --env=... tv.plex.PlexHTPC` (plus `LIBGL_ALWAYS_SOFTWARE=1` when the box draws in software): Couchbox starts `plex-bin` directly with the same environment as the app's `/app/bin/Plex` script (HTPC 1.70.1), except `LIBVA_DRIVERS_PATH`, which the script forces to a folder the flatpak does not have, so Plex would find no video driver; left unset, libva uses the runtime's own driver folders. `PlexApp.FlatpakArgs` has the list, and a test fails when the pinned Plex commit changes until it is re-checked. No playback tuning beyond the video driver below (`LIBVA_DRIVER_NAME` is set only in the newer-Intel-chip case there), no `mpv.conf`, no passthrough, no refresh-rate switching, no HDR, no player settings.
- **Leaving Plex.** Press **Guide** or **Home** (or F12 on a keyboard, or hold your two leave buttons for 2 seconds, the same Retro Games > Settings choice) and Plex shows its own "Are you ready to exit Plex?" question: choose Exit. Couchbox does this by typing Ctrl+Shift+F12 into Plex (XTest, which does not go through `/dev/input`). **Back** and **Esc** stay Back inside Plex. Afterwards leftovers are swept with `flatpak kill` (never a plain TERM, which leaves Plex's web engine and its last picture on screen) and Home comes back on the Plex tile. While Plex runs the launcher ignores all its own keys and pad presses; Retro Games and Plex never run at once, and nothing installs, updates or removes Plex while it is open.
- **What Couchbox writes.** Before every start, under Plex's own folder: `data/plex/inputmaps/keyboard.json` (Couchbox's complete keyboard map, with the exit chord and no Home or F12 key), `xbox-one.json`, `xbox-series.json`, `dualshock4.json` (no longer catches Xbox pads), `couchbox-xbox-wireless.json` (Bluetooth Xbox pads) and `couchbox-pads.json` (controller maps written from one place, each pad matched by exactly one file; Guide and PS are left to Couchbox; the first four replace Plex's own maps of the same file name) and `config/alsa/asoundrc` (ALSA on the output chosen in couchbox-sound, shared through `dmix` since 0.6.42 so Plex's web view and its player cannot lock each other out: on 0.6.41 and older the player got "Device or resource busy" on a bare `hw` device and played video with no sound; stereo 48 kHz, no passthrough; deleted when no output is chosen).
- **Intel video decoding (extensions).** A flatpak app in the Store list may have an optional `flatpak.extensions` list of runtime extensions to install next to it, each `{ "ref": "runtime/<id>/<arch>/<branch>", "commit": "<64 hex>" }` (at most 4, the arch must be one of the app's, no repeats, never on Retro Games; `Catalog.cs` and `scripts/store-feed.py check` both enforce this; an older launcher ignores the key). Plex lists `runtime/org.freedesktop.Platform.VAAPI.Intel/x86_64/23.08` (the Intel VA-API driver: `iHD`, `i965`; about 14 MB to download). Flatpak never installs it by itself (`no-autodownload`), so Couchbox does, right after the app is installed and pinned: `flatpak --installation=couchbox install -y --noninteractive flathub <ref>` (again with `--no-static-deltas` if that fails), `update -y --noninteractive --commit=<commit> <ref>`, then `info --show-commit <ref>` must equal the pin. Any failure undoes the app the same way (the extensions this job added are uninstalled, then the app). installed.json records them in an optional `extensions` list (`ref`, `commit`); records without it stay valid. A Plex that is installed but lacks an extension (or has it at another commit) shows "Plex: new version", so it gets the driver through the normal update paths (Store Update, the overnight updater, Settings > Updates, web Updates, Plex settings > Updates). Remove uninstalls the extensions too, then `--unused`; Retro Games' runtimes are never touched. Nothing else is set on Plex's own driver: no `LIBVA_DRIVER_NAME`, no player settings; the runtime's libva picks `iHD` on Intel by itself, and on other PCs the driver is simply unused. **Newer Intel chips (0.6.43).** That 23.08 driver is intel-media-driver 23.4.4 (libva 2.19, VA-API 1.19), which predates Intel Core Ultra (Meteor Lake, Arrow Lake) graphics, so there `iHD` fails to start ("init failed" in Plex's log) and Plex decoded in software (0.6.42 and before). PC images now also carry `/usr/lib/couchbox/vaapi/`: intel-media-driver 24.2.5 (the newest release that still compiles against libva 2.19; it knows Arrow Lake-H, PCI 7D51; 24.3 and later need libva 2.22 headers) with gmmlib 22.4.1 and a small test program `vaprobe`. `image/vaapi/build.sh` (run by `./build.sh pc` and by the CI `pc` job; versions, source sha256 sums and the SDK commit are in `image/vaapi/pins.env`) builds them inside the Plex runtime's own SDK (`org.freedesktop.Sdk` 23.08, pinned commit), so the driver is linked against exactly the libva, glibc and libstdc++ Plex's sandbox has and exports `__vaDriverInit_1_19`; nothing in Plex's runtime is replaced, and the Pi images never contain any of it. It is used only when needed: before every Plex start (`PlexVaapi`), if the render node `/dev/dri/renderD128` (the one mpv opens first) is an Intel chip, the launcher copies the bundle into `<Plex data>/vaapi/` (a flatpak sandbox cannot see `/usr`) and runs `vaprobe` inside Plex's own sandbox (`flatpak run --command=...vaprobe tv.plex.PlexHTPC`, 15 second limit) twice at most: first with Plex's stock settings. If that initializes and offers H.264 or HEVC decoding, nothing changes. Only if it fails, `vaprobe` runs again with `LIBVA_DRIVER_NAME=iHD` and `LIBVA_DRIVERS_PATH=<Plex data>/vaapi/dri`; if that works, Plex is started with those two variables (nothing else differs from before). If both fail, if the graphics chip is AMD or NVIDIA (or anything not Intel), if there is no render node, or if anything in the check goes wrong, Plex starts exactly as before (software decoding where the stock driver cannot work). The verdict is one line in the journal (`couchbox-plex: video decoding: ...`) and in `<Plex data>/vaapi/status.txt`. The iHD file finds its `libigdgmm.so.12` through its own run path (`$ORIGIN`), so `LD_LIBRARY_PATH` is not touched. Whether Plex then really decodes on the GPU is shown in Plex's log (`HTPC.log`: no more "init failed", and mpv reports the `vaapi` decoder); that needs a computer with such a chip.
- **Plex settings.** Store > Plex > **Settings** (asks for the PIN) opens Plex settings with two rows: **Updates** (shows "Updates: Up to date" or "Updates: new version"; it opens the same generic app updates screen Retro Games uses, with app id `plex`: it says Plex is up to date or lets a grown-up update it; Back returns to Plex settings with the row highlighted; updating while Plex is open is refused with "Plex is open. Close it first, then try again.") and **Sign out of Plex**: it asks first, only works while Plex is closed, and deletes Plex's saved data (`.var/app/tv.plex.PlexHTPC`), so Plex asks for a code next time. Main Settings has nothing about Plex.
- **Remove and update.** Remove (PIN) uninstalls the app but keeps `/var/lib/couchbox/apps/plex-player`, so a reinstall comes back signed in. A Plex whose installed commit is not the one in the Store list shows "Plex: new version" on the Store page (Update button), the Updates screens and the web Updates page, and the automatic updater installs it in the overnight window (see above) when nothing is playing and Plex is closed.

## Arcade games in Retro Games (0.6.34)

PC only, like the rest of Retro Games (x86_64; the catalog and the Store are unchanged for the Pi images, where Retro Games is not installable).

- **Where.** Put MAME 2010 (0.139) zips, as they are, in a folder named `Arcade` or `mame` (also `arcade`, `mame2010`, any capitals, at any depth the scanner already walks) in your ROMs folder or the box's own games folder. These are the folders tidy-up files arcade zips into. A zip anywhere else is looked at exactly as before. Zips are never moved, renamed, repacked or written to.
- **Split sets.** MAME looks for a clone's parent zip (and a BIOS zip such as `neogeo.zip`) beside the game, so they must be in the SAME folder. A BIOS zip is not a tile. Zips that can't be played (not really a zip, a set MAME 2010 doesn't know, a clone without its parent or BIOS, a `.7z`) are not tiles; Retro Games, Games library, Needs attention lists them with why and "still in mame/". They are listed only (no buttons, nothing moves).
- **Same rules as tidy-up.** `TidyWalker.ClassifyToc` decides what a zip is for tidy-up and for the Games scanner. The set list is the shipped MAME 2010 list (`Apps/GameLists/arcade.txt.gz`).
- **Names and art.** The title is MAME's description without its (...) and [...] parts. Box art: your own picture by the zip's name (`boxart/altbeast.png`), then libretro's `MAME` thumbnails by the full description, then ScreenScraper (system 75, the zip's file name) when a login is saved, else a title card. An Arcade chip follows NES and SNES when arcade games are present; search works on arcade titles.
- **Controls.** Select (Couch / View / Back on pads) is a coin, Start starts. Face buttons: bottom = Button 1, right = Button 2, left = Button 3, top = Button 4, LB = 5, RB = 6, players 1 to 4. Before every arcade game the launcher writes a RetroArch core remap (`<run>/arcade-remaps/MAME 2010/MAME 2010.rmp`), a core options file (the three `mame_current_skip_*` options enabled, so no MAME screen waits for a key) and MAME's `default.cfg` in `<saves>/mame2010/cfg/` (every UI key, service and tilt input set to NONE). No RetroArch or MAME menu can open. NES and SNES settings are unchanged. Arcade ignores the per-controller NES/SNES maps; since 0.6.38 it has a map of its own (see "Arcade in the Controller map (0.6.38)").
- **Catalog.** `cores.files` has `mame2010_libretro.so`; a separate `"arcade": {"id": "arcade", "name": "Arcade", "core": "mame2010_libretro.so"}` object sits beside `systems` (which is unchanged, so older versions ignore it). An invalid arcade object is ignored, not the whole app; `scripts/store-feed.py check` reports it.
- **Already installed.** On the Store page of Retro Games an **Update** button (PIN) appears between Open and Remove when the install record lacks a core the list names. It runs the install job again: the emulator stays, the cores are replaced (the old ones come back if anything fails). Until then the Games page says arcade games need an update.

### Loading card (0.6.34)

While a Retro Games title (NES, SNES or arcade) starts, a full-screen card shows the game's box art (the same picture as its tile; nothing is fetched for it), its name and "Loading...", until the game draws its first real picture. Arcade games can be black for half a minute, which is what it is for. PC only, like Retro Games, but the code is the same on every architecture.

- **How it is drawn.** The game window is RetroArch's, above the launcher, so the card is a RetroArch overlay. Before every game the launcher writes `<run>/loading/card.png` (1280 x 720, made by `Apps/LoadingCardRenderer.cs` from the art and a glyph atlas), `blank.png` (1 x 1, transparent) and `overlay.cfg` (card first, blank second) fresh, and adds `input_overlay*`, `stdin_cmd_enable`, `video_gpu_screenshot = false`, `auto_screenshot_filename = false` and `screenshot_directory = <saves>/.loading` to the settings. Without a card (any failure writing it) those lines are not there and the game starts exactly as before.
- **When it goes.** The launcher writes `SCREENSHOT` to RetroArch's stdin (first 400 ms after the start, then every 300 ms, each answer waited for up to 250 ms) and decodes the PNG, which is the core's own frame without the overlay. When at least 0.3% of its pixels have a channel of 24 or more it writes `OVERLAY_NEXT` once, which switches to the blank overlay. The command port stays off (`network_cmd_enable = false`). If the game ends first, nothing is sent. A safety timeout of 90 seconds sends it anyway, so the card can never stay over a running game. Back, Home, Esc and Guide end the game as always.
- **Cleanup.** When the loading phase is over the screenshots are deleted; when the game ends `<saves>/.loading` is emptied and `<run>/loading` is removed. The text uses a glyph atlas of Liberation Sans Bold (SIL Open Font License 1.1; made by `scripts/gen-loading-font.py`; the license is `src/Couchbox.Launcher/Apps/LoadingCard/OFL.txt`).

## Hardware detection and Retro Games, Systems (0.6.45)

Retro Games settings has a **Systems** row (after **Box art**, before **Updates**) that opens **Systems** (`/games/systems`). It is behind the parental PIN like the rest of Retro Games settings, it only exists while Retro Games is installed (`/games/systems` goes Home without it), and nothing about it is in the main Settings. Back or Esc returns to Retro Games settings with the Systems row highlighted, Home goes Home, and the whole page is driven with the arrows, Enter (A) and Esc (B).

- **What it shows.** One row for each system Retro Games plays today (read from the Retro Games catalog: NES, SNES and Arcade, and since 0.6.46 Nintendo 64; GameCube is not there yet): the system, a tag (**Works**, **Cautioned** or **Won't work**), a short plain-English reason and an On/Off switch, then a **Check this box again** button. A line above the rows says what the tags were worked out from ("This box: Intel Core Ultra 5 225H, Intel Graphics (ARL), 31 GB memory"). A Works row shows the suggested resolution when the data file gives one for this box's graphics ("Works, 4x"); NES, SNES and Arcade have none.
- **Switches.** Works systems start on; Cautioned and Won't work systems start off. Select flips a switch (Left switches off, Right on). Switching a Won't work system on asks once more first ("This box probably can't run SNES. Press again to switch it on anyway."); Back or moving away takes the question back. A system switched by hand keeps that switch for good: a refresh or a change of hardware changes only its tag and reason. Systems with no switch of their own follow the default for their current tag. Only hand switches are saved, in `systems.json` in the Retro Games config folder (`/var/lib/couchbox/apps/games/config/`, removed with the app, like the other Retro Games settings).
- **Switched off means invisible.** The scan still finds every system's games (visibility is only a filter), but a switched-off system has no games in the grid, no chip in the system filter, no search hits, and cannot be launched (`GamePlayer.LaunchAsync` refuses it). It is not greyed out; the Controller map (the Controls chip) has no pad for it either; only the Systems page lists it. The Games library (tidy-up, Needs attention, Undo, Import) works on files, not on what is shown, so it is not filtered. If every system is off the page says so and keeps its buttons, so Settings can be reached. Switching a system on shows its games at once: the Games page uses the scan it already has (for two minutes after a switch) instead of looking again. Box art is asked for only the games of systems that are on; switching one on later fetches its art then. Switching off deletes nothing.
- **Updating from 0.6.44.** There is no `systems.json` yet, so no system has a hand switch and every system follows the default for its tag: **on only if it is tagged Works, otherwise off**. A system that is already in use on the box and would be tagged Cautioned or Won't work (for example Arcade on a Raspberry Pi 4) therefore starts off after the update, and the Games page says "All your game systems are switched off" if nothing else is left; one press on its row in Systems brings it back (and that choice is then kept). While the first check after the update is still running (about 10 seconds) the tags say "Checking this box…" and nothing is hidden. On the GEEKOM-like box every system is Works, so nothing changes.
- **Detection** (`Hardware/`, same code on pc, pi4 and pi5). It reads the processor (model, cores and threads from `/proc/cpuinfo` and `lscpu`, and a single-thread speed score from a 5 second benchmark on one low-priority thread), the graphics (`lspci -nn` for the vendor and device ids; `vulkaninfo --summary` for the version and device name and the full `vulkaninfo` for the video memory; a software renderer is recorded as "software", not as real graphics), the memory (`/proc/meminfo`) and the board (pc, pi4 or pi5, from the image). A short draw test (`vkmark --winsys headless`, one second, nothing on screen) confirms the driver really draws; a box with no way to run it records "unknown" instead of failing. The image carries `pciutils`, `vulkan-tools`, `vkmark` and `mesa-vulkan-drivers`.
- **Where it is stored.** `/var/lib/couchbox/hardware/hardware.json` (a small JSON file the launcher writes and the page reads). It holds the board, a fingerprint (processor model and threads, the PCI graphics ids, memory in whole gigabytes), the processor, graphics and memory facts and the time.
- **When it runs.** About 20 seconds after the launcher starts (never in the way of startup, and it waits while a game or Plex is running), the boot check reads the fingerprint (three small reads, no tools) and runs the full detection only if it changed or there is no result yet. **Check this box again** runs it on demand and shows its steps in plain words ("Looking at the processor…", "Testing the processor's speed (about 5 seconds)…"), then recalculates the tags. The fingerprint does not include the Vulkan device, so a box that installs a driver for a card that was already on the PCI list is refreshed with that button.
- **The data file** (`/usr/share/couchbox/systems.json`, from `image/mkosi.extra/usr/share/couchbox/systems.json`). Per system id: `needsVulkan`, `works` and `cautioned` levels (`minScore`, optional `minGraphics` of none, basic, good or strong), `resolution` per graphics tier, and optional `reasons`. Shared `reasons` and the `graphics` rules (which detected graphics is which tier) are at the top. The tag is Works when the Works level is met, Cautioned when only the Cautioned level is, else Won't work; a system that needs Vulkan on a box without working Vulkan is Won't work; an unmeasured processor speed is at most Cautioned. To add a system later (GameCube), add a row with the id the Retro Games catalog uses. The scores in the shipped file are estimates (about 2600 measured in a virtual machine on a 12th generation Intel laptop core; a recent desktop or mini PC core roughly 2700 to 3200, Raspberry Pi 5 about 800, Raspberry Pi 4 about 450: the last ones are estimates) and are to be confirmed on real boxes.
- **Fixtures.** Setting `COUCHBOX_HW_FIXTURE` to a folder of saved tool output (`cpuinfo.txt`, `lscpu.txt`, `meminfo.txt`, `lspci.txt`, `vulkan-summary.txt`, `vulkan-full.txt`, `drawtest.txt`, `score.txt`, `board.txt`) makes the launcher detect from those files instead of the box. The unit tests use `tests/Couchbox.Tests/Fixtures/Hardware/` (GEEKOM IT15, ASRock desktop without the NVIDIA driver, Pi 4, Pi 5, no Vulkan, a software renderer, no tools) the same way, and a test box can use it to see how another machine would be tagged.

## Nintendo 64 in Retro Games (0.6.46)

Retro Games plays Nintendo 64 games. Files are `.z64`, `.n64` and `.v64` (the three byte orders of the same game; the cores read all of them as they are), anywhere under the ROMs folder (the scan goes by extension, so `N64`, `n64`, `Nintendo 64` or any other folder name works). Tidy-up knows only NES, SNES and arcade by content, so it never touches Nintendo 64 files (`Program.cs` gives it only the systems that have a game list). Box art comes from libretro-thumbnails (`Nintendo_-_Nintendo_64`, list in `Apps/ArtNames/n64.txt.gz`, made by `scripts/art-names.py`) and, like every system, is fetched only while Nintendo 64 is switched on.

- **Cores, pinned.** Both are in the same pinned libretro 1.22.2 core pack as the other emulators (`cores.files` in both `catalog.json` copies, checked by SHA-256): `parallel_n64_libretro.so` (ParaLLEl N64 with ParaLLEl-RDP on Vulkan) and `mupen64plus_next_libretro.so` (Mupen64Plus-Next with GLideN64 on OpenGL). The `n64` system entry has `core` (ParaLLEl) and `fallbackCore` (Mupen). A box that already has Retro Games gets the two files through the usual Retro Games update ("new emulator files"); until they are on the box Nintendo 64 is not listed anywhere (`GameLibrary.Systems` only lists a system whose core file is there). The catalog serial is 5.
- **Which core.** Per game, when it starts (`N64Cores`, `N64PlanSource`): Mupen64Plus-Next on a Raspberry Pi (pi4, pi5), on a game that is on the Mupen-only list, and wherever ParaLLEl can't run (no hardware result yet, no working Vulkan, a software renderer such as a virtual machine, a failed draw test, Vulkan below 1.1); otherwise ParaLLEl. A core file that is not on the box gives way to the other one. The log line "Nintendo 64 game, core ..., picture Nx" says which ran and why (no path, no title). Retro Games is still PC only in the Store, so the Pi rule is in the code for when it is not.
- **The Mupen-only list.** `/usr/share/couchbox/n64-games.json` (from `image/mkosi.extra/usr/share/couchbox/n64-games.json`): `{"version":1,"mupenOnly":[{"id":"NFU","title":"...","crc":"...","note":"..."}]}`. A game matches when its header's 3-letter game id (any region), its internal title or its CRC pair matches (`N64Rom` reads the header in any byte order, 64 bytes only). A file of the same shape in the Retro Games config folder (`n64-games.json`) adds to it, so a game can be added without a new image. The shipped entries are a starting list to confirm on real hardware.
- **Settings.** `N64Launch` writes `n64-core-options.opt` in the run folder before every game (graphics plugin, picture size, the independent C-button layout) and, for ParaLLEl, switches RetroArch to the Vulkan video driver. The picture size is the `resolution` for the box's graphics tier in the data file (`Works, 4x` on the GEEKOM tier, 2x on Intel UHD 730, 1x without Vulkan). Menus, hotkeys and the core's own screens are never reachable (the same RetroArch settings as every system). The keyboard and remote: arrows d-pad, Enter A, Backspace B, Space Start, Z, Q and W are Z, L and R, J I K L the C buttons.
- **Systems row.** `systems.json` has an `n64` row: Works at processor score 2200 and Vulkan graphics (basic tier or better), Cautioned from 400 ("Lighter games only" for a slow processor; "the older Nintendo 64 emulator is used" without Vulkan), else Won't work. With the scores in the file: GEEKOM (3493, measured on the real box) Works 4x; Intel UHD 730 desktop Works 2x; Pi 5 and Pi 4 Cautioned; a box without working Vulkan Cautioned. A box updating from 0.6.45 has no hand switch for Nintendo 64, so it follows its tag: on when Works, otherwise off.
- **Controllers.** The Controller map has a **Nintendo 64** page: L, Z, R, C-Up, C-Left, C-Right, Start, C-Down, B, A on a plain generic picture (`scripts/gen-n64-pad.py` draws it; no logo, no copied art). The default places are the Xbox pad's: A the bottom button, B the left one, Z the left trigger, L and R the bumpers, Start, and the C buttons on the right stick. The right stick's four directions are places like the buttons (`rsup`, `rsdown`, `rsleft`, `rsright`); a press can't pick one, but a button reaches one by swapping with the C button there, and Reset puts everything back. A Switch Pro-style pad starts with Nintendo's own A (right) and B (bottom); PlayStation, 8BitDo, generic, the 8BitDo 64 and real N64 pads on USB adapters start with the standard layout, because RetroArch's own profile for each already puts every button where the console has it (`N64Layouts.KindOf` tells them apart by name and ids). Both cores are always run in their independent C-button layout, so every connected pad gets a generated profile (`couchbox-N.cfg`, headed `# Couchbox Nintendo 64 map`) and the right stick's own analog keys are not copied (the stick never also acts as the C buttons). The page is hidden while Nintendo 64 is switched off.

## Leaving Plex or Retro Games (0.6.44)

The card behind Plex said "Opening Plex…" the whole time, so after Plex's window went away (Back, Home or Guide, Plex quitting itself, a crash) the screen said "Opening Plex…" until the clean-up finished. The card (`PlexPlayer.CardText`) now says "Opening Plex…" only for the first 20 seconds after the start and until a leave key is pressed (Plex's window covers it long before), nothing while Plex runs after that (Plex's window can vanish a second or more before its process ends, and the card must not say "Opening" then), and "Closing Plex…" from the moment the process is over (`PlexPlayer.Closing`); Retro Games' "Playing <game>" card likewise says "Closing Retro Games…" (`GamePlayer.Closing`) once the game's process is over. Every exit path ends in the same place (the process ends), so one flag covers them all.
