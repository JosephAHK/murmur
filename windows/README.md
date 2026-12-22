# Murmur for Windows

A Windows port of Murmur: hold a key, talk, let go, and the text lands at your cursor. Same features and
look as the macOS app, rebuilt natively for Windows. It lives entirely in this `windows/` folder; the macOS
app (`app/`, `engines/`, `scripts/`) is untouched.

## Install

1. **Download** `Murmur-x.y.z-windows-x64.exe` from [Releases](https://github.com/JosephAHK/murmur/releases)
   (the one titled *Murmur … for Windows*).
2. **Run it.** Builds aren't code-signed yet, so Windows SmartScreen may say *"Windows protected your PC"*:
   click **More info › Run anyway**. No admin rights are needed.
3. It **installs itself** to `%LOCALAPPDATA%\Programs\Murmur`, adds Murmur to the Start menu, the desktop and
   *Settings › Apps* (for uninstalling), and starts at login (turn that off in Settings › General).
   Running a newer download later replaces it in place; an older one never downgrades it.
4. **That's it.** The welcome window sets up the speech model by itself (NVIDIA Parakeet, about 3 GB with an
   NVIDIA GPU) and moves on to Home once the microphone and model are ready. Murmur sets up its own private
   Python with [uv](https://github.com/astral-sh/uv): you don't need Python, .NET, git or anything else installed.
   Models, logs and history live in `%LOCALAPPDATA%\Murmur`.

Needs Windows 10 (1809+) or 11, x64. An NVIDIA GPU makes it fast; without one, every model runs on the CPU.

To uninstall: *Settings › Apps › Murmur › Uninstall*, which also offers to delete the models and history.

**Build from source instead:** see [Build from source](#build-from-source).

## Using it

Everything works as on the Mac: hold the shortcut (default **Left Ctrl + Left Shift**), talk, let go. Double-tap for
hands-free, Esc cancels, holding the shortcut and pressing another key is treated as a normal shortcut.
Fit to cursor (through UI Automation), Dictionary, Replacements, Snippets, per-app Styles, the optional
Prompt rewrite (keys in Windows Credential Manager), History with replay and benchmarks: all the same.

Shortcut presets: Left Ctrl + Left Shift, Right Ctrl, Right Alt, Ctrl + Win, Ctrl + Shift, Ctrl + Space,
Caps Lock, or record any other. Alt and Win shortcuts don't open menus or Start when released.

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
(about 2–4 minutes once, then 2–4 minutes per start from the cache). You don't wait for that: they answer within
seconds of starting, a little slower, and switch to the compiled version by themselves when it's ready.

## Build from source

Everything builds with one PowerShell script. You need:

- **Windows 10 (1809+) or 11, x64**, with Windows PowerShell 5.1 (built in).
- **[git](https://git-scm.com/download/win)** to get the code (or download the repo as a ZIP from GitHub).
- **An internet connection.** The **.NET 10 SDK** is installed for your user automatically if it's missing
  (about 250 MB, into `%LOCALAPPDATA%\Microsoft\dotnet`, no admin). NuGet packages come from nuget.org.

Nothing else: no Visual Studio, no Python. The speech engines' Python is set up by the app itself, at run time.

**1. Get the code**

```powershell
git clone https://github.com/JosephAHK/murmur
cd murmur
```

**2. Build**

```powershell
# Release: one self-contained exe, as published
powershell -ExecutionPolicy Bypass -File windows\build.ps1
#   → windows\dist\Murmur-1.0.0-windows-x64.exe  and  SHA256SUMS-windows-1.0.0.txt

# Stamp a version
powershell -ExecutionPolicy Bypass -File windows\build.ps1 -Version 1.0.1

# Quick debug build, then run it in place (doesn't install itself)
powershell -ExecutionPolicy Bypass -File windows\build.ps1 -Debug -Run
#   → windows\app\bin\Debug\net10.0-windows10.0.19041.0\win-x64\Murmur.exe
```

**3. Install or run**

Run the release exe and it installs itself like the download does. Or build and install in one step:

```powershell
powershell -ExecutionPolicy Bypass -File windows\install.ps1
```

**Test and benchmark**

```powershell
$exe = "windows\app\bin\Debug\net10.0-windows10.0.19041.0\win-x64\Murmur.exe"
& $exe --selftest none        # text pipeline, hotkey, silence checks (no model needed)
& $exe --selftest parakeet    # plus a real-time speech replay through an installed engine
python windows\bench\bench.py   # latency + word error rate per installed engine (any Python 3.9+)
```

**Work on an engine**

```powershell
powershell -ExecutionPolicy Bypass -File windows\engines\install.ps1 whisper   # venv + packages + weights
powershell -ExecutionPolicy Bypass -File windows\engines\run.ps1 whisper       # run it by hand, logs to the console
```

The app unpacks the engine sources it was built with into `%LOCALAPPDATA%\Murmur\engines` (`MURMUR_HOME`
moves that whole folder), and restarts any engine whose files changed. Murmur's CI builds the Windows app and
runs `--selftest none` on every push (`.github/workflows/build.yml`).

```
windows/
├── app/          C# / WPF tray app (.NET 10): Core (audio, hotkey hook, recorder, engines, insert, installer)
│                 and UI (pages, pill overlay, tray panel, welcome)
├── engines/      one folder per model (server.py, requirements, models.txt) + install.ps1 / run.ps1
├── bench/        bench.py
├── build.ps1     build from source (→ windows\dist)
└── install.ps1   build + install for this user
```

## Troubleshooting

| Symptom | Fix |
|---|---|
| "Windows is blocking the microphone" | Settings › Privacy › Microphone › turn on *Let desktop apps access your microphone* |
| Nothing is typed into an app running as administrator | Windows blocks input from normal apps into elevated ones. Run that app normally, or Murmur as administrator |
| A model won't start | Models page › ⋯ › Open log, or Reinstall. Logs are in `%LOCALAPPDATA%\Murmur\logs` |
| Your PC won't sleep | Keep *Close it when I'm away* on (Settings › Microphone): the warm mic closes after 10 idle minutes |
