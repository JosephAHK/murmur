"""Shared HTTP protocol for every Windows dictation engine. Same wire protocol as the macOS engines.

  GET  /health      -> {"ready": bool, "engine": str, "model": str, "device": str, "error": str|null,
                       "optimizing": bool}   (true: answering already, but a faster version is still loading)
  POST /transcribe  body = little-endian float32 mono PCM at 16 kHz
                    headers (all optional):
                      X-Language: "en" (default) | any code the engine supports | "auto"
                      X-Mode:     "clean" | "verbatim"   (engines that support it)
                      X-Prompt:   vocabulary hint, percent-encoded (engines that support it)
                    -> {"text": str, "ms": float, "audio_s": float}
  POST /shutdown    -> exits (Windows has no SIGTERM for a process we didn't start)

The model stays loaded and warmed up, so a request costs only inference time.
"""

import gc
import glob
import http.client
import json
import os
import socket
import subprocess
import sys
import threading
import time
from concurrent.futures import ThreadPoolExecutor
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from urllib.parse import unquote

import numpy as np

SAMPLE_RATE = 16000

# Set in the helper process that an engine starts to load its slow-to-load, faster version.
IS_HELPER = os.environ.get("MURMUR_HELPER") == "1"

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


def serve(engine: str, model_name: str, port: int, load, transcribe, device=lambda state: "?", has_faster=None):
    """load() -> state; transcribe(state, audio: np.float32[N], opts: dict) -> str
    has_faster() -> True if load() gives a faster version in a helper process (IS_HELPER). It has to be a separate
    process: PyTorch can't compile on one thread while another runs the model."""
    status = {"ready": False, "engine": engine, "model": model_name, "device": "", "error": None, "optimizing": False}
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

    def _parent_watch():
        """The helper's stdin is a pipe held by the engine: it closes when the engine goes, however it goes."""
        try:
            while os.read(0, 1):
                pass
        except OSError:
            pass
        os._exit(0)

    threading.Thread(target=_parent_watch if IS_HELPER else _idle_watch, daemon=True).start()

    def _load():
        try:
            t = time.perf_counter()
            holder["state"] = load()
            # Warm up across clip lengths: first calls compile kernels and size caches. Odd lengths matter:
            # whole seconds alone left a compiled decoder guard (encoder length vs 8/64 frames) that a
            # 1.2 s clip broke later, costing a ~75 s recompile in the middle of a dictation.
            rng = np.random.default_rng(0)
            faster = not IS_HELPER and has_faster is not None and has_faster()
            for secs in (1, 6) if faster else (1, 3, 6, 10, 20, 1.2, 2.7, 4.3, 7.9, 1, 6):
                noise = (rng.standard_normal(int(SAMPLE_RATE * secs)) * 0.05).astype(np.float32)
                transcribe(holder["state"], noise, {"language": "en", "mode": "clean", "prompt": ""})
            status["device"] = device(holder["state"])
            if IS_HELPER and os.name == "nt":  # loaded at low priority; answers at the engine's own
                import ctypes
                k32 = ctypes.windll.kernel32
                k32.GetCurrentProcess.restype = ctypes.c_void_p
                k32.SetPriorityClass(ctypes.c_void_p(k32.GetCurrentProcess()), 0x8000)  # ABOVE_NORMAL
            status["optimizing"] = faster
            status["ready"] = True
            if faster:
                threading.Thread(target=_start_helper, daemon=True).start()
            print(f"[{engine}] ready on {status['device']} in {time.perf_counter() - t:.1f}s on :{port}", flush=True)
        except Exception as e:  # surfaced through /health
            status["error"] = repr(e)
            print(f"[{engine}] load failed: {e!r}", flush=True)

    def _start_helper():
        proc = None
        try:
            t = time.perf_counter()
            with socket.socket() as s:
                s.bind(("127.0.0.1", 0))
                helper_port = s.getsockname()[1]
            flags = subprocess.CREATE_NO_WINDOW | subprocess.BELOW_NORMAL_PRIORITY_CLASS if os.name == "nt" else 0
            proc = subprocess.Popen(
                [sys.executable, "-I", os.path.abspath(sys.argv[0])], stdin=subprocess.PIPE, creationflags=flags,
                env={**os.environ, "MURMUR_HELPER": "1", "PORT": str(helper_port)})
            holder["proc"] = proc  # keeps the pipe open
            while True:
                time.sleep(0.5)
                if proc.poll() is not None:
                    raise RuntimeError(f"helper exited with {proc.returncode}")
                try:
                    c = http.client.HTTPConnection("127.0.0.1", helper_port, timeout=5)
                    c.request("GET", "/health")
                    h = json.loads(c.getresponse().read())
                    c.close()
                except (OSError, http.client.HTTPException):
                    continue
                if h["error"]:
                    raise RuntimeError(h["error"])
                if h["ready"]:
                    break
            status["device"] = h["device"]
            holder["helper"] = helper_port
            worker.submit(_unload).result()
            print(f"[{engine}] faster version took over after {time.perf_counter() - t:.1f}s: {h['device']}", flush=True)
        except Exception as e:  # this process keeps answering
            print(f"[{engine}] no faster version: {e!r}", flush=True)
            if proc:
                proc.kill()
                proc.stdin.close()
        finally:
            status["optimizing"] = False

    def _unload():
        """Frees this process's copy of the model once the helper answers."""
        holder.pop("state", None)
        gc.collect()
        if "torch" in sys.modules:
            sys.modules["torch"].cuda.empty_cache()
        if os.name == "nt":  # from here on this process only passes requests along: hand its ~1.5 GB of RAM back
            import ctypes
            k32 = ctypes.windll.kernel32
            k32.GetCurrentProcess.restype = ctypes.c_void_p
            k32.SetProcessWorkingSetSize(ctypes.c_void_p(k32.GetCurrentProcess()), ctypes.c_size_t(-1), ctypes.c_size_t(-1))

    def _here(audio, opts):
        if "state" not in holder:
            if holder.get("helper"):
                return None  # the helper took over while this request was queued
            holder["state"] = load()
            status["device"] = device(holder["state"])
        return transcribe(holder["state"], audio, opts) or ""

    def _infer(raw, headers, audio, opts):
        while True:
            helper = holder.get("helper")
            if helper:
                try:
                    c = http.client.HTTPConnection("127.0.0.1", helper, timeout=170)
                    c.request("POST", "/transcribe", raw, {k: v for k, v in headers.items() if k.startswith("X-")})
                    r = c.getresponse()
                    body = json.loads(r.read())
                    c.close()
                    if r.status == 200:
                        return body["text"]
                    raise RuntimeError(body.get("error"))
                except Exception as e:  # load the model here again and carry on
                    print(f"[{engine}] helper failed: {e!r}; answering without it", flush=True)
                    holder["helper"] = None
                    holder["proc"].kill()
            text = worker.submit(_here, audio, opts).result()
            if text is not None:
                return text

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
                text = _infer(raw, self.headers, audio, opts)
            except Exception as e:
                print(f"[{engine}] transcribe failed: {e!r}", flush=True)
                return self._send(500, {"error": repr(e)})
            ms = (time.perf_counter() - t) * 1000
            secs = audio.size / SAMPLE_RATE
            if not IS_HELPER:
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
