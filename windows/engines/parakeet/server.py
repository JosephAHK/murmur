"""Parakeet TDT 0.6B v2 (NVIDIA, English) on ONNX Runtime via onnx-asr. CUDA, CPU fallback. Port 8712."""
import os
import sys

sys.path.insert(0, os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
from engine_http import add_cuda_dlls, serve  # noqa: E402

MODEL = os.environ.get("PARAKEET_MODEL", "istupakov/parakeet-tdt-0.6b-v2-onnx")


def materialize(snap):
    """The Hugging Face cache links each file to its own blob folder, and ONNX Runtime refuses external weight
    data (encoder-model.onnx.data) outside the model's folder. Hard-link the files into one real folder: no copy."""
    import shutil

    dest = os.path.join(os.environ.get("HF_HOME", os.path.dirname(snap)), "local", MODEL.replace("/", "--"))
    os.makedirs(dest, exist_ok=True)
    for name in os.listdir(snap):
        src = os.path.realpath(os.path.join(snap, name))
        dst = os.path.join(dest, name)
        if os.path.isfile(src) and not (os.path.exists(dst) and os.path.getsize(dst) == os.path.getsize(src)):
            if os.path.exists(dst):
                os.remove(dst)
            try:
                os.link(src, dst)
            except OSError:
                shutil.copyfile(src, dst)
    return dest


def load():
    add_cuda_dlls()
    import onnx_asr
    import onnxruntime as ort

    try:
        ort.preload_dlls()  # CUDA/cuDNN from the nvidia-* pip packages
    except Exception:
        pass
    available = ort.get_available_providers()
    providers = [p for p in ("CUDAExecutionProvider", "CPUExecutionProvider") if p in available]
    from huggingface_hub import snapshot_download

    snap = snapshot_download(MODEL, ignore_patterns=["*.int8.onnx"])  # fp32 only, as installed
    model = onnx_asr.load_model("nemo-parakeet-tdt-0.6b-v2", materialize(snap), providers=providers)
    return model, providers[0]


def transcribe(state, audio, opts):
    model, _ = state
    return model.recognize(audio, sample_rate=16000)


def device(state):
    return "CUDA" if state[1] == "CUDAExecutionProvider" else "CPU"


serve("parakeet", MODEL, int(os.environ.get("PORT", 8712)), load, transcribe, device)
