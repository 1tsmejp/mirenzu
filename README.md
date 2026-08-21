# MultiSite Viewer

Standalone Windows client for viewing cameras from multiple Milestone XProtect
sites (including Milestone Federated Architecture hierarchies) in one interface.
Built on the Milestone MIP SDK (`MilestoneSystems.VideoOS.Platform.SDK` 26.1.2),
modeled on Milestone's official `MultiSiteViewer` component sample and extended
with a camera grid, playback, PTZ control, and persisted site profiles.

## Features

- **Multiple sites** — add any number of XProtect systems by address + credentials.
  Auth: Windows/AD (Negotiate), XProtect basic user, or the current Windows user.
- **Federated sites** — per site, choose: this site only, children loaded by the
  SDK, or children logged in individually by the app.
- **Camera grid** — 1x1 / 2x2 / 3x3 live view; click a tile to add or replace a
  camera via a picker that spans all connected sites.
- **Playback** — a shared playback controller drives all tiles in sync: play
  forward/reverse (repeated clicks double the speed), stop, and a timeline
  slider over a selectable window (1h / 6h / 24h / 7d) — drag to jump in time.
- **PTZ** — panel appears when the selected tile's camera is PTZ-capable.
  Hold a direction/zoom button for continuous movement, short-click for a single
  step; presets listed in a dropdown.
- **Saved sites** — profiles persist to `%APPDATA%\MultiSiteViewer\sites.json`
  with passwords encrypted via Windows DPAPI (current-user scope — the file is
  useless to other accounts/machines). Sites auto-reconnect at launch; an
  unreachable site shows a failed status in the tree without blocking the rest.

## Requirements

- Windows 10/11 x64 (.NET Framework 4.8, in-box — no runtime install needed)
- Network access to the XProtect management server(s)

## Install

- **MSI**: `dist/MultiSiteViewer-<version>.msi` — installs to Program Files,
  Start-menu shortcut, clean uninstall, upgrades in place.
- **Portable**: `dist/MultiSiteViewer-<version>-portable.zip` — extract anywhere
  and run `MultiSiteViewer.exe`.

## Building (WSL driving the Windows toolchain)

```bash
build/setup-windows.sh   # once: user-local .NET SDK 8 + WiX v6 (no admin needed)
build/build.sh           # Release x64 -> src/MultiSiteViewer/bin/x64/Release/net472/
build/package.sh         # -> dist/*.msi + dist/*-portable.zip
```

Version comes from the `VERSION` file (used by both the assembly and the MSI).

The project is an SDK-style csproj targeting .NET Framework 4.7.2 (the only
target the Milestone SDK package supports), built with `dotnet build` using the
`Microsoft.NETFramework.ReferenceAssemblies` package instead of a targeting-pack
install. WiX is pinned to v6 — v7+ requires accepting the Open Source
Maintenance Fee EULA.

## Verification status

Verified without a live site: build, launch, SDK initialization, grid switching,
site-profile save/load round trip (DPAPI), graceful failure against an
unreachable site at auto-reconnect, MSI content extraction, portable zip running
from an arbitrary folder.

**Requires a live XProtect site to verify** (all code paths are
exception-guarded to fail into visible error states rather than crash): actual
login and federated child enumeration, live video rendering, camera picker
contents, PTZ commands and preset listing, playback transport/scrub behavior.

## Notes

- Log file: `%APPDATA%\MultiSiteViewer\app.log` (errors only).
- The integration identifies itself to XProtect servers as "MultiSite Viewer"
  (fixed integration GUID in `SiteConnectionService`).
