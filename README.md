# MIRENZU

Standalone Windows client for viewing and monitoring cameras across multiple
Milestone XProtect sites (including Milestone Federated Architecture) in one
Linear-inspired dark interface. Built on the Milestone MIP SDK
(`MilestoneSystems.VideoOS.Platform.SDK` 26.1.2).

## Features

- **Live** — camera wall with preset (1x1–4x4) and custom R×C grids; click a
  tile to pick a camera from any connected site; double-click (or `F`) to
  maximize a tile, `Esc` to restore; per-tile camera rotation (add multiple
  cameras to one tile with the hover **+** button); saveable named layouts
  ("Views") loadable from the sidebar; automatic view cycling ("Cycle views").
- **Playback** — independent grid driven by a shared playback controller (all
  tiles scrub in sync, live tab unaffected): forward/reverse with speed
  doubling, stop, timeline scrub over a 1h–7d window, and green recording bands
  on the timeline for the selected tile's camera.
- **Monitor** — real-time health via each site's Event Server (port 22333):
  stat cards (sites, cameras, warnings, offline), per-site status cards, and a
  Recent Activity feed of state changes; management-server heartbeat every 5s.
  Sites without a reachable Event Server degrade to "Monitoring unavailable".
- **Settings** — site management (Basic / Windows AD / current-user auth,
  three federated-child modes), rotation intervals, startup view, motion-event
  feed toggle.
- **Command palette** — `Ctrl+K`: fuzzy-search cameras, views, and commands.
- **Streams** — per-tile stream picker (tile hover bar): default, explicit
  stream, or Milestone adaptive streaming (fits stream to tile size, live only).
- **Bookmarks** — from the tile hover bar (live = now, playback = cursor time)
  or the playback bar; requires XProtect Corporate/Expert/Professional+.
- **Fullscreen** — `F11` toggle plus a launch-fullscreen setting; sidebar
  collapses to an icon rail via the chevron in its bottom corner.
- **Shortcuts** — `1`–`4` switch tabs, arrows move tile selection, `F`
  maximize, `Esc` restore, `Ctrl+S` save view, `Space` play (Playback tab), `F11` fullscreen.
- **Favorites** — star cameras from a tile header; one click assigns them from
  the sidebar.
- Site profiles persist with DPAPI-encrypted passwords
  (`%APPDATA%\Mirenzu\sites.json`); layouts, favorites and settings are plain
  JSON next to it. Sites auto-reconnect at launch; failures show in the tree
  without blocking anything.

## Requirements

- Windows 10/11 x64 (.NET Framework 4.8 in-box)
- Network access to the XProtect management server(s); Event Server reachable
  on 22333 for monitoring features

## Install

- **MSI**: `dist/Mirenzu-<version>.msi` (upgrades replace the previous
  MIRENZU/MultiSite Viewer install; Start-menu shortcut; clean uninstall)
- **Portable**: `dist/Mirenzu-<version>-portable.zip` — extract and run
  `Mirenzu.exe`

## Building (WSL driving the Windows toolchain)

```bash
build/setup-windows.sh   # once: user-local .NET SDK 8 + WiX v6 (no admin)
build/build.sh           # Release x64 -> src/Mirenzu/bin/x64/Release/net472/
build/package.sh         # -> dist/*.msi + *-portable.zip (version from VERSION)
```

SDK-style csproj targeting net472 (the only target Milestone's SDK supports),
built with `dotnet build` + `Microsoft.NETFramework.ReferenceAssemblies`.
WiX pinned to v6 (v7+ requires the OSMF EULA).

## Verification status

Verified without a live site: build, launch, all four tabs render, tab
switching bounds decoder load (hidden tab grids disconnect), command palette,
saved-view round trip incl. unresolvable-camera placeholders and startup-view
load, graceful auto-reconnect failure, MSI extraction + extracted exe launch,
portable zip. **Requires a live XProtect site**: video rendering, PTZ,
playback transport and recording bands, monitoring truth (Event Server states,
camera online/offline), federated enumeration — all exception-guarded to fail
into visible error states.

## Notes

- Log: `%APPDATA%\Mirenzu\app.log` (errors only).
- Legacy `%APPDATA%\MultiSiteViewer` settings migrate automatically on first run.
- Monitoring state strings are matched literally ("Enabled", "Not Responding",
  ...); non-English server locales will show raw states with best-effort
  health classification.
