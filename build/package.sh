#!/usr/bin/env bash
# Build Release, then produce dist/MultiSiteViewer-<ver>.msi and a portable zip.
set -euo pipefail

REPO_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
WIX="/mnt/c/Users/JP/.dotnet/tools/wix.exe"
VERSION="$(tr -d '[:space:]' < "$REPO_DIR/VERSION")"
RELEASE_DIR="$REPO_DIR/src/MultiSiteViewer/bin/x64/Release/net472"

"$REPO_DIR/build/build.sh" Release

mkdir -p "$REPO_DIR/dist"

echo "==> Portable zip"
rm -f "$REPO_DIR/dist/MultiSiteViewer-$VERSION-portable.zip"
/mnt/c/Windows/System32/WindowsPowerShell/v1.0/powershell.exe -NoProfile -Command \
  "Compress-Archive -Path '$(wslpath -w "$RELEASE_DIR")\*' -DestinationPath '$(wslpath -w "$REPO_DIR/dist/MultiSiteViewer-$VERSION-portable.zip")' -CompressionLevel Optimal"

echo "==> MSI"
"$WIX" build \
  "$(wslpath -w "$REPO_DIR/installer/Product.wxs")" \
  -arch x64 \
  -d "Version=$VERSION" \
  -d "SourceDir=$(wslpath -w "$RELEASE_DIR")" \
  -o "$(wslpath -w "$REPO_DIR/dist/MultiSiteViewer-$VERSION.msi")"

ls -lh "$REPO_DIR/dist/"
