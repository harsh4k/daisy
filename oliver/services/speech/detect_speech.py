"""Screen local PCM candidates without loading the Whisper decoder."""

import base64
import binascii
from concurrent.futures import ThreadPoolExecutor
import sys
from pathlib import Path

import numpy as np
from faster_whisper.vad import VadOptions, get_speech_timestamps, get_vad_model
from wake_keyword import MODEL, detects_address, load_spotter


def prepare_keywords():
    model = Path(__file__).resolve().parents[2] / ".expo" / MODEL
    if (model / "tokens.txt").is_file():
        try:
            return load_spotter(model), load_spotter(model, full_phrase=True)
        except (ImportError, OSError, RuntimeError, AssertionError):
            pass  # Silero remains available if optional keyword files are unavailable.
    return None, None


def run(prewarm):
    options = VadOptions(min_speech_duration_ms=48, threshold=0.30)
    keyword_options = VadOptions(min_speech_duration_ms=48, threshold=0.30, speech_pad_ms=0)
    print("ready", flush=True)
    limit = 384 * 1024
    while line := sys.stdin.buffer.readline(limit + 1):
        if len(line) > limit:
            break
        try:
            frames = line.startswith(b"frames ")
            keyword = line.startswith(b"keyword ")
            payload = line[7:] if frames else line[8:] if keyword else line
            pcm = base64.b64decode(payload.strip(), validate=True)
            audio = np.frombuffer(pcm, dtype="<i2").astype(np.float32) / 32768
            if frames and audio.size == 10240:
                # 480 ms of preceding context followed by five new 32 ms windows.
                rms = np.sqrt(np.mean(audio * audio))
                audio *= min(12.0, 0.06 / max(float(rms), 0.006))
                probabilities = get_vad_model()(audio).reshape(-1)[-5:]
                print("bits " + "".join("1" if p >= 0.35 else "0" for p in probabilities), flush=True)
                continue
            speech = 0 < audio.size <= 128000 and get_speech_timestamps(audio, keyword_options if keyword else options)
            if keyword and speech:
                first = speech[0]["start"]
                spotter, phrase_spotter = prewarm.result()
                if phrase_spotter is not None and detects_address(phrase_spotter, audio, first, full_phrase=True):
                    print("wake_phrase", flush=True)
                    continue
                print("keyword" if spotter is not None and detects_address(spotter, audio, first) else "speech", flush=True)
                continue
            print("speech" if speech else "noise", flush=True)
        except (ValueError, binascii.Error):
            print("noise", flush=True)


if __name__ == "__main__":
    get_vad_model()
    with ThreadPoolExecutor(max_workers=1) as thread:
        run(thread.submit(prepare_keywords))
