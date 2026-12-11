"""Check sample_capture.py without a microphone (about 30 s).

    python check_sample_capture.py

A fake stream calls the callback with 10 ms blocks from a thread, at a chosen share of real time
and for a chosen time, as a microphone that loses frames or is reset by Windows would. Exits 1 if
any check fails.
"""
import builtins
import tempfile
import threading
import time
import wave
from pathlib import Path

import numpy

import sample_capture
from sample_capture import CallbackInput, CaptureError, DeviceLost, record_background

RATE = 16000
FRAME = RATE // 100


class FakeStream:
    def __init__(self, callback, ratio, seconds):
        self.callback, self.ratio, self.seconds, self.running = callback, ratio, seconds, False

    def start(self):
        self.running = True
        threading.Thread(target=self.run, daemon=True).start()

    def run(self):
        began, sent = time.monotonic(), 0
        while self.running and (self.seconds is None or time.monotonic() - began < self.seconds):
            due = int((time.monotonic() - began) * RATE * self.ratio)
            while sent + FRAME <= due:
                self.callback(numpy.zeros((FRAME, 1), dtype=numpy.int16), FRAME, None, 0)
                sent += FRAME
            time.sleep(0.005)

    def close(self, ignore_errors=False):
        self.running = False


def opener(*plans):
    """Hands out one fake stream per (ratio, seconds) plan in turn; a plan of None fails to open."""
    plans = list(plans)

    def open_stream(callback):
        plan = plans.pop(0) if plans else (1.0, None)
        if plan is None:
            raise SystemExit("Pinned microphone matched 0 WASAPI inputs.")
        return FakeStream(callback, *plan)
    return open_stream


def flush(stream):
    while stream.read_available:
        stream.read(stream.read_available)


def seconds_in(folder):
    lengths = {}
    for path in sorted(folder.glob("*.wav")):
        with wave.open(str(path), "rb") as source:
            lengths[path.name] = source.getnframes() / source.getframerate()
    return lengths


def read_for(stream, seconds):
    began = time.monotonic()
    while time.monotonic() - began < seconds:
        stream.read(RATE // 10)


def full_rate():
    with CallbackInput(opener((1.0, None)), RATE) as stream:
        read_for(stream, 6.5)
    return True, "6.5 s of reads at the full rate raised nothing"


def low_rate():
    with CallbackInput(opener((0.6, None)), RATE) as stream:
        try:
            read_for(stream, 12)
        except DeviceLost as error:
            return False, f"DeviceLost instead: {error}"
        except CaptureError as error:
            return True, str(error)
    return False, "60% delivery was accepted for 12 s"


def device_lost():
    with CallbackInput(opener((1.0, 1.0)), RATE) as stream:
        try:
            read_for(stream, 6)
        except DeviceLost as error:
            return True, str(error)
    return False, "no DeviceLost after the stream went silent"


def background(plans, existing, minutes):
    with tempfile.TemporaryDirectory() as name:
        folder = Path(name)
        for file_name, seconds in existing.items():
            with wave.open(str(folder / file_name), "wb") as target:
                target.setnchannels(1)
                target.setsampwidth(2)
                target.setframerate(RATE)
                target.writeframes(bytes(2 * RATE * seconds))
        with CallbackInput(opener(*plans), RATE) as stream:
            record_background(stream, folder, minutes, lambda: "", flush)
        return seconds_in(folder)


def background_resumes_and_reopens():
    lengths = background([(1.0, 1.5), (1.0, None)], {"background-1.wav": 1}, 4 / 60)
    expected = {"background-1.wav": 1.0, "background-2.wav": 1.0, "background-3.wav": 2.0}
    return lengths == expected, f"files {lengths}"


def background_keeps_minutes():
    lengths = background([(1.0, 1.3), None], {}, 5 / 60)
    return lengths == {"background-1.wav": 1.0}, f"files {lengths}"


def background_drops_empty_file():
    lengths = background([(1.0, 0.4), None], {}, 5 / 60)
    return lengths == {}, f"files {lengths}"


def main():
    builtins.input = lambda prompt="": ""
    sample_capture.REOPEN_SECONDS = 0
    checks = [full_rate, low_rate, device_lost, background_resumes_and_reopens, background_keeps_minutes,
              background_drops_empty_file]
    failed = 0
    for check in checks:
        passed, detail = check()
        failed += not passed
        print(f"\n{'PASS' if passed else 'FAIL'} {check.__name__}: {detail}", flush=True)
    return 1 if failed else 0


if __name__ == "__main__":
    raise SystemExit(main())
