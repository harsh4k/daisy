"""Compare speech-to-text engines on the recorded utterances (T0.4).

    python stt_compare.py --samples <utterances dir> --out <report.json> --engines a,b,...
        [--sapi-exe sapi_dictation.exe] [--whisper-cli whisper-cli.exe] [--wcpp-models DIR]

Each engine runs as a fresh child process per utterance, as a recognizer that starts for one
question and exits would. After the child exits, its peak working set and peak private commit are
read from Windows with K32GetProcessMemoryInfo, as the budget meter does. Latency is spawn to exit.
WER is (substitutions + deletions + insertions) / reference words, over all utterances.

Engines: sapi (Windows dictation, sapi_dictation.c); fw-base and fw-small.en (faster-whisper in
Oliver's voice-env, accuracy references only); wcpp-<model> for each ggml-<model>.bin in
--wcpp-models (whisper.cpp), and wcpp-<model>@ac<N> for the same model with audio context N
(512 covers 10 s of audio). Run it with the voice-env Python so faster-whisper is importable.
"""
import argparse
import ctypes
import json
import os
import re
import statistics
import subprocess
import sys
import time
import wave
from ctypes import wintypes
from pathlib import Path

OLIVER = Path("C:/Users/harsh/Documents/ChatGPT/Oliver/.expo")
WHISPER_DIRS = {"fw-base": OLIVER / "voice-model-base", "fw-small.en": OLIVER / "voice-model-small-en"}
SIZE_T = ctypes.c_size_t
kernel = ctypes.WinDLL("kernel32", use_last_error=True)


class Memory(ctypes.Structure):
    _fields_ = [("size", wintypes.DWORD), ("faults", wintypes.DWORD), ("peak_working", SIZE_T),
                ("working", SIZE_T), ("pool", SIZE_T * 4), ("commit", SIZE_T),
                ("peak_commit", SIZE_T), ("private", SIZE_T)]


kernel.K32GetProcessMemoryInfo.argtypes = (wintypes.HANDLE, ctypes.POINTER(Memory), wintypes.DWORD)
kernel.K32GetProcessMemoryInfo.restype = wintypes.BOOL


def whisper_child(model_dir, wav):
    """Child mode: load faster-whisper with Oliver's settings, transcribe one WAV, print JSON."""
    begin = time.perf_counter()
    import numpy
    from faster_whisper import WhisperModel
    model = WhisperModel(model_dir, device="cpu", compute_type="int8", cpu_threads=min(4, os.cpu_count() or 1),
                         local_files_only=True)
    loaded = time.perf_counter()
    with wave.open(wav, "rb") as source:
        audio = numpy.frombuffer(source.readframes(source.getnframes()), dtype=numpy.int16).astype(numpy.float32)
    segments, _ = model.transcribe(audio / 32768, language="en", beam_size=2, temperature=0.0,
                                   condition_on_previous_text=False, vad_filter=False)
    text = " ".join(segment.text.strip() for segment in segments)
    done = time.perf_counter()
    print(json.dumps({"text": text, "loadMs": round((loaded - begin) * 1000),
                      "recognizeMs": round((done - loaded) * 1000)}))


def words(text):
    text = text.lower().replace("-", " ")
    return re.sub(r"[^a-z0-9' ]+", " ", text).replace("'", "").split()


def edits(reference, hypothesis):
    row = list(range(len(hypothesis) + 1))
    for i, word in enumerate(reference, 1):
        previous, row[0] = row[0], i
        for j, guess in enumerate(hypothesis, 1):
            previous, row[j] = row[j], min(row[j] + 1, row[j - 1] + 1, previous + (word != guess))
    return row[-1]


def folder_bytes(path):
    path = Path(path)
    if path.is_file():
        return path.stat().st_size
    return sum(item.stat().st_size for item in path.rglob("*") if item.is_file())


def engines(options):
    found = {}
    venv_python = sys.executable
    base_python = getattr(sys, "_base_executable", sys.executable)
    script = str(Path(__file__).resolve())
    env_size = folder_bytes(Path(sys.prefix))
    for name in options.engines:
        if name == "sapi":
            exe = Path(options.sapi_exe).resolve()
            found[name] = {"command": lambda wav, exe=exe: ([str(exe)], {"DAISY_DICTATION_FILE": str(wav)}),
                           "parse": parse_sapi, "diskBytes": exe.stat().st_size,
                           "disk": "probe exe; recognizer ships with Windows"}
        elif name in WHISPER_DIRS:
            model = WHISPER_DIRS[name]
            # The venv's python.exe is a launcher that starts the real interpreter as a second
            # process. Starting the base interpreter with __PYVENV_LAUNCHER__ keeps one measured process.
            found[name] = {"command": lambda wav, model=model: (
                [base_python, "-B", script, "--child-whisper", str(model), str(wav)],
                {"__PYVENV_LAUNCHER__": venv_python}),
                "parse": parse_json, "diskBytes": env_size + folder_bytes(model),
                "disk": f"voice-env {env_size} + model {folder_bytes(model)}"}
        elif name.startswith("wcpp-"):
            model_name, _, tweak = name[5:].partition("@")
            if tweak and not re.fullmatch(r"ac\d+", tweak):
                raise SystemExit(f"Unknown whisper.cpp option @{tweak}; only @ac<audio context> is known")
            extra = ["-ac", tweak[2:]] if tweak else []
            model = Path(options.wcpp_models) / f"ggml-{model_name}.bin"
            cli = Path(options.whisper_cli).resolve()
            runtime = sum(item.stat().st_size for item in cli.parent.iterdir()  # what whisper-cli loads
                          if item.name in ("whisper-cli.exe", "whisper.dll") or item.name.startswith("ggml"))
            found[name] = {"command": lambda wav, model=model, cli=cli, extra=extra: (
                [str(cli), "-m", str(model), "-f", str(wav), "-l", "en", "-t", str(min(4, os.cpu_count() or 1)),
                 "-bs", "2", "-nt", "-np", *extra], {}),
                "parse": parse_text, "diskBytes": runtime + model.stat().st_size,
                "disk": f"runtime {runtime} + model {model.stat().st_size}"}
        else:
            raise SystemExit(f"Unknown engine {name}")
    return found


def parse_sapi(output):
    lines = output.splitlines()
    text = lines[0][5:] if lines and lines[0].startswith("text=") else ""
    stats = dict(item.split("=", 1) for item in (lines[1].split() if len(lines) > 1 else []))
    if stats.get("status") not in (None, "0"):
        raise RuntimeError(f"SAPI status {int(stats['status']):#010x}")
    return text, {key: int(value) for key, value in stats.items() if key != "status"}


def parse_json(output):
    data = json.loads(output.strip().splitlines()[-1])
    return data.pop("text"), data


def parse_text(output):
    return " ".join(line.strip() for line in output.splitlines() if line.strip()), {}


def run_once(engine, wav):
    command, extra = engine["command"](wav)
    started = time.perf_counter()
    child = subprocess.Popen(command, stdout=subprocess.PIPE, stderr=subprocess.PIPE,
                             env={**os.environ, **extra}, creationflags=subprocess.CREATE_NO_WINDOW)
    try:
        output, errors = child.communicate(timeout=180)
    except subprocess.TimeoutExpired:
        child.kill()
        output, errors = child.communicate()
    elapsed = time.perf_counter() - started
    memory = Memory(size=ctypes.sizeof(Memory))
    if not kernel.K32GetProcessMemoryInfo(int(child._handle), ctypes.byref(memory), memory.size):
        raise ctypes.WinError(ctypes.get_last_error())
    row = {"latencyMs": round(elapsed * 1000), "exitCode": child.returncode,
           "peakWorkingBytes": memory.peak_working, "peakPrivateCommitBytes": memory.peak_commit}
    try:
        if child.returncode:
            raise RuntimeError(errors.decode("utf-8", "replace").strip()[-300:] or f"exit {child.returncode}")
        row["text"], row["child"] = engine["parse"](output.decode("utf-8", "replace"))
    except (RuntimeError, ValueError, KeyError, IndexError) as error:
        row["text"], row["error"] = "", str(error)
    return row


def compare(options):
    log = json.loads((options.samples / "takes.json").read_text(encoding="utf-8"))
    clips = [(options.samples / name, entry["text"]) for name, entry in sorted(log.items())
             if name.startswith("utt") and (options.samples / name).exists()]
    if not clips:
        raise SystemExit("No utterances found.")
    report = {"utterances": len(clips), "settings": "faster-whisper int8, beam 2, cpu_threads min(4, cores); "
              "whisper.cpp -bs 2 -t min(4, cores); one discarded warm-up run per engine", "engines": {}}
    for name, engine in engines(options).items():
        run_once(engine, clips[0][0])
        rows, errors_total, reference_total = [], 0, 0
        for wav, reference in clips:
            row = run_once(engine, wav)
            expected, heard = words(reference), words(row["text"])
            row.update(file=wav.name, reference=reference, wordErrors=edits(expected, heard))
            errors_total += row["wordErrors"]
            reference_total += len(expected)
            rows.append(row)
            print(f"{name:12} {wav.name:12} {row['latencyMs']:6} ms  {row['peakWorkingBytes'] / 1e6:7.1f} MB  "
                  f"{row['text'][:60]!r}", flush=True)
        report["engines"][name] = {
            "wer": round(errors_total / reference_total, 4), "failures": sum("error" in row for row in rows),
            "medianLatencyMs": statistics.median(row["latencyMs"] for row in rows),
            "medianRecognizeMs": statistics.median(row.get("child", {}).get("recognizeMs", row["latencyMs"])
                                                   for row in rows),
            "peakWorkingBytes": max(row["peakWorkingBytes"] for row in rows),
            "peakPrivateCommitBytes": max(row["peakPrivateCommitBytes"] for row in rows),
            "diskBytes": engine["diskBytes"], "disk": engine["disk"], "runs": rows}
    options.out.parent.mkdir(parents=True, exist_ok=True)
    options.out.write_text(json.dumps(report, indent=1), encoding="utf-8")
    print("\n| Engine | WER | Median latency | Peak working set | Peak private commit | Disk |")
    print("|---|---:|---:|---:|---:|---:|")
    for name, data in report["engines"].items():
        print(f"| {name} | {data['wer']:.1%} | {data['medianLatencyMs'] / 1000:.2f} s | "
              f"{data['peakWorkingBytes'] / 1e6:.1f} MB | {data['peakPrivateCommitBytes'] / 1e6:.1f} MB | "
              f"{data['diskBytes'] / 1e6:.1f} MB |")


def main():
    if len(sys.argv) == 4 and sys.argv[1] == "--child-whisper":
        return whisper_child(sys.argv[2], sys.argv[3])
    parser = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    parser.add_argument("--samples", type=Path, required=True)
    parser.add_argument("--out", type=Path, required=True)
    parser.add_argument("--engines", type=lambda value: value.split(","), default=["sapi", "fw-base", "fw-small.en"])
    parser.add_argument("--sapi-exe")
    parser.add_argument("--whisper-cli")
    parser.add_argument("--wcpp-models")
    compare(parser.parse_args())


if __name__ == "__main__":
    main()
