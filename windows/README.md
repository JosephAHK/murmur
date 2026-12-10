# Murmur for Windows

A Windows port of Murmur: hold a key, talk, let go, and the text lands at your cursor. Same features and
look as the macOS app, rebuilt natively for Windows. It lives entirely in this `windows/` folder; the macOS
app (`app/`, `engines/`, `scripts/`) is untouched.

## Install

```powershell
powershell -ExecutionPolicy Bypass -File windows\install.ps1
```

This builds a single self-contained `Murmur.exe` into `%LOCALAPPDATA%\Programs\Murmur`, adds a Start menu
shortcut and starts it at login. On first run the welcome window installs a speech model in one click.
Murmur sets up its own private Python with [uv](https://github.com/astral-sh/uv), so you don't need Python
installed. Models, logs and history live in `%LOCALAPPDATA%\Murmur`.

Needs Windows 10 or 11 (x64). An NVIDIA GPU makes it fast; without one, every model still runs on the CPU.

## Using it

Everything works as on the Mac: hold the shortcut (default **Right Ctrl**), talk, let go. Double-tap for
hands-free, Esc cancels, holding the shortcut and pressing another key is treated as a normal shortcut.
Fit to cursor (through UI Automation), Dictionary, Replacements, Snippets, per-app Styles, the optional
Prompt rewrite (keys in Windows Credential Manager), History with replay and benchmarks: all the same.

Shortcut presets: Right Ctrl, Right Alt, Ctrl + Win, Ctrl + Shift, Ctrl + Space, Caps Lock, or record any
other. Alt and Win shortcuts don't open menus or Start when released.

## The models on Windows

MLX is Apple-only, so each model runs on the best Windows backend for it, over the same localhost protocol:

| Model | Backend | 2.9 s phrase | 7 s sentence | 23 s dictation |
|---|---|---:|---:|---:|
| **NVIDIA Parakeet TDT v2** (default) | ONNX Runtime, CUDA | **30 ms** | **58 ms** | **113 ms** |
| Cohere Transcribe 2 Nano | PyTorch + torch.compile, CUDA bf16 | 60 ms | 80 ms | 155 ms |
| Cohere Transcribe 2 | PyTorch + torch.compile, CUDA bf16 | 100 ms | 124 ms | 217 ms |
| Whisper large-v3-turbo | CTranslate2 (faster-whisper), CUDA fp16 | 122 ms | 149 ms | 244 ms |

<sub>Engine time, median of 5, RTX 3090, measured with `windows\bench\bench.py`. Every model transcribed the
test clips with 0% word error rate. A 55.7 s real-time replay through the recorder with Parakeet comes back
228 ms after release with pause-chunking on.</sub>

Parakeet is the default on Windows: it's the fastest here and loads in about 3 seconds, but it's English only.
Pick Cohere for 14 languages or Whisper for 99. The Cohere models compile their GPU kernels on first start
(about 2–4 minutes once, then ~45 s per start from the cache); until then they're simply "Loading".

## Build, test, benchmark

```powershell
dotnet build windows\app -c Debug                     # .NET 10 SDK
windows\app\bin\Debug\net10.0-windows10.0.19041.0\win-x64\Murmur.exe --selftest parakeet
python windows\bench\bench.py                         # latency + WER per installed engine
powershell -File windows\engines\install.ps1 whisper  # install an engine by hand
```

`--selftest` runs the text-pipeline and silence checks, then replays speech through the recorder in real
time. `Murmur.exe --page settings` opens a page in the running app.

```
windows/
├── app/          C# / WPF tray app (Core: audio, hotkey hook, recorder, engines, insert; UI: pages, pill, tray)
├── engines/      one folder per model (server.py, requirements, models.txt) + install.ps1 / run.ps1
├── bench/        bench.py
└── install.ps1   build + install
```

## Troubleshooting

| Symptom | Fix |
|---|---|
| "Windows is blocking the microphone" | Settings › Privacy › Microphone › turn on *Let desktop apps access your microphone* |
| Nothing is typed into an app running as administrator | Windows blocks input from normal apps into elevated ones. Run that app normally, or Murmur as administrator |
| A model won't start | Models page › ⋯ › Open log, or Reinstall. Logs are in `%LOCALAPPDATA%\Murmur\logs` |
| Your PC won't sleep | Keep *Close it when I'm away* on (Settings › Microphone): the warm mic closes after 10 idle minutes |
