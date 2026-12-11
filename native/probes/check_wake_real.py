"""Score the native wake detector on Harsh's recorded voice (T0.2).

    python check_wake_real.py <dll> <samples dir> <report.json>

The DLL holds wake_fingerprint.c and command_stream.c. Templates come from the enroll set: every
"Oliver" take is a wake template and every similar word a competing one. A take matches as in
check_wake_fingerprint.py:49: the nearest wake template scores at most the threshold, and that
score plus the margin stays below the nearest competing template.

Each take is scored two ways:
  clip    the whole recorded take fingerprinted directly with read_fingerprint (the plan's method);
  stream  the take pushed through command_stream_push after its set's room tone, as the native
          client's microphone path does; the take matches if any candidate clip matches.
Each path picks its threshold and margin on the tune set only, then applies them unchanged to the
test sets, the confusers and the background hour, which is always streamed. Only stdlib is needed.
"""
import ctypes
import json
import sys
import wave
from pathlib import Path

from check_wake_fingerprint import Fingerprint, load_detector, read_fingerprint

RATE = 16000
PUSH = RATE // 10
Block = ctypes.POINTER(ctypes.c_int16)
Candidate = ctypes.CFUNCTYPE(None, Block, ctypes.c_uint, ctypes.c_void_p)
UNUSABLE = 2 ** 32 - 1  # wake_distance returns UINT_MAX for an empty fingerprint
TEST_SETS = ("tune", "test-quiet", "test-playback", "confusers")


def configure(detector):
    detector.command_stream_size.restype = ctypes.c_size_t
    detector.command_stream_push.argtypes = (ctypes.c_void_p, Block, ctypes.c_uint, Candidate, ctypes.c_void_p)
    detector.command_stream_push.restype = None


def pcm_of(path):
    with wave.open(str(path), "rb") as source:
        if (source.getframerate(), source.getnchannels(), source.getsampwidth()) != (RATE, 1, 2):
            raise ValueError(f"{path} is not 16 kHz mono 16-bit")
        return source.readframes(source.getnframes())


def label_of(path):
    return path.stem.rsplit("-", 1)[0]


class Scorer:
    def __init__(self, detector, enroll):
        self.detector = detector
        marks = {path: read_fingerprint(detector, path) for path in sorted(enroll.glob("*.wav"))
                 if label_of(path) != "room"}
        self.unusable = sorted(path.name for path, mark in marks.items() if not mark.count)
        self.wake = [mark for path, mark in marks.items() if mark.count and label_of(path) == "oliver"]
        self.rival = [mark for path, mark in marks.items() if mark.count and label_of(path) != "oliver"]
        if not self.wake or not self.rival:
            raise RuntimeError("The enroll set needs usable 'Oliver' takes and usable similar words.")

    def score(self, mark):
        distance = self.detector.wake_distance
        wake = min(distance(ctypes.byref(mark), ctypes.byref(item)) for item in self.wake)
        rival = min(distance(ctypes.byref(mark), ctypes.byref(item)) for item in self.rival)
        return wake, rival

    def stream(self, pcm, state=None, at=0.0):
        """Push PCM through the native segmenter; return (wake, rival, frames, seconds) per candidate."""
        state = state or ctypes.create_string_buffer(self.detector.command_stream_size())
        found, pushed = [], [0]

        @Candidate
        def heard(block, count, _context):
            mark = Fingerprint()
            self.detector.wake_fingerprint(block, count, ctypes.byref(mark))
            end = at + (pushed[0] / RATE)
            found.append((*self.score(mark), mark.count, round(end - count / RATE, 2)))

        for offset in range(0, len(pcm), PUSH * 2):
            chunk = pcm[offset:offset + PUSH * 2]
            samples = (ctypes.c_int16 * (len(chunk) // 2)).from_buffer_copy(chunk)
            pushed[0] += len(samples)
            self.detector.command_stream_push(state, samples, len(samples), heard, None)
        return found


def accepted(pairs, threshold, margin):
    return any(wake <= threshold and wake + margin < rival for wake, rival, *_ in pairs)


def slack(pairs, threshold, margin, is_wake):
    if is_wake:
        return max(min(threshold - wake, rival - wake - margin - 1) for wake, rival, *_ in pairs)
    return min(max(wake - threshold - 1, margin - (rival - wake)) for wake, rival, *_ in pairs)


def tune(rows):
    """Fewest false accepts, then most wakes, then the most room between every tune take and the
    decision boundary; ties go to the lower threshold and the larger margin."""
    usable = [(wake, rival) for _, pairs in rows for wake, rival, *_ in pairs if wake < UNUSABLE]
    top_threshold = max((wake for wake, _ in usable), default=0) + 100
    top_margin = max((rival - wake for wake, rival in usable if rival < UNUSABLE), default=0) + 50
    best = None
    for threshold in range(top_threshold + 1):
        for margin in range(max(top_margin, 0) + 1):
            false_accepts = hits = 0
            room = []
            for is_wake, pairs in rows:
                if not pairs:
                    continue
                matched = accepted(pairs, threshold, margin)
                hits += is_wake and matched
                false_accepts += (not is_wake) and matched
                if matched == is_wake:
                    room.append(slack(pairs, threshold, margin, is_wake))
            key = (false_accepts, -hits, -min(room, default=0), threshold, -margin)
            if best is None or key < best:
                best = key
    return {"threshold": best[3], "margin": -best[4], "tuneSlack": -best[2]}


def summarize(cases, path, rule):
    results = {}
    for name in TEST_SETS:
        rows = [case for case in cases if case["set"] == name]
        matched = [case for case in rows if accepted(case[path], rule["threshold"], rule["margin"])]
        wakes = [case for case in rows if case["label"] == "oliver"]
        misses = {}
        for case in wakes:
            if case not in matched:
                misses[case["style"]] = misses.get(case["style"], 0) + 1
        unusable = [case for case in wakes if not any(item[0] < UNUSABLE for item in case[path])]
        results[name] = {"wakeTakes": len(wakes), "hits": sum(case["label"] == "oliver" for case in matched),
                         "wakeTakesWithoutUsableClip": len(unusable),
                         "otherTakes": len(rows) - len(wakes),
                         "falseAccepts": sum(case["label"] != "oliver" for case in matched),
                         "missesByStyle": misses,
                         "falseAcceptFiles": [case["file"] for case in matched if case["label"] != "oliver"]}
    return results


def background(scorer, folder, rules):
    files = sorted(folder.glob("background-*.wav"), key=lambda item: int(item.stem.rsplit("-", 1)[1]))
    state = ctypes.create_string_buffer(scorer.detector.command_stream_size())
    candidates, seconds, per_file = [], 0.0, []
    for path in files:
        pcm = pcm_of(path)
        found = scorer.stream(pcm, state, seconds)
        per_file.append(len(found))
        candidates += found
        seconds += len(pcm) / 2 / RATE
    # A file with no candidates while the room was loud points to the segmenter lockout.
    report = {"files": len(files), "seconds": round(seconds, 1), "candidates": len(candidates),
              "candidatesPerFile": per_file}
    for path, rule in rules.items():
        threshold, margin = rule["threshold"], rule["margin"]
        wakes = [item for item in candidates if accepted([item], threshold, margin)]
        closeness = sorted((max(wake - threshold, margin + 1 - (rival - wake)), wake, rival, at)
                           for wake, rival, frames, at in candidates if frames)
        report[path] = {"falseWakes": len(wakes),
                        "falseWakesPerHour": round(len(wakes) * 3600 / seconds, 2) if seconds else None,
                        "events": [{"atMinute": round(at / 60, 2), "wake": wake, "rival": rival}
                                   for wake, rival, _, at in wakes],
                        "closestRejected": [{"short": gap, "wake": wake, "rival": rival, "atMinute": round(at / 60, 2)}
                                            for gap, wake, rival, at in closeness if gap > 0][:5]}
    return report


def verdict(results, quiet_hits, playback_hits, confuser_accepts, false_wakes, seconds):
    lines = {"test-quiet >= 29/30": quiet_hits >= 29, "test-playback >= 26/30": playback_hits >= 26,
             "confusers 0/30": confuser_accepts == 0,
             "background <= 1 false wake in 60 min": false_wakes <= 1 and seconds >= 3600}
    results["passLine"] = {**lines, "pass": all(lines.values())}


def run(dll, samples, out):
    detector = load_detector(dll)
    configure(detector)
    silence = (ctypes.c_int16 * RATE)()
    if detector.wake_fingerprint(silence, RATE, ctypes.byref(Fingerprint())):
        raise RuntimeError("The detector accepted silence as a usable wake clip.")
    scorer = Scorer(detector, samples / "enroll")
    cases = []
    for name in TEST_SETS:
        folder = samples / name
        if not folder.is_dir():
            continue
        log_path = folder / "takes.json"
        log = json.loads(log_path.read_text(encoding="utf-8")) if log_path.exists() else {}
        room = pcm_of(folder / "room-1.wav")[:2 * RATE * 2]
        for path in sorted(folder.glob("*.wav")):
            if label_of(path) == "room":
                continue
            clip = read_fingerprint(detector, path)
            cases.append({"set": name, "file": path.name, "label": label_of(path),
                          "style": log.get(path.name, {}).get("style", "unknown"),
                          "clip": [(*scorer.score(clip), clip.count, 0.0)] if clip.count else [],
                          "stream": scorer.stream(room + pcm_of(path) + bytes(RATE))})
    rules, paths = {}, {}
    for path in ("clip", "stream"):
        rows = [(case["label"] == "oliver", case[path]) for case in cases if case["set"] == "tune"]
        rules[path] = tune(rows)
        paths[path] = {**rules[path], **summarize(cases, path, rules[path])}
    noise = background(scorer, samples / "background", rules) if (samples / "background").is_dir() else None
    for path, results in paths.items():
        false_wakes = noise[path]["falseWakes"] if noise else 0
        verdict(results, results["test-quiet"]["hits"], results["test-playback"]["hits"],
                results["confusers"]["falseAccepts"], false_wakes, noise["seconds"] if noise else 0)
    report = {"templateBytes": ctypes.sizeof(Fingerprint),
              "templates": {"wake": len(scorer.wake), "competing": len(scorer.rival), "unusable": scorer.unusable},
              "rule": "nearest wake template <= threshold and nearest wake + margin < nearest competing",
              "paths": paths, "background": noise, "cases": cases}
    out.parent.mkdir(parents=True, exist_ok=True)
    out.write_text(json.dumps(report, indent=1), encoding="utf-8")
    print(json.dumps({path: {key: value for key, value in results.items() if key not in ("tune",)}
                      for path, results in paths.items()}, indent=1))
    if noise:
        print(json.dumps({key: value for key, value in noise.items()}, indent=1))


if __name__ == "__main__":
    run(*(Path(arg) for arg in sys.argv[1:4]))
