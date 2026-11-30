# Couchbox Store design

| | |
|---|---|
| **Status** | Draft v0.2. Design only. No code in this change. |
| **Date** | Nov 29, 2026 |
| **Owner** | Mark R. Lalich ([@007darkmatter5](https://github.com/007darkmatter5)) |
| **Related** | [design.md](design.md) §5–§7.1 (launcher, cage, tile registry), §10 (PIN), §11 (Games library), §12.3 (A/B root slots + `/var` data), §14 (updates), §16 (milestones) |
| **Decision already made** | Mark curates the catalog himself. The shipped catalog starts **empty** and contains only titles he adds. Installed titles sit on an **Apps** row, and favorites can be pinned to the main tile row (the pin is stored on `/var`). The default age cap **hides 13+** until it is raised in Settings, behind the PIN. A later PIN-gated **Browse Flathub** mode is a milestone after the curated catalog is solid. The Store offers only titles the hardware can handle. |

This document lives on its own branch so it does not touch the in-flight M2 or M3 work. It complements `design.md`; it does not replace it. One follow-up, after Mark accepts this, is a short patch to `design.md` §2 (the v1 non-goal that names an app store) and §16 (a new milestone).

---

## 1. Summary

Add a **Store** tile to the Blazor launcher. The person on the couch browses the catalog Mark curates, installs the titles they want with a remote or a controller, and launches them full screen. Linux is never visible. Installs land on the `/var` data partition, so they survive the A/B OS updates in [design.md](design.md) §14. The list is a versioned file in this repo, shipped with the image and refreshable without a full reflash.

The shipped catalog starts empty. It contains only titles Mark adds, by a pull request to `config/store/catalog.yaml` (§12). Adding a title is a catalog edit, not a new architecture. The appendix is a list of ideas, not a selection.

---

## 2. Goals and non-goals

### Goals

1. A Store tile that works on a 10-foot screen with the same navigation as the rest of the launcher (§6, §7.1): move, select, back, and Home.
2. A family-safe catalog that Mark curates himself. The shipped file starts empty. Every entry is one he adds and checks in. Expanding the list is a pull request.
3. Apps and games install as **Flatpaks from Flathub**, system-wide, onto `/var`, so they outlive an OS slot swap or a rollback.
4. The box measures itself (GPU class, RAM, free disk, CPU) and **shows, hides, or marks "May run slowly"** each title.
5. Install, update, and remove use a **progress bar and a short status line**. No logs on the TV (same rule as the new OS-update screen).
6. Installing or removing a title requires the Settings PIN (§10). The default age cap hides OARS 13+ titles until it is raised in Settings, behind the PIN.
7. A running Store app is a full-screen Wayland client in the same `cage` session as Plex and RetroArch. **Home / Guide always returns to the launcher.**
8. Hardware-agnostic, with the GEEKOM IT15 (Intel Core Ultra, Arc 140T) as the reference. Other boxes work if they meet an entry's stated minimums.

### Non-goals (for the first Store slices)

- A general-purpose Linux desktop, a file browser, or a terminal.
- Browsing all of Flathub, sideloading a `.flatpak`, or adding a third-party remote. A PIN-gated "Browse Flathub" mode is a later milestone (M12f), after the curated catalog is solid. It is not part of M12a–M12e.
- Replacing the Plex tile or the RetroArch Games library. Those stay first-class. Store titles do not appear as ROMs in Games.
- Shipping Steam, a full GPU driver store, or Windows games on the box. Streaming a house PC is not a built-in tile. If a streaming client belongs in the Store, Mark adds it to the catalog.
- Preinstalling Store apps into the 6 GiB OS slot. The slot stays small; apps download to `/var` when chosen. The catalog file itself is only a list, and it ships empty.
- Bundling titles that need separately purchased game files (for example OpenRCT2, which exists on Flathub but needs the original RCT2 data).
- Changing the M2 update machinery or the in-flight M3 slices (M3d CEC, M3e cutover). The Store is a later milestone and must not land on those branches.
- Shipping any pre-chosen set of games or apps. The appendix is not the catalog.

---

## 3. How this fits the current architecture

- **Launcher.** §7 already says tiles come from a provider registry. Store is a new tile in that registry, next to Plex, Games, Status, and Settings. It uses the same spatial-navigation module, the same themes (TV and LCARS, §7.1), and the same input host. A favorite the household pins is another tile in that same row. The pin list is data on `/var`, not part of the read-only image.
- **Session.** `cage` still hosts the kiosk. couchbox-core launches a Store app the same way it launches Plex HTPC or RetroArch: a full-screen Wayland client as user `couch`. `couchbox-input` already owns global Home: close the foreground app (SIGTERM, then SIGKILL after 3 s) and reveal the launcher.
- **Disk.** Implemented layout ([design.md](design.md) §12.3, M2): two read-only GPT **root** slots (6 GiB each) plus a `var` data partition that fills the rest of the disk. Flatpak's system directory is `/var/lib/flatpak` by default, which is already on that data partition. Settings, the catalog cache, icons, install state, and the pin list live under `/var/lib/couchbox/store/`. An OS update or a rollback does not uninstall apps and does not clear pins. A factory reset that wipes `var` does both.
- **Updates.** OS updates stay on `systemd-sysupdate` and `couchbox-update` ([design.md](design.md) §14). Store app updates are a separate job that talks to Flathub, not to GitHub Releases.
- **PIN and profiles.** The existing Settings PIN gates install and remove, and it gates raising the age cap. The `profiles.max_game_rating` column already designed in §10 is reused as the Store age cap, including in v1's single implicit adult profile. The default cap hides 13+.
- **Image size.** The OS image gains Flatpak, its portals, and a Flathub remote definition in `mkosi.extra`. It does not gain the games themselves. The catalog file baked into the image starts with no entries.

---

## 4. Packaging

**Recommendation: Flatpak, system-wide, from Flathub, installed into `/var/lib/flatpak`.**

That is the default system install path, so no special mount is required once `/var` is the data partition. Runtimes, locales, and GL/FFmpeg extensions land there too. The read-only root only needs the Flatpak stack itself.

### Alternatives considered

| Option | Why not, for Couchbox |
|---|---|
| Debian packages on the OS slot | The root is immutable. A package cannot be installed there without breaking A/B and verity-later. |
| Debian packages unpacked onto `/var` | Possible but messy: no sandbox, no shared runtime, painful upgrades, easy to leave a box half-updated. |
| AppImage | No central repo, weak sandbox, awkward GPU/runtime updates, not a 10-foot install flow. |
| Snap | Confinement exists, but the store and classic confinement are Ubuntu-centric and a poor fit on a minimal Debian appliance. |
| Containers (Podman, Distrobox) | Too much Linux in the story, and a worse input and GPU path for a TV. |

Flatpak is also the path already considered for Plex HTPC (§8.1). The Store should not depend on Plex's package, but the same runtime and portal stack can serve both if HTPC stays a Flatpak.

### Immutable root

The image must include `flatpak`, `ostree`, `bubblewrap`, `xdg-dbus-proxy`, `xdg-desktop-portal`, a portal backend that works under `cage` (wlroots or GTK, decided in the first plumbing slice), FUSE, and CA certificates. `mkosi.extra` ships a system Flathub remote (GPG key included). No Store apps are preinstalled. User `couch` does not get a raw `flatpak` sudo path. A small root helper, `couchbox-flatpak`, mirrors `couchbox-update`: `couch` may only invoke allowlisted verbs (`install`, `uninstall`, `update`, `list`, `info`, `repair`) for a catalog id. The helper refuses any ref that is not in the current catalog. The later Browse Flathub milestone (M12f) is the one exception, and only from that PIN-gated mode.

Writable paths the stack needs (`/var/lib/flatpak`, `/var/tmp`, `/var/cache`) already sit on the data partition. `/home` is a symlink to `/var/home` ([design.md](design.md) §12.3), so per-app sandbox data under `~/.var/app` survives an OS update.

### Disk space

Before an install starts, the helper asks Flatpak for the download and installed size (dry-run / `flatpak install --no-deploy` size, plus catalog `disk_mb` as a fallback). The UI shows that size on the detail page. Install is refused, with a plain sentence, if `/var` would drop below a **reserve** (default 4 GiB or 10 % of the data partition, whichever is larger). That reserve is for PMS metadata, logs, saves, and Couchbox itself. Uninstall deletes the app; unused runtimes are pruned only when no remaining app needs them.

### Offline

- The bundled catalog, cached art, and already-installed apps work with no network. An empty catalog is a valid offline state.
- Install, update, and catalog refresh need the internet. The Install button becomes "Connect this box to the internet to install."
- Uninstall works offline.
- A dropped connection mid-install leaves a failed job, not a half-visible tile. The next attempt resumes the ostree pull where it can. The sentence on screen is "The download was interrupted. Try again." — never an ostree error.

---

## 5. Catalog

The catalog is the product. The Store does not query Flathub's full app stream for the TV UI. Mark decides every curated entry. The file that ships has an empty `entries` list.

### Format and location

- **Source of truth:** versioned YAML at `config/store/catalog.yaml`, plus a JSON Schema at `config/store/catalog.schema.json`. Mark edits the YAML when he adds a title (§12). CI validates it and fails the build if an entry is missing an id, a required field is empty, or the schema version is unknown. An empty `entries` list is valid, and it is what ships.
- **Shipped copy:** baked into the OS image at `/usr/share/couchbox/store/catalog.yaml`. That copy starts empty.
- **Active copy:** `/var/lib/couchbox/store/catalog.yaml`. On boot, if this file is missing or has an older `catalog_version` than the shipped copy, the shipped copy is installed. A successful refresh writes a newer file here.
- **Refresh, without an OS update:** a job (Settings → Store → "Check for new apps", and a quiet weekly check when idle) fetches the catalog from this GitHub repo (a pinned path on a published branch, or a `catalog` asset on a GitHub Release). The file is schema-validated before it replaces the active copy. Signing the catalog (alongside `SHA256SUMS` in M8) is a follow-up; until then the fetch uses HTTPS and schema checks only.
- **`schema_version`:** integer. A box running an older Store silently ignores unknown fields and ignores entries that require a newer schema, so a catalog can grow without bricking an un-updated box.

Art is cached under `/var/lib/couchbox/store/art/<id>/` from the URLs in the catalog (usually Flathub icons and screenshots). The TV never depends on a live Flathub image request. With no entries, there is nothing to cache.

If `entries` is empty, the Store shows one line: the catalog has no titles yet. The Apps row is hidden until something is installed.

### Entry fields

The block below is the shape of one entry. It is an example of the fields, not a title in the catalog. The shipped file is the empty document in §12 until Mark adds an entry of this shape.

```yaml
schema_version: 1
catalog_version: 1          # bumped on every published catalog edit
updated: 2026-11-29

entries:
  - id: net.supertuxkart.SuperTuxKart   # Flathub / Flatpak application id
    name: SuperTuxKart
    category: game                      # game | app
    short: A 3D kart racer made for a couch and a controller.
    art:
      icon: https://dl.flathub.org/repo/appstream/x86_64/icons/128x128/net.supertuxkart.SuperTuxKart.png
      banner: null                      # optional 16:9 still
    age:
      oars: "13+"                       # copied from Flathub OARS at review time
      oars_adaptive: false              # true if Flathub marks the rating Adaptive
    controller: yes                     # yes | partial | pointer
    requires:
      gpu_class: igpu-basic             # minimum (see §6)
      gpu_class_recommended: igpu-modern
      ram_mb: 4096
      ram_mb_recommended: 8192
      disk_mb: 2500                     # installed size, conservative
      cpu_cores: 2
      features: [opengl3]               # opengl3, vulkan, vaapi
    launch:
      fullscreen: true
      wayland: true
      args: []
      env: {}
      input: gamepad                    # gamepad | pointer-ok | pointer-preferred
    source: flathub
    license: GPL-3.0-or-later
    proprietary: false                  # true for an official but closed client
    verified: 2026-11-29                # last time flathub.org/apps/<id> was checked
```

`category` is only `game` or `app` in schema 1. Sub-tags (racing, kids, media) can be added later without a schema bump if they are optional.

---

## 6. Hardware capability

A probe runs at boot and after a display / GPU change, and writes `/var/lib/couchbox/capability.json`. It is a classification, not a benchmark.

| Signal | How it is measured |
|---|---|
| GPU class | DRM render node + driver + GL/Vulkan. `software` (llvmpipe or no GPU), `igpu-basic` (older iGPU, GL 3 but no solid Vulkan/Arc-class parts), `igpu-modern` (Intel Arc or a recent Intel/AMD iGPU with Vulkan and VA-API; the IT15 is this), `dgpu` (discrete). |
| RAM | Total memory. |
| Disk | Free space on `/var`, minus the reserve in §4. |
| CPU | Core count and a coarse family (x86_64 baseline). No model allowlists. |
| Features | Presence of OpenGL 3, Vulkan, and VA-API (needed for hardware decode in media and streaming apps). |

The reference box, the GEEKOM IT15, is `igpu-modern`,  typical 32 GB class RAM, and a large `/var`. A title whose minimums are at or below that class shows as runnable. The same rules have to work on a smaller Intel NUC or an AMD box without writing those names into the catalog.

### Show, hide, or warn

| Box vs entry | What the Store does |
|---|---|
| Below the minimum (`gpu_class`, RAM, CPU, or a required feature) | Hidden by default. Settings → Store can show them, behind the PIN, marked **"This box may not run this."** Install still asks for a second confirm. |
| Meets the minimum, misses the recommended GPU or RAM | Shown with a quiet badge: **"May run slowly."** Install is allowed. |
| Meets recommended | Shown normally. |
| Not enough free disk | Shown, but Install is disabled: **"Needs 3 GB free on this box."** |
| Offline | Shown; Install disabled as in §4. |
| OARS 13+ or higher, and the age cap has not been raised | Hidden, on the Store and on the home screen (§8). This is the default. |

VA-API is a *feature* for media and streaming apps, not a hard hide for a title that does not decode video. A box without VA-API can still install a media app; the detail page says playback may fall back to software.

---

## 7. Install, launch, and where titles live

### Flow

1. Open the Store tile. Browse rows, or open a title. If the catalog is empty, the screen says so and there is nothing to browse.
2. The detail page shows art, the short description, the age badge, controller support, size, and the hardware note.
3. **Install** asks for the Settings PIN, then opens a full-screen progress view: title, a single bar, a short phase ("Downloading…", "Installing…"), and **Cancel**. No log, no command, no percent-of-percent.
4. On success the bar fills and the buttons become **Open** and **Back to Store**. The title appears on the home **Apps** row, below the main tiles.
5. **Open** on an installed title launches it immediately (no PIN).
6. **Remove** asks for the PIN, confirms with "Remove this title from this box?", then a short progress bar. Removing a pinned title also clears its pin.
7. **Update** of a single title, from the detail page, uses the same progress view as Install.
8. **Pin** on an installed title places it on the main tile row. **Unpin** leaves it on the Apps row only. No PIN.

Progress is a job on couchbox-core (`/api/store/jobs/{id}`): `percent`, `phase`, `state`. The helper parses Flatpak / ostree progress and never forwards raw stderr to the UI. Failures are one sentence ("This title could not be installed. Try again.") plus Try again / Back.

### Home screen placement

Decided. Installed titles appear in an **Apps** row below the main tiles, and the household can pin favorites up onto the main tile row.

- The **Store** tile sits in the main row (registry, default on). Settings can hide or reorder it, like any other tile (§7).
- Installed titles appear in a second home row, **Apps**, below the main tiles, in install order, with a recently-used sort. This is the same idea as the planned "Continue playing" row. The row is hidden when nothing is installed.
- From an installed title, the household can **pin** it onto the main tile row. A pin shows, hides, and reorders like any other tile (§7). Nothing is pinned until someone pins it. The pin list is stored on `/var`, under `/var/lib/couchbox/store/`, and it survives an OS update or a rollback. A factory reset that wipes `var` clears it.
- They also appear under an **Installed** filter in the Store.
- Store games do not go into the RetroArch Games grid. That grid is the ROM library (§11).
- The age cap applies to the Apps row and to pinned tiles. A title the cap hides is not shown in either place (§8).

### Launch

couchbox-core runs `flatpak run <id>` (plus `launch.args` and `launch.env`) as `couch`, as a Wayland client in the current `cage` session, with `launch.fullscreen: true`. The Chromium launcher stays running underneath. Home / Guide, or hold B+Start, takes the path already defined in §6.3: the input host asks core to stop the foreground app and the launcher comes back. A Store app must not be able to swallow that hotkey. If an app grabs input exclusively, the input host still sees the raw evdev device.

`launch.input` is a hint for the detail badge and for default mappings: `gamepad` means a pad is enough; `pointer-preferred` still launches, and the on-screen pointer / mouse path from §7 is available, but the badge says it works better with a pointer.

---

## 8. Parental controls

- **PIN to install or remove.** The same 4-digit Settings PIN, the same lockout, the same on-screen pad (§10). Opening an already-installed title does not ask again. Pin and unpin do not ask.
- **Age filter.** Each entry carries the Flathub OARS label as reviewed (`3+`, `10+`, `13+`, `14+`, …). The default cap **hides 13+ and above**. Those titles stay off the Store, off the Apps row, and off the main tile row until someone raises the cap in Settings. Settings already requires the PIN, so raising the cap is behind the PIN. Titles under 13+ (for example `3+` and `10+`) show at the default. `oars_adaptive: true` is treated as the listed age, with a one-line note on the detail page that online content can change what a child actually sees. A 13+ Adaptive entry stays hidden until the cap is raised.
- **M10 profiles.** When kid/adult profiles arrive, `max_game_rating` applies to the Store as well as the ROM library. Until then, this single household cap is the rule, and its default hides 13+.
- **Browse Flathub (later, M12f).** After the curated catalog is solid, a PIN-gated browse of Flathub is added. It is not in the first slices. The same age cap applies there, including the default that hides 13+. See §13.

---

## 9. Background app updates

Separate from OS A/B updates.

- When idle (nothing playing, no game, no Store install in progress), a timer checks Flathub for updates to **already-installed** apps and their runtimes.
- Default window can match the eventual OS window (03:00–05:00 local, M8). Until overnight OS updates exist, the job may also run after a quiet hour. Settings → Store can switch this to "ask me" or "off".
- No PIN for a background update of a title the household already approved. The next Open just starts the new version.
- No reboot. If a running app needs to quit to update, the job waits until it has exited.
- If the update would break the disk reserve, it is skipped and Status gets a quiet notice.
- The OS image, Plex HTPC, PMS, and RetroArch cores stay pinned to Couchbox releases ([design.md](design.md) §14). The Store job must not update those.

---

## 10. Security and sandboxing

- Only curated catalog ids can be installed in the first slices. The helper will not take a random ref, a local bundle, or a second remote. M12f is the exception: from the PIN-gated Browse Flathub mode, the helper may install a Flathub id that is not in the curated file. It still refuses a local bundle or another remote.
- The only remote in v1 is Flathub, with its GPG key shipped in the image.
- Apps run inside the Flatpak sandbox as `couch`, not as root. Host filesystem access is whatever the Flathub manifest already grants; Couchbox does not add `flatpak override --filesystem=host`. USB and share access go through the portals and the share manager where possible.
- Catalog review includes a glance at the app's permissions (network, devices, home). A title that demands broad host access stays off the list unless Mark documents a living-room reason on the entry (a media app may need media paths).
- A proprietary client is marked `proprietary: true` and called out on the detail page. It is still sandboxed as a Flatpak. Mark adds it the same way as any other entry, or not at all.
- The couchbox-core API for the Store binds to localhost, like the rest of the API.
- Chromium stays locked to the launcher origin. Store apps are not opened inside the kiosk browser.

---

## 11. UI wireframes (10-foot, controller)

Same type size, safe margins, and focus ring as the rest of the launcher. TV and LCARS themes only restyle it. Names in the drawings are layout placeholders. They are not catalog titles.

```text
Home
┌──────────────────────────────────────────────────────────┐
│  Plex   Games   Store  [Pin]  Status   Settings          │  ← main tiles
│                         (focus)                          │
│  APPS                                                    │
│  [ App ]        [ App ]        [ App ]                  │  ← installed only
└──────────────────────────────────────────────────────────┘

Store
┌──────────────────────────────────────────────────────────┐
│  Store                                      Search       │
│  [ All ]  [ Games ]  [ Apps ]  [ Installed ]             │
│                                                          │
│  Games                                                   │
│  ┌──────────┐ ┌──────────┐ ┌──────────┐                  │
│  │ Title    │ │ Title    │ │ Title    │                  │
│  │ 3+       │ │ 10+      │ │ 3+       │                  │
│  │          │ │ Installed│ │          │                  │
│  └──────────┘ └──────────┘ └──────────┘                  │
│                                                          │
│  Apps                                                    │
│  ┌──────────┐ ┌──────────┐                               │
│  │ Title    │ │ Title    │                               │
│  │ 3+       │ │ 10+      │                               │
│  └──────────┘ └──────────┘                               │
└──────────────────────────────────────────────────────────┘

Detail                         Install progress
┌──────────────────────────┐   ┌──────────────────────────┐
│ ← Title             3+   │   │                          │
│ [ art ]                  │   │   Installing             │
│ Short description.       │   │   Title                  │
│ Controller  ·  size      │   │                          │
│ Looks fine on this box   │   │   ████████░░░░  42%      │
│                          │   │   Downloading…           │
│      [ Install ]         │   │      [ Cancel ]          │
└──────────────────────────┘   └──────────────────────────┘
```

`[Pin]` is a favorite the household pinned onto the main row. The Apps row sits below the main tiles and lists installed titles. The pin list is stored on `/var` and survives an OS update. At the default age cap the grids show only titles under 13+.

On an installed title, Install is replaced by **Open**, and **Pin** (or **Unpin**) is beside it. On success the progress view replaces Cancel with **Open** and **Back to Store**. On failure it shows the sentence, **Try again**, and **Back**.

```mermaid
flowchart TD
  Home["Home: main tiles, pinned favorites, Apps row"] -->|Select Store| Browse["Store: rows and filters"]
  Home -->|Select an App or a pin| Launch["Full-screen app in cage"]
  Browse -->|Select a title| Detail["Detail: art, age, size, hardware note"]
  Detail -->|Open if installed| Launch
  Detail -->|Pin or Unpin| Home
  Detail -->|Install or Remove| PIN["PIN pad"]
  PIN -->|OK| Progress["Full-screen progress bar"]
  Progress -->|Done| Detail
  Launch -->|Home or Guide| Home
  Browse -->|Back| Home
  Detail -->|Back| Browse
```

Controls are the same as §6.3 / §7.1: D-pad or left stick moves, A or Enter selects, B or Esc goes back, Guide or F12 or hold B+Start goes Home.

---

## 12. How Mark adds an entry

Mark curates the catalog himself. The shipped `config/store/catalog.yaml` starts **empty**. It contains only titles he adds. The appendix is not copied in. No other list is treated as chosen.

The file that ships:

```yaml
schema_version: 1
catalog_version: 1
updated: 2026-11-29

entries: []
```

### The pull request

Mark adds a title by opening a pull request that edits `config/store/catalog.yaml`:

1. Append one entry, using the fields in §5.
2. Bump `catalog_version`.
3. Set `updated` to the day of the edit.
4. Copy the Flathub application id and the OARS label from the Flathub page on the day of the review, and set `verified` to that day.
5. CI validates the file against `config/store/catalog.schema.json` and fails the build if the entry is incomplete or the schema version is unknown.

After the pull request merges, a box picks the new file up on the next catalog refresh (§5) without a full OS reflash. A newly built image bakes the same file in. One title per pull request is the normal case. A pull request that only fixes a description still bumps `catalog_version`.

### Example entry

This is an example of the YAML a pull request would add. **It is not a selected title.** It is not in the shipped catalog unless Mark later adds it himself.

```yaml
schema_version: 1
catalog_version: 2          # was 1 when entries was empty
updated: 2026-11-29

entries:
  - id: net.supertuxkart.SuperTuxKart   # Flathub / Flatpak application id
    name: SuperTuxKart
    category: game                      # game | app
    short: A 3D kart racer made for a couch and a controller.
    art:
      icon: https://dl.flathub.org/repo/appstream/x86_64/icons/128x128/net.supertuxkart.SuperTuxKart.png
      banner: null                      # optional 16:9 still
    age:
      oars: "13+"                       # copied from Flathub OARS at review time
      oars_adaptive: false              # true if Flathub marks the rating Adaptive
    controller: yes                     # yes | partial | pointer
    requires:
      gpu_class: igpu-basic             # minimum (see §6)
      gpu_class_recommended: igpu-modern
      ram_mb: 4096
      ram_mb_recommended: 8192
      disk_mb: 2500                     # installed size, conservative
      cpu_cores: 2
      features: [opengl3]               # opengl3, vulkan, vaapi
    launch:
      fullscreen: true
      wayland: true
      args: []
      env: {}
      input: gamepad                    # gamepad | pointer-ok | pointer-preferred
    source: flathub
    license: GPL-3.0-or-later
    proprietary: false                  # true for an official but closed client
    verified: 2026-11-29                # last time flathub.org/apps/<id> was checked
```

A `13+` example stays hidden on the box until the age cap is raised (§8). That is a property of the rating, not a reason to treat the example as part of the catalog.

---

## 13. Milestones (Store slices)

These are a new milestone after M3, written so they can be built without touching the M2 or M3 branches. Suggested number: **M12**. Implementation starts only after M3b/M3c are in a good place on the box (the Store needs the Blazor shell, pad input, and themes). CEC (M3d) is not a blocker: the Store uses the same input actions.

M12f waits until the curated catalog is solid. It is not part of the first Store slices.

| Slice | Done when |
|---|---|
| **M12a Design** | This document is reviewed. `config/store/catalog.yaml` and its schema exist, and the shipped catalog is empty. `design.md` §2 and §16 are updated to point here. |
| **M12b Plumbing** | The image has the Flatpak stack and a Flathub remote. The capability probe writes its file. `couchbox-flatpak` can install and remove one catalog id onto `/var` in QEMU. A rollback of the OS slot leaves the app in place. No TV UI yet. |
| **M12c Browse** | A Store tile opens a 10-foot browse and detail UI. An empty catalog shows the empty line. Hardware badges, age badges, the offline copy, and the default age cap (13+ hidden) all work. Install is not wired. |
| **M12d Install and launch** | PIN-gated install / remove / update with a progress bar (no logs). Installed titles show on the Apps row below the main tiles and launch full screen in `cage`. Pinning a favorite puts it on the main tile row, and the pin survives an OS update because it is stored on `/var`. Home / Guide returns to the launcher. Disk reserve is enforced. |
| **M12e Refresh and upkeep** | Catalog refresh without an OS update, so a title Mark adds by pull request shows up without a reflash. Background app updates when idle. Unused runtimes are pruned after a remove. QEMU walkthrough: browse, PIN, install, pin, Home, reboot, app and pin still there, then remove. |
| **M12f Browse Flathub (later)** | After the curated catalog is solid. Settings → Store offers a PIN-gated **Browse Flathub** mode. Results still pass the age cap (13+ hidden until raised) and the hardware checks in §6. Every title from this mode is marked **not curated**. Install still uses the PIN, the helper, the progress bar, and the disk reserve. The helper may accept a Flathub id that is not in the curated file, and it still refuses a local bundle or a second remote. The default Store remains the curated catalog. |

Hands-on VM testing is required before any of these ships, same standing rule as the rest of Couchbox: every new tile, Back/Esc and Home from each screen, and screenshots.

---

## 14. Open questions

All decided Nov 29, 2026. No open questions remain.

- **Catalog.** Mark curates it himself. The shipped catalog starts empty and contains only titles he adds, by a pull request to the catalog YAML (§12). The appendix is not a selection.
- **Home.** Installed titles appear in an Apps row below the main tiles. The household can pin favorites to the main tile row. The pin is stored on `/var` and survives updates (§7, §11).
- **Age cap.** The default hides OARS 13+ titles until it is raised in Settings, behind the PIN (§8).
- **Browse Flathub.** A PIN-gated Browse Flathub mode is a later milestone (M12f), after the curated catalog is solid. It still applies the age cap and the hardware checks, and it marks titles "not curated" (§13).

---

## 15. Suggested repo layout (additions)

```text
config/store/
  catalog.yaml              ← starts empty; Mark adds entries by PR
  catalog.schema.json
docs/store.md               ← this file
src/Couchbox.Store/         ← catalog loader, capability probe, jobs, helper API
```

The helper binary lives with the other root helpers next to `couchbox-update`. The Store tile is a provider in `Couchbox.Ui`, themed like every other page.

---

## 16. Wishlist / future

### Web app links

Requested by Mark on Nov 29, 2026.

In the Store, behind the Settings PIN, the owner can add a custom link. The link has a name, a URL (for example `http://host:7878` for Radarr), and an optional icon. If no icon is set, the box fetches the site's favicon and, if that fails, shows a letter tile. Adding the link installs it as a tile and an app, the same way any other Store item is installed.

Selecting the tile opens that URL full screen in the kiosk. The page runs in its own Chromium app window and profile, separate from the launcher, so a login saved there persists on `/var`. Back and Home return to the launcher. A pad or a remote moves through the page, and a text field brings up the on-screen keyboard.

Each link has its own options:

- **Require the PIN to open.** This defaults to on for admin tools such as Radarr, Sonarr, Lidarr, Prowlarr, and SABnzbd.
- **Pin to the main row.**

These are owner-entered links, not curated catalog entries, so the catalog stays curated by Mark and starts empty.

Open questions:

- Self-signed HTTPS certificates.
- Local-network-only URLs.

---

## Appendix. Candidate ideas (not selected; Mark decides)

These 15 titles are ideas only. They are **not** the catalog, and none of them ship. Mark decides what, if anything, is added, one pull request at a time (§12). Every id below was checked on `https://flathub.org/apps/<id>` on **29 Nov 2026** and loaded successfully. Age labels are the ones Flathub showed that day (OARS). Nothing here is copied into `catalog.yaml` unless Mark adds it.

### Games

| Name | Flathub id | OARS | Why it was noted |
|---|---|---|---|
| SuperTuxKart | `net.supertuxkart.SuperTuxKart` | 13+ | The obvious couch kart racer; excellent pad support. |
| SuperTux | `org.supertuxproject.SuperTux` | 3+ | A well-known all-ages platformer that plays cleanly with a pad. |
| Extreme Tux Racer | `net.sourceforge.ExtremeTuxRacer` | 3+ | A simple downhill racer; easy to pick up on a TV. |
| Neverball | `org.neverball.Neverball` | 3+ | Tilt / stick marble game; includes local Neverputt mini-golf. |
| Frozen Bubble | `org.frozen_bubble.frozen-bubble` | 3+ | A short couch puzzle with two-player support. The Flathub package is old but the id is live. |
| GCompris | `org.kde.gcompris` | 3+ | A large kids' activity suite for a family box. Better with a pointer; badge it `pointer-preferred`. |
| OpenTTD | `org.openttd.OpenTTD` | 13+ | The open Transport Tycoon; deep, but playable on a TV with a pointer for building. |
| Luanti | `org.luanti.luanti` | 13+ (Adaptive) | The open voxel sandbox (formerly Minetest). Adaptive because of community servers; keep the note. |
| Battle for Wesnoth | `org.wesnoth.Wesnoth` | 10+ | A long-running turn-based fantasy strategy game with a huge free campaign library. |
| Hedgewars | `org.hedgewars.Hedgewars` | 13+ | Cartoon artillery, built for local multiplayer on a couch. |
| 0 A.D. | `com.play0ad.zeroad` | 14+ | Historical RTS, widely known and fully free. Flathub also marks it "Desktop Only", so the detail page should say it prefers a pointer, and a weaker box may get "May run slowly." |

### Apps

| Name | Flathub id | OARS | Why it was noted |
|---|---|---|---|
| Kodi | `tv.kodi.Kodi` | 3+ | A real 10-foot media centre, remote-friendly, open source. |
| VLC | `org.videolan.VLC` | 3+ | Plays almost any file or USB stick the share manager can see. |
| Moonlight | `com.moonlight_stream.Moonlight` | 3+ | Streams a house PC running Sunshine or GeForce Experience; pad support is first-class. |
| Steam Link | `com.valvesoftware.SteamLink` | 13+ | Official Valve client to stream an existing Steam PC. Marked `proprietary: true`; still useful on a living-room box. |

That is 15 ideas. None are selected.

### Also noted (not proposed; Mark decides)

These were looked at and are not in the tables above. That is not a decision to keep them out forever.

- **OpenRCT2** (`io.openrct2.OpenRCT2`) — live on Flathub, but it needs the original RollerCoaster Tycoon 2 files, which we will not ship or scrape.
- **Jellyfin media players** — `design.md` §2 still says v1 will not replace Plex or run Jellyfin/Emby. Easy to add later if Mark wants one as a Store entry, not a second built-in tile.
- **RetroArch** and **Plex HTPC** — already first-class tiles. They must not be Store duplicates.
- **OpenRA**, **Xonotic**, **Endless Sky** — either need original assets, are shooters that do not fit a family-first first cut, or carry a 15+ rating Mark can add later on purpose.
