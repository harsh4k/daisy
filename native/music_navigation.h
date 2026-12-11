#ifndef DAISY_MUSIC_NAVIGATION_H
#define DAISY_MUSIC_NAVIGATION_H

#include "island.h"

typedef struct {
    wchar_t executable[MAX_PATH];
    wchar_t command[MAX_PATH + 80];
} MusicLaunch;

bool format_music_launch(enum IslandAction action, const wchar_t *registered, bool spotify,
                         MusicLaunch *launch);
bool launch_music(enum IslandAction action);

#endif
