"""Record Harsh's voice samples for the wake-word and speech-to-text probes (T0.2, T0.4).

Run with the Oliver voice environment, which has sounddevice:
    python record_samples.py            # interactive sets, in the plan's order
    python record_samples.py --check    # show the pinned microphone, record nothing
    python record_samples.py --sets background --minutes 60

Audio is 16 kHz mono 16-bit from the microphone pinned in %LOCALAPPDATA%\\Oliver\\voice-input.txt,
converted by the Windows audio engine as the native client's capture does, and read through a
callback stream with a rate guard (sample_capture.py). A spoken check line comes first. Files go to
%LOCALAPPDATA%\\Oliver\\voice-samples\\<set>\\<label>-<n>.wav and stay on this PC. A rerun skips
takes that already exist, so a session can stop and resume.
"""
import argparse
import json
import msvcrt
import os
import random
import struct
import subprocess
import sys
import time
import traceback
import wave
import winreg
from pathlib import Path

import sounddevice

from sample_capture import CallbackInput, record_background

RATE = 16000
WORD_SAMPLES = 2 * RATE  # read_fingerprint accepts at most 32,000 samples
FRAME = RATE // 100
ROOT = Path(os.environ["LOCALAPPDATA"], "Oliver")
WHISPER = ROOT / "phase0" / "t04" / "whisper.cpp"
CHECK_LINE = "Oliver, what is the weather like in London today"
NAME_KEY = "{a45c254e-df1c-4efd-8020-67d146a850e0},2"
DESCRIPTION_KEY = "{b3f8fa53-0004-438e-9003-51a46e139bfc},6"
QUIET_STYLES = ["normal voice"] * 4 + ["casual, a little quicker"] * 3 + ["a bit softer, leaning back"] * 3
CONFUSABLE = {"olivia": "Olivia", "all-of-her": "all of her", "all-over": "all over", "olive": "olive"}
UTTERANCES = [
    "Open Spotify", "Pause the music", "Play the next song", "Turn the volume down a little",
    "Switch to Brave", "Open YouTube in the browser", "Start a focus timer",
    "Take a note to call the bank tomorrow", "Close Notepad", "What is my battery level",
    "What time is it in London right now", "How far is the moon from the earth",
    "What should I cook for dinner tonight", "When is my exam",
    "Remember that my exam is on Friday", "Explain what a binary search tree is",
    "Who wrote the theory of relativity", "What is the weather like outside today",
    "Tell me a fun fact about octopuses", "Remind me to drink some water in an hour",
]


def word_takes(pairs, styles):
    takes = [(label, text) for label, text, count in pairs for _ in range(count)]
    random.Random(len(takes)).shuffle(takes)
    rotation = iter(styles * len(takes))
    return [(label, text, next(rotation) if label == "oliver" else "normal voice") for label, text in takes]


SETS = {
    "enroll": word_takes([("oliver", "Oliver", 10)] + [(k, v, 3) for k, v in CONFUSABLE.items()],
                         ["normal, clear voice"]),
    "tune": word_takes([("oliver", "Oliver", 10)] + [(k, v, 2) for k, v in CONFUSABLE.items()]
                       + [("ollie", "Ollie", 1), ("a-lever", "a lever", 1)], QUIET_STYLES),
    "test-quiet": word_takes([("oliver", "Oliver", 30)], QUIET_STYLES),
    "test-playback": word_takes([("oliver", "Oliver", 30)], ["normal voice, do not raise it over the music"]),
    "confusers": word_takes([("oh-liver", "oh liver", 3), ("deliver", "deliver", 3), ("only", "only", 3),
                             ("alright", "alright", 3), ("ollie", "Ollie", 2), ("believer", "believer", 2)]
                            + [(k, v, 2) for k, v in CONFUSABLE.items()]
                            + [("own", "any short phrase of your own, under 1.5 seconds", 6)], ["normal voice"]),
    "utterances": [(f"utt{index:02}", text, "normal voice, as you would ask Oliver")
                   for index, text in enumerate(UTTERANCES, 1)],
}
INTROS = {
    "enroll": "Enrollment: Oliver's templates, plus the similar words he must refuse.",
    "tune": "Tuning set: used only to pick the detector's threshold.",
    "test-quiet": "Quiet test: 30 takes of 'Oliver' in a quiet room.",
    "test-playback": "Playback test: START MUSIC on the laptop speakers at your normal volume now.",
    "confusers": "Confusers: words that sound close to Oliver. Never say 'Oliver' here.",
    "utterances": "Questions and commands for the speech-to-text test. Read each line naturally.",
}


def ascii_name(text):
    return "".join(character for character in text if character.isascii()).strip().lower()


def pinned_device():
    pin = (ROOT / "voice-input.txt").read_text(encoding="utf-8").strip()
    endpoint = pin.rsplit(".", 1)[-1]
    key = rf"SOFTWARE\Microsoft\Windows\CurrentVersion\MMDevices\Audio\Capture\{endpoint}\Properties"
    with winreg.OpenKey(winreg.HKEY_LOCAL_MACHINE, key) as properties:
        name = winreg.QueryValueEx(properties, NAME_KEY)[0]
        description = winreg.QueryValueEx(properties, DESCRIPTION_KEY)[0]
    wasapi = next(index for index, api in enumerate(sounddevice.query_hostapis()) if api["name"] == "Windows WASAPI")
    wanted = ascii_name(f"{name} ({description})")
    matches = [index for index, device in enumerate(sounddevice.query_devices())
               if device["hostapi"] == wasapi and device["max_input_channels"] > 0
               and ascii_name(device["name"]) == wanted]
    if len(matches) != 1:
        raise SystemExit(f"Pinned microphone {name} ({description}) matched {len(matches)} WASAPI inputs.")
    return matches[0], f"{name} ({description})", pin


def levels(pcm):
    count = len(pcm) // 2 // FRAME
    samples = struct.unpack(f"<{count * FRAME}h", pcm[:count * FRAME * 2])
    return [sum(abs(value) for value in samples[i * FRAME:(i + 1) * FRAME]) // FRAME for i in range(count)]


def take_problem(pcm, room_level):
    frames = levels(pcm)
    peak = max(frames)
    if peak < max(3 * room_level, 30):
        return "no speech heard"
    active = [index for index, level in enumerate(frames) if level > max(peak / 14, 3 * room_level)]
    if active[0] < 3 or active[-1] > len(frames) - 4:
        return "speech touched the edge of the window"
    return None


def save(path, pcm):
    path.parent.mkdir(parents=True, exist_ok=True)
    with wave.open(str(path), "wb") as target:
        target.setnchannels(1)
        target.setsampwidth(2)
        target.setframerate(RATE)
        target.writeframes(pcm)


def flush(stream):
    while stream.read_available:
        stream.read(stream.read_available)


def keys():
    pressed = ""
    while msvcrt.kbhit():
        pressed += msvcrt.getwch().lower()
    return pressed


def countdown(stream):
    for mark in ("3", "2", "1"):
        print(f"  {mark} ", end="", flush=True)
        time.sleep(0.45)
        flush(stream)
    print(" >> SPEAK NOW", end="", flush=True)


def record_word(stream):
    return stream.read(WORD_SAMPLES)[0].tobytes()


def record_utterance(stream, room_level):
    threshold = max(4 * room_level, 40)
    pcm, heard, quiet = b"", False, 0
    while len(pcm) < 8 * RATE * 2:
        block = stream.read(RATE // 10)[0].tobytes()
        pcm += block
        loud = max(levels(block)) > threshold
        heard = heard or loud
        quiet = 0 if loud else quiet + 1
        if heard and quiet >= 12 and len(pcm) >= 2 * RATE * 2:
            break
    return pcm


def room_clip(stream, folder, log):
    path = folder / "room-1.wav"
    if not path.exists():
        print("  Room tone: stay silent for 3 seconds...", flush=True)
        flush(stream)
        save(path, stream.read(3 * RATE)[0].tobytes())
    with wave.open(str(path), "rb") as source:
        frames = sorted(levels(source.readframes(source.getnframes())))
    room = frames[len(frames) // 2]
    log["room-1.wav"] = {"medianFrameLevel": room}
    return room


def run_set(stream, name, samples):
    folder = samples / name
    folder.mkdir(parents=True, exist_ok=True)
    log_path = folder / "takes.json"
    log = json.loads(log_path.read_text(encoding="utf-8")) if log_path.exists() else {}
    print(f"\n=== {name} ({len(SETS[name])} takes) ===\n{INTROS[name]}")
    input("Press Enter when ready... ")
    room = room_clip(stream, folder, log)
    counts, index = {}, 0
    while index < len(SETS[name]):
        label, text, style = SETS[name][index]
        counts[label] = counts.get(label, 0) + 1
        path = folder / f"{label}-{counts[label]}.wav"
        if path.exists():
            index += 1
            continue
        prompt = text if label == "own" else f'"{text}"'
        print(f"\n[{name} {index + 1}/{len(SETS[name])}]  Say: {prompt}   ({style})")
        attempts = 0
        while True:
            attempts += 1
            countdown(stream)
            begun = time.monotonic()
            pcm = record_utterance(stream, room) if name == "utterances" else record_word(stream)
            wall = time.monotonic() - begun
            problem = None if name == "test-playback" else take_problem(pcm, room)
            if problem and attempts < 3:
                print(f"   -- {problem}, again.")
                continue
            break
        save(path, pcm)
        log[path.name] = {"text": text, "style": style, "attempts": attempts, "flag": problem,
                          "peakFrameLevel": max(levels(pcm)), "seconds": len(pcm) / 2 / RATE,
                          "wallSeconds": round(wall, 2)}
        log_path.write_text(json.dumps(log, indent=1), encoding="utf-8")
        print(f"   saved {path.name}.  [r] redo  [p] pause  [q] quit", end="", flush=True)
        time.sleep(0.6)
        pressed = keys()
        print()
        if "r" in pressed:
            path.unlink()
            counts[label] -= 1
            continue
        if "q" in pressed:
            raise SystemExit("Stopped. Run the same command again to resume.")
        if "p" in pressed:
            input("Paused. Press Enter to continue... ")
        index += 1
    if name == "test-playback":
        input("You can STOP THE MUSIC now. Press Enter... ")


def mic_check(stream, samples):
    """Records one spoken line and shows what whisper.cpp heard, so a broken capture stops here."""
    cli, model = WHISPER / "runtime" / "Release" / "whisper-cli.exe", WHISPER / "models" / "ggml-base.en-q5_1.bin"
    if not (cli.exists() and model.exists()):
        print(f"Microphone check skipped: whisper.cpp is not in {WHISPER}.")
        return
    path = samples / "mic-check.wav"
    while True:
        print(f'\n=== Microphone check ===\nSay: "{CHECK_LINE}"   (normal voice)')
        input("Press Enter when ready... ")
        flush(stream)
        countdown(stream)
        save(path, stream.read(4 * RATE)[0].tobytes())
        result = subprocess.run([str(cli), "-m", str(model), "-f", str(path), "-l", "en", "-nt", "-np"],
                                capture_output=True, text=True, check=False)
        heard = " ".join(line.strip() for line in result.stdout.splitlines() if line.strip())
        print(f'\n  Heard: "{heard}"' if heard else f"\n  Heard nothing. whisper-cli: {result.stderr.strip()[-200:]}")
        answer = input("  Is that what you said? [y] yes  [n] say it again  [q] stop: ").strip().lower()
        if answer.startswith("y"):
            return
        if answer.startswith("q"):
            raise SystemExit("Stopped at the microphone check. Nothing else was recorded.")


def main():
    parser = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    parser.add_argument("--sets", default=",".join(SETS), help="comma-separated, from: " + ", ".join([*SETS, "background"]))
    parser.add_argument("--minutes", type=int, default=60)
    parser.add_argument("--check", action="store_true")
    options = parser.parse_args()
    device, name, pin = pinned_device()
    settings = sounddevice.WasapiSettings(auto_convert=True)
    sounddevice.check_input_settings(device=device, samplerate=RATE, channels=1, dtype="int16", extra_settings=settings)
    print(f"Microphone: {name}  (pin {pin}, device {device}, 16 kHz mono)")
    if options.check:
        return
    samples = ROOT / "voice-samples"
    wanted = [item.strip() for item in options.sets.split(",") if item.strip()]
    unknown = set(wanted) - set(SETS) - {"background"}
    if unknown:
        raise SystemExit(f"Unknown sets: {', '.join(sorted(unknown))}")
    def open_stream(callback):
        return sounddevice.InputStream(device=pinned_device()[0], samplerate=RATE, channels=1, dtype="int16",
                                       extra_settings=settings, blocksize=FRAME, callback=callback)
    try:
        with CallbackInput(open_stream, RATE) as stream:
            if any(name != "background" for name in wanted):
                mic_check(stream, samples)
            for name in wanted:
                if name == "background":
                    record_background(stream, samples / "background", options.minutes, keys, flush)
                else:
                    run_set(stream, name, samples)
    except KeyboardInterrupt:
        raise SystemExit("\nStopped. Saved takes are kept; run the same command again to resume.")
    except Exception:
        samples.mkdir(parents=True, exist_ok=True)
        with open(samples / "record-error.log", "a", encoding="utf-8") as log:
            log.write(f"{time.strftime('%Y-%m-%d %H:%M:%S')}\n{traceback.format_exc()}\n")
        raise
    print(f"\nDone. Samples are in {samples}")


if __name__ == "__main__":
    sys.exit(main())
