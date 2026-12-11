#include "island.h"
#include "music_navigation.h"

static WORD expected_key;
static UINT seen, complete;
static BOOL partial;

static UINT WINAPI capture_input(UINT count, LPINPUT events, int event_size) {
    if (event_size != sizeof(INPUT) || count < 1 || count > 2) return 0;
    for (UINT i = 0; i < count; ++i) {
        DWORD expected = KEYEVENTF_EXTENDEDKEY | ((i || count == 1) ? KEYEVENTF_KEYUP : 0);
        if (events[i].type != INPUT_KEYBOARD || events[i].ki.wVk != expected_key ||
            events[i].ki.wScan || events[i].ki.dwFlags != expected) return 0;
    }
    ++seen;
    if (partial && count == 2) return 1;
    complete += count;
    return count;
}

static UINT check_commands(void) {
    const WORD expected[] = {VK_MEDIA_PREV_TRACK, VK_MEDIA_PLAY_PAUSE, VK_MEDIA_NEXT_TRACK};
    for (unsigned i = 0; i < ARRAYSIZE(expected); ++i) {
        expected_key = expected[i];
        if (!send_media_command((enum IslandAction)(ACTION_MEDIA_PREVIOUS + i), capture_input))
            return 1;
    }
    if (seen != 3 || complete != 6 || send_media_command(ACTION_NOTEPAD, capture_input)) return 2;

    partial = TRUE;
    seen = complete = 0;
    if (send_media_command(ACTION_MEDIA_NEXT, capture_input) || seen != 2 || complete != 1)
        return 3;
    return 0;
}

void WINAPI daisy_entry(void) {
    UINT failure = check_commands();
    if (failure) ExitProcess(failure);
    MusicLaunch launch;
    if (!format_music_launch(ACTION_YOUTUBE, L"C:\\Apps\\Brave Browser\\brave.exe", false, &launch) ||
        lstrcmpW(launch.command, L"\"C:\\Apps\\Brave Browser\\brave.exe\" --new-tab \"https://www.youtube.com/\""))
        ExitProcess(4);
    if (!format_music_launch(ACTION_LIKED_SONGS, L"\"C:\\Apps\\Spotify.exe\" --protocol-uri=\"%1\"", true, &launch) ||
        lstrcmpW(launch.executable, L"C:\\Apps\\Spotify.exe") ||
        lstrcmpW(launch.command, L"\"C:\\Apps\\Spotify.exe\" --protocol-uri=\"spotify:collection:tracks\""))
        ExitProcess(5);
    if (!format_music_launch(ACTION_LIKED_SONGS, L"C:\\Brave\\brave.exe", false, &launch) ||
        lstrcmpW(launch.command, L"\"C:\\Brave\\brave.exe\" --new-tab \"https://open.spotify.com/collection/tracks\""))
        ExitProcess(6);
    if (format_music_launch(ACTION_NOTEPAD, L"C:\\Brave\\brave.exe", false, &launch) ||
        format_music_launch(ACTION_YOUTUBE, L".\\brave.exe", false, &launch) ||
        format_music_launch(ACTION_SPOTIFY, L"\"C:\\Apps\\Spotify.exe\" --extra=\"%1\"", true, &launch) ||
        format_music_launch(ACTION_YOUTUBE, L"C:\\Brave.exe\\other.exe", false, &launch))
        ExitProcess(7);
    ExitProcess(0);
}
