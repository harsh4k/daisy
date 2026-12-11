"""Run quiet prerecorded audio through the same PCM stream the mic uses."""

import ctypes
import json
from pathlib import Path
import struct
import sys

from check_command_fingerprint import Fingerprint, fingerprint, load_detector, read_fixture


Block = ctypes.POINTER(ctypes.c_int16)
Candidate = ctypes.CFUNCTYPE(None, Block, ctypes.c_uint, ctypes.c_void_p)


def configure(detector):
    detector.command_stream_size.restype = ctypes.c_size_t
    detector.command_stream_push.argtypes = (ctypes.c_void_p, Block, ctypes.c_uint, Candidate, ctypes.c_void_p)
    detector.command_stream_push.restype = None
    detector.command_fingerprint.argtypes = (Block, ctypes.c_uint, ctypes.POINTER(Fingerprint))
    detector.command_fingerprint.restype = ctypes.c_uint
    detector.command_matches.argtypes = (ctypes.POINTER(Fingerprint), ctypes.POINTER(Fingerprint), ctypes.c_uint,
                                        ctypes.POINTER(Fingerprint), ctypes.c_uint)
    detector.command_matches.restype = ctypes.c_bool


def classify(detector, examples, positive_count, negative_count, pcm, attenuate):
    positives = ctypes.cast(examples, ctypes.POINTER(Fingerprint))
    negatives = ctypes.cast(ctypes.byref(examples, positive_count * ctypes.sizeof(Fingerprint)), ctypes.POINTER(Fingerprint))
    state = ctypes.create_string_buffer(detector.command_stream_size())
    heard = 0
    chunks = (77, 160, 297, 640)

    @Candidate
    def decide(block, count, _context):
        nonlocal heard
        mark = Fingerprint()
        if detector.command_fingerprint(block, count, ctypes.byref(mark)) and detector.command_matches(
                ctypes.byref(mark), positives, positive_count, negatives, negative_count):
            heard += 1

    samples = [((index * 253 + 17) % 21) - 10 for index in range(4800)]
    samples.extend(value[0] // attenuate for value in struct.iter_unpack("<h", pcm))
    samples.extend([0] * 8800)
    offset = 0
    index = 0
    while offset < len(samples):
        clip = samples[offset:offset + chunks[index % len(chunks)]]
        buffer = (ctypes.c_int16 * len(clip))(*clip)
        detector.command_stream_push(state, buffer, len(buffer), decide, None)
        offset += len(buffer)
        index += 1
    return heard


def run(dll, assets, out):
    detector = load_detector(dll)
    configure(detector)
    profile = (out / "command-profile.bin").read_bytes()
    signature, positive, negative = struct.unpack_from("<4sII", profile)
    if signature != b"OVC1":
        raise RuntimeError("Wrong command profile format.")
    examples = (Fingerprint * (positive + negative)).from_buffer_copy(profile[12:])
    clips = {tuple(path.stem.split(".")): read_fixture(path) for path in sorted(assets.glob("*.wav"))}
    reference = {}
    for voice in ("0", "1"):
        enrolled = [(phrase, fingerprint(detector, pcm)) for (speaker, phrase, variation), pcm in clips.items()
                    if voice != speaker and variation == "normal"]
        yes = [mark for phrase, mark in enrolled if phrase.startswith("yes-")]
        no = [mark for phrase, mark in enrolled if phrase.startswith("no-")]
        reference[voice] = ((Fingerprint * (len(yes) + len(no)))(*(yes + no)), len(yes), len(no))
    rows = []
    for (voice, phrase, variation), pcm in clips.items():
        if variation == "normal":
            continue
        expected = phrase.startswith("yes-")
        attenuate = 2 if variation == "quiet" else 1
        heard = classify(detector, examples, positive, negative, pcm, attenuate)
        unfamiliar = classify(detector, *reference[voice], pcm, attenuate)
        rows.append({"voice": voice, "phrase": phrase, "variation": variation, "expected": expected,
                     "heard": heard, "unfamiliar": unfamiliar})
    positive_rows = [row for row in rows if row["expected"]]
    quiet_voices = {row["voice"] for row in positive_rows if row["variation"] == "quiet" and row["heard"] == 1}
    results = {"positives": len(positive_rows), "accepted": sum(row["heard"] == 1 for row in positive_rows),
               "negatives": len(rows) - len(positive_rows), "falseActions": sum(row["heard"] for row in rows if not row["expected"]),
               "quietAccepted": sum(row["heard"] == 1 for row in positive_rows if row["variation"] == "quiet"),
               "unfamiliarAccepted": sum(row["unfamiliar"] == 1 for row in positive_rows),
               "unfamiliarFalseActions": sum(row["unfamiliar"] for row in rows if not row["expected"])}
    long_loud = struct.pack("<hh", -5000, 5000) * 40000
    direct = clips["0", "yes-direct", "normal"]
    for clip in (bytes(32000), struct.pack("<h", 5000) + bytes(32000), long_loud + direct):
        if classify(detector, examples, positive, negative, clip, 1):
            raise RuntimeError("Silence, an impulse, or sustained audio triggered an action.")
    if classify(detector, examples, positive, negative, long_loud + bytes(19200) + direct, 1) != 1:
        raise RuntimeError("A fresh command did not recover after sustained audio stopped.")
    (out / "stream-recognition.json").write_text(json.dumps({**results, "cases": rows}, indent=2), encoding="utf-8")
    print(json.dumps(results))
    if results["accepted"] < 13 or results["falseActions"] or quiet_voices != {"0", "1"} or any(row["heard"] > 1 for row in rows):
        raise RuntimeError("The command stream did not meet the synthetic recognition gate.")


if __name__ == "__main__":
    run(*(Path(arg) for arg in sys.argv[1:]))
