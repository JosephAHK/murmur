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
  .venv/bin/python -I - "$repo" <<'PY'
import os, sys, threading, time
from huggingface_hub import HfApi, snapshot_download
repo = sys.argv[1]
try:
    info = HfApi().model_info(repo, files_metadata=True)
    total = sum((f.size or 0) for f in info.siblings)
except Exception:
    total = 0
done = threading.Event()
def work():
    try: snapshot_download(repo)
    finally: done.set()
threading.Thread(target=work, daemon=True).start()
cache = os.path.join(os.environ["HF_HOME"], "hub", "models--" + repo.replace("/", "--"))
gb = lambda b: f"{b / 1e9:.1f} GB"
while not done.wait(1):
    have = 0
    for root, _, files in os.walk(cache):
        for f in files:
            try: have += os.path.getsize(os.path.join(root, f))
            except OSError: pass
    if total:
        print(f"STEP Downloading the model: {min(99, int(have * 100 / total))}% of {gb(total)}", flush=True)
    else:
        print(f"STEP Downloading the model: {gb(have)}", flush=True)
PY
done < models.txt
touch .installed
echo "STEP Done"
