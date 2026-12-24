#!/usr/bin/env bash
set -euo pipefail

# Publishes AI-Translate for Linux and packages .deb and .AppImage (with .tar.gz fallback).
# Usage: ./package-linux.sh [version] [linux-x64|linux-arm64] [output_dir]

VERSION="${1:-0.1.0}"
RUNTIME="${2:-linux-x64}"
OUTPUT_DIR="${3:-dist/linux}"

CLEAN_VERSION="${VERSION#v}"
CLEAN_VERSION="${CLEAN_VERSION#V}"

case "$RUNTIME" in
  linux-x64)
    DEB_ARCH="amd64"
    APPIMAGE_ARCH="x86_64"
    ;;
  linux-arm64)
    DEB_ARCH="arm64"
    APPIMAGE_ARCH="aarch64"
    ;;
  *)
    echo "Error: Unsupported Linux runtime '$RUNTIME'. Expected 'linux-x64' or 'linux-arm64'." >&2
    exit 1
    ;;
esac

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
REPO_ROOT="$(cd "$SCRIPT_DIR/../.." && pwd)"
PROJECT_PATH="$REPO_ROOT/src/AITranslate/AITranslate.Desktop/AITranslate.Desktop.csproj"
ICON_PNG="$REPO_ROOT/src/AITranslate/AITranslate.Desktop/Assets/app-icon.png"

if [[ "$OUTPUT_DIR" = /* ]]; then
  RESOLVED_OUTPUT="$OUTPUT_DIR"
else
  RESOLVED_OUTPUT="$REPO_ROOT/$OUTPUT_DIR"
fi

STAGING_DIR="$REPO_ROOT/dist/staging/$RUNTIME"
PUBLISH_DIR="$STAGING_DIR/publish"
DEB_ROOT="$STAGING_DIR/deb-pkg"
APPDIR="$STAGING_DIR/AI-Translate.AppDir"

rm -rf "$STAGING_DIR"
mkdir -p "$PUBLISH_DIR" "$RESOLVED_OUTPUT"

echo "==> Publishing AI-Translate $CLEAN_VERSION ($RUNTIME)..."
dotnet publish "$PROJECT_PATH" \
  -c Release \
  -r "$RUNTIME" \
  --self-contained true \
  -p:PublishSingleFile=false \
  -p:Version="$CLEAN_VERSION" \
  -p:InformationalVersion="$CLEAN_VERSION" \
  -o "$PUBLISH_DIR"

chmod +x "$PUBLISH_DIR/AITranslate.Desktop"

# 1. Build .deb package via dpkg-deb
if command -v dpkg-deb >/dev/null 2>&1; then
  echo "==> Building Debian package (.deb)..."
  mkdir -p \
    "$DEB_ROOT/DEBIAN" \
    "$DEB_ROOT/opt/ai-translate" \
    "$DEB_ROOT/usr/bin" \
    "$DEB_ROOT/usr/share/applications" \
    "$DEB_ROOT/usr/share/icons/hicolor/256x256/apps"

  cp -R "$PUBLISH_DIR"/. "$DEB_ROOT/opt/ai-translate/"
  ln -sf /opt/ai-translate/AITranslate.Desktop "$DEB_ROOT/usr/bin/ai-translate"

  if [[ -f "$ICON_PNG" ]]; then
    cp "$ICON_PNG" "$DEB_ROOT/usr/share/icons/hicolor/256x256/apps/ai-translate.png"
  fi

  cat > "$DEB_ROOT/usr/share/applications/ai-translate.desktop" <<'EOF'
[Desktop Entry]
Type=Application
Name=AI-Translate
Comment=Cross-platform AI translation desktop application
Exec=/usr/bin/ai-translate
Icon=ai-translate
Terminal=false
Categories=Utility;Office;
StartupWMClass=AITranslate.Desktop
EOF

  cat > "$DEB_ROOT/DEBIAN/control" <<EOF
Package: ai-translate
Version: ${CLEAN_VERSION}
Section: utils
Priority: optional
Architecture: ${DEB_ARCH}
Depends: libfontconfig1, libx11-6, libice6, libsm6
Maintainer: EI-robot <noreply@github.com>
Description: AI-Translate cross-platform AI translation desktop application
 Built with .NET 10 and Avalonia UI, featuring a unified multi-provider LLM Hub.
EOF

  DEB_PATH="$RESOLVED_OUTPUT/ai-translate_${CLEAN_VERSION}_${DEB_ARCH}.deb"
  dpkg-deb --build --root-owner-group "$DEB_ROOT" "$DEB_PATH"
  echo "==> Debian package ready: $DEB_PATH"
else
  echo "Warning: dpkg-deb not found on PATH; skipping .deb package." >&2
fi

# 2. Build .AppImage via appimagetool (fallback to portable .tar.gz)
if command -v appimagetool >/dev/null 2>&1; then
  echo "==> Building AppImage..."
  mkdir -p "$APPDIR/usr/bin"
  cp -R "$PUBLISH_DIR"/. "$APPDIR/usr/bin/"

  cat > "$APPDIR/AppRun" <<'EOF'
#!/usr/bin/env bash
HERE="$(dirname "$(readlink -f "${0}")")"
exec "$HERE/usr/bin/AITranslate.Desktop" "$@"
EOF
  chmod +x "$APPDIR/AppRun"

  cat > "$APPDIR/ai-translate.desktop" <<'EOF'
[Desktop Entry]
Type=Application
Name=AI-Translate
Comment=Cross-platform AI translation desktop application
Exec=AITranslate.Desktop
Icon=ai-translate
Terminal=false
Categories=Utility;Office;
StartupWMClass=AITranslate.Desktop
EOF

  if [[ -f "$ICON_PNG" ]]; then
    cp "$ICON_PNG" "$APPDIR/ai-translate.png"
    cp "$ICON_PNG" "$APPDIR/.DirIcon"
  fi

  APPIMAGE_PATH="$RESOLVED_OUTPUT/AI-Translate-${CLEAN_VERSION}-${APPIMAGE_ARCH}.AppImage"
  APPIMAGE_EXTRACT_AND_RUN=1 ARCH="$APPIMAGE_ARCH" appimagetool "$APPDIR" "$APPIMAGE_PATH"
  chmod +x "$APPIMAGE_PATH"
  echo "==> AppImage ready: $APPIMAGE_PATH"
else
  TAR_PATH="$RESOLVED_OUTPUT/AI-Translate-${CLEAN_VERSION}-${RUNTIME}.tar.gz"
  echo "==> appimagetool not found on PATH; creating portable tarball fallback: $TAR_PATH"
  tar -czf "$TAR_PATH" -C "$PUBLISH_DIR" .
fi
