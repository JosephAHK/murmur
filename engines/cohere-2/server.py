"""Cohere Transcribe 2 (full size, 14 languages) on MLX via mlx-audio. Port 8714."""
import os
from mlx_audio.stt import load as load_stt
from engine_http import serve

MODEL = os.environ.get("COHERE_MODEL", "mlx-community/cohere-transcribe-2.0-bf16")


def load():
    return load_stt(MODEL)


def transcribe(model, audio, opts):
    mode = "verbatim" if opts["mode"] == "verbatim" else "clean"
    return model.generate(audio, language=opts["language"], transcript_mode=mode).text


serve("cohere-2", MODEL, int(os.environ.get("PORT", 8714)), load, transcribe)
