"""Smoke test Daisy against a silent, exclusive Windows media session."""
import asyncio
import ctypes as c
import json
import subprocess
import sys
from ctypes import wintypes as w
from pathlib import Path

from winsdk.windows.media import MediaPlaybackStatus, MediaPlaybackType, SystemMediaTransportControlsButton
from winsdk.windows.media.control import GlobalSystemMediaTransportControlsSessionManager
from winsdk.windows.media.playback import MediaPlayer

user32 = c.WinDLL("user32", use_last_error=True)
kernel32 = c.WinDLL("kernel32", use_last_error=True)
LRESULT = c.c_ssize_t
TITLE = "Daisy silent playback test"


def native(dll, name, result, *arguments):
    fn = getattr(dll, name)
    fn.restype = result
    fn.argtypes = arguments
    return fn


find_window = native(user32, "FindWindowW", w.HWND, w.LPCWSTR, w.LPCWSTR)
get_owner = native(user32, "GetWindowThreadProcessId", w.DWORD, w.HWND, c.POINTER(w.DWORD))
get_dpi = native(user32, "GetDpiForWindow", w.UINT, w.HWND)
get_client = native(user32, "GetClientRect", w.BOOL, w.HWND, c.POINTER(w.RECT))
get_foreground = native(user32, "GetForegroundWindow", w.HWND)
set_dpi = native(user32, "SetThreadDpiAwarenessContext", w.HANDLE, w.HANDLE)
is_visible = native(user32, "IsWindowVisible", w.BOOL, w.HWND)
send = native(user32, "SendMessageTimeoutW", LRESULT, w.HWND, w.UINT, w.WPARAM,
              w.LPARAM, w.UINT, w.UINT, c.POINTER(c.c_size_t))

class MemoryCounters(c.Structure):
    _fields_ = [("size", w.DWORD), ("faults", w.DWORD)] + [
        (name, c.c_size_t) for name in (
            "peak_working", "working", "peak_paged_pool", "paged_pool",
            "peak_nonpaged_pool", "nonpaged_pool", "commit", "peak_commit", "private_bytes",
        )
    ]


open_process = native(kernel32, "OpenProcess", w.HANDLE, w.DWORD, w.BOOL, w.DWORD)
close_handle = native(kernel32, "CloseHandle", w.BOOL, w.HANDLE)
get_memory = native(kernel32, "K32GetProcessMemoryInfo", w.BOOL, w.HANDLE,
                    c.POINTER(MemoryCounters), w.DWORD)


def measure(pid):
    handle = open_process(0x0410, False, pid)  # query information and read memory counters
    if not handle:
        raise c.WinError(c.get_last_error())
    try:
        usage = MemoryCounters()
        usage.size = c.sizeof(usage)
        if not get_memory(handle, c.byref(usage), usage.size):
            raise c.WinError(c.get_last_error())
        return {
            "PeakWorkingSetBytes": usage.peak_working,
            "PeakPrivateCommitBytes": usage.peak_commit,
        }
    finally:
        close_handle(handle)


def message(hwnd, kind, position=0):
    result = c.c_size_t()
    if not send(hwnd, kind, 0, position, 2, 1000, c.byref(result)):
        raise RuntimeError(f"Daisy did not handle message {kind:x}")


async def exclusive_fixture(manager):
    sessions = manager.get_sessions()
    session = manager.get_current_session()
    if len(sessions) != 1 or session is None:
        return False
    properties = await session.try_get_media_properties_async()
    return properties is not None and properties.title == TITLE


async def main(executable, report=None):
    if not set_dpi(w.HANDLE(-4)):
        raise c.WinError(c.get_last_error())
    manager = await GlobalSystemMediaTransportControlsSessionManager.request_async()
    if len(manager.get_sessions()) or manager.get_current_session() is not None:
        raise RuntimeError("Skipped to avoid changing an existing Windows media session")
    if find_window("DaisyNativeIsland", "Daisy Native"):
        raise RuntimeError("The native preview is already running")

    player = MediaPlayer()
    player.is_muted = True
    player.command_manager.is_enabled = False
    transport = player.system_media_transport_controls
    player_token = None
    process = None
    hwnd = None
    try:
        loop = asyncio.get_running_loop()
        events = asyncio.Queue()

        def on_button(_sender, event):
            loop.call_soon_threadsafe(events.put_nowait, event.button)

        player_token = transport.add_button_pressed(on_button)
        transport.is_enabled = True
        transport.is_play_enabled = transport.is_pause_enabled = True
        transport.is_previous_enabled = transport.is_next_enabled = True
        transport.display_updater.type = MediaPlaybackType.MUSIC
        transport.display_updater.music_properties.title = TITLE
        transport.display_updater.update()
        transport.playback_status = MediaPlaybackStatus.PLAYING
        for _ in range(40):
            if await exclusive_fixture(manager):
                break
            await asyncio.sleep(.05)
        else:
            raise RuntimeError("Windows did not make the silent fixture its only active player")
        print("Windows selected the exclusive silent player.", flush=True)

        process = subprocess.Popen([str(executable)], creationflags=subprocess.CREATE_NO_WINDOW)
        for _ in range(40):
            candidate = find_window("DaisyNativeIsland", "Daisy Native")
            owner = w.DWORD()
            if candidate and get_owner(candidate, c.byref(owner)) and owner.value == process.pid:
                hwnd = candidate
                break
            if process.poll() is not None:
                raise RuntimeError("Daisy did not start")
            await asyncio.sleep(.05)
        if not hwnd:
            raise RuntimeError("Daisy did not create its window")
        message(hwnd, 0x02A1)
        area = w.RECT()
        if not get_client(hwnd, c.byref(area)):
            raise c.WinError(c.get_last_error())
        dpi = get_dpi(hwnd)
        if not is_visible(hwnd) or area.bottom <= round(103 * dpi / 96):
            raise RuntimeError("The native playback panel is not visible")
        x_positions = (round(64 * dpi / 96), area.right // 2, area.right - round(64 * dpi / 96))
        y = round(103 * dpi / 96)
        foreground = get_foreground()
        buttons = SystemMediaTransportControlsButton
        checked = []
        for x, expected in zip(x_positions, (buttons.PREVIOUS, buttons.PAUSE, buttons.NEXT)):
            if not await exclusive_fixture(manager):
                raise RuntimeError("The silent fixture lost exclusive access")
            message(hwnd, 0x0202, x | (y << 16))
            event = await asyncio.wait_for(events.get(), timeout=1.5)
            if event != expected:
                raise RuntimeError(f"Received {event.name}, expected {expected.name}")
            if get_foreground() != foreground:
                raise RuntimeError("Daisy moved the focus")
            checked.append(event.name)
        result = {"CommandsReceived": checked, **measure(process.pid), "RuntimeCapBytes": 10_000_000}
        if report:
            report.write_text(json.dumps(result, indent=2) + "\n", encoding="utf-8")
        print(json.dumps(result, indent=2), flush=True)
        if max(result["PeakPrivateCommitBytes"], result["PeakWorkingSetBytes"]) >= result["RuntimeCapBytes"]:
            raise RuntimeError("Daisy exceeded 10 MB while controlling playback")
    finally:
        if process:
            if hwnd and process.poll() is None:
                try:
                    message(hwnd, 0x10)
                except RuntimeError:
                    process.terminate()
            try:
                process.wait(timeout=2)
            except subprocess.TimeoutExpired:
                process.terminate()
                process.wait(timeout=2)
        if player_token is not None:
            transport.remove_button_pressed(player_token)
        transport.is_enabled = False
        player.close()


if __name__ == "__main__":
    if len(sys.argv) not in (2, 3):
        raise SystemExit("Usage: python check_player.py PATH_TO_DAISY_NATIVE [REPORT_JSON]")
    asyncio.run(main(Path(sys.argv[1]).resolve(strict=True), Path(sys.argv[2]) if len(sys.argv) == 3 else None))
