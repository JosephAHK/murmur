"""Whisper large-v3-turbo (OpenAI) on CTranslate2 via faster-whisper. CUDA fp16, CPU int8 fallback. Port 8711.

Takes a vocabulary/context prompt (X-Prompt), which the other engines ignore.
"""
import os
import sys

sys.path.insert(0, os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
from engine_http import add_cuda_dlls, serve  # noqa: E402

MODEL = os.environ.get("WHISPER_MODEL", "deepdml/faster-whisper-large-v3-turbo-ct2")


def load():
    add_cuda_dlls()
    import ctranslate2
    from faster_whisper import WhisperModel
    from huggingface_hub import snapshot_download

    path = snapshot_download(MODEL)
    if ctranslate2.get_cuda_device_count() > 0:
        try:
            return WhisperModel(path, device="cuda", compute_type="float16"), "CUDA (float16)"
        except Exception as e:  # missing cuDNN/cuBLAS: run on the CPU rather than not at all
            print(f"[whisper] CUDA unavailable ({e!r}); using CPU", flush=True)
    return WhisperModel(path, device="cpu", compute_type="int8"), "CPU (int8)"


def transcribe(state, audio, opts):
    model, _ = state
    lang = None if opts["language"] == "auto" else opts["language"]
    segments, _ = model.transcribe(
        audio, language=lang, beam_size=1, temperature=0.0,
        initial_prompt=opts["prompt"] or None,
        condition_on_previous_text=False, without_timestamps=True, vad_filter=False,
    )
    return "".join(s.text for s in segments)


serve("whisper", MODEL, int(os.environ.get("PORT", 8711)), load, transcribe, lambda s: s[1])
