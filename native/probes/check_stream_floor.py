"""Check that the command stream keeps hearing words while steady sound plays in the room.

    python check_stream_floor.py <dll>

The DLL holds command_stream.c and wake_fingerprint.c (built as in check_command_action.ps1 or
check_wake_real.py). Every signal is generated here: a quiet room, a steady music bed (the dry-run
bed of T0.2), a steady fan hiss, continuous speech-like syllables and a two-syllable word.
Only the standard library is needed.
"""
import ctypes
import math
import random
import sys
from pathlib import Path

RATE = 16000
Block = ctypes.POINTER(ctypes.c_int16)
Candidate = ctypes.CFUNCTYPE(None, Block, ctypes.c_uint, ctypes.c_void_p)


class Fingerprint(ctypes.Structure):
    _fields_ = [("count", ctypes.c_uint), ("frames", (ctypes.c_int8 * 23) * 124)]


def load(path):
    detector = ctypes.CDLL(str(path.resolve()))
    detector.command_stream_size.restype = ctypes.c_size_t
    detector.command_stream_push.argtypes = (ctypes.c_void_p, Block, ctypes.c_uint, Candidate, ctypes.c_void_p)
    detector.command_stream_push.restype = None
    detector.wake_fingerprint.argtypes = (Block, ctypes.c_uint, ctypes.POINTER(Fingerprint))
    detector.wake_fingerprint.restype = ctypes.c_uint
    return detector


def room(seconds, level=10, seed=1):
    rng = random.Random(seed)
    return [rng.randint(-2 * level, 2 * level) for _ in range(int(seconds * RATE))]


def bed(seconds):
    """The T0.2 dry-run music bed, with a little room noise so that no two frames are identical."""
    hiss = room(seconds, level=1, seed=4)
    return [int(900 * (math.sin(2 * math.pi * 220 * i / RATE) * (0.6 + 0.4 * math.sin(2 * math.pi * 2 * i / RATE))
                       + 0.5 * math.sin(2 * math.pi * 330 * i / RATE))) + hiss[i] for i in range(len(hiss))]


def fan(seconds):
    return room(seconds, level=300, seed=2)


def word(amplitude=3000, seconds=0.6):
    """Two voiced syllables with a short closure between them."""
    count, out = int(seconds * RATE), []
    for i in range(count):
        phase = i / count
        envelope = math.sin(math.pi * phase / 0.45) if phase < 0.45 else             math.sin(math.pi * (phase - 0.55) / 0.45) if phase > 0.55 else 0.0
        voice = sum(math.sin(2 * math.pi * 140 * k * i / RATE) / k for k in range(1, 6))
        out.append(int(amplitude * envelope * voice / 2))
    return out


def talk(seconds):
    """Speech-like syllables with no pause: each ends in a consonant whose level varies many times
    over (a closure, a fricative, a glide), as in real and synthesized speech. Not steady."""
    rng = random.Random(3)
    out = []
    while len(out) < seconds * RATE:
        nucleus, strength = int(RATE * rng.uniform(0.1, 0.2)), rng.uniform(800, 3000)
        out += [int(strength * math.sin(math.pi * i / nucleus) * math.sin(2 * math.pi * 160 * i / RATE))
                for i in range(nucleus)]
        rest = math.exp(rng.uniform(math.log(15), math.log(600)))
        out += [int(rest * rng.uniform(-2, 2)) for _ in range(int(RATE * rng.uniform(0.02, 0.08)))]
    return out[:int(seconds * RATE)]


def mix(*layers):
    length = max(len(layer) for layer in layers)
    return [max(-32768, min(32767, sum(layer[i] for layer in layers if i < len(layer)))) for i in range(length)]


def candidates(detector, pcm):
    """(start, end) in seconds of every candidate clip the stream hands on, found by its first frame."""
    state = ctypes.create_string_buffer(detector.command_stream_size())
    found = []
    frames = {tuple(pcm[i:i + 160]): i for i in reversed(range(0, len(pcm) - 159, 160))}

    @Candidate
    def heard(block, count, _context):
        start = frames.get(tuple(block[:160]))
        found.append((round(start / RATE, 2), round((start + count) / RATE, 2)) if start is not None else (None, None))

    for offset in range(0, len(pcm), 1600):
        chunk = pcm[offset:offset + 1600]
        detector.command_stream_push(state, (ctypes.c_int16 * len(chunk))(*chunk), len(chunk), heard, None)
    return found


def usable(detector, pcm):
    mark = Fingerprint()
    return detector.wake_fingerprint((ctypes.c_int16 * len(pcm))(*pcm), len(pcm), ctypes.byref(mark))


def expect(name, found, starts):
    """Each expected start must match one candidate that begins within 0.25 s before it, and nothing else."""
    ok = len(found) == len(starts) and all(begin is not None and start - 0.25 <= begin <= start
                                           for (begin, _), start in zip(found, starts))
    print(f"{'ok  ' if ok else 'FAIL'} {name}: {found}")
    return ok


def run(dll):
    detector = load(dll)
    tail = [0] * RATE
    checks = [
        expect("word in a quiet room", candidates(detector, room(2) + mix(room(0.6), word()) + room(1)), [2.0]),
        expect("music bed alone", candidates(detector, bed(5) + tail), []),
        expect("fan hiss alone", candidates(detector, fan(5) + tail), []),
        expect("word over the music bed", candidates(detector, mix(bed(5), [0] * 3 * RATE + word(2000)) + tail), [3.0]),
        expect("word over the fan", candidates(detector, mix(fan(5), [0] * 3 * RATE + word(2000)) + tail), [3.0]),
        expect("word 0.6 s after the bed stops", candidates(detector, bed(3) + mix(room(1.2), [0] * 9600 + word()) + tail), [3.6]),
        # Talk with no pause for 2.5 s is speech, not steady sound: it stays one candidate.
        expect("2.5 s of continuous talk", candidates(detector, talk(2.5) + tail), [0.0]),
    ]
    clip = mix(bed(2), [0] * 8000 + word(2000))
    checks.append(usable(detector, clip) > 0)
    print(f"{'ok  ' if checks[-1] else 'FAIL'} 2 s clip with a word over the bed has a usable fingerprint")
    checks.append(usable(detector, bed(2)) == 0)
    print(f"{'ok  ' if checks[-1] else 'FAIL'} 2 s clip of the bed alone has none")
    checks.append(usable(detector, [0] * 2 * RATE) == 0)
    print(f"{'ok  ' if checks[-1] else 'FAIL'} silence has none")
    if not all(checks):
        raise SystemExit("The command stream lost words under steady sound.")


if __name__ == "__main__":
    run(Path(sys.argv[1]))
