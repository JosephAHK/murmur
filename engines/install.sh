#!/bin/bash
# Installs one engine: its own Python venv (pinned requirements.txt) and its model weights.
#   engines/install.sh <engine>      e.g. engines/install.sh parakeet
# Prints "STEP <text>" lines the app shows as progress. Safe to re-run.
set -euo pipefail
E="${1:?usage: install.sh <engine>}"
ENGINES="$(cd "$(dirname "$0")" && pwd)"
ROOT="$(cd "$ENGINES/.." && pwd)"
DIR="$ENGINES/$E"
[ -f "$DIR/server.py" ] || { echo "unknown engine: $E"; exit 2; }

UV="$(command -v uv || true)"
[ -n "$UV" ] || [ ! -x "$ROOT/bin/uv" ] || UV="$ROOT/bin/uv"
if [ -z "$UV" ]; then
  echo "STEP Installing uv (Python package manager)"
  mkdir -p "$ROOT/bin"
  curl -LsSf https://astral.sh/uv/install.sh | env UV_UNMANAGED_INSTALL="$ROOT/bin" INSTALLER_NO_MODIFY_PATH=1 sh >/dev/null
  UV="$ROOT/bin/uv"
fi

echo "STEP Creating Python environment"
cd "$DIR"
[ -x .venv/bin/python ] || "$UV" venv -q --python 3.12 .venv
echo "STEP Installing packages"
"$UV" pip install -q --python .venv/bin/python -r requirements.txt

export HF_HOME="$ROOT/models/hf" HF_HUB_DISABLE_TELEMETRY=1
while read -r repo; do
  [ -n "$repo" ] || continue
  echo "STEP Downloading $repo"
  .venv/bin/python -I -c 'import sys; from huggingface_hub import snapshot_download as s; s(sys.argv[1])' "$repo"
done < models.txt
touch .installed
echo "STEP Done"
