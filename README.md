<div align="center">

<img src="docs/hero.png" alt="Murmur: hold a key, talk, let go." width="100%">

# Murmur

**Dictation for the Mac that keeps up with you.**<br>
Hold a key, talk, let go. The text lands at your cursor about **50 ms** later.<br>
It runs on four open speech models, entirely on your Mac.

[![Download](https://img.shields.io/badge/Download-Murmur%20for%20macOS-5b45f9?style=for-the-badge&logo=apple&logoColor=white)](https://github.com/JosephAHK/murmur/releases/latest)

![macOS 14+](https://img.shields.io/badge/macOS-14%2B-111?logo=apple)
![Apple Silicon](https://img.shields.io/badge/Apple%20Silicon-M1%E2%80%93M5-111)
![SwiftUI](https://img.shields.io/badge/SwiftUI-native-0a84ff?logo=swift&logoColor=white)
![MLX](https://img.shields.io/badge/inference-MLX-7d4cdb)
![License: MIT](https://img.shields.io/badge/license-MIT-2ea44f)
![On-device](https://img.shields.io/badge/audio-never%20leaves%20your%20Mac-e76624)

</div>

---

## Contents

- [Why Murmur](#why-murmur)
- [Install](#install)
- [Using it](#using-it)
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
| Where your voice goes | a server | **nowhere.** Inference runs on the Mac's GPU |
| Price | subscription | free, MIT licensed |

<p align="center"><img src="docs/states.png" alt="The floating pill: listening, hands-free, transcribing, inserted" width="100%"></p>

## Install

1. **Download** `Murmur-1.0.0.dmg` from [Releases](https://github.com/JosephAHK/murmur/releases/latest) and drag **Murmur** into **Applications**.
2. **Open it the first time.** Builds aren't notarized yet (see [Roadmap](#roadmap)), so macOS will refuse the first launch.
   Either right-click Murmur in Applications › **Open** › **Open**, or run:
   ```bash
   xattr -dr com.apple.quarantine /Applications/Murmur.app
   ```
3. **Follow the welcome window.** It asks for:
   - **Microphone**, to hear you.
   - **Accessibility**, for the global hotkey, reading the characters around your cursor, and pasting.
   - **A model.** One click installs Cohere Transcribe 2 Nano: a private Python environment and the weights,
     about 1 GB, into `~/Library/Application Support/Murmur`. Other models install from the menu bar.

Murmur needs an Apple Silicon Mac (M1 or later) with macOS 14 Sonoma or newer.
It's been developed and measured on an M5 with 16 GB.

## Using it

| Gesture | What happens |
|---|---|
| **Hold** Right Option, talk, **release** | Text is inserted at the cursor in whatever app you're in |
| **Tap** and say one word | It works the same: there's no minimum length |
| **Double-tap** (a silent tap, then press again) | Hands-free: keep talking with your hands off the keyboard; press once to finish |
| **Esc** while recording | Cancel; nothing is inserted |
| Hold the key and press another key | Treated as a shortcut (⌥E, ⌥←…) and the recording is dropped |
| Say **"new line"** / **"new paragraph"** | A line break, or a blank line |

The hotkey can be Right Option, Right Command, Right Control, Fn/Globe or Control+Option.
Text goes in as a paste (your clipboard is put back afterwards) or as typed keystrokes for fields that block paste.

**Fit to cursor.** When you press, Murmur reads up to three characters before the cursor and one after,
through Accessibility. It then adds a space if you're right after a word and capitalizes after a full stop or in an empty field.
It lower-cases a sentence-start capital when you're mid-sentence, unless the word is "I" or a name you've listed.
It also drops the trailing period when you're dictating into the middle of a line. This works in Electron and
Chromium apps too: Murmur switches on their accessibility tree for you.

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

The surest way to choose is to dictate for a day, then open **History & Compare** and run your own clips through all four.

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

<table>
<tr>
<td width="44%" valign="top">

**Menu bar.** Switch models with one click, see each model's typical latency from your own dictations, and
install models. The last result and its latency are always one glance away.

</td>
<td><img src="docs/menu.png" alt="Menu bar panel"></td>
</tr>
<tr>
<td valign="top">

**History & Compare.** Every dictation is saved with its audio and timings, plus the app it went into.
Replay any of them, or press **Compare all models** to run the same audio through every engine side by side.
Models that aren't loaded start for the comparison and stop afterwards, one at a time, so 16 GB is enough.

</td>
<td><img src="docs/history.png" alt="History and compare window"></td>
</tr>
<tr>
<td valign="top">

**Settings › General.** Hotkey, hands-free double-tap, model and language, verbatim or clean transcripts,
paste or type, clipboard restore, sounds, live preview, launch at login.

</td>
<td><img src="docs/settings.png" alt="General settings"></td>
</tr>
<tr>
<td valign="top">

**Settings › Text.** Fit-to-cursor, filler removal, spoken commands, a vocabulary hint, and whole-word replacements
for the names models always get wrong.

</td>
<td><img src="docs/settings-text.png" alt="Text settings"></td>
</tr>
<tr>
<td valign="top">

**Settings › Engines.** Install, start and stop each model and see its memory use. Open its log or its folder,
and see its typical and worst-case latency from your own dictations.

</td>
<td><img src="docs/settings-engines.png" alt="Engines settings"></td>
</tr>
<tr>
<td valign="top">

**First run.** Three steps with live checkmarks: microphone, accessibility, model.

</td>
<td><img src="docs/onboarding.png" alt="Welcome window"></td>
</tr>
</table>

## Settings reference

| Setting | Default | Notes |
|---|---|---|
| Hotkey | Right Option | Right ⌘ / Right ⌃ / Fn / ⌃⌥. For Fn, set *Keyboard › Press 🌐 key to* **Do Nothing** |
| Double-tap to lock | on | A silent tap, then press again, within 0.45 s |
| Model | Cohere Transcribe 2 Nano | Switching loads the new model before freeing the old one |
| Keep every model loaded | off | Instant switching; needs about 11 GB for all four |
| Language | en | Or `auto`, or any of the model's languages |
| Verbatim | off | Keep "um", false starts and repetitions |
| Insert method | Paste | Or *Type keystrokes* for fields that block paste (newlines become ⇧↩) |
| Restore clipboard | on | Your clipboard is put back after the paste |
| Keep the mic warm | on | Zero wake-up delay. macOS shows the orange mic dot |
| Input device | System default | Pick the built-in mic if you use AirPods for audio (see below) |
| Pre-roll | 300 ms | Audio kept from before you pressed |
| Tail | 60 ms | Audio kept after you release |
| Transcribe at pauses | on | Pause-chunking |
| Fit to cursor / fillers / spoken commands | on | |
| Vocabulary hint | empty | Comma-separated; used by Whisper as its prompt |
| Replacements | examples | Whole-word, case-insensitive, tolerant of spaces and hyphens |
| Save audio in history | on | Needed for replay and Compare. Stays on your Mac |

## Benchmark it yourself

```bash
# Latency and word error rate per model on generated speech (each model loaded alone)
python3 bench/bench.py
python3 bench/bench.py parakeet cohere-nano            # just some
python3 bench/bench.py ~/some.wav history/audio/*.f32  # your own recordings

# Text-pipeline unit checks + a real-time replay of 50 s of speech through the recorder,
# release → text with pause-chunking on and off, for every installed model
app/build/Murmur.app/Contents/MacOS/Murmur --selftest [engine…]
```

## Bring your own model

An engine is a folder in `engines/` with five files. Murmur finds it once it's listed in `allEngines` in `Engines.swift`.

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
│   └── Sources/Murmur/  Audio · Recorder · Hotkey · Insert · TextPipeline · Engines · Overlay · History · views
├── engines/             one folder per model + install.sh
├── bench/               bench.py
├── scripts/             bundle · release · render-docs · charts
└── docs/                README images and the app icon
```

## Privacy

- **Audio never leaves your Mac.** Engines listen on `127.0.0.1` only and run with `HF_HUB_OFFLINE=1`.
- **The network is used for installs only:** `uv`, Python packages and model weights, from PyPI, GitHub and Hugging Face.
- **History is local:** `history/history.json` plus raw audio in `history/audio/`. Turn off *Save audio*, or clear it from the History window.
- **The log records events, not words.** `logs/murmur.log` holds key presses, permission changes and errors, never transcripts.
- **Accessibility is used narrowly:** to read a few characters around the cursor, switch on Chromium and Electron accessibility trees,
  and post ⌘V. Murmur doesn't read the rest of the screen.

## Troubleshooting

| Symptom | Fix |
|---|---|
| Nothing happens when I hold the key | System Settings › Privacy & Security › **Accessibility**. Remove any old Murmur entry, then add and enable the current one. The hotkey activates within a second, with no restart |
| "Microphone permission needed" | Privacy & Security › **Microphone** › enable Murmur |
| macOS says the app is damaged or from an unidentified developer | `xattr -dr com.apple.quarantine /Applications/Murmur.app` (the builds are ad-hoc signed and not notarized) |
| My AirPods sound bad while Murmur runs | A warm mic holds Bluetooth headsets in call mode. Choose the built-in mic in Settings › Audio, or turn off *Keep the mic warm* |
| Another dictation app grabs the same key | Give one of them a different key |
| Fn opens the emoji picker | Keyboard settings › *Press 🌐 key to* › **Do Nothing** |
| The first word is clipped | Raise *Pre-roll* in Settings › Audio |
| The last word is clipped | Raise *Tail* in Settings › Audio |
| A model won't start | Settings › Engines › log icon. Reinstall with `engines/install.sh <name>` |
| The full Cohere model is slow | It needs about 5 GB; close memory-heavy apps, or use Nano |

## Roadmap

The end state is dictation that feels like a keyboard: something you stop noticing.

**Speed**
- [ ] Streaming decoders (Parakeet's cache-aware streaming) so text appears word by word while you talk, with **0 ms** left at release
- [ ] Speculative decoding of the in-progress chunk every 500 ms, keeping the result if no new speech arrives
- [ ] Core ML / Neural Engine builds of every model, so the GPU stays free for everything else
- [ ] An in-process Swift engine (no Python), using MLX Swift

**Accuracy**
- [ ] Per-user vocabulary biasing for every model, not just Whisper (contextual biasing / shallow fusion)
- [ ] Learning from corrections: when you fix a word right after dictating, offer it as a replacement
- [ ] Ensemble mode: run two models in parallel and arbitrate differences with confidence scores

**Writing**
- [ ] Per-app styles: casual in Slack, formal in Mail, code-aware in editors
- [ ] Optional on-device rewrite with a small local LLM ("make this friendlier"), off by default and never in the latency path
- [ ] Voice commands: "delete that", "select last sentence", "send"
- [ ] Snippets: say a trigger, insert a saved block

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
