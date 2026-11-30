"""Compare Windows microphones directly. Report signal and wake counts only."""

import argparse
from concurrent.futures import ThreadPoolExecutor
from pathlib import Path
import sys

import numpy as np
import sounddevice as sd
from faster_whisper.vad import VadOptions, get_speech_timestamps

ROOT = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(ROOT / "services" / "speech"))
from wake_keyword import MODEL, load_spotter  # noqa: E402

RATE = 16000
BLOCK = 320


def capture(device, seconds):
    detector = load_spotter(ROOT / ".expo" / MODEL)
    stream = detector.create_stream()
    settings = sd.WasapiSettings(auto_convert=True)
    blocks, overflows, wakes = [], 0, 0
    with sd.InputStream(
        device=device["index"], samplerate=RATE, channels=1, dtype="float32",
        blocksize=BLOCK, extra_settings=settings,
    ) as mic:
        for _ in range(seconds * RATE // BLOCK):
            block, overflow = mic.read(BLOCK)
            overflows += int(overflow)
            samples = block[:, 0]
            blocks.append(samples)
            stream.accept_waveform(RATE, samples)
            while detector.is_ready(stream):
                detector.decode_stream(stream)
                if detector.get_result(stream).strip() in ("OLIVER", "HEY_OLIVER"):
                    wakes += 1
                    detector.reset_stream(stream)
    audio = np.concatenate(blocks)
    levels = np.std(audio.reshape(-1, BLOCK), axis=1)
    speech = get_speech_timestamps(audio, VadOptions(
        threshold=0.35, min_speech_duration_ms=80, min_silence_duration_ms=300, speech_pad_ms=0,
    ))
    voice = sum(segment["end"] - segment["start"] for segment in speech) / RATE
    print(f'{device["name"]}: frames={len(blocks)}, empty={np.count_nonzero(levels == 0)}, '
          f'overflow={overflows}, RMS p90={np.percentile(levels, 90):.4f}, '
          f'speech={voice:.2f}s, Oliver detections={wakes}', flush=True)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--seconds", type=int, default=10, choices=range(2, 31), metavar="2-30")
    args = parser.parse_args()
    apis = sd.query_hostapis()
    devices = [
        device for device in sd.query_devices()
        if device["max_input_channels"] and apis[device["hostapi"]]["name"] == "Windows WASAPI"
    ]
    if not devices:
        raise SystemExit("Windows WASAPI exposed no microphone input.")
    print("Capturing now. Say Oliver several times, then speak normally or make a voice sound.", flush=True)
    with ThreadPoolExecutor(max_workers=len(devices)) as threads:
        probes = [threads.submit(capture, device, args.seconds) for device in devices]
        for probe in probes:
            probe.result()


if __name__ == "__main__":
    main()
