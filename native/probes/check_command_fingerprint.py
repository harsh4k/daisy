"""Check command phrases and build the synthetic profile used by the native probe."""

import ctypes
import json
from pathlib import Path
import struct
import sys
import wave

from check_wake_fingerprint import Fingerprint, load_detector


def read_fixture(path):
    with wave.open(str(path), "rb") as source:
        if (source.getframerate(), source.getnchannels(), source.getsampwidth()) != (16000, 1, 2):
            raise ValueError(f"Unexpected audio format for {path.name}")
        return source.readframes(source.getnframes())


def fingerprint(detector, pcm):
    length = len(pcm) // 2
    frames = (ctypes.c_int16 * length).from_buffer_copy(pcm)
    result = Fingerprint()
    detector.command_fingerprint(frames, length, ctypes.byref(result))
    return result


def test(detector, assets, out):
    detector.command_fingerprint.argtypes = (ctypes.POINTER(ctypes.c_int16), ctypes.c_uint, ctypes.POINTER(Fingerprint))
    detector.command_fingerprint.restype = ctypes.c_uint
    detector.command_matches.argtypes = (ctypes.POINTER(Fingerprint), ctypes.POINTER(Fingerprint), ctypes.c_uint,
                                        ctypes.POINTER(Fingerprint), ctypes.c_uint)
    detector.command_matches.restype = ctypes.c_bool
    if fingerprint(detector, bytes(32000)).count:
        raise RuntimeError("The command fingerprint accepted silence.")
    clips = {tuple(file.stem.split(".")): read_fixture(file) for file in sorted(assets.glob("*.wav"))}
    marks = {name: fingerprint(detector, pcm) for name, pcm in clips.items()}
    positive = [mark for (_, phrase, version), mark in marks.items() if version == "normal" and phrase.startswith("yes-")]
    negative = [mark for (_, phrase, version), mark in marks.items() if version == "normal" and phrase.startswith("no-")]
    if len(positive) != 6 or len(negative) != 12 or not all(mark.count for mark in positive + negative):
        raise RuntimeError("The fixture did not generate all enrollment fingerprints.")
    yes = (Fingerprint * len(positive))(*positive)
    no = (Fingerprint * len(negative))(*negative)
    cases = []
    for (voice, phrase, variation), mark in marks.items():
        if variation == "normal":
            continue
        expected = phrase.startswith("yes-")
        matched = detector.command_matches(ctypes.byref(mark), yes, len(yes), no, len(no))
        cases.append({"voice": voice, "phrase": phrase, "variation": variation, "expected": expected, "matched": matched,
                      "score": min(detector.wake_distance(mark, exemplar) for exemplar in yes),
                      "competitor": min(detector.wake_distance(mark, exemplar) for exemplar in no)})
    missed = [case for case in cases if case["expected"] and not case["matched"]]
    triggered = [case for case in cases if not case["expected"] and case["matched"]]
    tally = {"positiveCases": sum(case["expected"] for case in cases), "missed": len(missed),
             "negativeCases": sum(not case["expected"] for case in cases), "falseActions": len(triggered)}
    (out / "recognition.json").write_text(json.dumps({**tally, "cases": cases}, indent=2), encoding="utf-8")
    print(json.dumps(tally))
    quiet = [case for case in cases if case["variation"] == "quiet" and case["expected"] and case["matched"]]
    if triggered or len(missed) > 4 or {case["voice"] for case in quiet} != {"0", "1"}:
        raise RuntimeError("The native recognizer did not meet the synthetic phrase gate.")
    accepted = next((case for case in quiet if case["phrase"] == "yes-direct"), quiet[0])
    sample_name = (accepted["voice"], accepted["phrase"], accepted["variation"])
    rejected = next(name for name in clips if name[1:] == ("no-negation", "quiet"))
    (out / "accept.pcm").write_bytes(clips[sample_name])
    (out / "reject.pcm").write_bytes(clips[rejected])
    (out / "command-profile.bin").write_bytes(struct.pack("<4sII", b"OVC1", len(yes), len(no)) + bytes(yes) + bytes(no))


if __name__ == "__main__":
    dll, assets, out = map(Path, sys.argv[1:])
    test(load_detector(dll), assets, out)
