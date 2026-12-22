"""Shared loader for the two Cohere Transcribe 2 models (transformers, CohereAsrV2ForConditionalGeneration).

Speed on Windows: in eager PyTorch the GPU finishes a short clip in ~20 ms, but launching ~6,000 small kernels
costs ~14 us each under WDDM, so a phrase takes ~200 ms. torch.compile (Triton, via triton-windows) fuses the
encoder and, with a static KV cache, turns each decoder step into one CUDA graph: ~60 ms for a phrase.
Compiling takes minutes the first time and still 2-4 minutes per start from the on-disk cache, so it never holds up
dictation: the engine answers in eager mode as soon as the weights are in, while a helper process (see engine_http)
loads the compiled version and takes over when it's warm. If anything about compiling fails, the engine stays in
eager mode rather than not working. MURMUR_COMPILE=0 turns it off.
"""
import os

from engine_http import IS_HELPER

LANGS = {"ar", "de", "el", "en", "es", "fr", "it", "ja", "ko", "nl", "pl", "pt", "vi", "zh"}


def _want_compile():
    if os.environ.get("MURMUR_COMPILE", "1") == "0":
        return False
    try:
        import triton  # noqa: F401  (triton-windows)
        return True
    except Exception:
        return False


def make(model_id):
    import torch

    cache = os.environ.get("MURMUR_CACHE")
    if cache:  # keep compiled kernels out of %TEMP%, which Disk Cleanup empties
        os.environ.setdefault("TORCHINDUCTOR_CACHE_DIR", os.path.join(cache, "torchinductor"))
        os.environ.setdefault("TRITON_CACHE_DIR", os.path.join(cache, "triton"))

    def load():
        from transformers import AutoModelForSpeechSeq2Seq, AutoProcessor

        cuda = torch.cuda.is_available()
        dev = "cuda" if cuda else "cpu"
        if cuda:
            dtype = torch.bfloat16 if torch.cuda.is_bf16_supported() else torch.float16
            torch.backends.cuda.matmul.allow_tf32 = True
            torch.backends.cudnn.allow_tf32 = True
        else:
            dtype = torch.float32
        processor = AutoProcessor.from_pretrained(model_id)
        model = AutoModelForSpeechSeq2Seq.from_pretrained(model_id, dtype=dtype).to(dev).eval()
        state = {"processor": processor, "model": model, "encoder": model.model.encoder, "compiled": False}
        if IS_HELPER and cuda and _want_compile():
            model.model.encoder = torch.compile(state["encoder"], dynamic=True)
            model.generation_config.cache_implementation = "static"
            state["compiled"] = True
        return state

    def _uncompile(state, err):
        print(f"[cohere] compiled path failed ({err!r}); falling back to eager", flush=True)
        state["model"].model.encoder = state["encoder"]
        state["model"].generation_config.cache_implementation = None
        state["compiled"] = False

    def _run(state, audio, lang, mode):
        processor, model = state["processor"], state["model"]
        inputs = processor.apply_transcription_request(audio, language=lang, transcript_mode=mode)
        inputs = inputs.to(model.device, dtype=model.dtype)
        with torch.inference_mode():
            out = model.generate(**inputs)
        kw = {"audio_chunk_index": inputs["audio_chunk_index"]} if "audio_chunk_index" in inputs else {}
        return processor.decode(out, skip_special_tokens=True, **kw)[0]

    def transcribe(state, audio, opts):
        lang = opts["language"]
        lang = lang if lang in LANGS else None  # "auto" or unsupported: let the model detect it
        mode = "verbatim" if opts["mode"] == "verbatim" else "clean"
        if state["compiled"]:
            try:
                return _run(state, audio, lang, mode)
            except Exception as e:
                _uncompile(state, e)
        return _run(state, audio, lang, mode)

    def device(state):
        model = state["model"]
        if model.device.type == "cuda":
            kind = "compiled" if state["compiled"] else "eager"
            return f"{torch.cuda.get_device_name(model.device)} ({str(model.dtype).replace('torch.', '')}, {kind})"
        return "CPU"

    def has_faster():
        return torch.cuda.is_available() and _want_compile()

    return load, transcribe, device, has_faster
