# Couchbox

**One box under the TV. Turn it on, pick a tile, watch or play. Nobody ever sees Linux.**

Couchbox is a self-hosted, open-source living-room appliance OS for a mini PC
(first target: GEEKOM IT15, Intel Core Ultra 9 285H with Arc graphics and Quick Sync).
It is a thin custom layer on a minimal Debian base that boots straight into a
full-screen, Roku-style tile launcher:

- **Plex**: watch the family Plex library on the TV, with a built-in **backup Plex Media Server**,
  health checks, per-user watch-history sync and optional alerts (Home Assistant, ntfy, email), plus an opt-in cloned-identity failover mode.
- **Games**: point it at a ROM folder once (any system RetroArch can run, with a friendly BIOS helper); it identifies games, fetches box art and shows a
  searchable grid. Pick a game and it plays. Emulators stay hidden.
- **Server Status**: one glance at whether the main and backup Plex servers and the NAS are healthy.
- **Settings**: behind a parental PIN.

Driven by an **Xbox-style controller** or keyboard/mouse in v1; TV-remote input (HDMI-CEC, Flirc IR, Bluetooth/RF) plugs in later through a pluggable input layer. No desktop. Everything is configurable with sensible defaults, so it works in other people's homes too.

The whole image is built reproducibly from one script and can be reflashed from USB.

## Status

**Design phase (M0), design doc v0.2.** Nothing is built yet. Read the design doc and leave feedback:

- [docs/design.md](docs/design.md)

## Stack (planned)

Debian 13 (trixie) + backports kernel · `cage` Wayland kiosk · Chromium kiosk ·
ASP.NET Core + Blazor + MudBlazor UI · Plex HTPC · Plex Media Server · RetroArch (libretro cores) ·
libretro database + thumbnails · `mkosi` image builds on GitHub Actions.

## License

[MIT](LICENSE)
