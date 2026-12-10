"""Shared HTTP protocol for every dictation engine (copied into each engine folder).

  GET  /health      -> {"ready": bool, "engine": str, "model": str}
  POST /transcribe  body = little-endian float32 mono PCM at 16 kHz
                    headers (all optional):
                      X-Language: "en" (default) | any code the engine supports | "auto"
                      X-Mode:     "clean" | "verbatim"   (engines that support it)
                      X-Prompt:   vocabulary hint        (engines that support it)
                    -> {"text": str, "ms": float, "audio_s": float}

The model stays loaded and warmed up, so a request costs only inference time.
"""

import json
import os
import signal
import sys
import threading
import time
from concurrent.futures import ThreadPoolExecutor
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer

import numpy as np
from urllib.parse import unquote

SAMPLE_RATE = 16000


def serve(engine: str, model_name: str, port: int, load, transcribe):
    """load() -> state; transcribe(state, audio: np.float32[N], opts: dict) -> str"""
    status = {"ready": False, "engine": engine, "model": model_name, "error": None}
    # One thread owns the model: MLX streams and Metal state are thread-local.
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
            # Warm up across clip lengths: first calls compile kernels and size caches.
            rng = np.random.default_rng(0)
            for secs in (1, 3, 6, 10, 20, 1, 6):
                noise = (rng.standard_normal(SAMPLE_RATE * secs) * 0.05).astype(np.float32)
                transcribe(holder["state"], noise, {"language": "en", "mode": "clean", "prompt": ""})
            status["ready"] = True
            print(f"[{engine}] ready in {time.perf_counter() - t:.1f}s on :{port}", flush=True)
        except Exception as e:  # surfaced through /health
            status["error"] = repr(e)
            print(f"[{engine}] load failed: {e!r}", flush=True)

    class Handler(BaseHTTPRequestHandler):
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
            if self.path != "/transcribe":
                return self._send(404, {"error": "not found"})
            if not status["ready"]:
                return self._send(503, {"error": status["error"] or "loading"})
            n = int(self.headers.get("Content-Length", 0))
            raw = self.rfile.read(n)
            audio = np.frombuffer(raw, dtype="<f4").astype(np.float32)
            opts = {
                "language": self.headers.get("X-Language", "en") or "en",
                "mode": self.headers.get("X-Mode", "clean") or "clean",
                "prompt": unquote(self.headers.get("X-Prompt", "") or ""),  # percent-encoded by the app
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
            print(f"[{engine}] {secs:5.2f}s audio -> {ms:6.1f} ms  {text[:80]!r}", flush=True)
            self._send(200, {"text": text.strip(), "ms": round(ms, 1), "audio_s": round(secs, 2)})

    server = ThreadingHTTPServer(("127.0.0.1", port), Handler)

    def _stop(*_):
        threading.Thread(target=server.shutdown, daemon=True).start()

    signal.signal(signal.SIGTERM, _stop)
    signal.signal(signal.SIGINT, _stop)
    worker.submit(_load)
    print(f"[{engine}] listening on 127.0.0.1:{port} (pid {os.getpid()})", flush=True)
    server.serve_forever()
    sys.exit(0)
