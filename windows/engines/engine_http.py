"""Shared HTTP protocol for every Windows dictation engine. Same wire protocol as the macOS engines.

  GET  /health      -> {"ready": bool, "engine": str, "model": str, "device": str, "error": str|null}
  POST /transcribe  body = little-endian float32 mono PCM at 16 kHz
                    headers (all optional):
                      X-Language: "en" (default) | any code the engine supports | "auto"
                      X-Mode:     "clean" | "verbatim"   (engines that support it)
                      X-Prompt:   vocabulary hint, percent-encoded (engines that support it)
                    -> {"text": str, "ms": float, "audio_s": float}
  POST /shutdown    -> exits (Windows has no SIGTERM for a process we didn't start)

The model stays loaded and warmed up, so a request costs only inference time.
"""

import glob
import json
import os
import sys
import threading
import time
from concurrent.futures import ThreadPoolExecutor
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from urllib.parse import unquote

import numpy as np

SAMPLE_RATE = 16000

# The app points MURMUR_LOG at logs\<engine>.log. Writing there ourselves (instead of through a pipe the app
# holds) lets the engine outlive the app: a closed pipe would make the next print() fail.
if os.environ.get("MURMUR_LOG"):
    sys.stdout = sys.stderr = open(os.environ["MURMUR_LOG"], "a", buffering=1, encoding="utf-8", errors="replace")


def add_cuda_dlls():
    """CUDA libraries installed from pip (nvidia-cublas-cu12, nvidia-cudnn-cu12, ...) keep their DLLs in
    site-packages/nvidia/*/bin. Windows only finds them once they're on the DLL search path."""
    for base in sys.path:
        for d in glob.glob(os.path.join(base, "nvidia", "*", "bin")) + glob.glob(os.path.join(base, "nvidia", "*", "*", "bin")):
            if os.path.isdir(d):
                try:
                    os.add_dll_directory(d)
                except OSError:
                    pass
                os.environ["PATH"] = d + os.pathsep + os.environ.get("PATH", "")


def serve(engine: str, model_name: str, port: int, load, transcribe, device=lambda state: "?"):
    """load() -> state; transcribe(state, audio: np.float32[N], opts: dict) -> str"""
    status = {"ready": False, "engine": engine, "model": model_name, "device": "", "error": None}
    # One thread owns the model: CUDA contexts and streams stay on one thread.
    worker = ThreadPoolExecutor(max_workers=1, thread_name_prefix="infer")
    holder = {}
    # Outlive app restarts: keep running while anyone talks to us; exit after a quiet stretch.
    idle_limit = float(os.environ.get("MURMUR_ENGINE_IDLE", "900"))
    last_seen = [time.time()]

    def _idle_watch():
        while True:
            time.sleep(15)
            if time.time() - last_seen[0] > idle_limit:
                print(f"[{engine}] idle for {idle_limit:.0f}s, exiting", flush=True)
                os._exit(0)

    threading.Thread(target=_idle_watch, daemon=True).start()

    def _load():
        try:
            t = time.perf_counter()
            holder["state"] = load()
            # Warm up across clip lengths: first calls compile kernels and size caches. Odd lengths matter:
            # whole seconds alone left a compiled decoder guard (encoder length vs 8/64 frames) that a
            # 1.2 s clip broke later, costing a ~75 s recompile in the middle of a dictation.
            rng = np.random.default_rng(0)
            for secs in (1, 3, 6, 10, 20, 1.2, 2.7, 4.3, 7.9, 1, 6):
                noise = (rng.standard_normal(int(SAMPLE_RATE * secs)) * 0.05).astype(np.float32)
                transcribe(holder["state"], noise, {"language": "en", "mode": "clean", "prompt": ""})
            status["device"] = device(holder["state"])
            status["ready"] = True
            print(f"[{engine}] ready on {status['device']} in {time.perf_counter() - t:.1f}s on :{port}", flush=True)
        except Exception as e:  # surfaced through /health
            status["error"] = repr(e)
            print(f"[{engine}] load failed: {e!r}", flush=True)

    class Handler(BaseHTTPRequestHandler):
        protocol_version = "HTTP/1.1"  # keep-alive: the app reuses one connection

        def log_message(self, *a):
            pass

        def _send(self, code, obj):
            body = json.dumps(obj).encode()
            self.send_response(code)
            self.send_header("Content-Type", "application/json")
            self.send_header("Content-Length", str(len(body)))
            self.end_headers()
            self.wfile.write(body)

        def do_GET(self):
            last_seen[0] = time.time()
            if self.path == "/health":
                self._send(200, status)
            else:
                self._send(404, {"error": "not found"})

        def do_POST(self):
            last_seen[0] = time.time()
            n = int(self.headers.get("Content-Length", 0))
            raw = self.rfile.read(n) if n else b""
            if self.path == "/shutdown":
                self._send(200, {"ok": True})
                print(f"[{engine}] shutdown requested", flush=True)
                threading.Timer(0.1, lambda: os._exit(0)).start()
                return
            if self.path != "/transcribe":
                return self._send(404, {"error": "not found"})
            if not status["ready"]:
                return self._send(503, {"error": status["error"] or "loading"})
            audio = np.frombuffer(raw, dtype="<f4").astype(np.float32)
            opts = {
                "language": self.headers.get("X-Language", "en") or "en",
                "mode": self.headers.get("X-Mode", "clean") or "clean",
                "prompt": unquote(self.headers.get("X-Prompt", "") or ""),
            }
            if audio.size < SAMPLE_RATE // 10:
                return self._send(200, {"text": "", "ms": 0.0, "audio_s": audio.size / SAMPLE_RATE})
            t = time.perf_counter()
            try:
                text = worker.submit(transcribe, holder["state"], audio, opts).result()
            except Exception as e:
                print(f"[{engine}] transcribe failed: {e!r}", flush=True)
                return self._send(500, {"error": repr(e)})
            ms = (time.perf_counter() - t) * 1000
            secs = audio.size / SAMPLE_RATE
            print(f"[{engine}] {secs:5.2f}s audio -> {ms:6.1f} ms", flush=True)  # never log the words
            self._send(200, {"text": (text or "").strip(), "ms": round(ms, 1), "audio_s": round(secs, 2)})

    ThreadingHTTPServer.daemon_threads = True
    server = ThreadingHTTPServer(("127.0.0.1", port), Handler)
    worker.submit(_load)
    print(f"[{engine}] listening on 127.0.0.1:{port} (pid {os.getpid()})", flush=True)
    try:
        server.serve_forever()
    except KeyboardInterrupt:
        pass
    os._exit(0)
