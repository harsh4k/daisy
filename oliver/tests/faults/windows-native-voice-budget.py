"""Measure the native Daisy preview alongside one-turn Oliver speech on Windows."""

import argparse
from collections import defaultdict
import ctypes
from ctypes import wintypes
import json
import os
from pathlib import Path
import subprocess
import tempfile
import time
import winreg


CAP = 10_000_000
INSTALL_CAP = 100_000_000
SAMPLE_SECONDS = 0.05
NO_WINDOW = subprocess.CREATE_NO_WINDOW
SIZE_T = ctypes.c_size_t
kernel = ctypes.WinDLL("kernel32", use_last_error=True)


class ProcessEntry(ctypes.Structure):
    _fields_ = [("size", wintypes.DWORD), ("usage", wintypes.DWORD), ("pid", wintypes.DWORD),
                ("heap", SIZE_T), ("module", wintypes.DWORD), ("threads", wintypes.DWORD),
                ("parent", wintypes.DWORD), ("priority", wintypes.LONG), ("flags", wintypes.DWORD),
                ("name", wintypes.WCHAR * 260)]


class Memory(ctypes.Structure):
    _fields_ = [("size", wintypes.DWORD), ("faults", wintypes.DWORD), ("peak_working", SIZE_T),
                ("working", SIZE_T), ("pool", SIZE_T * 4), ("commit", SIZE_T),
                ("peak_commit", SIZE_T), ("private", SIZE_T)]


kernel.CreateToolhelp32Snapshot.argtypes = (wintypes.DWORD, wintypes.DWORD)
kernel.CreateToolhelp32Snapshot.restype = wintypes.HANDLE
for snapshot_read in (kernel.Process32FirstW, kernel.Process32NextW):
    snapshot_read.argtypes = (wintypes.HANDLE, ctypes.POINTER(ProcessEntry))
    snapshot_read.restype = wintypes.BOOL
kernel.OpenProcess.argtypes = (wintypes.DWORD, wintypes.BOOL, wintypes.DWORD)
kernel.OpenProcess.restype = wintypes.HANDLE
kernel.CloseHandle.argtypes = (wintypes.HANDLE,)
kernel.K32GetProcessMemoryInfo.argtypes = (wintypes.HANDLE, ctypes.POINTER(Memory), wintypes.DWORD)
kernel.K32GetProcessMemoryInfo.restype = wintypes.BOOL


def processes():
    snapshot = kernel.CreateToolhelp32Snapshot(2, 0)
    if snapshot == ctypes.c_void_p(-1).value:
        raise ctypes.WinError(ctypes.get_last_error())
    try:
        entry = ProcessEntry(size=ctypes.sizeof(ProcessEntry))
        if not kernel.Process32FirstW(snapshot, ctypes.byref(entry)):
            raise ctypes.WinError(ctypes.get_last_error())
        entries = {entry.pid: (entry.name, entry.parent)}
        while kernel.Process32NextW(snapshot, ctypes.byref(entry)):
            entries[entry.pid] = (entry.name, entry.parent)
        return entries
    finally:
        kernel.CloseHandle(snapshot)


def memory(pid):
    process = kernel.OpenProcess(0x1000, False, pid)
    if not process:
        return None
    try:
        result = Memory(size=ctypes.sizeof(Memory))
        if kernel.K32GetProcessMemoryInfo(process, ctypes.byref(result), result.size):
            return result
    finally:
        kernel.CloseHandle(process)
    return None


class Budget:
    def __init__(self, panel, voice):
        self.roots = {panel: "native panel", voice: "voice fixture"}
        self.peak_working = self.peak_commit = self.samples = 0
        self.by_process = {}

    def sample(self):
        entries = processes()
        duties = self.roots.copy()
        children = defaultdict(list)
        for pid, (name, parent) in entries.items():
            children[parent].append((pid, name.lower()))
        pending = list(duties)
        while pending:
            for pid, name in children[pending.pop()]:
                if pid in duties or name in ("brave.exe", "csc.exe", "cvtres.exe"):
                    continue
                duties[pid] = "speech worker" if name in ("python.exe", "pythonw.exe") else "runtime child"
                pending.append(pid)
        working = commit = 0
        for pid, role in duties.items():
            data = memory(pid)
            if data is None:
                continue
            working += data.working
            commit += data.commit
            name = entries.get(pid, ("unknown", 0))[0]
            stats = self.by_process.setdefault(pid, {"role": role, "image": name,
                                                     "peakWorkingBytes": 0, "peakPrivateCommitBytes": 0})
            stats["peakWorkingBytes"] = max(stats["peakWorkingBytes"], data.peak_working)
            stats["peakPrivateCommitBytes"] = max(stats["peakPrivateCommitBytes"], data.peak_commit)
        self.peak_working = max(self.peak_working, working)
        self.peak_commit = max(self.peak_commit, commit)
        self.samples += 1


def brave_path():
    key = r"Software\Microsoft\Windows\CurrentVersion\App Paths\brave.exe"
    for hive in (winreg.HKEY_CURRENT_USER, winreg.HKEY_LOCAL_MACHINE):
        try:
            with winreg.OpenKey(hive, key) as installed:
                candidate = Path(winreg.QueryValue(installed, "").strip('"'))
                if candidate.name.lower() == "brave.exe" and candidate.is_file():
                    return candidate
        except FileNotFoundError:
            continue
    raise FileNotFoundError("Brave was not found in Windows App Paths.")


def debug_port(brave, profile):
    endpoint = profile / "DevToolsActivePort"
    deadline = time.monotonic() + 12
    while time.monotonic() < deadline and brave.poll() is None:
        if endpoint.exists():
            lines = endpoint.read_text(encoding="utf-8").splitlines()
            if lines and lines[0].isdigit():
                return int(lines[0])
        time.sleep(0.08)
    raise RuntimeError("The isolated Brave profile did not open its local debug endpoint.")


def run(root, panel_path, turns, fixture):
    if any(name.lower() == "daisynative.exe" for name, _ in processes().values()):
        raise RuntimeError("Close the native Daisy preview before running the budget check.")
    panel_env = {**os.environ, "DAISY_NATIVE_PREVIEW_WIDTH": "1024",
                 "DAISY_NATIVE_PREVIEW_FILE": str(fixture / "panel.bmp")}
    brave = brave_path()
    profile = fixture / "brave"
    children = []
    try:
        panel = subprocess.Popen([panel_path], env=panel_env, creationflags=NO_WINDOW)
        children.append(panel)
        browser = subprocess.Popen([brave, "--user-data-dir=" + str(profile), "--remote-debugging-port=0",
                                    "--no-first-run", "--no-default-browser-check", "--force-renderer-accessibility",
                                    "--window-position=-2800,-1800", "about:blank"], creationflags=NO_WINDOW,
                                   stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
        children.append(browser)
        port = debug_port(browser, profile)
        runner = root / "tests/faults/native-voice-budget-turn.ps1"
        helper = subprocess.Popen(["powershell.exe", "-NoProfile", "-File", runner, "-Panel", str(panel.pid),
                                   "-Browser", str(browser.pid), "-Brave", brave, "-Profile", profile,
                                   "-Port", str(port), "-Turns", str(turns)], stdout=subprocess.PIPE,
                                  stderr=subprocess.STDOUT, text=True, encoding="utf-8", errors="replace",
                                  creationflags=NO_WINDOW)
        children.append(helper)
        budget = Budget(panel.pid, helper.pid)
        deadline = time.monotonic() + 40 + 20 * turns
        while helper.poll() is None and time.monotonic() < deadline:
            budget.sample()
            time.sleep(SAMPLE_SECONDS)
        output, _ = helper.communicate(timeout=2)
        if helper.returncode:
            raise RuntimeError(output.strip())
        observations = [json.loads(line) for line in output.splitlines() if line.startswith("{")]
        roles = {row["role"] for row in budget.by_process.values()}
        if len(observations) != turns or not (set(budget.roots.values()) | {"speech worker"}) <= roles:
            raise RuntimeError("The fixture did not measure all turns and required processes.")
        return budget, observations
    finally:
        for child in reversed(children):
            if child.poll() is None:
                child.terminate()
                child.wait(timeout=5)


def folder_bytes(path):
    return sum(file.stat().st_size for file in path.rglob("*") if file.is_file())


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("native_panel", type=Path)
    parser.add_argument("report", type=Path)
    parser.add_argument("--turns", default=4, type=int, choices=range(1, 9))
    parser.add_argument("--enforce-budget", action="store_true")
    options = parser.parse_args()
    report = options.report.resolve()
    panel = options.native_panel.resolve(strict=True)
    root = Path(__file__).resolve().parents[2]
    report.parent.mkdir(parents=True, exist_ok=True)
    with tempfile.TemporaryDirectory(prefix="daisy-voice-", dir=report.parent, ignore_cleanup_errors=True) as fixture:
        budget, turns = run(root, panel, options.turns, Path(fixture))
    storage = {"nativePanel": panel.stat().st_size,
               "localSpeechModel": folder_bytes(root / ".expo/voice-model-base"),
               "localSpeechEnvironment": folder_bytes(root / ".expo/voice-env"),
               "voiceAndSpeechSources": folder_bytes(root / "apps/windows-voice") + folder_bytes(root / "services/speech")}
    result = {"scope": "Headless native hover and signed-out browser with paced synthetic voice and wave readout",
              "excludes": ["physical microphone and speaker", "browser and test compiler", "GPU and OS brokers"],
              "sampleIntervalMs": SAMPLE_SECONDS * 1000, "samples": budget.samples,
              "ramCapBytes": CAP, "peakSampledWorkingBytes": budget.peak_working,
              "peakSampledPrivateCommitBytes": budget.peak_commit, "processPeaks": list(budget.by_process.values()),
              "installCapBytes": INSTALL_CAP, "storageBytesByComponent": storage,
              "storageLowerBoundBytes": sum(storage.values()), "turns": turns}
    result["withinSampledBudget"] = (max(budget.peak_working, budget.peak_commit) <= CAP and
                                     result["storageLowerBoundBytes"] <= INSTALL_CAP)
    payload = json.dumps(result, indent=2) + "\n"
    report.write_text(payload, encoding="utf-8")
    print(payload, end="")
    return int(options.enforce_budget and not result["withinSampledBudget"])


if __name__ == "__main__":
    raise SystemExit(main())
