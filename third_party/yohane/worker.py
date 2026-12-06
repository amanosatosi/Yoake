# Adapted from Japan7/yohane yohane/audio.py and yohane/subtitles.py
# at 3b08b606cd3de54962be6f4d289a43c3099fa15c (MIT, see LICENSE).
import json
import os
import sys
import time

# Set these before importing any Hugging Face module.
os.environ["HF_HUB_OFFLINE"] = "1"
os.environ["TRANSFORMERS_OFFLINE"] = "1"
os.environ["HF_HUB_DISABLE_TELEMETRY"] = "1"


def send(**message):
    print(json.dumps(message, ensure_ascii=False, allow_nan=False), flush=True)


def peak_working_set():
    if sys.platform == "win32":
        import ctypes
        from ctypes import wintypes

        class MemoryCounters(ctypes.Structure):
            _fields_ = [
                ("size", wintypes.DWORD),
                ("faults", wintypes.DWORD),
                ("peak_working_set", ctypes.c_size_t),
                ("working_set", ctypes.c_size_t),
                ("quota_peak_paged", ctypes.c_size_t),
                ("quota_paged", ctypes.c_size_t),
                ("quota_peak_non_paged", ctypes.c_size_t),
                ("quota_non_paged", ctypes.c_size_t),
                ("pagefile", ctypes.c_size_t),
                ("peak_pagefile", ctypes.c_size_t),
            ]

        current_process = ctypes.windll.kernel32.GetCurrentProcess
        current_process.restype = wintypes.HANDLE
        read_counters = ctypes.windll.psapi.GetProcessMemoryInfo
        read_counters.argtypes = [wintypes.HANDLE, ctypes.POINTER(MemoryCounters), wintypes.DWORD]
        read_counters.restype = wintypes.BOOL
        counters = MemoryCounters()
        counters.size = ctypes.sizeof(counters)
        if read_counters(current_process(), ctypes.byref(counters), counters.size):
            return counters.peak_working_set
    elif sys.platform.startswith("linux"):
        import resource
        return resource.getrusage(resource.RUSAGE_SELF).ru_maxrss * 1024
    return None


def dictionary_readings(groups):
    from sudachipy import Dictionary, SplitMode

    analyzer = Dictionary(dict="small").tokenizer()
    result = []
    for text in groups:
        words = []
        # Sudachi indexes Python code points; the editor uses UTF-16 spans.
        utf16 = [0]
        for char in text:
            utf16.append(utf16[-1] + (2 if ord(char) > 0xFFFF else 1))
        for word in analyzer.tokenize(text, SplitMode.A):
            reading = word.reading_form()
            if word.part_of_speech()[0] == "助詞":
                reading = {"は": "ワ", "へ": "エ", "を": "オ"}.get(word.surface(), reading)
            words.append({
                "start": utf16[word.begin()],
                "end": utf16[word.end()],
                "reading": reading,
                "unknown": word.is_oov(),
            })
        result.append(words)
    return result


class Wav2Vec2ForcedAligner:
    def __init__(self, model_path, device):
        import torch
        from transformers import Wav2Vec2ForCTC, Wav2Vec2Processor

        if device == "cuda" and not torch.cuda.is_available():
            raise ValueError(
                "CUDA is unavailable. Check the NVIDIA driver and runtime, or select CPU."
            )
        self.device = torch.device(device)
        self.processor = Wav2Vec2Processor.from_pretrained(
            model_path, local_files_only=True
        )
        self.model = Wav2Vec2ForCTC.from_pretrained(
            model_path, local_files_only=True, use_safetensors=True
        ).eval().to(self.device)
        self.blank = self.model.config.pad_token_id
        if self.blank is None:
            raise ValueError("The local model is missing its CTC blank token.")

    def align(self, path, lines):
        import wave

        import numpy as np
        import torch
        from torchaudio.functional import forced_align, merge_tokens, resample

        tokenizer = self.processor.tokenizer
        groups = [tokenizer.encode(mora, add_special_tokens=False)
                  for line in lines for mora in line]
        if any(not group or self.blank in group or tokenizer.unk_token_id in group
               for group in groups):
            raise ValueError("A lyric reading contains a token this model cannot align.")
        with wave.open(path, "rb") as wav:
            rate = wav.getframerate()
            channels = wav.getnchannels()
            if wav.getsampwidth() != 2:
                raise ValueError("Yoake did not produce 16-bit PCM audio.")
            count = wav.getnframes()
            waveform = np.frombuffer(wav.readframes(count), dtype="<i2")
        mono = waveform.reshape(-1, channels).astype(np.float32).mean(axis=1) / 32768
        target_rate = self.processor.feature_extractor.sampling_rate
        waveform = resample(torch.from_numpy(mono), rate, target_rate)
        inputs = self.processor(
            audio=waveform.numpy(), sampling_rate=target_rate, return_tensors="pt"
        )
        start = time.perf_counter()
        with torch.inference_mode():
            outputs = self.model(**inputs.to(self.device))
            emission = torch.nn.functional.log_softmax(outputs.logits, dim=-1).cpu()
            # Yohane's CTC alignment: flatten model tokens, align, merge
            # non-blank spans, then restore the caller's original groups.
            tokens = torch.tensor([[token for group in groups for token in group]],
                                  dtype=torch.int32)
            aligned, scores = forced_align(emission, tokens, blank=self.blank)
            spans = merge_tokens(aligned[0], scores[0].exp(), blank=self.blank)
        elapsed = time.perf_counter() - start
        if len(spans) != sum(map(len, groups)):
            raise ValueError("Yohane returned a different number of spans than tokens.")

        # Use Yohane's emission-frame to input-duration conversion.
        frame_ms = count * 1000 / (rate * emission.shape[1])
        span_offset = 0
        group_lengths = iter(map(len, groups))
        result = []
        for line in lines:
            times = []
            for _ in line:
                length = next(group_lengths)
                unit = spans[span_offset:span_offset + length]
                span_offset += length
                times.append({
                    "start": round(unit[0].start * frame_ms),
                    "end": round(unit[-1].end * frame_ms),
                    "minimumTokenProbability": min(span.score for span in unit),
                })
            result.append(times)
        return result, elapsed


def main(request):
    operation = request["operation"]
    if operation == "probe":
        from importlib.metadata import version
        import numpy
        import safetensors
        import torch
        import torchaudio
        import transformers
        from sudachipy import Dictionary
        from torchaudio.functional import forced_align, merge_tokens, resample  # noqa: F401
        from transformers import Wav2Vec2ForCTC, Wav2Vec2Processor  # noqa: F401

        Dictionary(dict="small").tokenizer()
        send(result={
            "python": sys.version.split()[0],
            "torch": torch.__version__,
            "torchaudio": torchaudio.__version__,
            "transformers": transformers.__version__,
            "numpy": numpy.__version__,
            "sudachipy": version("SudachiPy"),
            "dictionary": version("SudachiDict-small"),
            "cudaVersion": torch.version.cuda,
            "cudaAvailable": torch.cuda.is_available()
        })
    elif operation == "readings":
        send(result=dictionary_readings(request["surfaces"]))
    elif operation == "align":
        send(status="Loading the local Yohane model…")
        before_load = time.perf_counter()
        aligner = Wav2Vec2ForcedAligner(request["modelPath"], request["device"])
        load_seconds = time.perf_counter() - before_load
        result = []
        elapsed = 0
        for index, clip in enumerate(request["clips"], 1):
            send(status=f"Aligning audio interval {index} of {len(request['clips'])}…")
            lines, inference = aligner.align(clip["path"], clip["lines"])
            result.append(lines)
            elapsed += inference
        send(result={
            "clips": result,
            "inferenceSeconds": elapsed,
            "modelLoadSeconds": load_seconds,
            "peakWorkingSetBytes": peak_working_set()
        })
    else:
        raise ValueError("Unknown Yohane operation.")


if __name__ == "__main__":
    sys.stdout.reconfigure(encoding="utf-8")
    sys.stdin.reconfigure(encoding="utf-8")
    try:
        main(json.load(sys.stdin))
    except (ImportError, OSError) as error:
        send(error="Yohane could not load its local runtime or files. Check the model "
                   "folder or use Install Runtime to repair the selected runtime.",
             details=repr(error))
        sys.exit(1)
    except MemoryError as error:
        send(error="Yohane ran out of memory. Try a shorter audio interval.", details=repr(error))
        sys.exit(1)
    except (RuntimeError, ValueError) as error:
        send(error=str(error), details=repr(error))
        sys.exit(1)
