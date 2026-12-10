#!/usr/bin/env python3
"""Windows benchmark for every dictation engine on the same clips: latency and word error rate.

  python windows\\bench\\bench.py             # TTS clips (generated once with Windows' built-in voice)
  python windows\\bench\\bench.py my.wav ...  # your own 16 kHz recordings (reference = none)
  python windows\\bench\\bench.py parakeet    # only some engines

Uses the engines installed in %LOCALAPPDATA%\\Murmur (or MURMUR_HOME). Starts any engine that isn't already
running, and stops the ones it started when done. Recordings the app saved (history\\audio\\*.f32) work too.
Standard library only, so any Python 3.9+ runs it.
"""
import json
import os
import re
import subprocess
import sys
import time
import urllib.request
import wave
import array

HOME = os.environ.get("MURMUR_HOME") or os.path.join(os.environ["LOCALAPPDATA"], "Murmur")
HERE = os.path.dirname(os.path.abspath(__file__))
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


def tts(text, path):
    """Windows' own speech synthesizer, straight to 16 kHz mono 16-bit WAV."""
    ps = (
        "Add-Type -AssemblyName System.Speech;"
        "$s = New-Object System.Speech.Synthesis.SpeechSynthesizer;"
        "$f = New-Object System.Speech.AudioFormat.SpeechAudioFormatInfo(16000, 'Sixteen', 'Mono');"
        f"$s.SetOutputToWaveFile('{path}', $f); $s.Speak($env:MURMUR_TTS); $s.Dispose()"
    )
    subprocess.run(["powershell", "-NoProfile", "-Command", ps], check=True, env={**os.environ, "MURMUR_TTS": text})


def to_f32(path):
    if path.endswith(".f32"):
        return open(path, "rb").read()
    with wave.open(path, "rb") as w:
        assert w.getframerate() == 16000 and w.getnchannels() == 1 and w.getsampwidth() == 2, "need 16 kHz mono 16-bit"
        pcm = array.array("h", w.readframes(w.getnframes()))
    return array.array("f", (x / 32768 for x in pcm)).tobytes()


def health(port):
    try:
        with urllib.request.urlopen(f"http://127.0.0.1:{port}/health", timeout=1) as r:
            return json.loads(r.read())
    except Exception:
        return None


def post(port, data, path="/transcribe"):
    req = urllib.request.Request(f"http://127.0.0.1:{port}{path}", data=data,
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


def clip_path(name):
    """Bench clips live in <home>\\bench so the app's --selftest finds them too."""
    os.makedirs(os.path.join(HOME, "bench"), exist_ok=True)
    return os.path.join(HOME, "bench", f"{name}.wav")


def main():
    args = sys.argv[1:]
    only = set(a for a in args if a in dict(ENGINES))
    files = [a for a in args if a not in only]
    if files:
        clips = [(os.path.basename(p), to_f32(p), None) for p in files]
    else:
        clips = []
        for name, text in CLIPS.items():
            wav = clip_path(name)
            if not os.path.exists(wav):
                tts(text, wav)
            clips.append((name, to_f32(wav), text))

    rows = []
    for name, port in ENGINES:
        if only and name not in only:
            continue
        py = os.path.join(HOME, "engines", name, ".venv", "Scripts", "python.exe")
        started = False
        if not health(port):  # start it alone so engines don't fight over memory/GPU
            if not os.path.exists(py):
                print(f"{name}: not installed")
                continue
            os.makedirs(os.path.join(HOME, "logs"), exist_ok=True)
            env = {**os.environ, "HF_HOME": os.path.join(HOME, "models", "hf"), "HF_HUB_OFFLINE": "1", "PORT": str(port),
                   "PYTHONUNBUFFERED": "1", "MURMUR_CACHE": os.path.join(HOME, "cache"), "MURMUR_LOG": os.path.join(HOME, "logs", f"{name}.log")}
            subprocess.Popen([py, "-I", os.path.join(HOME, "engines", name, "server.py")], env=env,
                             creationflags=subprocess.CREATE_NO_WINDOW)
            started = True
        h = None
        for _ in range(2400):
            h = health(port)
            if h and (h["ready"] or h.get("error")):
                break
            time.sleep(0.25)
        if not h or not h["ready"]:
            print(f"{name}: not ready ({h and h.get('error')})")
        else:
            print(f"{name}: ready on {h.get('device')}")
            for clip, data, ref in clips:
                runs = [post(port, data) for _ in range(5)]
                best = min(runs, key=lambda r: r["rt_ms"])
                rows.append((name, clip, len(data) / 4 / 16000, sorted(r["rt_ms"] for r in runs)[2],
                             None if ref is None else wer(ref, best["text"]), best["text"]))
        if started:
            try:
                post(port, b"", "/shutdown")
            except Exception:
                pass

    print(f"\n{'engine':12} {'clip':10} {'audio':>6} {'median ms':>10} {'WER':>6}  text")
    for e, c, secs, ms, w, text in rows:
        ws = "" if w is None else f"{w * 100:5.1f}%"
        print(f"{e:12} {c:10} {secs:5.1f}s {ms:10.0f} {ws:>6}  {text[:90]}")


if __name__ == "__main__":
    main()
