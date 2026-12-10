#!/bin/bash
# bundle.sh <binary> <out.app> <dev|release> <repo root> [version]
# Assembles the .app: binary, Info.plist, icon, and (release) the engine sources.
set -euo pipefail
BIN="$1"; APP="$2"; MODE="$3"; ROOT="$4"; VERSION="${5:-0.0.0-dev}"
rm -rf "$APP"; mkdir -p "$APP/Contents/MacOS" "$APP/Contents/Resources"
cp "$BIN" "$APP/Contents/MacOS/Murmur"
[ -f "$ROOT/docs/AppIcon.icns" ] && cp "$ROOT/docs/AppIcon.icns" "$APP/Contents/Resources/AppIcon.icns"
DEVKEY=""
[ "$MODE" = dev ] && DEVKEY="<key>MurmurDevRoot</key><string>$ROOT</string>"
if [ "$MODE" = release ]; then
  mkdir -p "$APP/Contents/Resources/engines"
  cp "$ROOT/engines/install.sh" "$APP/Contents/Resources/engines/"
  for d in "$ROOT"/engines/*/; do
    e="$(basename "$d")"; mkdir -p "$APP/Contents/Resources/engines/$e"
    for f in server.py engine_http.py run.sh requirements.txt models.txt; do cp "$d/$f" "$APP/Contents/Resources/engines/$e/"; done
  done
fi
cat > "$APP/Contents/Info.plist" <<PLIST
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0"><dict>
  <key>CFBundleName</key><string>Murmur</string>
  <key>CFBundleDisplayName</key><string>Murmur</string>
  <key>CFBundleIdentifier</key><string>io.github.josephahk.murmur</string>
  <key>CFBundleExecutable</key><string>Murmur</string>
  <key>CFBundleIconFile</key><string>AppIcon</string>
  <key>CFBundlePackageType</key><string>APPL</string>
  <key>CFBundleShortVersionString</key><string>$VERSION</string>
  <key>CFBundleVersion</key><string>$VERSION</string>
  <key>LSMinimumSystemVersion</key><string>14.0</string>
  <key>LSArchitecturePriority</key><array><string>arm64</string></array>
  <key>LSUIElement</key><true/>
  <key>NSMicrophoneUsageDescription</key><string>Murmur transcribes what you say, on this Mac.</string>
  <key>NSHighResolutionCapable</key><true/>
  $DEVKEY
</dict></plist>
PLIST
