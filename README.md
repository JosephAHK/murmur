<div align="center">

<img src="docs/hero.png" alt="Murmur: hold a key, talk, let go." width="100%">

# Murmur

**Dictation for Mac and Windows that keeps up with you.**<br>
Hold a key, talk, let go. The text lands at your cursor about **50 ms** later.<br>
It runs on four open speech models, entirely on your computer.

[![Download for Mac](https://img.shields.io/badge/Download-Murmur%20for%20Mac-5b45f9?style=for-the-badge&logo=apple&logoColor=white)](https://github.com/JosephAHK/murmur/releases/latest)
[![Download for Windows](https://img.shields.io/badge/Download-Murmur%20for%20Windows-5b45f9?style=for-the-badge&logo=windows&logoColor=white)](https://github.com/JosephAHK/murmur/releases/tag/windows-v1.0.2)

![macOS 14+](https://img.shields.io/badge/macOS-14%2B-111?logo=apple)
![Apple Silicon](https://img.shields.io/badge/Apple%20Silicon-M1%E2%80%93M5-111)
![SwiftUI](https://img.shields.io/badge/SwiftUI-native-0a84ff?logo=swift&logoColor=white)
![MLX](https://img.shields.io/badge/inference-MLX-7d4cdb)
![Windows 10/11](https://img.shields.io/badge/Windows-10%20%2F%2011-111?logo=windows)
![NVIDIA CUDA](https://img.shields.io/badge/NVIDIA-CUDA-76b900?logo=nvidia&logoColor=white)
![License: MIT](https://img.shields.io/badge/license-MIT-2ea44f)
![On-device](https://img.shields.io/badge/audio-never%20leaves%20your%20computer-e76624)

</div>

---

## Contents

- [Why Murmur](#why-murmur)
- [Install](#install)
- [Using it](#using-it)
- [Writing your way](#writing-your-way)
- [The models](#the-models)
- [How it gets to ~50 ms](#how-it-gets-to-50-ms)
- [A tour of the app](#a-tour-of-the-app)
- [Settings reference](#settings-reference)
- [Benchmark it yourself](#benchmark-it-yourself)
- [Bring your own model](#bring-your-own-model)
- [Build from source](#build-from-source)
- [Privacy](#privacy)
- [Troubleshooting](#troubleshooting)
- [Roadmap](#roadmap)
- [Credits and licenses](#credits-and-licenses)

---

## Why Murmur

Most dictation tools make you wait twice. There's a pause after you press while they wake up the
microphone and open a connection, and another after you let go while the audio goes to a server
and comes back. A second and a half each way is common, and it's enough to break your train of thought.

Murmur removes both waits:

| | Typical cloud dictation | **Murmur** |
|---|---|---|
| Press → recording | ~1–1.5 s | **0 ms.** The mic is already open and keeps the last 300 ms |
| Release → text (short phrase) | ~1–1.5 s | **≈ 40–50 ms** |
| Release → text (a minute of talking) | grows with length | **≈ 100 ms.** Pauses are transcribed while you talk |
| Where your voice goes | a server | **nowhere.** Inference runs on your Mac's or PC's GPU |
| Price | subscription | free, MIT licensed |

<p align="center"><img src="docs/states.png" alt="The floating pill: listening, hands-free, transcribing, inserted" width="100%"></p>

## Install

### Mac

1. **Download** the latest `Murmur-x.y.z.dmg` from [Releases](https://github.com/JosephAHK/murmur/releases/latest), open it, and drag **Murmur** into **Applications**.
2. **Open it the first time.** Builds aren't notarized by Apple yet (see [Roadmap](#roadmap)), so macOS stops the first launch with *"Murmur" Not Opened*. Click **Done**, then either:
   - open **System Settings › Privacy & Security**, scroll down to *"Murmur" was blocked* and click **Open Anyway** (macOS 15 and later no longer allow right-click › Open), or
   - run this once in Terminal:
     ```bash
     xattr -dr com.apple.quarantine /Applications/Murmur.app
     ```
3. **Follow the welcome window.** It asks for:
   - **Microphone**, to hear you.
   - **Accessibility**, for the global shortcut, reading the characters around your cursor, and pasting. Switch Murmur on in the list that opens.
   - **A model.** One click installs Cohere Transcribe 2 Nano, about 1 GB, with a progress bar. Murmur sets up its own private Python with [uv](https://github.com/astral-sh/uv), so you don't need Python, Homebrew, git or Xcode. Everything goes into `~/Library/Application Support/Murmur`.

Then hold **right ⌥** (or any shortcut you set) and talk. The whole first run takes about a minute on a fast connection.

Murmur needs an Apple Silicon Mac (M1 or later) with macOS 14 Sonoma or newer.
It's developed and measured on an M5 with 16 GB.

### Windows

1. **Download** `Murmur-x.y.z-windows-x64.exe` from [Murmur for Windows](https://github.com/JosephAHK/murmur/releases/tag/windows-v1.0.2) and run it. It isn't code-signed yet, so if SmartScreen says *"Windows protected your PC"*, click **More info › Run anyway**. No admin rights needed.
2. It **installs itself** (Start menu, desktop, *Settings › Apps*, opens at login) and the welcome window sets up the speech model, NVIDIA Parakeet, on its own. No Python, .NET or anything else to install first.

Then hold **Left Ctrl + Left Shift** (or any shortcut you set) and talk. Murmur for Windows needs Windows 10 (1809+) or 11, x64; an NVIDIA GPU makes it fast, and it also runs on the CPU. Its models, latencies and details are in [windows/README.md](windows/README.md).

## Using it

| Gesture | What happens |
|---|---|
| **Hold** your shortcut, talk, **release** | Text is typed at the cursor in whatever app you're in |
| **Tap** and say one word | It works the same: there's no minimum length |
| **Double-tap** (a silent tap, then press again) | Hands-free: talk with your hands off the keyboard; press once to finish |
| **Esc** while recording | Cancel; nothing is typed |
| Hold the shortcut and press another key | Treated as a normal shortcut (⌘⇧4, ⌥E…), and the dictation is dropped |
| Say **"new line"** / **"new paragraph"** | A line break, or a blank line |
| Say a **snippet** phrase on its own | The saved text is typed instead (see [Writing your way](#writing-your-way)) |

**Any shortcut you like.** In Settings, click the shortcut field and press whatever you want to hold:
- **Modifiers on their own**, such as ⌘⇧ or ⌃⌥. A single modifier is tied to one side, so "right ⌥" leaves the left Option key free.
- **Modifiers plus a key**, such as ⌥Space or ⌃`. The key is swallowed, so it never types.
- **A special key on its own**, such as F5 or F13.

There are presets for the common choices, and your current shortcut is paused while you record a new one. The default is right ⌥.

**Fit to cursor.** When you press, Murmur reads a few characters on either side of the cursor through Accessibility.
It then adds a space when you're right after a word and capitalizes after a full stop or in an empty field.
It lower-cases a sentence-start capital when you're mid-sentence, unless the word is "I" or one of your Dictionary words.
It also drops the closing period when you're dictating into the middle of a line.
This works in Electron and Chromium apps too: Murmur switches their accessibility tree on for you.

## Writing your way

| | |
|---|---|
| **Dictionary** | Names and terms that should always come out right. They're never lower-cased, and Whisper gets them as a hint. Murmur suggests names it has heard you say more than once |
| **Replacements** | When a model hears "git hub", write "GitHub". Whole words, any case, and tolerant of spaces and hyphens |
| **Snippets** | Say "meeting link" (or "insert meeting link") on its own and the saved block is typed: a signature, an address, a URL |
| **Styles** | **Standard** cleans up and fits the cursor. **Casual** starts lower-case with no final period. **Formal** always starts with a capital and ends with punctuation. **Raw** types exactly what the model wrote, for terminals and code. Pick a default, then override it per app: Slack casual, Mail formal, Terminal raw |
| **Cleanup** | "um" and "uh" are removed, or keep everything verbatim |

## The models

All four run through the same protocol and can be swapped from the menu bar mid-sentence.
Each lives in its own folder with its own Python environment, so they never conflict.

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/latency-dark.svg">
  <img src="docs/latency-light.svg" alt="Release to text latency: Cohere Transcribe 2 Nano 39 ms short / 111 ms for 50 s; Parakeet 45 / 101; Cohere Transcribe 2 96 / 182; Whisper large-v3-turbo 386 / 503" width="100%">
</picture>

| Model | Params · precision | Languages | 1.7 s phrase | 6 s sentence | 50 s dictation | Memory |
|---|---|---|---:|---:|---:|---:|
| **Cohere Transcribe 2 Nano** (default) | 450M · bf16 | 14 | **39 ms** | **71 ms** | 111 ms | ~1.3 GB |
| **NVIDIA Parakeet TDT v2** | 600M · fp32 | English | 45 ms | 79 ms | **101 ms** | ~2.8 GB |
| **Cohere Transcribe 2** | full · bf16 | 14 | 96 ms | 175 ms | 182 ms | ~5 GB |
| **Whisper large-v3-turbo** | 809M · fp16 | 99 | 386 ms | 445 ms | 503 ms | ~2 GB |

<sub>Measured from key release to text, median of 5, with one model loaded at a time on an Apple M5 / 16 GB.
Short and medium clips come from `bench/bench.py`. The 50 s figure comes from `Murmur --selftest`, which plays speech into the recorder at
real-time speed with pause-chunking on. Every model transcribed the test clips with 0–3% word error rate.
Whisper is the slowest here because it always processes a fixed 30-second window, however short the clip.</sub>

**Which one should I use?**
- **Nano** is the best all-rounder: the fastest on short phrases, multilingual, with a native "clean" mode that drops fillers.
- **Parakeet** is the fastest on long English dictation and transcribes numbers and names well.
- **Cohere Transcribe 2** is the most accurate Cohere model, if you have the memory to spare. On a 16 GB Mac with a lot open, it can slow down.
- **Whisper** covers 99 languages, and it's the only model that takes your vocabulary list as a prompt.

The surest way to choose: dictate for a day, then open a recording in **History** and click **Benchmark other models**.

## How it gets to ~50 ms

```mermaid
flowchart LR
    K[Hotkey<br/>CGEventTap] -->|press| R
    M[Mic<br/>AVAudioSinkNode<br/>~10 ms IO cycles] --> P[Pre-roll ring<br/>last 2 s]
    P --> R[Recorder<br/>20 ms VAD frames]
    R -->|pause after 4 s| C[Chunk pipeline<br/>in order, with context]
    R -->|release| C
    C -->|float32 PCM over localhost| E[(Engine server<br/>model resident + warmed)]
    E --> C
    C --> T[Text pipeline<br/>commands · fillers · replacements · fit to cursor]
    X[AX context<br/>read at press] --> T
    T --> I[Insert<br/>paste + clipboard restore]
```

Every millisecond is accounted for:

1. **The microphone never sleeps.** An `AVAudioSinkNode` receives samples on every IO cycle (about 10 ms) and doesn't batch them into
   the 100 ms buffers an audio tap would, so the last syllable has already arrived when your finger comes up. A 2-second
   ring buffer always holds the recent past, and each recording starts **300 ms before you pressed**, so the first word isn't clipped.
2. **The model never sleeps either.** Each engine is a small resident HTTP server holding its model in GPU memory.
   It's warmed up at five clip lengths on start, so the first dictation is as fast as the hundredth. MLX streams are
   thread-local, so one dedicated thread owns all inference.
3. **Pause-chunking.** While you hold the key, a 20 ms energy-based voice-activity detector (VAD) tracks an adaptive noise floor.
   Once you've spoken for at least 4 seconds, the next pause of about ⅓ second cuts a chunk at its midpoint. The chunk goes
   straight to the model while you keep talking. When you release, only the stretch since your last pause is left,
   so a minute of dictation comes back as fast as a sentence. Chunks are transcribed in order, and each gets the text so far as context
   (Whisper uses it as a prompt). If you go 25 s without a pause, Murmur cuts at the quietest point instead.
4. **No work at release that could happen earlier.** The cursor context is read through Accessibility the moment you
   press, on a background thread. At release, Murmur only transcribes the last chunk, cleans up the text, and pastes.
5. **Nothing goes over the network.** Audio travels as raw float32 PCM to `127.0.0.1`, so there's no encoding and no TLS.
6. **The paste can't trip on your modifier key.** If your hotkey is a modifier, Murmur waits until it's physically released, so ⌘V doesn't become ⌥⌘V.
   Pasted text is marked transient, so clipboard managers skip it, and your previous clipboard is put back 0.6 s later.

## A tour of the app

Murmur lives in the menu bar. **Open Murmur** brings up its main window, which follows the light theme with a purple accent.
While that window is open Murmur has a Dock icon; close it and Murmur goes back to the menu bar only.

<p align="center"><img src="docs/home.png" alt="Home: words dictated, speaking speed, time saved, last 30 days, recent dictations" width="100%"></p>

**Home.** It shows how much you've dictated, how fast you speak compared with your typing, and how much time that saved.
Below that are the last 30 days (hover a bar for the day's count) and your recent dictations with the app each went into.
Hover a dictation to copy it or delete it with ✕.

<table>
<tr>
<td width="50%" valign="top"><img src="docs/home-start.png" alt="Getting started"><br>
<b>Getting started.</b> Until you've dictated a few times, Home shows a practice box, a checklist that ticks itself off (permissions, a model, your first sentence, your words, a style, your shortcut) and things to try.</td>
<td width="50%" valign="top"><img src="docs/home-models.png" alt="Models"><br>
<b>Models.</b> One card per model, saying what it's best at, how fast it usually is for <i>you</i>, and how much memory it uses. Install, load and switch here.</td>
</tr>
<tr>
<td valign="top"><img src="docs/home-history.png" alt="History"><br>
<b>History.</b> Everything you've said, grouped by day and searchable. Play the recording back (and stop it), copy it, delete it with ✕, or clear everything. <b>Benchmark other models</b> runs the same recording through each model, one at a time and after a warm-up, so the timings are fair.</td>
<td valign="top"><img src="docs/home-dictionary.png" alt="Dictionary"><br>
<b>Dictionary.</b> Your words as chips, suggestions taken from what you've said, and replacements.</td>
</tr>
<tr>
<td valign="top"><img src="docs/home-style.png" alt="Style"><br>
<b>Style.</b> Click a card to set the default, then give individual apps their own style.</td>
<td valign="top"><img src="docs/home-snippets.png" alt="Snippets"><br>
<b>Snippets.</b> A trigger phrase and the text it types.</td>
</tr>
<tr>
<td valign="top"><img src="docs/home-settings.png" alt="Settings"><br>
<b>Settings.</b> General, Microphone and Writing, including the shortcut recorder.</td>
<td valign="top"><img src="docs/menu.png" alt="Menu bar panel" width="70%"><br>
<b>Menu bar.</b> Switch models, see the last result and how long it took, and open the main window.</td>
</tr>
</table>

## Settings reference

| Setting | Default | Notes |
|---|---|---|
| Hold to talk | right ⌥ | Any shortcut: modifiers alone, modifiers + key, or a lone F-key. Presets include ⌘⇧ |
| Double-tap for hands-free | on | A silent tap, then press again within 0.45 s |
| Model / Language | Cohere Transcribe 2 Nano / English | Or `Detect automatically` |
| How text goes in | Paste | Or *Type keystrokes* for fields that block paste (newlines become ⇧↩) |
| Put my clipboard back | on | Your clipboard is restored after the paste |
| Show words as I talk | on | Text from finished chunks appears above the pill |
| Microphone | System default | Follows the system default when it changes. Pick the built-in mic if you use AirPods for audio |
| Keep the microphone ready | on | Zero wake-up delay. macOS shows the orange mic dot |
| Audio before press / after release | 300 ms / 60 ms | So the first and last words are never cut off |
| Transcribe while I'm still talking | on | Pause-chunking |
| Keep recordings in History | on | Needed for replay and benchmarks. Stays on your computer |
| Fit to cursor / remove fillers / spoken line breaks | on | |
| Default style | Standard | Per-app overrides on the Style page |
| My typing speed | 40 wpm | Used for "saved vs typing" |
| Keep every model loaded | off | Instant switching; needs about 11 GB for all four |
| Open at login / show the window at start | off / on | |

## Benchmark it yourself

```bash
# Latency and word error rate per model on generated speech (each model loaded alone)
python3 bench/bench.py
python3 bench/bench.py parakeet cohere-nano            # just some
python3 bench/bench.py ~/some.wav history/audio/*.f32  # your own recordings

# 16 text checks (cleanup, replacements, snippets, styles) + a real-time replay of 50 s of speech
# through the recorder, release → text with pause-chunking on and off, for every installed model
app/build/Murmur.app/Contents/MacOS/Murmur --selftest [engine…]
```

## Bring your own model

An engine is a folder in `engines/` with five files. Murmur finds it once it's listed in `allEngines` in `Engines.swift`, and it shows up on the Models page.

| File | Purpose |
|---|---|
| `server.py` | `load()` returns your model; `transcribe(model, audio, opts)` returns text. `audio` is float32 mono at 16 kHz |
| `engine_http.py` | The shared server: health, warm-up, a single inference thread. Copy it unchanged |
| `requirements.txt` | Pinned packages for the engine's own venv |
| `models.txt` | Hugging Face repos to download at install |
| `run.sh` | Starts the server, offline, with `HF_HOME` pointing at Murmur's own model folder |

```python
# engines/my-model/server.py
import os
from engine_http import serve

def load():
    from my_asr import Model
    return Model.from_pretrained("me/my-asr")

def transcribe(model, audio, opts):          # opts: language, mode ("clean"|"verbatim"), prompt
    return model.transcribe(audio, language=opts["language"]).text

serve("my-model", "me/my-asr", int(os.environ.get("PORT", 8715)), load, transcribe)
```

The wire protocol is two endpoints, if you'd rather write the server in another language:

```http
GET  /health       → {"ready": true, "engine": "my-model", "model": "me/my-asr", "error": null}
POST /transcribe   body: little-endian float32 PCM, 16 kHz mono
                   headers: X-Language, X-Mode (clean|verbatim), X-Prompt (percent-encoded)
                   → {"text": "…", "ms": 41.2, "audio_s": 1.7}
```

`engines/install.sh <name>` installs `uv` if needed, creates the venv, installs the pinned requirements and downloads the weights.
It reports `STEP …` lines, which the app shows as install progress.

## Build from source

**Windows:** one script, `windows\build.ps1`; see [windows/README.md › Build from source](windows/README.md#build-from-source).

**Mac:**

```bash
git clone https://github.com/JosephAHK/murmur && cd murmur
engines/install.sh cohere-nano        # or parakeet, cohere-2, whisper
app/build.sh                          # builds app/build/Murmur.app and launches it
```

Builds made with `app/build.sh` read engines, models and history from the checkout itself, so you can hack on an engine
and restart it from Settings › Engines. Code signing uses `MURMUR_SIGN_IDENTITY` if set, or else the first
code-signing identity in your keychain. A stable identity keeps the Microphone and Accessibility grants across rebuilds;
ad-hoc signing makes macOS ask again each time.

```bash
scripts/render-docs.sh                # regenerate the icon, screenshots and charts in docs/ from the real views
scripts/release.sh 1.0.0              # dist/Murmur-1.0.0.dmg + .zip + SHA256SUMS
```

The release build compiles from a clean copy at a neutral path, bundles the engine sources (no venvs or weights),
and refuses to package if the local username appears anywhere in the binary or bundle.

```
murmur/
├── app/                 SwiftUI menu-bar app (Swift Package)
│   └── Sources/Murmur/  Audio · Recorder · Hotkey · Insert · TextPipeline · Engines · Overlay · History · HomeView (main window)
├── engines/             one folder per model + install.sh
├── bench/               bench.py
├── scripts/             bundle · release · render-docs · charts
└── docs/                README images and the app icon
```

## Privacy

- **Audio never leaves your computer.** Engines listen on `127.0.0.1` only and run with `HF_HUB_OFFLINE=1`.
- **The network is used for installs only:** `uv`, Python packages and model weights, from PyPI, GitHub and Hugging Face.
- **History is local and yours to delete:** `history/history.json` plus raw audio in `history/audio/`.
  Delete one item with ✕ or clear everything from History or Settings › Microphone. Or turn off *Keep recordings in History*.
- **The log records events, not words.** `logs/murmur.log` holds key presses, audio-device changes, permission changes and errors, never what you said.
- **Accessibility is used narrowly:** to read a few characters around the cursor, switch on Chromium and Electron accessibility trees,
  watch for your shortcut, and post ⌘V. Murmur doesn't read the rest of the screen.

## Troubleshooting

| Symptom | Fix |
|---|---|
| Nothing happens when I hold the shortcut | System Settings › Privacy & Security › **Accessibility**. Remove any old Murmur entry, then add and enable the current one. The shortcut works within a second, with no restart |
| "Microphone permission needed" | Privacy & Security › **Microphone** › enable Murmur |
| *"Murmur" Not Opened* or "damaged" on first launch | System Settings › Privacy & Security › **Open Anyway**, or `xattr -dr com.apple.quarantine /Applications/Murmur.app` (builds aren't notarized yet) |
| The audio sounds sped up or garbled | Usually the mic switched (a headset connected) or changed sample rate. Murmur watches for both and rebuilds the audio path within about 2 seconds. Check *Microphone* in Settings |
| Whisper types "Thank you" or "You" | It invents those on near-silence. Murmur drops them when the clip had almost no speech, so try again a little louder |
| AirPods sound bad while Murmur runs | Keeping the mic ready holds Bluetooth headsets in call mode. Choose the built-in mic, or turn off *Keep the microphone ready* |
| Another dictation app grabs the same shortcut | Record a different shortcut for one of them |
| Fn opens the emoji picker | Keyboard settings › *Press 🌐 key to* › **Do Nothing** |
| The first or last word is clipped | Raise *Audio before press* or *after release* in Settings › Microphone |
| A model won't start | Models page › Retry. Its log is in `logs/<model>.log`. Reinstall with `engines/install.sh <name>` |
| The full Cohere model is slow | It needs about 5 GB of memory. Close memory-heavy apps, or use Nano |

## Roadmap

The end state is dictation that feels like a keyboard: something you stop noticing.

**Speed**
- [ ] Streaming decoders (Parakeet's cache-aware streaming) so text appears word by word while you talk, with **0 ms** left at release
- [ ] Speculative decoding of the in-progress chunk every 500 ms, keeping the result if no new speech arrives
- [ ] Core ML / Neural Engine builds of every model, so the GPU stays free for everything else
- [ ] An in-process Swift engine (no Python), using MLX Swift

**Accuracy**
- [ ] Per-user vocabulary biasing for every model, not just Whisper (contextual biasing / shallow fusion)
- [x] Dictionary suggestions from names you say often
- [ ] Learning from corrections: when you fix a word right after dictating, offer it as a replacement
- [ ] Ensemble mode: run two models in parallel and arbitrate differences with confidence scores

**Writing**
- [x] Per-app styles: casual in Slack, formal in Mail, raw in terminals
- [ ] Code-aware style: identifiers in camelCase or snake_case, symbols spoken by name
- [ ] Optional on-device rewrite with a small local LLM ("make this friendlier"), off by default and never in the latency path
- [ ] Voice commands: "delete that", "select last sentence", "send"
- [x] Snippets: say a trigger, insert a saved block
- [ ] Snippets with placeholders that fill in the date, the clipboard or the selected text

**Platform**
- [ ] Developer ID signing and notarization, Sparkle auto-updates, a Homebrew cask
- [ ] A Shortcuts and AppleScript API, plus a local HTTP API for other apps
- [ ] iPhone and iPad keyboard extension sharing the same engines over the local network

## Credits and licenses

Murmur is MIT licensed (see [LICENSE](LICENSE)). The models are their authors' work, under their own licenses:

| Model | Authors | License |
|---|---|---|
| [Cohere Transcribe 2 / Nano](https://huggingface.co/CohereLabs/cohere-transcribe-2.0-nano) | Cohere, Cohere Labs | Apache 2.0 |
| [Parakeet TDT 0.6B v2](https://huggingface.co/nvidia/parakeet-tdt-0.6b-v2) | NVIDIA | CC-BY-4.0 |
| [Whisper large-v3-turbo](https://huggingface.co/openai/whisper-large-v3-turbo) | OpenAI | MIT |

The models run on [MLX](https://github.com/ml-explore/mlx), [mlx-audio](https://github.com/Blaizzy/mlx-audio),
[parakeet-mlx](https://github.com/senstella/parakeet-mlx) and [mlx-whisper](https://github.com/ml-explore/mlx-examples),
using the MLX conversions published by the [mlx-community](https://huggingface.co/mlx-community). Python environments are managed by
[uv](https://github.com/astral-sh/uv).

<div align="center"><br><img src="docs/icon.png" width="96" alt=""><br><sub>Made for people who think faster than they type.</sub></div>
