"""Whisper large-v3-turbo (OpenAI), full fp16 weights on MLX. Port 8711.

Takes a vocabulary/context prompt (X-Prompt), which the other engines ignore.
"""
import os

import mlx_whisper
from engine_http import serve

MODEL = os.environ.get("WHISPER_MODEL", "mlx-community/whisper-large-v3-turbo")


def load():
    return MODEL


def transcribe(model, audio, opts):
    lang = None if opts["language"] == "auto" else opts["language"]
    r = mlx_whisper.transcribe(
        audio, path_or_hf_repo=model, language=lang, fp16=True,
        initial_prompt=opts["prompt"] or None,
        condition_on_previous_text=False, without_timestamps=True,
        temperature=0.0,
    )
    return r["text"]


serve("whisper", MODEL, int(os.environ.get("PORT", 8711)), load, transcribe)
