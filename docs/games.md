# Couchbox Games library

| | |
|---|---|
| **Status** | Draft v0.2. Design only. No code in this change. |
| **Date** | Nov 30, 2026 |
| **Owner** | Mark R. Lalich ([@007darkmatter5](https://github.com/007darkmatter5)) |
| **Related** | [design.md](design.md) §3 (configuration), §5–§7 (cage, launcher), §6 (input), §10 (PIN), §11 (games), §12 (shares and disk), §13 (secrets) |
| **Decisions already made** | Nov 29, 2026. Play from the household ROMs share over SMB, and keep an LRU copy on `/var` of each game that has been played. Art is libretro-thumbnails. ScreenScraper is optional and uses credentials the household types in (no baked-in app id). The system comes from the folder name (broad aliases), then the extension and the header or hash. An unknown folder is **Unsorted**, never an error. The same day: unrated games stay visible under Hide mature games, and saves on `/var` are the source of truth (§18). |

This document specializes [design.md](design.md) §11. It does not replace that doc, and it does not edit it: `design.md` is shared with in-flight branches. It was checked against the launcher on `cursor/m3a-launcher-shell-790e` (read-only). That branch is a Debian 13 `mkosi` image with two read-only A/B root slots and a `/var` data partition, a `cage` session that runs Chromium in kiosk mode, a Blazor launcher served by `couchbox-core`, and `couchbox-input` for the keyboard and the pad. The TV and LCARS themes are both registered. Lite render mode is the `html.cb-lite` class, turned on when `/run/couchbox/render-mode` says `lite`.

`design.md` §16 still lists Plex as M4 and Games as M7. Mark named this work **M4**, with the slices in §17. After this doc is accepted, a short follow-up should point §11 and §16 here. That follow-up is not part of this change.

The image stays generic x86-64. The GEEKOM IT15 (Intel Core Ultra, Arc 140T iGPU, PCI ID 7D51) is the reference machine the core defaults are written for. Nothing in the table is compiled for that PCI ID.

---

## 1. Summary

Open **Games**, point it at the ROM library once, and it scans. Games show up as box art. Pick one and it plays. RetroArch stays hidden behind one generated config per system.

The library Mark plays from is his UniFi UNAS-Pro share named `ROMs`, mounted over SMB. The image does not contain that host name. The share is an ordinary share-manager entry whose purpose is Games. The first game session reads the file from the share. `couchbox-core` copies it onto `/var` in the background. The next session uses the copy, so a played game still works when the NAS is asleep. A size cap evicts the least recently played copies.

Daily play uses an Xbox pad, and a CEC remote when the adapter is present. Search uses an on-screen keyboard driven by that pad. A physical keyboard is not part of this UI.

---

## 2. Goals and non-goals

### Goals

1. **Dead simple.** One library location, a grid, a filter, a search box, and **Play**. No emulator menu and no wall of options.
2. **Play from the share, then from the box.** The first session streams from SMB. A finished copy on `/var` is what plays after that, including when the NAS is offline.
3. **Identify whatever the share contains.** Folder aliases, extension, header, and a No-Intro / Redump hash. Unknown folders land in Unsorted.
4. **Art without an account.** libretro-thumbnails by canonical name. A generated title card when nothing comes back. ScreenScraper only after the household types its own developer credentials into Settings.
5. **One good core per system**, with BIOS called out in plain language when a game cannot start without it.
6. **The same launcher.** TV and LCARS, lite mode, the existing focus model, the existing Home path, the Settings PIN from [design.md](design.md) §10.

### Non-goals

- Emulator menus, shader pickers, core pickers, per-game option screens, netplay, achievements, and a save-state manager.
- Downloading or shipping ROMs or BIOS files. See §16.
- A physical keyboard UI, a mouse UI, or a second input stack for CEC. CEC is another source in `couchbox-input` when that source exists.
- Kid profiles. The parental filter is one switch on the single profile. Profiles stay [design.md](design.md) §10 / M10.
- PlayStation 3, Wii U, Switch, Xbox, or anything else this iGPU does not run. Those folders show up as Unsorted.
- Hiding a system that is actually on the share. A heavy system gets a small "May run slowly" badge. It is not removed from the grid.

---

## 3. How this fits the box

```mermaid
flowchart LR
  PAD["Xbox pad"] --> INPUT["couchbox-input"]
  CEC["CEC remote, when the adapter is there"] --> INPUT
  INPUT --> UI["Blazor Games screens"]
  UI --> CORE["couchbox-core<br/>scanner and library"]
  CORE --> DB["SQLite on /var"]
  CORE --> MNT["/srv/shares/games<br/>SMB automount"]
  CORE --> CACHE["LRU cache, art, BIOS,<br/>saves, states on /var"]
  UI -->|"Play"| RA["RetroArch, fullscreen, under cage"]
  RA --> MNT
  RA --> CACHE
  INPUT -->|"Guide or hold B+Start"| CORE
  CORE -->|"save state, then quit"| RA
```

- **Launcher.** `LauncherScreen.Games` is the placeholder panel ("Games is a placeholder in this test image."). This work replaces that panel. Focus stays on `LauncherNavigation`: targets have a column and a row, and D-pad already moves to the nearest one. Home clears the stack to the four tiles. Back pops one screen.
- **Process.** The scanner is a hosted service inside `couchbox-core`, beside the Blazor circuit. It is not a second daemon. `ForegroundApps` gains a RetroArch mode next to the Plex one. RetroArch is a Wayland client in the same `cage` session, as user `couch`.
- **Disk.** Two read-only root slots (6 GiB, `ReadOnly=yes` in the repart files) and a `var` partition that grows to fill the disk. The database, art, cache, BIOS, saves, states, and generated RetroArch configs live under `/var/lib/couchbox/games/`. An OS update or a rollback leaves them in place. A factory reset that wipes `/var` clears them.
- **Lite mode.** `/usr/lib/couchbox/couchbox-render-mode` writes `full` when the DRM driver is `i915`, `xe`, `amdgpu`, `radeon`, `nvidia`, or `nouveau`, and `lite` otherwise (QEMU's virtio, qxl, bochs). The IT15 is `full`. Lite keeps the same screens and drops shadow, blur, and focus scaling, which the launcher CSS already does for `html.cb-lite`. Heavy systems stay off in lite mode (§10).
- **PIN.** The Settings PIN is the one in [design.md](design.md) §10 (4 digits, salted hash, lockout). The M3a shell does not draw that pad yet. Games does not invent a second PIN. The grid itself is not locked.
- **Settings page.** Behind that PIN, the whole Games page is: the library share, Rescan, the BIOS list, the parental filter, ScreenScraper (developer credentials and an optional user login), the cache size, resume (always continue / ask / always start fresh), and the save backup. Cores, video, and shaders are not on it.
- **Classic page.** `wwwroot/classic/games.html` stays the placeholder. Games ships in the Blazor launcher only.
- **Input today.** `couchbox-input` posts pad and keyboard actions to `http://127.0.0.1:8080/api/input/action`, and posts Guide to `/api/home`. The pad map is A = select, B = back, Guide = home, and B held with Start for 2 seconds = home when the pad has no Guide button. Games uses those actions. Y becomes Favorite (§11). The keyboard source stays for the rest of the launcher and for VNC. Games screens do not mention it.

---

## 4. The share, the credentials, and the cache

### Share

The first time Games opens and no Games share is saved, the screen is **Where are your games?**

- **SMB** is the primary choice: server, share, username, password. The pad uses the on-screen keyboard, which has letters, digits, and the symbols a password needs (`@ ! $`, space, and a shift key). A keyboard or VNC types straight into the focused field. The password is shown as dots. A name like `WORKGROUP\user` is saved as the user plus the domain. *Default:* SMB 3.x, read-only.
- NFS and a USB drive are the other two choices, the same types the share manager already has. They are there so the image is not tied to one house. Mark's library is the SMB share named `ROMs`.
- A failed connect stays on that screen: "That share didn't open. Check the name and password."
- The mount is a generated systemd `.mount` plus `.automount` under `/var/lib/couchbox/mounts/`, `Where=/srv/shares/games`, `_netdev`, `x-systemd.automount`, `x-systemd.mount-timeout=10s`. The helper installs those files in `/run` as `srv-shares-games.mount` and `srv-shares-games.automount`, because systemd refuses a unit whose name does not match `Where=`. The root filesystem is read-only, so the unit is not written under `/etc`. A sleeping NAS must not stall boot or the UI.
- Mount options for SMB: `vers=3.0`, `soft`, `retrans=1`, `noserverino`, and read-only file modes. The image kernel's CIFS client rejects the old SMB1 `timeo` option, so it is not set. `soft` matters: a hung NAS returns an error, and the UI shows §15, instead of freezing the TV.
- `x-systemd.idle-timeout=120s` lets the mount drop after play. An open ROM or an in-progress copy keeps it up. Boot does not wait on the automount.

### Credentials

The password is written by a small root helper, the same shape as `couchbox-update`: user `couch` cannot edit unit files itself.

- File: `/var/lib/couchbox/secrets/shares/<id>.cred`, mode `0600`, owner root. The mount unit points at it with `Credentials=`. The password is not in the unit, not in SQLite, and not in the repo. Settings reads `<id>.cred.status` (mode `0644`), which is only the word `guest` or `user`.
- The Settings page shows "Saved" and **Change**. It does not echo the password back.
- Changing it, or turning on the save backup in §10, requires the PIN. The backup is the only reason this share is ever read-write, and only after the confirmation [design.md](design.md) §12.2 already requires. The scanner never writes to the share.
- ScreenScraper credentials live in `/var/lib/couchbox/secrets/screenscraper`, mode `0600`, owner root: the household's developer id and password, plus an optional user login. The image and the repo contain no ScreenScraper application id. When nothing is saved, the fields say "Optional. Art comes from libretro-thumbnails." Once something is saved, the page shows "Saved" and **Change**, and does not echo the values back.

### Cache

*Default:* a ceiling of **100 GiB**, and never eat the last **8 GiB** free on `/var`. The space actually used is the lower of those two. Both numbers sit on the PIN page. They are not on the grid.

- Files live at `/var/lib/couchbox/games/cache/<system>/<sha1><ext>`.
- On a cache miss, play starts immediately from the share. A background copy writes a `.partial` file and renames it when the hash matches.
- The next launch uses the cache only if that copy finished and the hash matches. A session does not switch paths while it is running.
- Evict the least recently played complete file. Incomplete copies go first. The game that is running is never evicted. The eight most recently played games are last in line.
- Eviction removes the ROM copy only. Art, saves, states, and the database row stay.
- Cart-sized files usually finish during the first session. A disc image may still be copying when the session ends; the next play finishes the copy if it is still short, or uses it if it is done.

---

## 5. Scanner and the database

The scanner is an `IHostedService` in `couchbox-core`. The Blazor screens call it in-process. Scan work does not run on the UI thread. SQLite writes are serialized.

Database: `/var/lib/couchbox/games/library.db`, WAL mode, on the data partition.

```sql
systems(id, name, core, tier, bios_state)          -- bios_state: ok | missing | none
games(id, system_id, title, sort_title, region, year, players, genre,
      rating, favorite, identified_by, art_kind,   -- rdb | header | filename
      bios_needed, updated_at)                      -- art_kind: box | snap | card
roms(id, game_id, role, relative_path, size, stamp, crc32, sha1, serial,
     cache_path, cache_bytes, cache_complete, last_played_at)
-- role: primary | disc | part
play_history(id, profile_id, game_id, started_at, ended_at)
```

`play_history` matches the profile column already sketched in [design.md](design.md) §10. v1 has one profile. Saves record the core version next to the state file (§10), not a second source of truth.

A scan that is interrupted leaves the last good rows in place. The grid never goes blank because a walk failed halfway.

---

## 6. Identification

Order, for each file:

1. A file named by a `.m3u` or a `.cue` in the same folder is a part, not its own game.
2. The parent folder name is matched against the alias table. Matching is case-insensitive, and it ignores punctuation and a trailing " - …" description. `snes`, `Super Nintendo`, and `SNES - Super Nintendo Entertainment System` are the same system.
3. The extension either confirms that system or, with the header, picks one when the folder was ambiguous (`.bin`, `.iso`, `.chd`, `.zip`).
4. A hash or a disc serial is looked up in the bundled libretro `.rdb` for that system (No-Intro for cartridges, Redump for discs). The `.rdb` name is the canonical title used for art.
5. An unknown folder whose hash hits a known system is filed under that system.
6. Anything else is **Unsorted**: a cleaned filename, a generated card, no core, and no error banner. The line on the detail page is "Couchbox doesn't know this system. It is listed under Unsorted."

**Hashes.** Cartridge zips use the CRC32 already stored in the zip central directory, so a scan does not decompress a whole set. A loose cart ROM is CRC32 plus SHA-1, streamed once. A CHD is identified from its header SHA-1 and serial (libchdr). The scan does not read a multi-gigabyte CHD end to end. A `.cue` / `.bin` pair hashes the `.bin` only when the size or the stamp changed.

**Filenames.** The display name strips the path, turns `_` into spaces, and drops trailing tags such as `(USA)`, `(Rev 1)`, `[!]`, and `(Disc 1)`. The disc number is kept for grouping only. The region tag is kept in the database for the preference order.

**Duplicates.** The same title on the same system is one tile. Preference is USA, then World, then Europe, then Japan, then anything else. There is no region picker.

**Multi-disc.** An existing `.m3u` is the game, and its members are hidden. Separate files whose names say Disc 1 / Disc 2 / CD1 are grouped, and the scanner writes one `.m3u` under `/var/lib/couchbox/games/playlists/` that points at them. RetroArch is given that playlist.

**Zip.** One ROM inside a zip is one game, launched from the zip when the core can read it. A zip of a cue/bin set is one game and is expanded into the cache on first play, not during the scan. A zip with many cartridge ROMs becomes many games. A zip of disc images is not unpacked during the scan.

**Change token.** The row stores size plus a short stamp (the zip CRC, or the first 64 KiB hash for everything else). SMB timestamps on a NAS are a weak signal, so mtime alone never decides that a file is unchanged.

---

## 7. Art

Lookup key is the canonical `.rdb` name. The thumbnail repository name for each system is in the same TOML as the core (`Nintendo - Super Nintendo Entertainment System`, and so on).

1. A file already under `/var/lib/couchbox/games/art/`.
2. libretro-thumbnails `Named_Boxarts` for that name. No account.
3. `Named_Snaps` if there is no box, shown in the same frame.
4. ScreenScraper, only when this household has saved its own developer credentials (§18): box art, one snap, and the text fields (year, players, genre, rating). The optional user login is sent when one was entered. No manuals and no videos. With no developer credentials, this step is skipped.
5. A generated title card.

Fetching is a background queue, two downloads at a time. Play does not wait on it. A miss is not an error on screen.

The title card is a layout, not a downloaded image: the system name and the game title on a flat color. TV uses a dark card, a 28 px sans, and a gold focus ring, with the Games green (`#3dbe8c`) as the system bar. LCARS uses a black card, amber (`#ff9900`) and blue (`#99ccff`) bars, and the pill radius the theme already sets. Lite mode paints the same card with no shadow and no motion. The word "missing" is not on the card.

---

## 8. Systems and cores

The table is the seed for `config/games/systems.toml`. The UI never shows a core name. A household that wants a different core edits the TOML. The TV does not grow a picker.

Video, for every row: **Vulkan** when render mode is `full` (ANV on the IT15's `i915` or `xe` driver), **GL** if that launch fails once, then the friendly sentence in §15. AMD uses the same cores through `amdgpu`. Internal resolution is **2× for PS1 and PSP**, and **1× everywhere else**. Aspect is the core's. Integer scale is off, so a 4:3 game fills the TV height instead of sitting in a postage stamp. Shaders, rewind, overlays, cheats, netplay, and achievements are off.

| System | Folder names (examples) | Files | Default core | BIOS | On the IT15 iGPU |
|---|---|---|---|---|---|
| NES | `nes`, `famicom`, `Nintendo Entertainment System` | nes, unf | Mesen | none | Full speed. |
| SNES | `snes`, `Super Nintendo`, `SNES - Super Nintendo Entertainment System` | sfc, smc | Snes9x | none | Full speed. |
| Game Boy / Color | `gb`, `gbc`, `Game Boy Color` | gb, gbc | Gambatte | none | Full speed. |
| Game Boy Advance | `gba`, `Game Boy Advance` | gba | mGBA | optional `gba_bios.bin` | Full speed. |
| Nintendo 64 | `n64`, `Nintendo 64` | n64, z64, v64 | Mupen64Plus-Next, GLideN64 | none | 1×, Vulkan. GLideN64 is the default because ParaLLEl has been unreliable on Arc. Most games are full speed. |
| Nintendo DS | `nds`, `Nintendo DS` | nds | melonDS | `bios7.bin`, `bios9.bin`, `firmware.bin` recommended | Full speed for most games. |
| GameCube | `gc`, `gamecube`, `Nintendo GameCube` | iso, gcm, rvz | Dolphin | none required | 1×, Vulkan. Many games are full speed. |
| Wii | `wii`, `Nintendo Wii` | iso, wbfs, rvz | Dolphin | none required | Mixed. Badge: May run slowly. |
| Master System, Game Gear, SG-1000 | `sms`, `gamegear`, `sg-1000` | sms, gg, sg | Genesis Plus GX | none | Full speed. |
| Genesis / Mega Drive | `genesis`, `megadrive`, `Sega Genesis` | md, gen, smd | Genesis Plus GX | none | Full speed. |
| Sega CD | `segacd`, `Mega-CD` | chd, cue | Genesis Plus GX | `bios_CD_U.bin` / `_E` / `_J` | Full speed once the BIOS is present. |
| 32X | `32x`, `Sega 32X` | 32x | PicoDrive | none | Full speed. |
| Saturn | `saturn`, `Sega Saturn` | chd, cue | Beetle Saturn | `saturn_bios.bin` | 1×. Many 2D games are fine. Some 3D games struggle. |
| Dreamcast | `dreamcast`, `dc` | chd, gdi, cdi | Flycast | optional (`dc_boot.bin`); HLE is the default | 1×, Vulkan. Most games are full speed. |
| PlayStation | `psx`, `ps1`, `playstation` | chd, cue, pbp, m3u | SwanStation | `scph5501.bin` (and the J/E images) | 2× is comfortable on the Arc 140T. |
| PlayStation 2 | `ps2`, `playstation 2` | iso, chd | PCSX2 | a PS2 BIOS for that region | Badge: May run slowly. Lighter games only. |
| PSP | `psp` | iso, cso, pbp | PPSSPP | none required | 2× for most games. |
| PC Engine | `pce`, `tg16`, `TurboGrafx-16` | pce | Beetle PCE Fast | none | Full speed. |
| PC Engine CD | `pcecd`, `tgcd` | chd, cue | Beetle PCE | `syscard3.pce` | Full speed once the BIOS is present. |
| Neo Geo | `neogeo`, `Neo Geo` | zip | FinalBurn Neo | `neogeo.zip` beside the games | Full speed. |
| Arcade | `arcade`, `fbneo`, `cps1`, `cps2`, `cps3` | zip | FinalBurn Neo | the FBNeo set, including its BIOS zips | Full speed for that set. |
| MAME | a folder actually named `mame` | zip | MAME (current, pinned) | that MAME set | Separate from Arcade. Sets are not converted. |
| Atari 2600 | `atari2600`, `a2600` | a26 | Stella | none | Full speed. |
| DOS | `dos`, `pc` | zip, conf | DOSBox-Pure | none | Fine for the games people put in a zip. |

The same TOML also lists the smaller systems, one core each, no extra TV copy: Famicom Disk System (Mesen, `disksys.rom`), Virtual Boy (Beetle VB), WonderSwan (Beetle Cygne), Neo Geo Pocket (Beetle NeoPop), Atari 7800 (ProSystem), Atari Lynx (Handy, `lynxboot.img`), ColecoVision (Gearcoleco, `coleco.rom`), Intellivision (FreeIntv, the two exec ROMs), Vectrex (vecx), C64 (VICE), Amiga (PUAE, Kickstart), MSX (blueMSX, the system ROMs).

**3DS** is recognized (`3ds`, `n3ds`, files `.3ds` and `.cia`) and listed, with the badge "Not playable on this box yet." No core is pinned until a build we can actually pin runs on the IT15. The folder is not an error and not a silent drop.

A folder that matches nothing, including PS3, Wii U, Switch, and Xbox, is Unsorted.

Cores are pinned by version and checksum in `config/cores.lock`, the same way the image pins everything else. The exact build is chosen on the IT15 in M4c. This doc names the core, not the tarball.

---

## 9. BIOS

- Each system that needs a BIOS lists the file name and the checksum in `config/games/bios.toml`, taken from libretro's system docs. The checksum is what decides a match. A same-named file with the wrong checksum is ignored.
- The scanner looks for a folder named `BIOS`, `bios`, or `Bios` at the root of the share, and it looks next to the games for `neogeo.zip`.
- Matches are copied to `/var/lib/couchbox/bios`, which is RetroArch's system directory. The share stays the place the household drops files. The box keeps the copy so play still works when the shelf is offline.
- A game whose BIOS is missing stays in the grid. The tile and the detail page say **Needs a BIOS**. Play is not offered. The sentence is "Add the BIOS file to the BIOS folder on the game shelf, then come back."
- Couchbox does not download a BIOS, does not link to a BIOS site, and does not ship one in the image.

The PIN page has a BIOS list: one line per system, "Found" or the file name that is missing. There is no import wizard beyond "put it in the BIOS folder and rescan."

---

## 10. Launch

Play starts RetroArch as user `couch`, fullscreen, in the `cage` session that is already showing the launcher:

```text
retroarch -f -L <core> \
  --config /var/lib/couchbox/games/retroarch/couchbox.cfg \
  --appendconfig /var/lib/couchbox/games/retroarch/systems/<system>.cfg \
  <content>
```

The root is read-only, so both configs are generated onto `/var` at launch. `couchbox.cfg` is the shared file (paths, menu off, Vulkan or GL, audio to the session default, udev joypad autodetect). The system file holds the core, the aspect, and the internal resolution from §8. The content path is the cache file when the copy is complete, and the share path otherwise.

`ForegroundApps` tracks the process the same way it tracks Plex. cage shows the newest window, so RetroArch covers the launcher. When it exits, the launcher is the window underneath.

**Menu.** The menu toggle is unbound. `input_menu_toggle_gamepad_combo` is off. Quick menu, core downloader, and online updater entries are off. A normal session cannot open the RetroArch menu. Guide is not given to RetroArch as a button. `couchbox-input` already treats it as Home.

**Leaving a game.** Guide, the on-screen Home control, or holding B and Start for 2 seconds is the same Home the launcher already uses. `couchbox-input` posts `/api/home`. For a RetroArch foreground process, `couchbox-core` sends `SAVE_STATE` on RetroArch's network command interface (`127.0.0.1` only) and on stdin, then waits until the state file is newer than the one already on disk and its size has settled, up to 8 seconds, before `QUIT`. `quit_press_twice` is off, so one `QUIT` leaves. If the process is still there, `QUIT` is sent once more, then the existing kill (SIGTERM, then SIGKILL after 3 seconds). While RetroArch is in front, the daemon forwards only Home. The Xbox autoconfig does not bind Guide to the RetroArch menu, so that press is Home. Play sends `LOAD_STATE` the same way once the command interface is up, and `savestate_auto_load` is on when a state for this core version already exists. Every other pad button belongs to the game, which reads the same evdev device. RetroArch must not grab it exclusively, or the daemon would miss Guide.

**Saves.** SRAM (`.srm`) and states live at `/var/lib/couchbox/games/saves/<profile>/<game>/` and `.../states/<profile>/<game>/<core_version>/`. They survive OS updates. `/var` is the source of truth. A state written by a different core version is kept on disk and not offered.

**Resume.** The detail page has one big **Play** button. When a state exists for this core version, the line under the button is "Picks up where you left off." A quieter **Start from the beginning** appears only in that case. Systems that cannot save state omit both the line and the quieter control, and Play starts the game. *Default:* ask by using that pair of controls. The PIN page can switch the household to "always continue" or "always start fresh," which is the choice already in [design.md](design.md) §11.7.

**Save backup.** *Default:* off, and the share stays read-only. When it is turned on (PIN, plus the read-write confirmation), the sync job copies saves and states one way, after a session, to a `saves/` folder at the root of the ROMs share. That folder is a backup. The box copy wins. The box does not read saves a PC wrote on the share, and it does not merge. Decided Nov 29, 2026 (§18).

**Lite mode.** Cartridge systems still launch, with GL. N64, disc systems, arcade, and DOS show "This box has no graphics chip for that system." The IT15 does not take this path.

---

## 11. Controllers

RetroArch's udev driver, with `input_autodetect_enable` on. The image ships the upstream autoconfig profiles for the Xbox 360 pad, the Xbox One pad, and the Xbox Series pad. Player 1 is the first pad connected. A second Xbox pad is player 2. There is no remap screen in Games. Pairing stays on Settings → Controllers, which [design.md](design.md) §6.4 already describes.

The Games screens speak pad buttons only:

| Action | Pad | CEC remote, once that source exists |
|---|---|---|
| Move | D-pad or left stick | Arrows |
| Play / activate | A | OK |
| Back | B | Back |
| Favorite | Y, on a game tile or the detail page | — |
| Home | Guide, or hold B+Start for 2 seconds | Home |

Hold B+Start still delivers Start to the game. RetroArch reads the pad on its own file, and the launcher cannot swallow those presses without taking the whole pad. The hold still saves and returns home.

Y is `BTN_NORTH`. The current map sends Y and Start both as Menu, and the shell ignores Menu. Games adds a Favorite action on Y only. Start stays unused on these screens so it does not also toggle the favorite. X stays unmapped. CEC arrives as the same `NavAction` values the pad already sends. Games does not wait on the adapter. The IT15's own HDMI port is not a CEC source; the adapter is the one in [design.md](design.md) §4.

---

## 12. The screens

Both themes are the same DOM and the same focus order. TV is the dark launcher already shipping: background `#0c0e13`, cream type at 28 px, gold focus `#f0b429`, 28 px corners, Games accent `#3dbe8c`. LCARS is the black theme already shipping: amber focus `#ff9900`, peach type `#ffcc99`, blue muted `#99ccff`, pill corners, and the amber elbow bar. Lite mode removes the focus scale and the shadows. It does not remove the ring.

Empty rows are omitted. Recently played is hidden until something has been played. Favorites is hidden until something is marked. The system filter lists All, then each system that has a visible game, then Unsorted if it is non-empty.

Search is a field at the top. A opens the on-screen keyboard (QWERTY, plus space, delete, and Done). The pad drives it. Done applies the filter to the current system chip. B on that keyboard is delete. Guide still goes Home.

### Grid, TV theme

```text
┌──────────────────────────────────────────────────────────┐
│ Games                                      shelf online  │
│ ┌──────────────────────┐                                 │
│ │ Search               │   (All)  SNES  PS1  Genesis     │
│ └──────────────────────┘                                 │
│ Recently played                                          │
│ ┌────────┐ ┌────────┐ ┌────────┐                         │
│ │  art   │ │  art   │ │  card  │      gold ring on focus │
│ │ title  │ │ title  │ │ title  │                         │
│ └────────┘ └────────┘ └────────┘                         │
│ Favorites                                                │
│ ┌────────┐ ┌────────┐                                    │
│ │  art   │ │  art   │                                    │
│ └────────┘ └────────┘                                    │
│                                                          │
│ ┌────────┐ ┌────────┐ ┌────────┐ ┌────────┐ ┌────────┐   │
│ │  art   │ │  art   │ │  art   │ │ BIOS   │ │  card  │   │
│ └────────┘ └────────┘ └────────┘ └────────┘ └────────┘   │
│ A play     B back     Y favorite     Guide home          │
└──────────────────────────────────────────────────────────┘
```

### Grid, LCARS theme

```text
▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓
▓ GAMES ▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓ SHELF ONLINE ▓▓▓▓▓▓
▓                                                        ▓
▓  ( search.................... )   (all)(snes)(ps1)     ▓
▓ RECENT ▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓
▓   ╭art╮  ╭art╮  ╭card╮            amber ring, pill     ▓
▓ FAVORITES ▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓
▓   ╭art╮  ╭art╮                                          ▓
▓ ▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓
▓   ╭art╮ ╭art╮ ╭art╮ ╭bios╮ ╭card╮                       ▓
▓ A PLAY   B BACK   Y FAVORITE   GUIDE HOME               ▓
▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓
```

### Detail

One big Play button. Badges sit under the title: Needs a BIOS, May run slowly, On this box. A game with no art uses the title card in the art slot. Favorite is Y, and a small mark on the art, not a second big button.

TV:

```text
┌──────────────────────────────────────────────────────────┐
│ Chrono Trigger                                           │
│ ┌──────────────┐   SNES · 1995 · 1 player                │
│ │              │   On this box                           │
│ │   box art    │                                         │
│ │              │   ┌─────────────────────────────────┐   │
│ └──────────────┘   │              Play               │   │
│                    └─────────────────────────────────┘   │
│                    Picks up where you left off.          │
│                    Start from the beginning              │
│ B back            Y favorite            Guide home       │
└──────────────────────────────────────────────────────────┘
```

LCARS, same blocks, amber frame and an amber Play pill:

```text
▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓
▓ CHRONO TRIGGER ▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓
▓  ╭──────────╮   SNES · 1995 · 1 PLAYER                 ▓
▓  │          │   ON THIS BOX                            ▓
▓  │   art    │                                          ▓
▓  │          │   ( PLAY ............................. ) ▓
▓  ╰──────────╯   Picks up where you left off.           ▓
▓                 ( start from the beginning )           ▓
▓ B BACK          Y FAVORITE          GUIDE HOME         ▓
▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓▓
```

Play is the wide amber pill with black type. The year line uses the blue muted color. "Start from the beginning" is a text pill, not a second primary.

Back from the detail page returns to the same tile on the grid. Home, including Home while a game is running, returns to the four tiles.

---

## 13. Parental filter

*Default:* off. The grid shows everything the share contains.

Behind the PIN, two controls:

- **Hide mature games.** Hides a game whose known rating is M or AO. A game with no rating stays visible. Ratings come from the `.rdb` when it has one, and from ScreenScraper when developer credentials are saved. With neither, this switch has nothing to hide, and the page says so.
- **Hide these systems.** A list of the systems that are actually in the library.

Hidden games leave the grid, search, Recently played, and Favorites. **Show hidden games** asks for the same PIN and reveals them until Games is left or the box sits idle for 15 minutes. Decided Nov 29, 2026 (§18).

---

## 14. Scanning a large shelf

The first scan is a walk, then identify. The grid fills as rows are committed. The line is "Reading the shelf." There is no fake percentage before the walk knows the count. After the walk, the line is "Identifying · 400 of 1,240."

- Unchanged files (size + stamp from §6) are not hashed again.
- CHD and ISO identification reads headers, not the whole disc.
- Zip CRC comes from the central directory.
- The scan yields the UI thread. A library of several thousand cartridge zips should settle in a few minutes on the IT15's NVMe once the NAS is answering. Disc shelves are bounded by the header reads and the directory listing, not by reading every byte.
- **Watching.** inotify does not see creates on a CIFS mount, so the share is polled: on open of Games, every 2 minutes while Games is on screen, and every 30 minutes otherwise. A transition of the automount to "mounted" schedules a poll too. The local cache directory does use inotify, so a finished copy updates the "On this box" badge without a poll.
- A poll is the cheap walk. It only hashes files whose stamp changed.
- Removing a file from the share hides the game. The row, the art, and the saves stay. If the file is still gone after 30 days and there is no cache copy, the row is dropped. Saves are not dropped.

Settings → Games has one **Rescan** button for the case where a poll is not soon enough. The grid does not have one.

---

## 15. When the shelf is down

The automount's 10 second timeout and the soft SMB mount are what keep a sleeping UNAS from hanging the box.

| What happened | What the person sees |
|---|---|
| Share not mounted, and at least one game is cached | "The game shelf is offline. Showing the games stored on this box." The grid is the cached subset. Play uses the cache. |
| Share dropped during a session | RetroArch gets a read error. Home returns to the launcher, which shows the same sentence. A finished cache copy is used next time. |
| Cached file's hash does not match | The copy is deleted. If the share is up, play streams again and the copy restarts. If it is down: "This copy on the box was damaged. It will be copied again when the shelf is back." |
| Game was never cached, share is down | It is not in the offline grid. Opening it from search shows "This one isn't stored on the box, and the shelf isn't answering." |
| BIOS missing | "Add the BIOS file to the BIOS folder on the game shelf, then come back." Play is not offered. |
| Unsorted | "Couchbox doesn't know this system. It is listed under Unsorted." Play is not offered. |
| Core exits immediately | "That game didn't start." No log on the TV. The journal keeps the core's last lines. |
| Lite mode, heavy system | "This box has no graphics chip for that system." |

A **Try again** action on the banner pokes the automount. None of these paths show a stack trace, a core name, or a RetroArch dialog.

---

## 16. Legal

Couchbox ships no ROMs and no BIOS files. The image does not contain Mark's library, a sample commercial game, or a BIOS dump.

Identification data is libretro's compiled `.rdb` files from a pinned libretro-database commit, which is the form [design.md](design.md) §11.2 already calls for. We do not redistribute No-Intro's or Redump's own DAT packs. If a pinned commit's license excludes a file, that file is left out and those games fall back to the filename. Tests use tiny synthetic headers, never a commercial ROM.

Box art is downloaded at runtime from libretro-thumbnails, or from ScreenScraper with developer credentials the household typed in, and cached on `/var`. No ScreenScraper application id is baked into the root slots. Generated title cards are drawn by the launcher.

---

## 17. Milestones

Games can start once the Blazor shell is the launcher. It does not wait on the Plex milestones. It also does not land on `cursor/m1-generic-image-790e`, `cursor/m2-updates-790e`, `cursor/m3a-launcher-shell-790e`, or `docs/store-design`.

| Slice | Done when |
|---|---|
| **M4a Scanner and database** | A fixture tree (aliases, a zip with a stored CRC, a `.cue` plus `.bin`, a CHD header, a multi-disc set, an unknown folder) produces the rows in §5. Unsorted has no error path. No TV UI. |
| **M4b Grid** | The Games placeholder is the grid in §12, in TV and LCARS, including lite mode. Search, the system filter, Recently played, Favorites, and the detail page work with the pad. Play is drawn and does not launch anything yet. |
| **M4c Launch and cores** | Play starts RetroArch under cage from the share. The generated config, the hidden menu, Guide / hold-B+Start with a save state, BIOS badges, and the Xbox autoconfig all work. Resume uses the one Play button in §10. |
| **M4d Art** | libretro-thumbnails fill the grid in the background. A miss is the generated title card, in both themes. |
| **M4e Cache and offline** | The LRU copy lands on `/var`. Pulling the network makes the banner and the cached grid in §15 appear, and a cached game still plays. |
| **M4f ScreenScraper** | Behind the PIN, the household can enter its own developer credentials and an optional user login. Empty fields say this is optional and that art comes from libretro-thumbnails. Nothing is baked into the image. With credentials saved, richer art and the text fields fill in. With none, the grid looks exactly like M4d. |

No slice in this document is a release.

---

## 18. Questions resolved Nov 29, 2026

Mark answered all three. None are still open.

1. **Unrated games when "Hide mature games" is on.** Resolved Nov 29, 2026. Unrated games stay visible. Only a game with a known M or AO rating is hidden (§13).
2. **ScreenScraper application id.** Resolved Nov 29, 2026. The image has no baked-in ScreenScraper app id. Each household enters its own developer credentials, and an optional user login, in Settings behind the PIN. Both are stored in `/var/lib/couchbox/secrets/`. When none is entered, the ScreenScraper fields say it is optional and that libretro-thumbnails is used (§7, M4f).
3. **Saves on the share.** Resolved Nov 29, 2026. Saves live on the box (`/var`) and that copy is the source of truth. An optional setting, off by default, syncs them one way to a `saves/` folder on the ROMs share as a backup. The box copy wins. The box does not pull saves a PC wrote on the share (§10).

---

## 19. Repo layout (planned)

```text
docs/games.md                          ← this file
config/games/systems.toml              ← aliases, extensions, core, art repo, tier
config/games/bios.toml                 ← file name and checksum, no BIOS data
config/cores.lock                      ← pinned cores, added when M4c chooses builds
src/Couchbox.Games/                    ← scanner, rdb reader, cache, art
```

The Games screens live in `Couchbox.Launcher`, themed the same way as the tiles. The root helper that writes the mount unit and the credential file lives next to `couchbox-update`. RetroArch configs are generated under `/var/lib/couchbox/games/retroarch/` and are not part of the read-only root.
