#!/usr/bin/env bash
# One-time Windows toolchain setup, driven from WSL. No admin rights needed:
# the .NET SDK installs user-locally and wix installs as a dotnet global tool.
set -euo pipefail

PS=/mnt/c/Windows/System32/WindowsPowerShell/v1.0/powershell.exe

echo "==> .NET SDK 8 (user-local, %LOCALAPPDATA%\\Microsoft\\dotnet)"
"$PS" -NoProfile -ExecutionPolicy Bypass -Command \
  "iwr https://dot.net/v1/dotnet-install.ps1 -OutFile \$env:TEMP\dotnet-install.ps1; & \$env:TEMP\dotnet-install.ps1 -Channel 8.0"

echo "==> WiX toolset (v6 - v7+ requires the OSMF EULA, do not upgrade casually)"
/mnt/c/Users/JP/AppData/Local/Microsoft/dotnet/dotnet.exe tool install --global wix --version 6.0.2

echo "Done. Build with build/build.sh, package with build/package.sh"
