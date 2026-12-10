"""Cohere Transcribe 2 Nano (450M, 14 languages) on MLX via mlx-audio. Port 8713."""
import os
from mlx_audio.stt import load as load_stt
from engine_http import serve

MODEL = os.environ.get("COHERE_MODEL", "mlx-community/cohere-transcribe-2.0-nano-bf16")


def load():
    return load_stt(MODEL)


def transcribe(model, audio, opts):
    mode = "verbatim" if opts["mode"] == "verbatim" else "clean"
    return model.generate(audio, language=opts["language"], transcript_mode=mode).text


serve("cohere-nano", MODEL, int(os.environ.get("PORT", 8713)), load, transcribe)
