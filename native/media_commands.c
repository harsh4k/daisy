#include "island.h"

bool send_media_command(enum IslandAction action, MediaInput submit) {
    WORD key;
    switch (action) {
    case ACTION_MEDIA_PREVIOUS: key = VK_MEDIA_PREV_TRACK; break;
    case ACTION_MEDIA_TOGGLE: key = VK_MEDIA_PLAY_PAUSE; break;
    case ACTION_MEDIA_NEXT: key = VK_MEDIA_NEXT_TRACK; break;
    default: return false;
    }
    INPUT events[] = {
        {.type = INPUT_KEYBOARD, .ki = {.wVk = key, .dwFlags = KEYEVENTF_EXTENDEDKEY}},
        {.type = INPUT_KEYBOARD, .ki = {.wVk = key, .dwFlags = KEYEVENTF_EXTENDEDKEY | KEYEVENTF_KEYUP}},
    };
    UINT sent = submit(ARRAYSIZE(events), events, sizeof(INPUT));
    if (sent == 1) submit(1, events + 1, sizeof(INPUT));
    return sent == ARRAYSIZE(events);
}
