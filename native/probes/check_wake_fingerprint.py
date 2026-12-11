"""Check a native acoustic template on a different synthetic voice."""
import ctypes
import json
import sys
import wave
from itertools import product
from pathlib import Path


class Fingerprint(ctypes.Structure):
    _fields_ = [("count", ctypes.c_uint), ("frames", (ctypes.c_int8 * 23) * 124)]


def load_detector(path):
    detector = ctypes.CDLL(str(path.resolve()))
    detector.wake_fingerprint.argtypes = (
        ctypes.POINTER(ctypes.c_int16), ctypes.c_uint, ctypes.POINTER(Fingerprint),
    )
    detector.wake_fingerprint.restype = ctypes.c_uint
    detector.wake_distance.argtypes = (ctypes.POINTER(Fingerprint), ctypes.POINTER(Fingerprint))
    detector.wake_distance.restype = ctypes.c_uint
    return detector


def read_fingerprint(detector, path):
    with wave.open(str(path), "rb") as source:
        if (source.getframerate(), source.getnchannels(), source.getsampwidth()) != (16000, 1, 2):
            raise ValueError(f"Unsupported fixture format in {path.name}")
        length = source.getnframes()
        if length > 32000:
            return Fingerprint()
        samples = (ctypes.c_int16 * length).from_buffer_copy(source.readframes(length))
    result = Fingerprint()
    detector.wake_fingerprint(samples, length, ctypes.byref(result))
    return result


def evaluate(detector, clips, enrolled_voice):
    wake_total = false_accepts = recognized = rejected_unrelated = 0
    details = []
    words = "oliver olivia allover olive ollie deliver activate hello weather".split()
    negatives = ("olivia", "allover", "olive", "ollie", "deliver")
    versions = ("quiet", "fast", "slow") if enrolled_voice else ("normal", "quiet", "fast", "slow")
    for voice, word, version in product("01", words, versions):
        source = voice if enrolled_voice else ("1" if voice == "0" else "0")
        clip = clips[voice, word, version]
        positive = detector.wake_distance(clip, clips[source, "oliver", "normal"])
        negative = min(detector.wake_distance(clip, clips[source, item, "normal"]) for item in negatives)
        matched = positive <= 270 and positive + 8 < negative
        if word == "oliver":
            wake_total += 1
            recognized += matched
        elif matched:
            false_accepts += 1
        else:
            rejected_unrelated += 1
        details.append({
            "case": f"{voice}-{word}-{version}", "frames": clip.count,
            "matched": matched, "wake_score": positive, "competing_score": negative,
        })
    return {
        "recognized": recognized,
        "wake_total": wake_total,
        "false_accepts": false_accepts,
        "negative_total": rejected_unrelated + false_accepts,
        "cases": details,
    }


if __name__ == "__main__":
    detector = load_detector(Path(sys.argv[1]))
    silence = (ctypes.c_int16 * 16000)()
    rejected = Fingerprint()
    if detector.wake_fingerprint(silence, len(silence), ctypes.byref(rejected)) != 0 or rejected.count != 0:
        raise RuntimeError("The detector accepted silence as a usable wake clip.")
    clips = {tuple(item.stem.split("-")): read_fingerprint(detector, item) for item in Path(sys.argv[2]).glob("*.wav")}
    result = {
        "template_bytes": ctypes.sizeof(Fingerprint),
        "cross_voice": evaluate(detector, clips, False),
        "enrolled_voice": evaluate(detector, clips, True),
    }
    Path(sys.argv[3]).write_text(json.dumps(result, indent=2), encoding="utf-8")
    print(json.dumps({
        label: {key: value for key, value in metrics.items() if key != "cases"}
        for label, metrics in result.items() if isinstance(metrics, dict)
    }))
