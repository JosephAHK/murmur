#!/bin/bash
# Development build: builds Murmur.app from this checkout and relaunches it.
# The app reads engines, models and history from this checkout (Info.plist MurmurDevRoot).
#
# Signing: MURMUR_SIGN_IDENTITY if set, else the first valid code-signing identity in your
# keychain, else ad-hoc. A stable identity keeps Microphone/Accessibility grants across rebuilds.
set -euo pipefail
cd "$(dirname "$0")"
ROOT="$(cd .. && pwd)"
swift build -c release 2>&1 | grep -vE "^\[[0-9]+/[0-9]+\]" || true
BIN=.build/release/Murmur
[ -x "$BIN" ] || { echo "build failed"; exit 1; }
APP=build/Murmur.app
"$ROOT/scripts/bundle.sh" "$BIN" "$APP" dev "$ROOT"
IDENTITY="${MURMUR_SIGN_IDENTITY:-$(security find-identity -v -p codesigning 2>/dev/null | awk -F'"' '/"/{print $2; exit}')}"
if [ -n "$IDENTITY" ] && codesign --force --deep --sign "$IDENTITY" "$APP" 2>/dev/null; then :; else
  echo "signing ad-hoc (macOS will ask for permissions again after each rebuild)"
  codesign --force --deep --sign - "$APP"
fi
pkill -x Murmur 2>/dev/null && sleep 0.5 || true
[ "${1:-}" = "--no-launch" ] || open "$APP"
echo "built $(pwd)/$APP"
