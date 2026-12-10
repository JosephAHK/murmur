"""Downloads one Hugging Face repo into HF_HOME, printing "STEP" progress lines for the app.

  python download.py <repo> [ignore-pattern ...]
"""
import os
import sys
import threading

from huggingface_hub import HfApi, snapshot_download
from fnmatch import fnmatch

repo, ignore = sys.argv[1], sys.argv[2:]
try:
    info = HfApi().model_info(repo, files_metadata=True)
    total = sum((f.size or 0) for f in info.siblings if not any(fnmatch(f.rfilename, p) for p in ignore))
except Exception:
    total = 0

done = threading.Event()
error = []


def work():
    try:
        snapshot_download(repo, ignore_patterns=ignore or None)
    except Exception as e:
        error.append(e)
    finally:
        done.set()


threading.Thread(target=work, daemon=True).start()
cache = os.path.join(os.environ["HF_HOME"], "hub", "models--" + repo.replace("/", "--"))


def gb(b):
    return f"{b / 1e9:.1f} GB"


while not done.wait(1):
    have = 0
    for root, _, files in os.walk(cache):
        for f in files:
            try:
                have += os.path.getsize(os.path.join(root, f))
            except OSError:
                pass
    if total:
        print(f"STEP Downloading the model: {min(99, int(have * 100 / total))}% of {gb(total)}", flush=True)
    else:
        print(f"STEP Downloading the model: {gb(have)}", flush=True)

if error:
    print(f"download failed: {error[0]!r}", flush=True)
    sys.exit(1)
