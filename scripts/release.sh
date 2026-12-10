#!/bin/bash
# release.sh <version>   e.g. scripts/release.sh 1.0.0
# Builds a distributable Murmur.app from a clean copy at a neutral path (so no local paths end
# up in the binary), bundles the engine sources, signs ad-hoc, and writes dist/Murmur-<v>.dmg/.zip.
set -euo pipefail
V="${1:?usage: release.sh <version>}"
ROOT="$(cd "$(dirname "$0")/.." && pwd)"
WORK="$(mktemp -d /tmp/murmur-release.XXXXXX)"
trap 'rm -rf "$WORK"' EXIT
mkdir -p "$WORK/src"
cp -R "$ROOT/app/Package.swift" "$ROOT/app/Sources" "$WORK/src/"
(cd "$WORK/src" && swift build -c release --arch arm64 2>&1 | grep -E "error|Compiling|Build complete" || true)
BIN="$WORK/src/.build/arm64-apple-macosx/release/Murmur"
[ -x "$BIN" ] || BIN="$WORK/src/.build/release/Murmur"
[ -x "$BIN" ] || { echo "build failed"; exit 1; }

if strings "$BIN" | grep -qi "$(id -un)"; then echo "refusing: binary contains the local username"; exit 1; fi

STAGE="$WORK/stage"; mkdir -p "$STAGE"
"$ROOT/scripts/bundle.sh" "$BIN" "$STAGE/Murmur.app" release "$ROOT" "$V"
codesign --force --deep --sign - "$STAGE/Murmur.app"
codesign --verify --deep --strict "$STAGE/Murmur.app"
if grep -rIqi "$(id -un)" "$STAGE/Murmur.app"; then echo "refusing: bundle contains the local username"; exit 1; fi

mkdir -p "$ROOT/dist"
ln -s /Applications "$STAGE/Applications"
rm -f "$ROOT/dist/Murmur-$V.dmg" "$ROOT/dist/Murmur-$V.zip"
hdiutil create -quiet -volname "Murmur $V" -srcfolder "$STAGE" -fs HFS+ -format UDZO -ov "$ROOT/dist/Murmur-$V.dmg"
(cd "$STAGE" && ditto -c -k --keepParent Murmur.app "$ROOT/dist/Murmur-$V.zip")
(cd "$ROOT/dist" && shasum -a 256 "Murmur-$V.dmg" "Murmur-$V.zip" > "SHA256SUMS-$V.txt" && cat "SHA256SUMS-$V.txt")
ls -lh "$ROOT/dist"
