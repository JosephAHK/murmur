#!/bin/bash
# Regenerates docs/: app icon (.icns), README screenshots (from the real views, demo data) and charts.
set -euo pipefail
ROOT="$(cd "$(dirname "$0")/.." && pwd)"
(cd "$ROOT/app" && swift build -c release 2>&1 | grep -E "error" || true)
TMP="$(mktemp -d /tmp/murmur-docs.XXXXXX)"; trap 'rm -rf "$TMP"' EXIT
MURMUR_DEMO=1 MURMUR_HOME="$TMP/home" "$ROOT/app/.build/release/Murmur" --render-assets "$TMP/out"
mkdir -p "$ROOT/docs"
for f in hero states menu settings settings-engines settings-text history onboarding home home-dictionary home-snippets home-style home-models; do cp "$TMP/out/$f.png" "$ROOT/docs/"; done
cp "$TMP/out/icon-512.png" "$ROOT/docs/icon.png"
SET="$TMP/AppIcon.iconset"; mkdir -p "$SET"
for s in 16 32 128 256 512; do
  sips -z $s $s "$TMP/out/icon-1024.png" --out "$SET/icon_${s}x${s}.png" >/dev/null
  d=$((s*2)); sips -z $d $d "$TMP/out/icon-1024.png" --out "$SET/icon_${s}x${s}@2x.png" >/dev/null
done
iconutil -c icns "$SET" -o "$ROOT/docs/AppIcon.icns"
python3 "$ROOT/scripts/charts.py" "$ROOT/docs"
echo "docs updated"
