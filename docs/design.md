# Couchbox design doc

| | |
|---|---|
| **Status** | Draft **v0.2** (incorporates Mark's decisions of Nov 28, 2026). Nothing is built yet. |
| **Date** | Nov 28, 2026 |
| **Owner** | Mark R. Lalich ([@007darkmatter5](https://github.com/007darkmatter5)) |
| **Reference hardware** | GEEKOM IT15: Intel Core Ultra 9 285H (Arrow Lake-H), Intel Arc 140T iGPU (Xe-LPG+, PCI ID 7D51), Quick Sync, HDMI 2.0 out |
| **Changes since v0.1** | Open questions replaced by §19 Decisions; new §3 (configuration model) and §9 (Plex failover Option A vs B); input is now a pluggable layer (v1 = controller + keyboard/mouse; CEC/IR/RF later); share manager, BIOS manager, per-user Plex sync, alert providers, profiles data model, SSH access, milestones reworked. |

---

## 1. Summary

Couchbox is a living-room appliance: one mini PC on the family TV that boots straight into a full-screen tile
launcher (**Plex**, **Games**, **Server Status**, **Settings**). In v1 it is driven by a game controller or a
keyboard and mouse; TV-remote support (HDMI-CEC, IR, Bluetooth/RF) plugs in later through the same input layer. It plays
the house Plex library, runs a **backup Plex Media Server** for the whole house, and plays retro games with no
setup beyond "here is my ROM folder".

It is **not** a new distro. It is a thin, opinionated layer on minimal **Debian 13 (trixie)** with the backports
kernel, built as a reproducible image with `mkosi` and flashed from USB.

Couchbox is designed to be **useful in other people's homes, not just Mark's**. Nothing about one household
(server names, IPs, share names, account types) is hard-coded: it is all configuration with sensible defaults (§3),
and a sanitized example profile (generic names and addresses) documents a typical setup like Mark's.

The disk image is the same kind of thing: **one generic x86-64 UEFI image**, not a GEEKOM build. It carries
firmware and VA-API for typical Intel and AMD mini PCs, and at runtime it chooses Quick Sync on Intel, VA-API
on AMD, or a software fallback. The IT15 is the first reference machine we test on. Machine-specific tweaks
stay in optional `profiles/` (for example `profiles/geekom-it15`) and are not part of the default image.

## 2. Goals and non-goals

### Goals

1. **Nobody ever sees Linux.** No desktop, no terminal, no boot text, no file pickers, no emulator menus.
   Power on, Couchbox logo, tiles.
2. **Every screen works with a controller (D-pad + A/B) or a keyboard/mouse in v1**, and with TV remotes once the
   input plugins land. A keyboard is never *required* for daily use.
3. **Plex that keeps working.** Good 10-foot playback on the TV, plus a backup Plex Media Server (PMS) with health
   checks, per-user watch-history sync, optional alerts and a status tile. A cloned-identity active/passive failover
   mode (§9) for people who want it. Honest about what can't fail over mid-stream.
4. **Dead-simple games.** Pick the ROM folder once. Couchbox identifies games, fetches box art, shows a searchable,
   filterable grid. Pick a game, it plays. Hotkey back to the launcher.
5. **Reproducible and reflashable.** One build command produces the image. One USB stick restores the box.
   Settings and libraries survive updates.
6. **Configurable with sensible defaults.** Works out of the box after a few questions; everything is changeable in
   Settings (PIN-protected) or in a config file for power users.
7. **Mark's stack where it fits.** UI and services in C# / ASP.NET Core / Blazor / MudBlazor.

### Non-goals (for v1)

- Being a general-purpose PC or a desktop. The image is generic x86-64 (Intel and AMD GPUs, picked at runtime).
  Only the IT15 is a tested reference device so far; other machines are welcome, they are just untested.
- Replacing Plex, or running Jellyfin/Emby.
- Live TV/DVR, music app, photos, web browsing, app store.
- Modern PC gaming (Steam). Possible later as a tile.
- Netplay, achievements, save-state management UI, shader UI. Good defaults only.
- Seamless, invisible Plex failover mid-stream. Plex clients cannot do this (§9.1).
- Managing anyone's other servers. Couchbox only *reads* from them (health checks, read-only media mounts),
  except where the user explicitly enables failover mode (§9), which copies the *primary's* data *to* Couchbox.

## 3. Configuration model (applies everywhere)

Recurring rule: **no household-specific values in code or in the image.** Every endpoint, path, account and
provider is data.

- **Three layers, last wins:** (1) built-in defaults; (2) `/etc/couchbox/*.toml` in the image or dropped in by an
  admin (e.g. a family member or integrator who builds a customized image); (3) `/var/lib/couchbox/config.db`
  written by the Settings UI. Settings shows only layer 3 and shows "managed by image" for locked keys.
- **First-run wizard** asks only what it must (language, Wi-Fi if no Ethernet, PIN, "where are your movies and
  games", Plex sign-in). Everything else keeps its default.
- **Pluggable providers** behind small interfaces: input sources, share types, alert providers, art providers, game
  systems/cores, Plex player (HTPC or Web). Adding one means adding a class and a TOML section, not touching the core.
- **Example profiles** in `config/examples/` (e.g. `windows-primary-nas.toml`: Windows primary PMS, NAS shares over SMB,
  Home Assistant webhook, with placeholder names/addresses) double as documentation and as tests.
- **Sensible defaults** are listed next to each feature below (marked *Default:*), chosen so a typical single-user home
  with one Plex server just works.

## 4. Research notes that drive the design (verified Nov 2026)

| Topic | Finding | Consequence |
|---|---|---|
| Arrow Lake-H iGPU on Linux | Intel lists PCI ID 7D51 (Arrow Lake-H) as fully supported in the upstream `i915` driver from kernel 6.9. The newer `xe` driver also works but must be forced (`xe.force_probe=7d51 i915.force_probe=!7d51`). Video decode uses Intel's `iHD` VA-API driver (`intel-media-va-driver-non-free`, Debian non-free). | Any 2026 kernel works. Start on `i915` (default); evaluate `xe` in the M1 spike. |
| Debian 13 vs Ubuntu | Debian 13 ships kernel 6.12 LTS and Mesa 25.0; `trixie-backports` currently has kernel 7.3 and Mesa 25.2. Ubuntu 26.04 LTS ships kernel 7.0. | Debian 13 + backports gives a lean base with new-enough graphics. Ubuntu 26.04 is the documented fallback. |
| HDMI-CEC | GEEKOM's IT15 specs list HDMI 2.0 video/audio only, with no mention of CEC. Like most Intel mini PCs it almost certainly cannot receive TV-remote key presses over HDMI. | CEC is **deferred** (decision 1) and, when added, needs a Pulse-Eight USB-CEC adapter (or similar). Without CEC, the box can't turn the TV on or switch inputs; in v1 the user does that. |
| Pulse-Eight on Linux | Works with `libcec` / `cec-client` (current 8.x) and with the in-kernel `pulse8-cec` driver (`/dev/cecN`). | CEC input plugin (later) uses the kernel CEC API, `libcec` as fallback. |
| Kiosk shell | `cage` 0.3.1 (June 2026, wlroots 0.20) runs one maximized app, blocks everything else, shows the most recently opened window on top. | `cage` is the compositor. Launcher, Plex HTPC and RetroArch are Wayland clients in one `cage` session. |
| Plex on Linux TV | Plex HTPC (official 10-foot app) ships as a Snap (1.71.1, base core20) and a Flatpak (1.70.1, on the deprecated 23.08 runtime). Forum reports show hardware decode failing on newer distros (reported on AMD/Ubuntu 26.04). | Plex HTPC is the player (decision 2) but is the **first thing to spike**; Plex Web in a Chromium kiosk window is the automatic fallback. |
| PMS + Arrow Lake | Plex HW transcoding needs an active **Plex Pass** on the server owner's account. Arrow Lake HW transcoding on Linux regressed in PMS 1.43.1 and was fixed in 1.43.2 (May 2026). | Pin and test PMS versions; detect Plex Pass at runtime (§8.2). |
| Watch sync | JellyPlex-Watched (v9.0.0, Nov 2026) syncs Plex↔Plex watched and in-progress state (not view dates), matches by provider IDs and filenames, maps users. | Use it, configured per user by Couchbox; own Plex-API sync only as a fallback. |
| Xbox controllers | Wired: in-kernel `xpad`. Bluetooth: BlueZ + kernel HID, `xpadneo` (DKMS) for better rumble/battery. The Xbox Wireless USB adapter needs the out-of-tree `xone` driver, which upstream describes as no longer actively maintained (July 2026); its firmware must be fetched separately. | Support all three (decision 5) but flag `xone` as best-effort (§6.4). |
| ROM identification | libretro's `.rdb` databases are compiled from No-Intro / Redump DATs and match mainly by CRC32. ScreenScraper identifies by CRC32/MD5/SHA-1 + size. libretro-thumbnails serves box art by No-Intro title. | Hash locally against libretro-database; art from libretro-thumbnails; ScreenScraper/IGDB optional. |
| Image build | `mkosi` v27.1 (Sept 2026) builds Debian trixie disk images and pairs with systemd-repart / systemd-sysupdate for A/B updates. | `mkosi` is the image builder; GitHub Actions builds releases. |
| Plex server identity | Plex apps find servers through plex.tv by **machine identifier**. Two servers with the same identifier appear as one, and claiming a third can displace the others. Linux keeps identity in `Preferences.xml`; Windows keeps it in the registry. Details and sources in §9.2. | Drives the whole failover analysis in §9. |

## 5. Architecture

```mermaid
flowchart TB
  subgraph TV["Family TV"]
    HDMI["HDMI input"]
  end

  subgraph BOX["Couchbox (generic x86-64, Debian 13)"]
    direction TB
    subgraph SESSION["cage kiosk session (user couch)"]
      UI["Launcher UI<br/>Chromium kiosk<br/>Blazor + MudBlazor"]
      HTPC["Plex HTPC<br/>(or Plex Web)"]
      RA["RetroArch<br/>(hidden menus, per-system config)"]
    end
    CORE["couchbox-core<br/>ASP.NET Core service<br/>API, Blazor host, launcher,<br/>games library, settings, health,<br/>share manager, alerts"]
    INPUT["couchbox-input<br/>pluggable sources to nav actions,<br/>global Home watchdog"]
    PMS["Plex Media Server<br/>(backup / standby)"]
    JPW["JellyPlex-Watched<br/>(per-user watch sync)"]
    MNT["/srv/shares (ro by default)<br/>SMB, NFS, USB"]
    DATA["/var/lib/couchbox<br/>settings, library DB, art cache,<br/>profiles, saves, BIOS"]
  end

  PAD["Controller: Bluetooth, USB, Xbox adapter"]
  KBM["Keyboard + mouse"]
  FUT["Later input plugins:<br/>HDMI-CEC, Flirc IR, BT/RF remotes"]

  subgraph HOUSE["Home network (read-only from Couchbox by default)"]
    PPMS["Primary PMS"]
    NAS["NAS or file server<br/>Movies, TV, Music, ROMs"]
    ALERT["Alert targets (optional):<br/>Home Assistant, ntfy, email"]
  end

  BOX -- "HDMI video/audio" --> HDMI
  PAD --> INPUT
  KBM --> INPUT
  FUT -. "future" .-> INPUT
  INPUT --> SESSION
  UI <--> CORE
  CORE -- launches --> HTPC
  CORE -- launches --> RA
  CORE --> DATA
  CORE -- health checks --> PPMS
  CORE -- health checks --> PMS
  CORE -- alerts --> ALERT
  CORE -- configures/runs --> JPW
  JPW <--> PPMS
  JPW <--> PMS
  PMS --> MNT
  RA --> MNT
  MNT -- "SMB or NFS" --> NAS
  HTPC -- streams --> PPMS
  HTPC -- "streams (failover)" --> PMS
  PPMS --> NAS
```

### 5.1 Components

| Component | What it is | Tech |
|---|---|---|
| **Base OS** | Minimal Debian 13 + `trixie-backports` kernel and Mesa. Intel: `i915`/`xe`, `firmware-intel-graphics`, `intel-media-va-driver-non-free`. AMD: `amdgpu`, `firmware-amd-graphics`, Mesa radeonsi VA-API. Common Wi-Fi, Bluetooth, and SOF audio firmware. No desktop environment, no display manager. The running system picks Quick Sync, AMD VA-API, or software. | Debian, systemd |
| **Kiosk session** | `cage` started by a systemd unit on tty1 as unprivileged user `couch` (autologin, no shell prompt). Plymouth hides boot text. | cage, Plymouth |
| **Launcher UI** | Full-screen 10-foot UI: tile home, Games grid, Status, Settings, PIN pad, on-screen keyboard. | Blazor (Interactive Server) + MudBlazor, custom TV theme, JS spatial-navigation module |
| **Browser shell** | Chromium in `--kiosk`/`--app` mode, locked by enterprise policy to `http://127.0.0.1:<port>`. | Chromium |
| **couchbox-core** | The brain. Hosts the Blazor app and local REST API. Launches/stops Plex HTPC and RetroArch, runs the games scanner, stores settings and profiles, runs share manager, health checks, alerts, Plex Pass detection, and failover tooling. | .NET 10 (LTS), ASP.NET Core, SQLite (EF Core), systemd |
| **couchbox-input** | Small daemon with **pluggable input sources** (§6). Maps all sources to navigation actions for whichever app is on top; owns the global Home hotkey. | C# (or Rust, TBD), evdev, uinput |
| **Plex player** | Plex HTPC (decision 2), else Plex Web in its own Chromium app window. | Snap/Flatpak, or Chromium |
| **Backup PMS** | Official Plex Media Server, libraries on shared mounts. | PMS 1.43.2+ |
| **Watch sync** | JellyPlex-Watched on a timer, configured per user by couchbox-core. | Python (pinned venv or container) |
| **Emulation** | RetroArch + pinned libretro cores, per-system generated config. | RetroArch, libretro |
| **Image + updates** | `mkosi` image, USB installer, A/B updates via `systemd-sysupdate`, CI on GitHub Actions. | mkosi, systemd-repart, systemd-sysupdate |

## 6. Input handling (pluggable)

### 6.1 Design

`couchbox-input` is a thin host for **input sources**. Each source turns raw device events into the same small
vocabulary of **navigation actions**: `Up, Down, Left, Right, Select, Back, Home, Menu, PlayPause, Stop, Next, Prev`.
Everything above that layer (launcher, Settings, app focus, global Home) is source-agnostic.

```text
IInputSource                      (one class per source type, loaded from config)
  Id, DisplayName
  Start(ct) / Stop()
  event Action<NavAction, SourceInfo> Emitted
  Devices -> list for the Settings "Controllers & remotes" screen
  Pair()  -> optional pairing/learning flow (Bluetooth pairing, IR/RF "press OK" learning)
```

Mapping is data: one **keymap profile** per device type under `config/input/*.toml`, user-overridable.
The simple remap flow in Settings is "pick an action, press the button you want".

### 6.2 Sources: now and later

| Source | Milestone | How it works |
|---|---|---|
| **Gamepad** (Bluetooth, wired USB, Xbox Wireless Adapter) | **v1** | evdev (`xpad`, `xpadneo`, `xone`, generic HID). Inside RetroArch the pad plays the game. See §6.4. |
| **Keyboard + mouse** | **v1** | evdev. Keyboard arrows/Enter/Esc map to nav actions; mouse works in the launcher (hover = focus, click = select) and auto-hides after 3 s idle. |
| **HDMI-CEC** (Pulse-Eight USB-CEC adapter) | Later (M9) | Kernel `pulse8-cec` (`/dev/cecN`, remote keys also appear as an input device); `libcec`/`cec-client` as fallback. Also lets Couchbox turn the TV on/off and switch input. Needs hardware (§4). |
| **Flirc IR receiver** | Later (M9) | Flirc presents itself as a USB keyboard once programmed, so it works through the keyboard source; Couchbox adds a "learn this button" helper that drives Flirc's Linux CLI. |
| **Bluetooth/RF remotes** | Later (M9) | Most appear as HID keyboard/consumer-control devices (evdev). Pairing screen reuses the Bluetooth flow. Air-mouse remotes use the mouse path. |

Mark wants all of these eventually. Because Flirc and most BT/RF remotes already look like keyboards to Linux,
only CEC needs a dedicated source implementation.

### 6.3 One navigation model

| Action | Controller | Keyboard / mouse | Remote (later) |
|---|---|---|---|
| Move | D-pad / left stick | arrows / hover | D-pad |
| Select | A | Enter / click | OK |
| Back | B | Esc / Backspace / right-click | Back |
| Home (always returns to launcher) | Guide button, or hold Back+Start 2 s | F12 / middle-click | Home / Exit |
| Menu / context | X / Y / Menu | `m` / right-click | Options |
| Media | (in player) | media keys | Play/Pause/Stop/FF/RW |

- **In the launcher**: Chromium receives key events; controller is read via the Gamepad API (polled in
  `requestAnimationFrame`, key-repeat, stick dead-zones). Everything feeds one JS **spatial-navigation** module
  (nearest focusable element in the pressed direction, 10-foot focus rings, focus memory per screen).
- **In Plex HTPC**: it understands keyboard and gamepad natively (to be confirmed in M1); our keymap only fills gaps.
- **In RetroArch**: the controller plays; RetroArch's own menu toggle is disabled. Exit is a hotkey (§11.5).
- **Global Home**: `couchbox-input` watches all devices; on Home it asks couchbox-core to close the foreground app
  gracefully (SIGTERM, SIGKILL after 3 s), revealing the launcher (cage shows the next most recent window).

### 6.4 Controllers and pairing (decision 5)

All connection types are supported, with a **Settings → Controllers** screen that lists connected pads, shows battery,
and runs pairing:

- **Bluetooth**: BlueZ over D-Bus; "put your controller in pairing mode" screen with live discovery; forget/rename.
  `xpadneo` (DKMS, built into the image for the pinned kernel) for Xbox-over-Bluetooth extras.
- **Wired USB**: nothing to do; appears instantly (`xpad` and generic HID).
- **Xbox Wireless Adapter**: needs the out-of-tree **`xone`** driver (built into the image at build time for the pinned
  kernel) and Microsoft's dongle firmware, which can't be redistributed in our image: the pairing screen offers
  "Download adapter firmware" (one tap, needs internet). Because `xone` is not actively maintained upstream, this is
  documented as best-effort and the recommended pad connection is Bluetooth.
- **Default**: Bluetooth Xbox Series pad. Player order (P1/P2/…) is by connection order, adjustable.

## 7. UI / launcher

- **Home screen**: one row of big tiles: **Plex**, **Games**, **Server Status**, **Settings** (PIN-locked).
  Optional second row: "Continue playing" (last 6 games), later "Continue watching" (Plex API).
- **Look**: dark theme, large type (≥ 28 px at 1080p), safe-area margins, animated focus scale, 1080p and 4K layouts.
  Closer to Roku/Apple TV than to a web admin page.
- **Status dots** in the corner: red if the primary Plex server is down (when health checks are enabled).
- **On-screen keyboard** for search, Wi-Fi password, share credentials; controller-friendly.
- **Pointer**: hidden unless a mouse moves; auto-hides again.
- **Tiles are configurable**: show/hide/reorder (Settings), and the tile list is a provider registry, so future tiles
  (Steam, Jellyfin…) don't need core changes. *Default:* the four tiles above.
- **Errors** are plain sentences ("The main Plex server isn't answering. Using the Couchbox backup."), never stack traces.

### 7.1 M3 plan: TV launcher, input, and themes

M3 replaces the current static tile page with a full-screen Blazor + MudBlazor launcher. M3a is the shell: four tiles, the default TV theme, keyboard navigation, and a setting that still opens the classic page. Controller input, the LCARS theme, CEC, and the cutover default are the later slices below. This section remains the plan for those.

**What the person on the couch sees.** The screen is the launcher and then the thing they opened. There is no desktop, no window title, no browser chrome, and no Linux text. Plymouth stays up until the launcher is on screen. cage still hosts one full-screen Chromium window. The shell inside that window is the Blazor app.

**Tiles and focus.** One row of large tiles: Plex, Games, Status, Settings. Focus is a single obvious highlight. Move it with a keyboard, a controller, or a TV remote. Activate with Enter, A, or the remote's OK. Back returns one level. Home, from any of those inputs, returns to the tiles and closes whatever was in front. The on-screen Home button from M2 stays until the Blazor shell draws its own, so a VNC session without a keyboard still has a way back.

**Input.** The existing pluggable input host stays the only place that reads devices. Keyboard and mouse are already there. A controller uses the same actions (directions, select, back, home). A CEC remote is another source in that host, not a separate navigation model: arrow keys, OK, back, and home arrive as the same actions the keyboard already sends. CEC itself can land in a later slice of M3 if the adapter is not ready; the launcher must not block on it. The acceptance bar for the first slice is keyboard and controller. CEC is required before M3 is called done.

**Themes.** The launcher has one layout and a replaceable theme. A theme is colors, type, shape, and motion. It is not a second set of screens. Settings has a theme choice. The default theme is the dark TV look already described above (large type, safe margins, a gold focus). The second theme is LCARS, in the spirit of Mark's Aggregatarr project: a black field, amber and blue bars, pill controls, and asymmetric frames, still with the same tiles and the same focus order. Adding a theme later means adding a theme package and a name in the Settings list, not editing each page. The classic HTML launcher is not a theme. It is the current app, kept only for the migration below.

**Migration from the current launcher.** The current UI is static files in couchbox-core, served at `http://127.0.0.1:8080/`. The API behind it stays. M3 adds the Blazor app beside it and a setting, `launcher`, with two values: `classic` and `blazor`. A box already in the house stays on `classic` until someone chooses the new launcher in Settings, or until the acceptance pass below flips the default for new images. Both read the same settings on the data partition, so an update does not wipe the choice. Rollback to the previous OS slot restores the previous launcher binary and leaves that setting in place. When `blazor` is the default, `classic` remains available for one release so a bad theme or a broken focus loop is not a dead end.

**Slices.** These are the review gates inside M3, in order.

| Slice | Done when |
|---|---|
| M3a Shell | A new image boots to the Blazor launcher with the four tiles, the default TV theme, and keyboard navigation. No browser chrome. The old page is still selectable. |
| M3b Controller | The same focus loop works with a gamepad: move, select, back, and home. Home closes Plex or a game and returns to the tiles. |
| M3c Themes | Settings can switch between the default TV theme and the LCARS theme. A third theme can be added by registering a package, without changing the tile pages. The choice survives reboot and an OS update. |
| M3d CEC | A CEC remote drives the same actions as the keyboard. If the adapter is missing, the launcher still works and says so. This does not wait on the rest of M9. |
| M3e Cutover | New images default to the Blazor launcher. The classic page remains one setting change away for that release. QEMU boots to the new launcher and a screenshot shows the focused tile. |

**Acceptance for M3 as a whole.** A person who has never seen Linux can turn the box on, move between the four tiles, open Settings, change the theme, and get home again, using either a controller or a keyboard. The LCARS theme and the default theme show the same destinations. An existing box can move from the current launcher to the new one and back without a reflash. CI boots the image and fails if the Blazor shell is not the screen that comes up on a new image.

## 8. Plex playback and baseline Plex HA

### 8.1 Playback on the TV

Plex HTPC (decision 2). Packaging is the risk (Snap on an old `core20` base, Flatpak on an end-of-life runtime,
reports of broken hardware decode on newer distros). The **M1 spike** verifies on the IT15: 4K HEVC 10-bit direct play
with VA-API, audio passthrough (AC3/E-AC3/TrueHD/DTS), gamepad + keyboard input, and HDR behaviour (IT15 is HDMI 2.0;
HDR passthrough under `cage` is not expected in v1).

**Fallback: Plex Web** (`app.plex.tv`) in its own Chromium app window. The Plex tile uses it automatically if HTPC
fails to start twice, or if the user picks "Plex Web" in Settings → Plex. *Default:* HTPC, auto-fallback on.

### 8.2 Backup Plex Media Server and Plex Pass detection (decision 3)

- Official PMS `.deb`, pinned to a tested version (≥ 1.43.2 for Arrow Lake HW transcoding).
- Claimed to the user's Plex account under a distinct name, *Default:* "Couchbox (backup)". (Cloned-identity failover
  mode in §9 changes this: the standby takes the primary's identity instead.)
- Libraries point at the same shares via **read-only** mounts (§12). Couchbox never writes to the NAS.
- Library scans: scheduled (default every 6 h) plus "scan now" from Status.
- **Plex Pass detection** runs at claim time and daily: couchbox-core asks plex.tv for the account's subscription state
  and then **verifies by doing**: a short probe transcode of a bundled test clip, checking the PMS log/session for
  `vaapi` decode+encode. Exact endpoints get nailed down in M4.
  - **Pass present + probe OK** → enable hardware acceleration in PMS (`HardwareAcceleratedCodecs`) and allow normal
    transcoding on Quick Sync. (Mark has a lifetime Plex Pass.)
  - **No pass, or probe fails** → backup runs **direct-play-only by policy**: hardware transcoding off and the number of
    simultaneous software transcodes capped (PMS advanced setting; to be verified), Status shows "Backup: direct play
    only", and the Plex tile (HTPC) still direct-plays almost everything. Other house clients that insist on
    transcoding may buffer; this is documented, not hidden.
- PMS metadata lives on the data partition so it survives image updates.

### 8.3 Health checks and alerts (decision 9)

couchbox-core polls the configured servers (any number, each with a role) every 60 s:

- `GET http://<server>:32400/identity` (reachability, machine ID, version), 3 s timeout.
- Authenticated `GET /library/sections` (libraries present).
- Share mounts: mount present and a canary file readable.

State machine per server: `Healthy → Degraded (1 failure) → Down (3 consecutive failures, ~3 min) → Recovered`.

**Alerts are optional and off by default.** When enabled, any combination of providers can be turned on:

| Provider | Needs | Notes |
|---|---|---|
| **Home Assistant webhook** | webhook URL | `POST` to `/api/webhook/<id>`; we ship a sample HA automation that forwards to `notify.mobile_app_*`. |
| **ntfy** | server URL (default `https://ntfy.sh`) + topic (+ optional token) | Treat the topic like a secret on public ntfy.sh; self-hosting recommended. |
| **Email (SMTP)** | host, port, TLS mode, user/password (or app password), from/to | Stored in the secrets file (§13). Provider interface makes more (Telegram, Pushover…) easy later. |

Alerts are rate-limited (≤ 1 per server per 15 min), include "Recovered after 12 min", and Settings has "Send test alert".
The **Server Status tile** works with or without alerts: primary PMS, backup PMS, share mounts, last watch-sync run,
disk space, CPU temp, version, IP.

### 8.4 Baseline failover: tile-level (always available)

Plex clients **cannot** transparently fail over between two independent servers (ratingKeys and section IDs are
unique to each server's database, and apps address servers by their plex.tv identity; §9). So the baseline, which
works with any two servers, is:

1. **The Plex tile health-checks first.** Primary healthy → open Plex HTPC as normal. Primary down → banner ("Main Plex
   server is offline, opening the Couchbox backup") and open Plex focused on the backup (HTPC with both servers' libraries
   pinned and the backup labelled "(Backup)", or Plex Web deep-linked to the backup).
2. **Other TVs and phones** must pick "Couchbox (backup)" in their Plex app. The alert (if enabled) tells the household.
3. **Watch state** stays in step through per-user sync (§8.5), so switching servers doesn't lose your place.
4. A stream playing when the primary dies **stops**; you restart it from the backup and resume from the synced
   position (up to one sync interval stale). **There is no mid-stream failover** in this or any option below.

This baseline needs no cloning, no unsupported tricks, and works with a Windows primary. §9 adds an opt-in mode that makes
*other* clients fail over too.

### 8.5 Watch-history sync, per user (decision 8)

- **JellyPlex-Watched** (Plex↔Plex, `sync_to` both ways) every 10 min (*default*, configurable), matching by provider
  IDs (IMDb/TMDb/TVDB) with filename fallback. This matters because servers may see the same files through different
  paths (`\\NAS\...` on Windows vs `/srv/shares/...` on Couchbox).
- Syncs *watched* and *in-progress* position; view dates aren't synced (tool limitation).
- **Plex users supported** (decision 8):
  1. *Single account*: one user, trivial.
  2. *Plex Home with managed users (with PINs)*: users are discovered from plex.tv; per-user tokens come from the server
     sharing relationship, so Couchbox does **not** need or store the users' Plex PINs (to be verified in M5; if it turns
     out a PIN is required, sync for that user is opt-in and the PIN is stored in the secrets file).
  3. *Several separate accounts* (friends/family): each account's token is added once via plex.tv link code.
  Settings → Plex → Users lists each user with a "sync on/off" toggle. *Default:* sync every user the primary shares.
- Known edge case: last-writer-wins when two people change the same item between runs. Documented.
- Fallback if JellyPlex-Watched proves flaky: own sync in `Couchbox.Plex` using the Plex API (`/:/scrobble`,
  `/:/unscrobble`, `/:/timeline`).
- **Couchbox's PIN (§10) is separate from Plex Home PINs**; Settings explains this in one sentence to avoid confusion.

## 9. Plex failover: Option A vs Option B

*Relayed from Pipboy at Mark's request; this section tests it against Plex's own docs, forum staff posts and community
reports (Nov 2026).* Two facts frame everything:

- **Plex apps resolve servers by `machineIdentifier` through plex.tv**, not by IP or hostname.
- **`ratingKey`s and library section IDs are unique to each server's database**, so two independently built servers
  are, to a client, two unrelated servers.

### 9.1 Why failover is impossible without one of these options

Clients get a list of servers (and their addresses) from plex.tv, pick one, and then talk directly to it, with item IDs
valid only on that server. A server going down doesn't make the client switch to another server, and a stream in progress
can't move. The only ways to make a client "follow" is to make two machines look like **one** server (Option A) or to put
something in front that **is** the server and hides the backends (Option B). In every option, **a stream that is playing
when the active server dies stops; the client must reconnect and resume.** That limitation is Plex's, not ours.

### 9.2 Research findings (what's verified, what isn't)

| Question | Finding | Source type |
|---|---|---|
| **Does a duplicate machine identifier work?** | Plex staff (ChuckPa) and forum regulars say: servers with the same identifier "appear as one"; "Plex.tv tracks servers by their ID"; claiming a third server can make the first or second disappear ("musical chairs"). The fix they give for *unintended* clones is to delete the identifiers and re-claim. | Plex forums, 2017–2025 |
| **Is cloning on purpose workable?** | One practitioner ran HAProxy (TCP mode) in front of two PMS instances with cloned identifiers and the same media share; clients saw one server and, after one stopped, just had to press play again. Staff describe keeping the same IDs on two machines as "the hairy edge" and "not a 100% guarantee". It is **unsupported by Plex but works in practice when only one instance is active**. | Reddit post (2021), Plex forum |
| **Which identity data must be cloned?** | Linux: `Preferences.xml` keys `MachineIdentifier`, `ProcessedMachineIdentifier`, `AnonymousMachineIdentifier`, `PlexOnlineToken`, `CertificateUUID`, plus `Cache/cert-v2.p12`. **Windows stores identity in the registry** (`HKCU\Software\Plex, Inc.\Plex Media Server`), not in `Preferences.xml`. Pipboy's "from Preferences.xml" is therefore only right for a Linux primary. | Plex forums; Plex's own Windows notice |
| **plex.tv registration and remote access** | Each server registers its addresses with plex.tv. The `*.plex.direct` hostname embeds the server's `CertificateUUID` (`https://<ip-with-dashes>.<CertificateUUID>.plex.direct:<port>`), and Plex issues the TLS cert for it, so the standby must carry the same `CertificateUUID` and `cert-v2.p12` to be reachable under the primary's name (inference from the above; needs a test). Remote access uses a manual WAN→LAN port map to port 32400 of one IP, so a keepalived VIP target works; if direct access fails, **Relay** is used (capped at 2 Mbps, needs secure connections on). | Plex support articles; forums |
| **Custom server access URLs** | They are published to plex.tv, but community reports say that adding a LAN IP there can make Plex treat it as remote and override the auto-detected local address. So "publish the VIP as a custom URL" is **not safe to assume** and is a test item. | Plex forum |
| **What does a client do after a swap?** | plex.tv refreshes a server's addresses when it (re)registers, so a standby with the same identity that registers after taking over should replace the old addresses; clients re-resolve when they reconnect. Timing (seconds vs minutes) is **not documented** and must be measured. | Inference |
| **DB copy vs a live DB** | PMS keeps SQLite databases (`com.plexapp.plugins.library.db` and `...blobs.db`) in WAL mode. A plain `cp`/`rsync` of a running server can give a torn copy or miss pending writes (Plex staff say the same). Use SQLite's online backup (`.backup`), preferably Plex's bundled "Plex SQLite" binary (PMS DBs use custom tokenizers, so stock `sqlite3` integrity checks report false errors), and never restore stale `-wal`/`-shm` files next to a new `.db`. The standby PMS must be **stopped** while its DB is replaced. | Plex forum; SQLite docs |
| **Paths inside the DB** | The DB stores absolute media paths (`media_parts.file`, library roots). A Windows primary using `\\NAS\share` or `Z:\` paths produces a DB a Linux standby cannot resolve. Making paths "identical" across Windows and Linux isn't possible; rewriting paths inside Plex's DB is unsupported surgery. Linux↔Linux with the same mount path (including inside containers) is clean. | Reasoning from Plex data model; forum guidance that metadata survives when paths are identical |
| **Plex ToS and support** | The ToS bars creating software that "performs substantially the same functionality as the Plex Solution" and reverse engineering, but expressly allows third-party "Interfacing Software" (clients, plug-ins) and PMS use on hardware you own; Plex publishes a PMS API and invites custom tools. Cloned-identity failover uses only Plex's own software and isn't forbidden, but **Plex will not support it** and may change behaviour. Emulating a PMS (Option B) is the risky reading of the ToS. | Plex ToS (rev. Oct 30, 2025), developer.plex.tv |
| **keepalived on Windows** | keepalived is a Linux tool. Third-party Windows ports exist but are niche. | GitHub (third-party) |

### 9.3 Option A: cloned identity + floating IP (active/passive)

```mermaid
flowchart LR
  C["Plex clients"] -->|"plex.tv resolves one server"| VIP["Floating IP e.g. 192.168.1.50:32400<br/>(keepalived / VRRP)"]
  VIP --> P["Active PMS<br/>same identity"]
  VIP -.->|"on failure"| S["Standby PMS<br/>same identity, STOPPED until takeover"]
  P -->|"online backup + rsync metadata<br/>every N min"| S
  P --> N["Shared media (read-only)"]
  S --> N
```

Design:

- **Identical identity** on both machines (all keys in §9.2, plus `cert-v2.p12`), **identical library paths**, one active
  at a time. The standby PMS is *stopped*; it must never run while the active is up.
- **keepalived (VRRP)** on both hosts owns a VIP (e.g. `192.168.1.50`); the router forwards WAN 32400 to the VIP. A
  `notify_master` script on the standby starts PMS; `notify_backup`/`fault` stops it (so a returning primary can't
  create two active servers). A **fencing check** (standby refuses to start PMS if the other node answers `/identity`)
  guards against split brain.
- **Data copy** from active to standby every N minutes (*default* 15): `.backup` of both DBs via Plex SQLite into a
  staging file, then `rsync` of `Metadata/` and `Media/` (posters, thumbnails), then the identity files once. Applied on
  the standby only while PMS is stopped, with `-wal`/`-shm` removed.
- **After failover**: the standby promotes itself with a data set up to N minutes old. couchbox-core **sync-backs watch
  state**: it has been journaling the active server's watch events (play history + in-progress positions via the PMS API)
  since the last copy and replays them into the promoted server, per user (idempotent scrobbles).
- **Failback** is a **role swap**, not a merge: the recovered machine becomes the new standby, its data is replaced from the
  active (reverse copy). Nothing is lost beyond the sync-back window and there is no two-way DB merge.

Honest limits: unsupported by Plex; real RPO = copy interval; Plex Pass/remote access/claim behaviour on duplicate identities
is observed, not guaranteed; keepalived is awkward on Windows and the DB path problem (§9.2) rules out a Windows primary
for the DB copy. **So the active/standby pair must be Linux machines with the same mount path**, e.g. Couchbox and a
Linux/Docker host on the LAN (an always-on home server), with PMS run in containers on both sides using the same
in-container media paths.

### 9.4 Option B: stand-in proxy PMS registered with plex.tv

A custom service claims a plex.tv identity, appears to clients as the one PMS, and forwards each request to whichever backend
is healthy, optionally on cloned databases or through an **ID-mapping layer** (translating ratingKeys/sections per backend).

Assessment:

- **Pros**: backends can be real, independent PMS instances (no identity cloning on them, Windows primary OK); the proxy sees
  every watch event and can replay it to all backends; it could be shipped as a standalone app people run on a Pi or NAS.
- **Cons**: (1) It is a **single point of failure** (you replace one with another, unless the proxy itself is made HA, at which
  point you need Option A for the proxy). (2) It must implement or faithfully pass through a large, frequently changing
  surface (identity, hubs, library, metadata, play queues, timeline, websocket notifications, transcoding decision and
  stream URLs), with ID rewriting if backends differ. (3) It must obtain a plex.tv server registration and the `plex.direct`
  certificate, which are provisioned for real PMS software; doing that with our own code leans into the ToS clauses on
  substantially replicating the Plex Solution and reverse engineering. (4) Without cloned DBs the mapping layer must be
  rebuilt whenever either database changes. (5) A **pure TCP proxy** (HAProxy-style) in front of cloned servers is not really
  Option B; it is Option A with a different failover mechanism.
- **Verdict**: not feasible as a v1 feature and ToS-risky as a product; interesting as a later, separately-licensed spin-off
  once Option A has proven the data-sync pieces.

### 9.5 Comparison

| | **A: cloned identity + VIP** | **B: stand-in proxy PMS** |
|---|---|---|
| Other TVs/phones fail over | Yes (they reconnect to the "same" server) | Yes, if the proxy is reachable |
| Mid-stream failover | **No** | **No** |
| Plex-supported | **No** (works in practice) | **No**, and higher ToS risk |
| Windows primary | Poor (registry identity, path mismatch, keepalived) | OK for backends, proxy itself still needs a host |
| New single point of failure | No (VIP moves) | **Yes** (the proxy) |
| Effort | Medium: scripts, copy job, journal, fencing | Very high: API proxy/ID mapping |
| Risk to existing primary | **High if done carelessly** (identity/duplicate claim) | Low-medium (backends untouched) |
| Data loss on failover | ≤ one copy interval, repaired by sync-back | None if proxy replays events |

### 9.6 Recommendation

**Option A for v1, with Option B kept as a possible later spin-off. This does not change Mark's lean; the research adds
guard rails.** A is the only option that makes *other* clients fail over without us building a Plex server, and a practitioner
report plus Plex's own identity rules support the premise (two machines, one identity, one active). The research adds
conditions: (1) the active/standby pair must be **Linux with identical mount paths** (a Windows primary stores identity in the
registry, keepalived is Linux-only and the DB holds Windows paths); (2) it is **unsupported by Plex**, so Couchbox ships it as an
explicit opt-in "Failover mode" and keeps the supported tile-level baseline (§8.4) as the default for everyone; (3) **role swap
instead of two-way merge**, with watch-event journaling to cover the copy interval; (4) a **throwaway-account spike** (M6) that tests
VIP/addresses/relay/swap timing before the real primary's identity is ever touched.

Hard safety rules for Mark's setup: never modify the primary's identity or data; only read from it (online backup + rsync);
take a snapshot of its identity (registry export or `Preferences.xml`) before M6 begins; the standby may only ever *receive*
a copy.

### 9.7 What this means for Mark's current home

Mark's primary PMS is a Windows desktop. Until a Linux primary exists, Mark gets the **baseline** (§8.4): distinct identities,
per-user sync, the Plex tile's automatic switch, and the alert. Mode A turns on when the primary role moves to a Linux host
(e.g. a container on an always-on Linux server) paired with Couchbox. That's the practical path to "other TVs fail over too".

## 10. Settings, PIN and profiles

Settings are behind a **parental PIN** (decision 11). v1: one 4-digit PIN (D-pad digit picker; set on first boot; salted
Argon2/PBKDF2 hash; 5 wrong tries → 1-minute lockout, doubling). *Default:* PIN required, prompt at first boot; can be
disabled only by entering the PIN.

**Kid/adult profiles come later (M10), but the data model exists now** so we don't migrate later:

```sql
profiles(id, name, kind /* adult | kid */, avatar, pin_hash NULL, is_default,
         max_game_rating NULL, allowed_systems NULL /* json */, plex_user_id NULL,
         created_at)
profile_settings(profile_id, key, value)        -- per-profile overrides of defaults
play_history(id, profile_id, game_id, started_at, ended_at)
save_slots(profile_id, game_id, kind /* auto | manual */, path, core_version, updated_at)
settings_lock(id, scope /* settings | profile:<id> */, pin_hash, failed_attempts, locked_until)
```

v1 ships with one implicit **adult** profile (`is_default = 1`) and all code reads preferences through the profile
layer. The parental game filter (§11.4) is per-profile from day one (it applies to the single profile in v1).

Sections (deliberately short):

- **Network**: Ethernet status; Wi-Fi join.
- **Controllers** (and later "remotes"): connected devices, pairing, remap (§6.4).
- **Plex**: sign in (plex.tv link code), servers and roles, backup server on/off, Plex Pass status, users and sync toggles, failover mode (§9), player (HTPC/Web).
- **Shares & storage**: the share manager (§12.2).
- **Games**: library folder(s), rescan, BIOS manager (§11.6), parental filter, art sources, resume behaviour.
- **Alerts**: providers on/off and config (§8.3), test alert. *Default:* off.
- **Remote access**: SSH on/off, authorized keys, Tailscale (§13).
- **System**: display resolution/overscan, updates (§14), restart, about, factory reset.
- **PIN**: change PIN. Recovery: hold a controller combo during boot to show a one-time reset code (details TBD, M3).

## 11. Games library and launcher

### 11.1 First run (the whole setup)

1. Open **Games** → "Where are your games?" → pick a share from the share manager (§12.2) or a USB drive. One choice, no
   file browser beyond that.
2. Scan runs in the background with a progress bar; games appear as they are identified.
3. Done. Re-scans run on a schedule and from Settings → Games → "Rescan".

### 11.2 Scanning and identification

- Walk the folder; infer the **system** from the folder name (aliases such as `snes`, `Super Nintendo`, `SNES`…) and
  extension; ambiguous files (`.bin`, `.iso`, `.chd`) use header/serial sniffing.
- Hash (CRC32 + SHA-1; archives: hash the inner ROM; very large disc images use serials instead).
- Look up in a bundled, versioned copy of **libretro-database** (`.rdb`, built from No-Intro / Redump DATs): canonical title,
  region, year, genre, players, rating where present.
- Unidentified files still appear (cleaned filename) under "Unknown" for their system.
- Duplicates (regions/revisions) collapse into one tile with a preferred region (*default* USA → World → Europe → Japan).
- Multi-disc games get automatic `.m3u` playlists.
- Stored in SQLite (`games`, `files`, `systems`, `art`, `play_history`).

### 11.3 Box art

- Default: **libretro-thumbnails** (`Named_Boxarts`, `Named_Snaps`, `Named_Titles`), looked up by No-Intro name, no
  account. Cached locally (never written to a read-only share).
- Optional: **ScreenScraper** (free account) or **IGDB** (Twitch credentials) for misses. Off by default.
- Missing art → generated tile (system color + title).

### 11.4 The grid

- Big box-art grid, recently played first; filter chips by **system**; **search** with on-screen keyboard.
- Game detail: art, title, year, players, a big **Play** button (and **Resume** when an auto-save exists, §11.7). No options.
- **Parental filter** (optional, off by default): hide games above a rating or hide whole systems unless the PIN is entered.

### 11.5 Emulation (hidden): everything RetroArch can run (decision 7)

- **RetroArch** with a curated, **pinned core per system** (exact versions + checksums in `config/cores.lock`).
  Support is **tiered**, so "everything RetroArch can run" is honest about the hardware:

  | Tier | Meaning | Examples |
  |---|---|---|
  | **1: verified on the IT15** | Tested, good defaults, full-speed on target hardware | NES, SNES, GB/GBC/GBA, Genesis/MD/SMS/GG, Sega CD, PC Engine, Atari 2600/7800/Lynx, Neo Geo/arcade, PS1, N64, Saturn, Dreamcast |
  | **2: supported, best effort** | Core pinned and launchable; performance depends on game | PSP, Nintendo DS, GameCube/Wii (Dolphin core), 3DO, DOS |
  | **3: heavy / experimental** | Listed, shown with a "may run slowly" note, hidden by default | PS2, 3DS and similar |

  Initial core picks (validated in M7): NES Mesen; SNES Snes9x; GB/GBC Gambatte; GBA mGBA; Genesis Plus GX; N64
  Mupen64Plus-Next; PS1 SwanStation or Beetle PSX; arcade FinalBurn Neo; Atari 2600 Stella. A system→core table in TOML
  lets other users change cores; the **UI shows no core names** unless "Advanced" is enabled in a config file.
- Launch: `retroarch -f -L <core> --config <base.cfg> --appendconfig <system.cfg> <rom>` as a Wayland client in the same
  `cage` session.
- **Generated configs**: menu toggle unbound; only on-screen note "Hold Back+Start to exit"; Xbox autoconfig; integer/aspect
  scaling per system; audio sync on; video driver (`vulkan`/`gl`) per spike.
- **Exit**: hotkey `enable_hotkey = Back`, `exit_emulator = Start` (hold), plus global Home from `couchbox-input` →
  graceful quit (`QUIT` over RetroArch's command interface, then SIGTERM).

### 11.6 BIOS files (decision 7)

- Each system declares required/optional BIOS files and their checksums (from libretro's system documentation).
- A game whose system needs a missing BIOS is still listed but shows a friendly notice: **"This system needs a BIOS file"**
  with a **Add BIOS** button (never a stack trace or a core error).
- **Settings → Games → BIOS** lists each system's status (✓ found / ✗ missing with the expected file name) and offers to
  import from: a folder on any configured share/USB (auto-detects by checksum, copies matching files into
  `/var/lib/couchbox/bios`). Couchbox does **not** download or ship BIOS files.
- BIOS also auto-detected from a `BIOS` folder next to the ROMs.

### 11.7 Resume behaviour (decision 12)

- On exit (hotkey, Home, or power-off request) RetroArch writes an **auto-save state** for that game and profile.
- Next launch of a game that has an auto-save shows a simple prompt: **Resume** / **Start fresh** (controller-friendly, default
  focus on Resume). "Start fresh" doesn't delete the auto-save until the next auto-save overwrites it.
- Systems/cores that can't do save states (rare) skip the prompt and rely on in-game saves.
- Save states are tied to the core version: the pin file records `core_version` per save, and when an update changes a
  core, existing auto-saves for that system are kept but marked "may not resume" (fallback to in-game saves), rather than
  silently failing.
- *Default:* on. Settings → Games can switch to "always resume", "always start fresh" or "ask".

## 12. Networking and storage

### 12.1 Network

Ethernet first (IT15 has 2.5 GbE); Wi-Fi via NetworkManager (or `iwd`); mDNS name `couchbox.local` (changeable). DHCP
reservation recommended. nftables firewall (§13).

### 12.2 Share manager (decision 6)

A generic **Settings → Shares & storage** screen replaces any hard-coded NAS.

| Type | Details |
|---|---|
| **SMB/CIFS** | host, share, user/password (or guest), SMB version (*default* auto, prefers 3.x). |
| **NFS** | host, export, version (*default* 4.x). |
| **Local/USB drives** | auto-detected on plug-in; shown by label; exFAT/NTFS/ext4/FAT. Mounted at a stable path by UUID. |

Each share gets a **purpose** (Movies / TV / Music / Games(ROMs) / Other), a mount name and an **access mode**.

- ***Default: read-only*, and recommended.** A share can only be made read-write by entering the PIN and ticking an
  "I understand Couchbox can then modify this share" box (needed only for the optional save-backup feature).
- Implemented with generated systemd `.mount`/`.automount` units under `/var/lib/couchbox/mounts` (via a small root
  helper behind polkit), `_netdev`, `x-systemd.automount`, soft timeouts so a NAS outage never freezes the UI. Credentials
  in a root-only file (§13). Each share has a "test" button (can list + read canary file).
- Mark's setup (example profile): a **read-only UNAS-Pro user** over SMB, shares Movies, TV Shows, Music, ROMs.
- The same mount paths are used by PMS, so Plex libraries and ROM folders resolve identically.

### 12.3 Disk layout (single disk)

M2 builds this layout with systemd-repart. The A/B OS slots are discoverable **root** partitions, not usr-only partitions: the image is a normal Debian tree, and the kernel mounts the active slot read-only with `root=PARTLABEL=couchbox_<version>`. dm-verity is not on these slots yet (§14).

| Partition | GPT type | Label | Size in the image | Mount |
|---|---|---|---|---|
| ESP | esp | esp | 1 GiB | firmware boot files, UKI |
| OS slot A | root (x86-64) | `couchbox_<version>` of the slot that is installed, read-only | 6 GiB | `/` read-only |
| OS slot B | root (x86-64) | `_empty` until an update writes it | 6 GiB | not mounted |
| data | var | `var` | 4 GiB, then grown to fill the rest of the disk | `/var` |

`/home` is a symlink to `/var/home`. Settings, the admin SSH key, SSH host keys, and the Chromium profile live on the data partition and survive an update. The OS slots do not.

A disk flashed from the M1 image has one root partition and no empty slot. systemd-sysupdate cannot update it. That machine needs one reflash onto this layout. After that, updates stay on the disk.

## 13. Security and remote access

- No desktop, no shell on tty, autologin user `couch` without sudo; services run as their own users.
- Chromium locked by policy: URL allowlist (`127.0.0.1`, plus `app.plex.tv` when Plex Web is enabled), devtools off,
  downloads off, no extensions, no `file://`.
- couchbox-core API binds to localhost; an optional read-only Status page may be exposed on the LAN, no secrets.
- Secrets (Plex tokens, alert credentials, SMB credentials) in `/var/lib/couchbox/secrets` (0600, root-owned helper
  access), never in the repo or image. *(Encrypting at rest with a TPM-sealed key is a stretch goal.)*
- **Remote admin (decision 13)**: **SSH with keys only, no passwords**, reachable on the LAN and over **Tailscale**.
  - *Default: off.* Enabled from Settings → Remote access (PIN required).
  - **Adding keys without a keyboard**: "Import from GitHub username" (fetches `github.com/<user>.keys`) or "Show a one-time
    URL + code on the TV" to paste a key from a laptop on the LAN. Keys stored in the `admin` user's `authorized_keys`.
  - **Tailscale** is optional; Settings shows a QR/login URL to join a tailnet. When enabled, the firewall allows SSH on the
    `tailscale0` interface and (if chosen) the LAN.
  - `PasswordAuthentication no`, root login off, `admin` user separate from `couch`, rate-limited.
- The OS slots are mounted read-only. Update payloads are checked against the `SHA256SUMS` file shipped in the GitHub release. The signature on that file (`SHA256SUMS.gpg`) is **not** checked yet (`Verify=no`); signing it, and dm-verity on the slots, is M8. Until then, someone who can replace both the payload and the checksum can substitute an update. Secure Boot with our own keys stays a stretch goal. The update helper does not take a URL as an argument. It uses the release the check step selected, or a base URL in `/var/lib/couchbox/update-base-url` for the QEMU test.
- Firewall (nftables): LAN allows PMS 32400 and mDNS; SSH only if enabled; nothing else inbound.
- Couchbox never writes to the user's servers or NAS, except opt-in features they explicitly enable (read-write share for
  save backup; failover-mode data copy to the *standby*, not the primary).

## 14. Build, flash and update pipeline

- **Builder**: `mkosi` (v27+) from `image/mkosi.conf`: Debian trixie + backports, package list, overlay files
  (`mkosi.extra/`), post-install scripts (publish .NET app, RetroArch cores, Plymouth theme, DKMS builds for `xpadneo` and `xone` against
  the pinned kernel). Output: GPT disk image with UKI. One command: `./build.sh` → `out/couchbox-<version>.raw` (+ `.img.zst`).
- **Reproducibility**: pinned Debian snapshot timestamp, pinned .NET SDK, pinned core versions + checksums, `SOURCE_DATE_EPOCH`.
- **Proprietary components**: Plex HTPC and Plex Media Server are proprietary, and Plex's ToS restricts redistribution of
  its software. **Public release images therefore must not bundle them**: the installer/first-boot step downloads them
  from Plex's own servers (pinned versions + checksums). Same for `xone` firmware. *(Mark's private builds can pre-bundle;
  see §19 follow-ups.)*
- **CI**: GitHub Actions on push/PR: unit tests, build the image, boot it in QEMU and screenshot the launcher, and (separate job) build version N and N+1, update, and roll back. A tag workflow publishes the compressed image, the per-slot OS image, the UKI, and SHA256SUMS. It refuses the already-published `v0.1.0-m1-test` tag. The manifest signature is not published yet.
- **Flash**: **USB installer**: boots, shows "Install Couchbox? This erases the internal drive" (A to confirm), writes
  the image, keeps or wipes the data partition.
- **Updates, as of M2: manual A/B, with automatic rollback.** Overnight install is still M8.
  - Settings → System shows the running version, checks GitHub Releases (pre-releases included, because test builds are pre-releases), and **Update now** runs `systemd-sysupdate` through `couchbox-update`. The helper is the only thing `couch` may run for this, and only `apply`, `bless`, and `reboot`.
  - sysupdate downloads `couchbox_<version>_<uuid>.root.gz` into the inactive slot and `couchbox_<version>.efi` onto the ESP with **2 boot tries**. The payload is gzip, not zstd: systemd 257's importer decompresses xz, gzip, and bzip2 only. The release workflow publishes those files next to the full `.img.zst`. Each version's ext4 UUID is derived from the version so the two slots can both be mounted.
  - **Rollback**: after the launcher has been on screen, couchbox-core marks the boot good (`systemd-bless-boot`). The stock `systemd-bless-boot.service` is masked, because it would mark every boot that reaches multi-user good, including one whose launcher health check failed. If the launcher never blesses the boot, systemd-boot spends the two tries and boots the previous slot.
  - **Not in this milestone**: the 03:00–05:00 idle window, "ask me" scheduling, signing `SHA256SUMS`, dm-verity, the USB installer, and "don't update the standby while the active box is updating." Those stay in M8.
  - PMS, Plex HTPC and RetroArch cores still update only with Couchbox releases (pinned) so a vendor update can't break the box overnight.

## 15. Repo layout (planned)

```text
couchbox/
├── README.md
├── LICENSE                     (MIT)
├── docs/
│   ├── design.md               ← this doc
│   ├── decisions/              ← ADRs
│   └── home-assistant/         ← sample automation YAML for alerts
├── image/
│   ├── mkosi.conf, mkosi.conf.d/, mkosi.extra/, mkosi.postinst
│   └── installer/              ← USB installer image
├── src/
│   ├── Couchbox.Core/          ← API, app launcher, health, alerts, settings, share manager
│   ├── Couchbox.Ui/            ← Blazor + MudBlazor TV UI, spatial-nav JS
│   ├── Couchbox.Games/         ← scanner, hashing, libretro-db reader, art, BIOS manager
│   ├── Couchbox.Plex/          ← Plex API client, health, sync, Plex Pass detection, failover tooling
│   └── Couchbox.Input/         ← input host + sources (Gamepad, KeyboardMouse; later Cec, Flirc, Remote)
├── config/
│   ├── defaults/               ← built-in defaults (layer 1)
│   ├── examples/               ← sanitized examples, e.g. windows-primary-nas.toml
│   ├── input/                  ← keymap profiles
│   ├── retroarch/              ← base.cfg + per-system overrides
│   └── cores.lock              ← pinned cores + checksums
├── tests/
├── build.sh
└── .github/workflows/          ← ci.yml, release.yml
```

## 16. Milestones

| # | Milestone | Done when |
|---|---|---|
| **M0** | Design + repo | v0.2 reviewed; decisions recorded. |
| **M1** | Hardware spike (generic x86-64 image on a USB SSD; internal disk untouched; IT15 is the first reference box) | `vainfo` works; `cage` + Chromium kiosk shows a test page; the diagnostics report names the video path (Quick Sync, AMD VA-API, or software); Plex HTPC plays 4K HEVC with HW decode and passthrough audio; Bluetooth/wired Xbox pad and keyboard/mouse work; (optional) Xbox adapter + `xone` tried; `i915` vs `xe`, HTPC Snap vs Flatpak decided. |
| **M2** | Image skeleton + updates | A/B slots plus a data partition; manual Update now; boot counting with rollback; on-screen Home; CI boots QEMU and runs an update/rollback test. The M3 launcher comes after this. |
| **M3** | Launcher + input + themes | Blazor full-screen TV launcher (§7.1). M3a is the shell: tiles, the TV theme, keyboard navigation, and the classic launcher kept as a setting. Controller, LCARS, and CEC are the later slices. |
| **M4** | Plex | Plex tile (HTPC/Web fallback); health checks; Status tile; optional alert providers (HA webhook, ntfy, email); backup PMS installed, claimed, Plex Pass detection. |
| **M5** | Plex HA baseline | Per-user watch sync (single / Home / separate accounts); tile-level failover; tested by stopping only the backup. |
| **M6** | Failover mode (Option A) spike, then build | Throwaway-account spike validates VIP, address refresh timing, relay, swap behaviour, DB copy/restore; then implementation: identity clone tooling, copy job, journal + sync-back, fencing, role swap. **Never touches the real primary's identity or data until the spike passes and a snapshot of it is taken.** |
| **M7** | Games | First-run folder pick, scan, art, grid, tiered cores, BIOS manager + notices, resume/start-fresh, exit hotkey, parental filter. |
| **M8** | Install + scheduled updates + remote | USB installer; overnight idle window; signed `SHA256SUMS` and dm-verity (the manual A/B path and rollback shipped in M2); SSH keys-only + Tailscale. |
| **M9** | Remote input plugins | HDMI-CEC (Pulse-Eight), Flirc IR learning, Bluetooth/RF remote pairing; TV on/off and input switch via CEC. |
| **M10** | Profiles | Kid/adult profiles, per-profile PIN/filters, Plex user linkage. |
| **M11** | Family beta | Two weeks of daily use; papercuts; v1.0 tag. |

## 17. Risks

| Risk | Likelihood | Impact | Mitigation |
|---|---|---|---|
| No TV-remote control in v1 (IT15 lacks CEC) | Certain | User turns the TV on/off and switches the input by hand | Documented; M9 adds CEC/Flirc/RF; controller wakes Couchbox. |
| Plex HTPC packaging (old Snap base, EOL Flatpak runtime) breaks HW decode | Medium | Stutter / transcodes | M1 spike; pin a working version; fall back to Plex Web; worst case a pinned container. |
| Cloned-identity failover misbehaves (duplicate IDs, address refresh, relay) | Medium | Plex clients can't find the server | Opt-in; throwaway-account spike; fencing; role swap; baseline mode always available. |
| Corrupt standby DB from a live copy | Low with online backup | Standby fails to start | Plex SQLite online backup, verify before swap, keep last-good copy. |
| Plex changes APIs, client or licensing | Medium | Features break | Pin versions, documented endpoints, isolate Plex code in `Couchbox.Plex`. |
| Public image redistribution of Plex/non-free bits | High if ignored | ToS/licence issues | Public images don't bundle Plex; download at install (§14). |
| Watch sync mismatches (paths, metadata agents, Plex Home PIN tokens) | Medium | Wrong/missing watched marks | Provider-ID matching; dry-run report; own sync fallback; verify token flow in M5. |
| "Everything RetroArch" overpromises on a mini PC | Medium | Slow PS2/3DS etc. | Tiered support with honest notes; hidden tier 3. |
| `xone` unmaintained, DKMS build breaks on new kernels | Medium-High | Adapter stops working after an update | Build in CI per pinned kernel; Bluetooth recommended; adapter marked best-effort. |
| Save states break when a core updates | Medium | "Resume" fails | Record `core_version`, mark stale states, fall back to in-game saves. |
| Blazor-in-Chromium feels "webby" | Medium | Not family-friendly | Strict 10-foot rules, 60 fps focus, real-TV testing. |
| ROM identification misses | Medium | Plain names | Filename fallback; optional ScreenScraper. |
| Scope creep | High | Never ships | Non-goals; milestones gated on review. |

## 18. Glossary

- **CEC**: HDMI Consumer Electronics Control; lets a TV remote control HDMI devices. **Flirc**: USB IR receiver that appears as a keyboard.
- **cage**: a Wayland kiosk compositor that shows one full-screen app.
- **PMS**: Plex Media Server. **Plex HTPC**: Plex's official TV-style desktop player. **machineIdentifier**: the ID by which plex.tv and Plex apps identify a server.
- **VIP / VRRP / keepalived**: a shared "floating" IP address that moves between machines; VRRP is the protocol; keepalived is the Linux daemon.
- **Role swap**: after failover the surviving server becomes the active one permanently, and the recovered machine becomes the standby.
- **libretro / RetroArch**: emulator framework; "cores" are the emulators. **No-Intro / Redump**: verified-dump databases used to identify ROMs by hash.
- **mkosi**: systemd's OS image builder. **A/B update**: two OS slots; update the idle one, roll back if it fails.

## 19. Decisions (Nov 28, 2026)

Mark's answers to the v0.1 open questions. Recurring theme: **Couchbox is for other people's setups too, so make things
configurable with sensible defaults** (§3).

| # | Topic | Decision | Where it lands |
|---|---|---|---|
| 1 | **Input** | v1 = game controller + keyboard and mouse. A **pluggable input layer** so HDMI-CEC (Pulse-Eight USB-CEC), Flirc IR and Bluetooth/RF remotes can be added in later milestones; Mark wants all of them eventually. | §6, M3, M9 |
| 2 | **Plex player** | Plex HTPC app, with Plex Web as fallback. | §8.1 |
| 3 | **Plex Pass** | Mark has a lifetime Plex Pass. Couchbox **detects Plex Pass**: Quick Sync HW transcode if present, otherwise direct-play-only on the backup. | §8.2 |
| 4 | **Base OS** | Debian 13 + backports (Grok Bot's call, delegated by Mark); Ubuntu 26.04 is the fallback. | §4, §5.1 |
| 5 | **Controllers** | Support all: Bluetooth, wired USB, Xbox Wireless Adapter (via `xone`), with a **pairing screen** in Settings. | §6.4 |
| 6 | **Media shares** | Generic **share manager** in Settings (SMB, NFS, local/USB), **read-only recommended by default**; Mark's setup = read-only UNAS user over SMB. | §12.2 |
| 7 | **Game systems** | Everything RetroArch can run; pinned core per system; friendly **"BIOS needed"** notice and a way to add BIOS files in Settings. | §11.5, §11.6 |
| 8 | **Plex users** | Support a single account, Plex Home managed users (with PINs), and several separate accounts; **watch sync per user**. | §8.5 |
| 9 | **Alerts** | Optional, **off by default**; providers: Home Assistant webhook, ntfy, email. | §8.3 |
| 10 | **Updates** | **Automatic A/B updates overnight when idle**, with automatic rollback. | §14 |
| 11 | **PIN** | v1 PIN guards Settings; kid/adult profiles in a later milestone; **data model designed now**. | §10, M10 |
| 12 | **Game resume** | Auto-save on exit; next launch asks **Resume or Start fresh**. | §11.7 |
| 13 | **Remote admin** | SSH, **keys only (no passwords)**, on the LAN and over Tailscale. | §13 |
| 14 | **License** | MIT. | LICENSE |
| 15 | **Plex failover** | Option A (cloned identity + floating IP) for v1 with a sync-back step; Option B (stand-in proxy) as a possible later spin-off. Research confirms, with guard rails. | §9 |

### 19.1 Conflicts and follow-ups found while applying the decisions

These don't reverse any decision, but each needs Mark's awareness or a later call.

1. **Decision 15 (A) vs Mark's Windows primary.** A needs Linux↔Linux with identical mount paths (registry identity, Windows
   paths in the DB, keepalived). Until a Linux primary exists Mark gets the baseline (§8.4). *Action:* decide which Linux
   host becomes the primary when Mode A is wanted.
2. **Decision 5 vs `xone` maintenance and firmware.** `xone` is upstream-unmaintained and needs separately downloaded firmware;
   treated as best-effort. Bluetooth is the recommended path.
3. **Decision 14 (MIT) vs shipping Plex.** MIT covers Couchbox's code; public images can't bundle Plex's proprietary software
   (and some libretro cores, RetroArch and Debian non-free parts have their own licences). Public images download Plex at
   install time. *Action:* Mark decides whether his own builds pre-bundle.
4. **Decision 1 (mouse) vs "no pointer" UX.** Pointer support is allowed but auto-hides; the TV UI stays focus-driven.
5. **Decision 1 vs HDMI-CEC reality.** No TV on/off or input switching until M9 + adapter.
6. **Decision 7 ("everything") vs hardware.** Tiered support (§11.5); tier 3 hidden by default.
7. **Decision 12 vs core updates.** Save states can break across core versions; handled by recording versions (§11.7).
8. **Decision 8 vs Plex Home PINs.** Sync should work from sharing tokens without storing PINs; to be verified in M5.
9. **Decision 13 vs no keyboard.** Key import is by GitHub username or a one-time LAN URL (§13).
10. **Decision 10 vs failover mode.** Updates must not hit the active and standby at the same time (§14).
11. **Public repo hygiene.** This doc deliberately avoids Mark's host names and addresses; they belong in a private config
    (Mark's real `mark-home.toml` stays local and uncommitted; the committed example uses placeholders).
