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


def dictionary_readings(groups):
    from sudachipy import Dictionary, SplitMode

    analyzer = Dictionary(dict="small").create()
    result = []
    for text in groups:
        words = []
        # Sudachi indexes Python code points; the editor uses UTF-16 spans.
        utf16 = [0]
        for char in text:
            utf16.append(utf16[-1] + (2 if ord(char) > 0xFFFF else 1))
        for word in analyzer.tokenize(text, SplitMode.A):
            words.append({
                "start": utf16[word.begin()],
                "end": utf16[word.end()],
                "reading": word.reading_form(),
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
        import torch
        from sudachipy import Dictionary
        from torchaudio.functional import forced_align  # noqa: F401
        from transformers import Wav2Vec2ForCTC, Wav2Vec2Processor  # noqa: F401

        Dictionary(dict="small").create()
        if request.get("device") == "cuda" and not torch.cuda.is_available():
            raise ValueError("CUDA is unavailable. Update the NVIDIA driver or select CPU.")
        send(result=True)
    elif operation == "readings":
        send(result=dictionary_readings(request["surfaces"]))
    elif operation == "align":
        send(status="Loading the local Yohane model…")
        aligner = Wav2Vec2ForcedAligner(request["modelPath"], request["device"])
        result = []
        elapsed = 0
        for index, clip in enumerate(request["clips"], 1):
            send(status=f"Aligning audio interval {index} of {len(request['clips'])}…")
            lines, inference = aligner.align(clip["path"], clip["lines"])
            result.append(lines)
            elapsed += inference
        send(result={"clips": result, "inferenceSeconds": elapsed})
    else:
        raise ValueError("Unknown Yohane operation.")


if __name__ == "__main__":
    sys.stdout.reconfigure(encoding="utf-8")
    sys.stdin.reconfigure(encoding="utf-8")
    try:
        main(json.load(sys.stdin))
    except (ImportError, OSError) as error:
        send(error=f"Yohane could not load its local runtime or files. Check the model "
                   f"and use Install runtime to repair the selected device. {error}")
        sys.exit(1)
    except (MemoryError, RuntimeError, ValueError) as error:
        send(error=f"{error} Try a shorter audio interval or switch to CPU if the GPU "
                   "cannot allocate memory.")
        sys.exit(1)
