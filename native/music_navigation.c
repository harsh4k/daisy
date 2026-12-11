#include "music_navigation.h"

static bool executable_path(const wchar_t *start, unsigned length, const wchar_t *name, wchar_t *path) {
    if (length < 4 || length >= MAX_PATH || start[1] != L':' || start[2] != L'\\') return false;
    wchar_t drive = start[0] | 32;
    if (drive < L'a' || drive > L'z') return false;
    unsigned base = 3;
    for (unsigned i = 3; i < length; ++i) {
        wchar_t c = start[i];
        if (c < L' ' || c == L'"' || c == L'*' || c == L'?' || c == L'<' || c == L'>' ||
            c == L'|' || c == L':' || c == L'/') return false;
        if (c == L'\\') base = i + 1;
    }
    if (length - base != (unsigned)lstrlenW(name) ||
        CompareStringOrdinal(start + base, (int)(length - base), name, -1, TRUE) != CSTR_EQUAL) return false;
    for (unsigned i = 0; i < length; ++i) path[i] = start[i];
    path[length] = L'\0';
    return true;
}

bool format_music_launch(enum IslandAction action, const wchar_t *registered, bool spotify,
                         MusicLaunch *launch) {
    if (action != ACTION_YOUTUBE && action != ACTION_SPOTIFY && action != ACTION_LIKED_SONGS) return false;
    const wchar_t *path = registered;
    const wchar_t *arguments;
    unsigned length;
    if (spotify) {
        if (action == ACTION_YOUTUBE || *path++ != L'"') return false;
        for (length = 0; path[length] && path[length] != L'"'; ++length) {}
        if (lstrcmpW(path + length, L"\" --protocol-uri=\"%1\"") ||
            !executable_path(path, length, L"Spotify.exe", launch->executable)) return false;
        arguments = action == ACTION_LIKED_SONGS ? L" --protocol-uri=\"spotify:collection:tracks\"" : L"";
    } else {
        length = (unsigned)lstrlenW(path);
        if (!executable_path(path, length, L"brave.exe", launch->executable)) return false;
        switch (action) {
        case ACTION_YOUTUBE: arguments = L" --new-tab \"https://www.youtube.com/\""; break;
        case ACTION_SPOTIFY: arguments = L" --new-tab \"https://open.spotify.com/\""; break;
        default: arguments = L" --new-tab \"https://open.spotify.com/collection/tracks\""; break;
        }
    }
    launch->command[0] = L'"';
    lstrcpyW(launch->command + 1, launch->executable);
    launch->command[length + 1] = L'"';
    lstrcpyW(launch->command + length + 2, arguments);
    return true;
}

static bool read_command(HKEY root, const wchar_t *key, wchar_t *value, DWORD bytes) {
    return RegGetValueW(root, key, NULL, RRF_RT_REG_SZ | RRF_RT_REG_EXPAND_SZ, NULL, value, &bytes) == ERROR_SUCCESS;
}

static bool start_music(MusicLaunch *launch) {
    STARTUPINFOW startup = {.cb = sizeof(startup)};
    PROCESS_INFORMATION process;
    if (!CreateProcessW(launch->executable, launch->command, NULL, NULL, FALSE, 0, NULL, NULL, &startup, &process))
        return false;
    CloseHandle(process.hThread);
    CloseHandle(process.hProcess);
    return true;
}

bool launch_music(enum IslandAction action) {
    wchar_t registered[MAX_PATH + 80];
    MusicLaunch launch;
    if (action != ACTION_YOUTUBE &&
        read_command(HKEY_CLASSES_ROOT, L"spotify\\shell\\open\\command", registered, sizeof(registered)) &&
        format_music_launch(action, registered, true, &launch) && start_music(&launch)) return true;

    const wchar_t key[] = L"Software\\Microsoft\\Windows\\CurrentVersion\\App Paths\\brave.exe";
    const HKEY roots[] = {HKEY_CURRENT_USER, HKEY_LOCAL_MACHINE};
    for (unsigned i = 0; i < ARRAYSIZE(roots); ++i)
        if (read_command(roots[i], key, registered, sizeof(registered)) &&
            format_music_launch(action, registered, false, &launch) && start_music(&launch)) return true;
    return false;
}
