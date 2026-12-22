"""Cohere Transcribe 2 Nano (450M, 14 languages) on PyTorch via transformers. CUDA bf16, CPU fallback. Port 8713."""
import os
import sys

sys.path.insert(0, os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
from cohere_common import make  # noqa: E402
from engine_http import serve  # noqa: E402

MODEL = os.environ.get("COHERE_MODEL", "CohereLabs/cohere-transcribe-2.0-nano")
load, transcribe, device, has_faster = make(MODEL)
serve("cohere-nano", MODEL, int(os.environ.get("PORT", 8713)), load, transcribe, device, has_faster)
