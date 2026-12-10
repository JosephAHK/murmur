#!/bin/bash
# Starts this engine. The model stays loaded; logs go to stdout.
HERE="$(cd "$(dirname "$0")" && pwd)"
ROOT="$(cd "$HERE/../.." && pwd)"
cd "$HERE"
[ -x .venv/bin/python ] || { echo "not installed: run $ROOT/engines/install.sh $(basename "$HERE")"; exit 3; }
export HF_HOME="$ROOT/models/hf" HF_HUB_OFFLINE=1 PYTHONUNBUFFERED=1
exec .venv/bin/python -I -c 'import sys,runpy; sys.path.insert(0,"."); runpy.run_path("server.py", run_name="__main__")'
