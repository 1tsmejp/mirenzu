#!/usr/bin/env bash
# Build MultiSiteViewer (Release x64) using the user-local Windows .NET SDK.
set -euo pipefail

REPO_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
DOTNET="/mnt/c/Users/JP/AppData/Local/Microsoft/dotnet/dotnet.exe"
CSPROJ_WIN="$(wslpath -w "$REPO_DIR/src/MultiSiteViewer/MultiSiteViewer.csproj")"

CONFIG="${1:-Release}"
"$DOTNET" build "$CSPROJ_WIN" -c "$CONFIG" -p:Platform=x64
echo "Output: $REPO_DIR/src/MultiSiteViewer/bin/x64/$CONFIG/net472/"
