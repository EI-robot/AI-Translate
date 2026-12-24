#!/usr/bin/env bash
set -euo pipefail

# Publishes AI-Translate for macOS, creates AI-Translate.app bundle, and packages a .dmg disk image.
# Usage: ./package-macos.sh [version] [osx-arm64|osx-x64] [output_dir]

VERSION="${1:-0.1.0}"
RUNTIME="${2:-osx-arm64}"
OUTPUT_DIR="${3:-dist/macos}"

CLEAN_VERSION="${VERSION#v}"
CLEAN_VERSION="${CLEAN_VERSION#V}"

if [[ "$RUNTIME" != "osx-arm64" && "$RUNTIME" != "osx-x64" ]]; then
  echo "Error: Unsupported macOS runtime '$RUNTIME'. Expected 'osx-arm64' or 'osx-x64'." >&2
  exit 1
fi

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
APP_NAME="AI-Translate.app"
APP_BUNDLE="$STAGING_DIR/$APP_NAME"
PUBLISH_DIR="$STAGING_DIR/publish"
DMG_STAGE="$STAGING_DIR/dmg-root"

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

echo "==> Assembling $APP_NAME bundle..."
mkdir -p "$APP_BUNDLE/Contents/MacOS" "$APP_BUNDLE/Contents/Resources"
cp -R "$PUBLISH_DIR"/. "$APP_BUNDLE/Contents/MacOS/"
chmod +x "$APP_BUNDLE/Contents/MacOS/AITranslate.Desktop"

# Generate AppIcon.icns on macOS if sips and iconutil are available
BUNDLE_ICON_FILE="AppIcon"
if [[ -f "$ICON_PNG" ]]; then
  if command -v sips >/dev/null 2>&1 && command -v iconutil >/dev/null 2>&1; then
    ICONSET_DIR="$STAGING_DIR/AppIcon.iconset"
    mkdir -p "$ICONSET_DIR"
    for size in 16 32 128 256 512; do
      sips -z "$size" "$size" "$ICON_PNG" --out "$ICONSET_DIR/icon_${size}x${size}.png" >/dev/null
      double=$((size * 2))
      sips -z "$double" "$double" "$ICON_PNG" --out "$ICONSET_DIR/icon_${size}x${size}@2x.png" >/dev/null
    done
    iconutil -c icns "$ICONSET_DIR" -o "$APP_BUNDLE/Contents/Resources/AppIcon.icns"
    BUNDLE_ICON_FILE="AppIcon"
  else
    cp "$ICON_PNG" "$APP_BUNDLE/Contents/Resources/app-icon.png"
    BUNDLE_ICON_FILE="app-icon.png"
  fi
fi

cat > "$APP_BUNDLE/Contents/Info.plist" <<EOF
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
    <key>CFBundleName</key>
    <string>AI-Translate</string>
    <key>CFBundleDisplayName</key>
    <string>AI-Translate</string>
    <key>CFBundleIdentifier</key>
    <string>com.eirobot.aitranslate</string>
    <key>CFBundleVersion</key>
    <string>${CLEAN_VERSION}</string>
    <key>CFBundleShortVersionString</key>
    <string>${CLEAN_VERSION}</string>
    <key>CFBundleExecutable</key>
    <string>AITranslate.Desktop</string>
    <key>CFBundlePackageType</key>
    <string>APPL</string>
    <key>CFBundleIconFile</key>
    <string>${BUNDLE_ICON_FILE}</string>
    <key>LSMinimumSystemVersion</key>
    <string>12.0</string>
    <key>NSHighResolutionCapable</key>
    <true/>
    <key>LSUIElement</key>
    <false/>
</dict>
</plist>
EOF

# Optional code signing hook
if [[ -n "${MACOS_SIGN_IDENTITY:-}" ]]; then
  echo "==> Signing $APP_NAME with identity '$MACOS_SIGN_IDENTITY'..."
  codesign --deep --force --verify --verbose --options runtime --timestamp \
    --sign "$MACOS_SIGN_IDENTITY" "$APP_BUNDLE"
else
  echo "==> MACOS_SIGN_IDENTITY not set; producing unsigned .app bundle."
fi

DMG_PATH="$RESOLVED_OUTPUT/AI-Translate-${CLEAN_VERSION}-${RUNTIME}.dmg"
rm -f "$DMG_PATH"

if command -v hdiutil >/dev/null 2>&1; then
  echo "==> Creating DMG image: $DMG_PATH"
  mkdir -p "$DMG_STAGE"
  cp -R "$APP_BUNDLE" "$DMG_STAGE/"
  ln -s /Applications "$DMG_STAGE/Applications"

  hdiutil create \
    -volname "AI-Translate" \
    -srcfolder "$DMG_STAGE" \
    -ov \
    -format UDZO \
    "$DMG_PATH"

  if [[ -n "${MACOS_SIGN_IDENTITY:-}" ]]; then
    echo "==> Signing DMG..."
    codesign --force --verify --verbose --timestamp --sign "$MACOS_SIGN_IDENTITY" "$DMG_PATH"
  fi

  # Optional Apple notarization hook
  if [[ -n "${MACOS_NOTARY_APPLE_ID:-}" && -n "${MACOS_NOTARY_TEAM_ID:-}" && -n "${MACOS_NOTARY_APP_PASSWORD:-}" ]]; then
    echo "==> Submitting DMG for Apple notarization..."
    xcrun notarytool submit "$DMG_PATH" \
      --apple-id "$MACOS_NOTARY_APPLE_ID" \
      --team-id "$MACOS_NOTARY_TEAM_ID" \
      --password "$MACOS_NOTARY_APP_PASSWORD" \
      --wait
    xcrun stapler staple "$DMG_PATH"
  fi

  echo "==> macOS DMG package ready: $DMG_PATH"
else
  echo "Error: hdiutil not found. Run this script on macOS to build .dmg images." >&2
  exit 1
fi
