#!/usr/bin/env python3
"""Benchmark every dictation engine on the same clips: latency and word error rate.

  python3 bench/bench.py            # TTS clips (generated once with `say`)
  python3 bench/bench.py my.wav ... # your own recordings (reference = none)
  python3 bench/bench.py parakeet    # only some engines

Starts any engine that isn't already running, and stops the ones it started when done.
Recordings saved by the app live in history/audio/*.f32 and can be passed too.
"""
import json
import os
import re
import subprocess
import sys
import time
import urllib.request

HOME = os.environ.get("MURMUR_HOME") or os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
ENGINES = [("whisper", 8711), ("parakeet", 8712), ("cohere-nano", 8713), ("cohere-2", 8714)]
CLIPS = {
    "short": "Sounds good, send it over.",
    "medium": "Hey Sam, quick update on the release. I fixed the export bug and pushed it to main this morning.",
    "long": (
        "I looked into issue 4521. The user imported a CSV with 300 rows, "
        "but the sync failed for 12 of them because the region field was blank. "
        "I'd suggest we add a validation step before import, and I'll draft a reply explaining how to fix "
        "the file on their end. Let me know if you want me to open a ticket as well."
    ),
}


def health(port):
    try:
        with urllib.request.urlopen(f"http://127.0.0.1:{port}/health", timeout=1) as r:
            return json.loads(r.read())
    except Exception:
        return None


def post(port, data):
    req = urllib.request.Request(f"http://127.0.0.1:{port}/transcribe", data=data,
                                 headers={"X-Language": "en", "X-Mode": "clean"})
    t = time.perf_counter()
    with urllib.request.urlopen(req, timeout=120) as r:
        out = json.loads(r.read())
    out["rt_ms"] = (time.perf_counter() - t) * 1000
    return out


def words(s):
    return re.sub(r"[^a-z0-9' ]+", " ", s.lower()).split()


def wer(ref, hyp):
    r, h = words(ref), words(hyp)
    d = list(range(len(h) + 1))
    for i in range(1, len(r) + 1):
        prev, d[0] = d[0], i
        for j in range(1, len(h) + 1):
            cur = min(d[j] + 1, d[j - 1] + 1, prev + (r[i - 1] != h[j - 1]))
            prev, d[j] = d[j], cur
    return d[len(h)] / max(1, len(r))


def to_f32(path):
    if path.endswith(".f32"):
        return open(path, "rb").read()
    return subprocess.run(["ffmpeg", "-loglevel", "error", "-i", path, "-ar", "16000", "-ac", "1",
                           "-f", "f32le", "-"], capture_output=True, check=True).stdout


def main():
    args = sys.argv[1:]
    only = set(a for a in args if a in dict(ENGINES))  # e.g. bench.py parakeet whisper
    files = [a for a in args if a not in only]
    clips = []
    if files:
        clips = [(os.path.basename(p), to_f32(p), None) for p in files]
    else:
        for name, text in CLIPS.items():
            aiff = f"{HOME}/bench/{name}.aiff"
            if not os.path.exists(aiff):
                subprocess.run(["say", "-o", aiff, text], check=True)
            clips.append((name, to_f32(aiff), text))

    rows = []
    for name, port in ENGINES:
        if only and name not in only:
            continue
        proc = None
        if not health(port):  # start it alone so engines don't fight over memory/GPU
            log = open(f"{HOME}/logs/{name}.log", "a")
            proc = subprocess.Popen([f"{HOME}/engines/{name}/run.sh"], stdout=log, stderr=log)
        h = None
        for _ in range(1200):
            h = health(port)
            if h and (h["ready"] or h.get("error")):
                break
            time.sleep(0.25)
        if not h or not h["ready"]:
            print(f"{name}: not ready ({h and h.get('error')})")
        else:
            for clip, data, ref in clips:
                runs = [post(port, data) for _ in range(5)]
                best = min(runs, key=lambda r: r["rt_ms"])
                rows.append((name, clip, len(data) / 4 / 16000, sorted(r["rt_ms"] for r in runs)[2],
                             None if ref is None else wer(ref, best["text"]), best["text"]))
        if proc:
            proc.terminate()
            proc.wait()

    print(f"\n{'engine':12} {'clip':10} {'audio':>6} {'median ms':>10} {'WER':>6}  text")
    for e, c, secs, ms, w, text in rows:
        ws = "" if w is None else f"{w * 100:5.1f}%"
        print(f"{e:12} {c:10} {secs:5.1f}s {ms:10.0f} {ws:>6}  {text[:90]}")



if __name__ == "__main__":
    main()
