#include "island.h"
#include "music_navigation.h"

void launch_shortcut(HWND window, enum IslandAction action) {
    if (action == ACTION_YOUTUBE || action == ACTION_SPOTIFY || action == ACTION_LIKED_SONGS) {
        if (!launch_music(action))
            MessageBoxW(window, L"Windows couldn't open that destination.", L"Daisy Native", MB_OK | MB_ICONWARNING);
        return;
    }
    const wchar_t *name = action == ACTION_NOTEPAD ? L"notepad.exe" : L"calc.exe";
    wchar_t path[MAX_PATH];
    UINT length = GetSystemDirectoryW(path, ARRAYSIZE(path));
    if (length && length + 1 + (UINT)lstrlenW(name) < ARRAYSIZE(path)) {
        path[length++] = L'\\';
        lstrcpyW(path + length, name);
        STARTUPINFOW startup = {.cb = sizeof(startup)};
        PROCESS_INFORMATION process;
        if (CreateProcessW(path, NULL, NULL, NULL, FALSE, 0, NULL, NULL, &startup, &process)) {
            CloseHandle(process.hThread);
            CloseHandle(process.hProcess);
            return;
        }
    }
    const wchar_t *error = action == ACTION_NOTEPAD ? L"Windows couldn't open Notepad."
                                                   : L"Windows couldn't open Calculator.";
    MessageBoxW(window, error, L"Daisy Native", MB_OK | MB_ICONWARNING);
}

enum IslandAction action_menu(HWND window, bool focus_running) {
    HMENU menu = CreatePopupMenu();
    if (!menu) return ACTION_NONE;
    AppendMenuW(menu, MF_STRING, ACTION_FOCUS, focus_running ? L"Stop focus timer" : L"Start focus timer");
    AppendMenuW(menu, MF_STRING, ACTION_CALENDAR, L"Calendar");
    AppendMenuW(menu, MF_STRING, ACTION_SYSTEM, L"System");
    AppendMenuW(menu, MF_STRING, ACTION_NOTEPAD, L"Open Notepad");
    AppendMenuW(menu, MF_STRING, ACTION_CALCULATOR, L"Open Calculator");
    AppendMenuW(menu, MF_SEPARATOR, 0, NULL);
    AppendMenuW(menu, MF_STRING, ACTION_YOUTUBE, L"Open YouTube");
    AppendMenuW(menu, MF_STRING, ACTION_SPOTIFY, L"Open Spotify");
    AppendMenuW(menu, MF_STRING, ACTION_LIKED_SONGS, L"Open Liked Songs");
    AppendMenuW(menu, MF_SEPARATOR, 0, NULL);
    AppendMenuW(menu, MF_STRING, ACTION_QUIT, L"Quit Daisy Native");
    POINT pointer;
    GetCursorPos(&pointer);
    SetForegroundWindow(window);
    UINT action = TrackPopupMenu(menu, TPM_RETURNCMD | TPM_NONOTIFY | TPM_RIGHTBUTTON,
                                 pointer.x, pointer.y, 0, window, NULL);
    PostMessageW(window, WM_NULL, 0, 0);
    DestroyMenu(menu);
    return (enum IslandAction)action;
}
