"""Parakeet TDT 0.6B v2 (NVIDIA, English) on MLX, float32 weights. Port 8712."""
import os
import mlx.core as mx
from parakeet_mlx import from_pretrained
from parakeet_mlx.audio import get_logmel
from engine_http import serve

MODEL = os.environ.get("PARAKEET_MODEL", "mlx-community/parakeet-tdt-0.6b-v2")


def load():
    return from_pretrained(MODEL, dtype=mx.float32)


def transcribe(model, audio, opts):
    mel = get_logmel(mx.array(audio), model.preprocessor_config)
    return model.generate(mel)[0].text


serve("parakeet", MODEL, int(os.environ.get("PORT", 8712)), load, transcribe)
