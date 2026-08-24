# MIRENZU

**Multisite VMS & video operations for Milestone XProtect — one client, every site, no federation required.**

MIRENZU is a standalone Windows client built on the Milestone MIP SDK that connects
directly to any number of XProtect sites — federated or completely independent —
using each site's own address and credentials. View, play back, monitor, configure
and report across all of them from a single dark, keyboard-driven interface.

Unlike the Smart Client, MIRENZU does not need Milestone Federated Architecture to
aggregate systems: independent sites with separate logins appear side by side in
one camera tree, one search index, and one video wall.

## Highlights

### Live
- Video wall with 1×1 – 6×6 presets, custom rows × columns, and **drag-resizable
  tiles** (span a tile across cells for one-big-many-small patterns)
- Saveable named **Views**, view cycling, per-tile camera rotation with play/pause
- Drag & drop cameras from the sidebar; double-click assignment auto-advances to
  the next empty tile for rapid wall building
- Per-tile **stream selection** including Milestone adaptive streaming (default),
  live resolution readout, favorites, and one-click bookmarks
- **Device groups**: browse them in the sidebar alongside the physical tree,
  double-click a group to fill the wall with its cameras
- Fullscreen video-wall mode (`F11`) that hides all chrome — peek the top bar
  (`Ctrl+T`) or the sidebar (`Ctrl+B`) without leaving it

### Playback
- Independent playback wall (your live wall keeps running) driven by a shared
  playback controller — every tile scrubs in sync
- Timeline with recording bands, clickable time ticks, date/time jump, variable
  speed forward/reverse, and bookmark creation at the cursor
- **User watermark** toggle: overlay the reviewing user's name and machine on
  every playback tile for accountable video review
- **Video export**: MKV (original quality) or AVI (re-encoded, with optional
  burned-in timestamp and user watermark) for any cameras on the wall, with
  live progress in the Task Center

### Monitor
- Real-time health across all sites via each site's Event Server: per-site cards,
  camera up/down counts, critical-events feed, offline drill-down
- Per-recorder **storage & retention** overview with **live drive usage** —
  used / free space and a color-coded usage bar straight from each recording
  server's Status API
- Click any camera to jump straight into its configuration

### Tweak
- Full camera configuration without opening Management Client: recording
  settings, live preview, device information (model, serial, MAC, firmware),
  actual per-stream device settings (FPS / codec / resolution / bitrate) and
  **stream usage** (default live / recording / playback streams, add streams)
- Browse by **recorder or by Milestone camera group** (premade device groups
  included, nested), with a live name filter; select any group for bulk
  actions on exactly its cameras
- **Bulk by model**: group a site's cameras by device model, create matching
  Milestone camera groups, and push *any* single-camera setting — recording,
  driver stream settings, stream usage — to every camera of a model in one action
- **Administration panel** (Tweak > Administration): roles & members, basic-user
  create/remove, role membership add/remove, adaptive-streaming toggle across
  Smart Client profiles, client-profile audit, and one-click export of the whole
  VMS configuration — all with listings in a sortable grid

### Reports
- Built-in [MilestonePSTools](https://www.milestonepstools.com/) integration:
  one-click per-user module install/check, camera / storage / stream / role /
  basic-user / client-profile reports rendered in a sortable grid with CSV export

### Everywhere
- `Ctrl+K` command palette: fuzzy-search every camera, device group, saved view
  and command across all connected sites
- **Role-aware UI**: the Playback, Tweak and Reports tabs hide themselves for
  logins whose XProtect role lacks playback/browse or configuration rights —
  the same permissions Management Client pushes (the server enforces them
  regardless; see docs/PERMISSIONS.md)
- Four themes (dark, light, emerald, crimson), custom branding (your logo and
  product name in the title bar), GPU-accelerated decoding (NVIDIA / Intel)
- PTZ with speed control, position lock, presets, and native in-video mouse PTZ
- Site credentials stored DPAPI-encrypted per Windows user; sites auto-reconnect
  and degrade gracefully when unreachable

## Requirements

- Windows 10/11 x64 (.NET Framework 4.8 — in-box)
- Network access to each XProtect management server; Event Server port 22333
  reachable for monitoring; XProtect Corporate/Expert/Professional+ for bookmarks
- Reports require internet access once, to install MilestonePSTools from the
  PowerShell Gallery

## Install

Grab the MSI (per-machine install, Start-menu shortcut, in-place upgrades) or the
portable zip (extract and run `Mirenzu.exe`) from the releases page.

## Building

Built as an SDK-style .NET Framework 4.7.2 WPF project (the only target the
Milestone SDK package supports), driven from WSL or any shell that can call the
Windows toolchain:

```bash
build/setup-windows.sh   # once: user-local .NET SDK 8 + WiX v6 (no admin needed)
build/build.sh           # Release x64 -> src/Mirenzu/bin/x64/Release/net472/
build/package.sh         # -> dist/Mirenzu-<version>.msi + portable zip
```

The version in `VERSION` feeds both the assembly and the MSI. WiX is pinned to
v6. Configuration lives in `%APPDATA%\Mirenzu\` (sites, views, favorites,
settings, log).

## Keyboard reference

| Keys | Action |
|---|---|
| `1`–`6` | Switch tab (Live, Playback, Monitor, Tweak, Reports, Settings) |
| `Ctrl+K` | Command palette |
| `F11` / `Esc` | Fullscreen video wall / exit |
| `Ctrl+T` / `Ctrl+B` | Toggle top bar / sidebar (works in fullscreen) |
| Arrows | Move tile selection |
| `F` | Maximize selected tile |
| `Ctrl+S` | Save current wall as a View |
| `Space` | Play (Playback tab) |

## License & trademarks

Milestone, XProtect and MIP SDK are trademarks of Milestone Systems A/S.
MIRENZU is an independent integration built on the publicly available MIP SDK
and is not affiliated with or endorsed by Milestone Systems.
