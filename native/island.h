#ifndef DAISY_ISLAND_H
#define DAISY_ISLAND_H

#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <stdbool.h>
#include "glances.h"

enum {
    PILL_WIDTH = 180, PILL_HEIGHT = 40, PANEL_WIDTH = 420, PANEL_HEIGHT = 248,
    SCREEN_MARGIN = 8, COMPACT_RADIUS = 20, PANEL_RADIUS = 24, INSET = 20,
};

enum IslandPage { PAGE_NOW, PAGE_CALENDAR, PAGE_SYSTEM };
enum IslandAction {
    ACTION_NONE, ACTION_FOCUS, ACTION_NOTEPAD, ACTION_CALCULATOR, ACTION_CALENDAR, ACTION_SYSTEM,
    ACTION_MEDIA_PREVIOUS, ACTION_MEDIA_TOGGLE, ACTION_MEDIA_NEXT,
    ACTION_BACK, ACTION_PREVIOUS_MONTH, ACTION_NEXT_MONTH, ACTION_TODAY, ACTION_QUIT,
    ACTION_YOUTUBE, ACTION_SPOTIFY, ACTION_LIKED_SONGS,
};

typedef struct {
    RECT work;
    UINT dpi;
    bool expanded;
} IslandLayout;

typedef struct {
    bool expanded;
    UINT dpi;
    unsigned focus_seconds;
    bool focus_running;
    bool media_failed;
    BYTE battery;
    BYTE ac_power;
    SYSTEMTIME time;
    enum IslandPage page;
    Month month;
    SystemGlance system;
} IslandView;

int scale(int value, UINT dpi);
RECT island_bounds(IslandLayout layout);
RECT action_bounds(RECT area, UINT dpi, enum IslandAction action);
enum IslandAction action_at(RECT area, UINT dpi, enum IslandPage page, POINT point);
enum IslandAction action_menu(HWND window, bool focus_running);
void launch_shortcut(HWND window, enum IslandAction action);
typedef UINT (WINAPI *MediaInput)(UINT count, LPINPUT events, int event_size);
bool send_media_command(enum IslandAction action, MediaInput submit);
void draw_island(HDC dc, RECT area, const IslandView *view);
bool save_preview(const wchar_t *path, RECT area, const IslandView *view);
int read_preview_width(wchar_t *path, DWORD capacity);

#endif
