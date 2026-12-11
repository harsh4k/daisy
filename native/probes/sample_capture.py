"""Microphone capture for record_samples.py that keeps every frame, and its background recording.

On 2026-12-03 PortAudio's blocking WASAPI read() lost about 40% of the frames from the pinned laptop
microphone (Intel Smart Sound array). It delivered 0.60 of the nominal rate, both at 16 kHz and at
the device's own 48 kHz, and raised no overflow flag. A callback stream on the same endpoint
delivered 1.000. So the callback queues each block, read() hands the blocks out, and reads compare
the frames delivered with the wall clock: no take is saved from a stream that is losing audio.
check_sample_capture.py exercises this module without a microphone.
"""
import queue
import time
import wave

import numpy

MIN_RATIO = 0.98  # frames delivered per wall-clock second, as a share of the nominal rate
RATE_WINDOW = 5.0  # wall seconds per rate check
SILENT_LIMIT = 2.0  # seconds without a block before the microphone counts as lost
CHUNK_SECONDS = 300  # background audio per file
REOPEN_SECONDS = 120  # how long the background waits for a reset microphone to come back


class CaptureError(RuntimeError):
    """The microphone is losing audio, so nothing more may be saved."""


class DeviceLost(CaptureError):
    """The microphone stopped sending audio, for example when Windows reset the endpoint."""


class CallbackInput:
    """A callback stream behind sounddevice's blocking interface: read(frames) and read_available.

    open_stream(callback) returns an unstarted sounddevice.InputStream that calls callback. It is
    called again by reopen(), so it should look the pinned device up afresh.
    """

    def __init__(self, open_stream, rate):
        self.open_stream = open_stream
        self.rate = rate
        self.stream = None
        self.status_flags = 0

    def __enter__(self):
        self.open()
        return self

    def __exit__(self, *_):
        self.close()

    def open(self):
        self.blocks = queue.Queue()
        self.pending = numpy.zeros((0, 1), dtype=numpy.int16)
        self.delivered = 0
        self.window = None  # (wall time, frames delivered) when the current rate check began
        self.stream = self.open_stream(self.heard)
        self.stream.start()

    def close(self):
        if self.stream is not None:
            self.stream.close(ignore_errors=True)
            self.stream = None

    def reopen(self, wait_seconds):
        """Opens the microphone again after DeviceLost. Raises DeviceLost if it is not back in time."""
        deadline = time.monotonic() + wait_seconds
        while True:
            self.close()
            try:
                self.open()
                return
            except (Exception, SystemExit) as error:  # the endpoint may still be missing or resetting
                if time.monotonic() >= deadline:
                    raise DeviceLost(f"The microphone did not come back within {wait_seconds} s: {error}") from error
            time.sleep(5)

    def heard(self, block, frames, _time, status):
        if self.window is None:  # measure from the first block, so the stream's start-up is not counted
            self.window = (time.monotonic(), self.delivered)
        self.blocks.put(block.copy())
        self.delivered += frames
        if status:
            self.status_flags += 1

    @property
    def read_available(self):
        parts = [self.pending]
        while True:
            try:
                parts.append(self.blocks.get_nowait())
            except queue.Empty:
                break
        self.pending = numpy.concatenate(parts)
        return len(self.pending)

    def read(self, frames):
        parts, have = [self.pending], len(self.pending)
        while have < frames:
            try:
                block = self.blocks.get(timeout=SILENT_LIMIT)
            except queue.Empty:
                raise DeviceLost(f"The microphone sent no audio for {SILENT_LIMIT:.0f} s.") from None
            parts.append(block)
            have += len(block)
        joined = numpy.concatenate(parts)
        self.pending = joined[frames:]
        self.check_rate()
        return joined[:frames], False

    def check_rate(self):
        if self.window is None:
            return
        began, counted = self.window
        now = time.monotonic()
        if now - began < RATE_WINDOW:
            return
        ratio = (self.delivered - counted) / ((now - began) * self.rate)
        self.window = (now, self.delivered)
        if ratio < MIN_RATIO:
            raise CaptureError(f"The microphone delivered only {ratio:.1%} of its audio over the last "
                               f"{now - began:.0f} s, so it is losing sound. Nothing more was saved.")


def recorded_seconds(folder):
    total = 0.0
    for path in folder.glob("background-*.wav"):
        with wave.open(str(path), "rb") as source:
            total += source.getnframes() / source.getframerate()
    return total


def record_background(stream, folder, minutes, keys, flush):
    """Records the room until the folder holds `minutes` of audio in 5-minute files.

    A rerun adds to what is already there. If Windows resets the microphone, the recording reopens
    it and goes on in a new file; if it does not come back, the minutes so far are kept.
    """
    folder.mkdir(parents=True, exist_ok=True)
    goal, have = round(minutes * 60), recorded_seconds(folder)
    if have >= goal:
        print(f"Background: {have / 60:.1f} minutes are already recorded.")
        return
    print("Background: records the room for normal use of the PC. Pick an hour without private calls,")
    print("and do not say 'Oliver' during it. Press q to stop early.")
    input("Press Enter to start... ")
    flush(stream)
    index = max((int(path.stem.rsplit("-", 1)[1]) for path in folder.glob("background-*.wav")), default=0)
    while have < goal:
        index += 1
        path, written, lost = folder / f"background-{index}.wav", 0, None
        with wave.open(str(path), "wb") as target:
            target.setnchannels(1)
            target.setsampwidth(2)
            target.setframerate(stream.rate)
            while written < CHUNK_SECONDS and have < goal:
                try:
                    block = stream.read(stream.rate)[0]
                except DeviceLost:
                    print(f"\n  The microphone stopped sending audio; reopening it (up to {REOPEN_SECONDS} s)...")
                    try:
                        stream.reopen(REOPEN_SECONDS)
                        flush(stream)
                    except DeviceLost as error:
                        lost = error
                    break
                target.writeframes(block.tobytes())
                written, have = written + 1, have + 1
                print(f"\r  recorded {int(have) // 60:02}:{int(have) % 60:02} of {minutes}:00  ", end="", flush=True)
                if "q" in keys():
                    print("\nStopped early; the minutes so far are kept. Run the session again to add the rest.")
                    return
        if not written:
            path.unlink()
        if lost:
            print(f"  {lost}\n  The minutes so far are kept. Run the session again to add the rest.")
            return
    print("\nBackground recording finished.")
