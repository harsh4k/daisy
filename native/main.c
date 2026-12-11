#include "island.h"
#include <imm.h>

enum { CLOCK_TIMER = 1, FOCUS_MINUTES = 25, SAVE_PREVIEW = WM_APP + 1, PREVIEW_MEDIA = WM_APP + 2 };

static struct {
    bool expanded;
    bool tracking_mouse;
    bool hidden;
    int preview_width;
    int preview_media;
    const wchar_t *preview_file;
    ULONGLONG focus_until;
    SystemSampler sampler;
    IslandView view;
} island;

static wchar_t preview_path[1024];

#ifdef DAISY_COMMAND_FIXTURE
DWORD WINAPI probe_command(void *panel);
bool command_memory_limit(void);
#endif

static MONITORINFO primary_monitor(void) {
    MONITORINFO info = {.cbSize = sizeof(info)};
    GetMonitorInfoW(MonitorFromPoint((POINT){0, 0}, MONITOR_DEFAULTTOPRIMARY), &info);
    return info;
}

static void place(HWND window) {
    MONITORINFO monitor = primary_monitor();
    if (island.preview_width > 0) {
        int width = scale(island.preview_width, island.view.dpi);
        if (width < monitor.rcWork.right - monitor.rcWork.left) {
            int middle = (monitor.rcWork.right + monitor.rcWork.left) / 2;
            monitor.rcWork.left = middle - width / 2;
            monitor.rcWork.right = monitor.rcWork.left + width;
        }
    }
    RECT bounds = island_bounds((IslandLayout){monitor.rcWork, island.view.dpi, island.expanded});
    int width = bounds.right - bounds.left, height = bounds.bottom - bounds.top;
    int radius = scale(island.expanded ? PANEL_RADIUS : COMPACT_RADIUS, island.view.dpi);
    SetWindowPos(window, HWND_TOPMOST, bounds.left, bounds.top, width, height, SWP_NOACTIVATE);
    HRGN corners = CreateRoundRectRgn(0, 0, width + 1, height + 1, radius * 2, radius * 2);
    if (corners && !SetWindowRgn(window, corners, TRUE)) DeleteObject(corners);
    InvalidateRect(window, NULL, FALSE);
}

static void change_expanded(HWND window, bool expanded) {
    if (island.expanded == expanded) return;
    island.expanded = island.view.expanded = expanded;
    if (!expanded) island.view.page = PAGE_NOW;
    place(window);
}

static void show_pill(HWND window) {
    SetWindowPos(window, NULL, 0, 0, 0, 0,
                 SWP_NOACTIVATE | SWP_NOSIZE | SWP_NOMOVE | SWP_NOZORDER | SWP_SHOWWINDOW);
}

static bool fullscreen(HWND window) {
    HWND active = GetForegroundWindow();
    if (!active || active == window || active == GetShellWindow() ||
        active == GetDesktopWindow() || IsIconic(active) || IsZoomed(active)) return false;
    MONITORINFO monitor = primary_monitor();
    RECT bounds;
    if (!GetWindowRect(active, &bounds)) return false;
    LONG_PTR style = GetWindowLongPtrW(active, GWL_STYLE);
    if ((style & WS_CAPTION) == WS_CAPTION) return false;
    RECT screen = monitor.rcMonitor;
    return bounds.left <= screen.left && bounds.top <= screen.top &&
           bounds.right >= screen.right && bounds.bottom >= screen.bottom;
}

static void tick(HWND window) {
    ULONGLONG now = GetTickCount64();
    unsigned seconds = island.focus_until > now ? (unsigned)((island.focus_until - now + 999) / 1000) : 0;
    SYSTEMTIME time;
    SYSTEM_POWER_STATUS power;
    GetLocalTime(&time);
    bool got_power = GetSystemPowerStatus(&power);
    BYTE battery = got_power ? power.BatteryLifePercent : GLANCE_UNAVAILABLE;
    BYTE ac_power = got_power ? power.ACLineStatus : GLANCE_UNAVAILABLE;
    bool redraw = time.wMinute != island.view.time.wMinute || time.wHour != island.view.time.wHour ||
                  time.wDay != island.view.time.wDay || time.wMonth != island.view.time.wMonth ||
                  time.wYear != island.view.time.wYear || battery != island.view.battery ||
                  (island.expanded && (ac_power != island.view.ac_power ||
                      (island.view.page == PAGE_NOW && seconds != island.view.focus_seconds))) ||
                  (seconds > 0) != island.view.focus_running;
    island.view.time = time;
    island.view.battery = battery;
    island.view.ac_power = ac_power;
    island.view.focus_seconds = seconds;
    island.view.focus_running = seconds > 0;

    bool hide = !island.preview_width && fullscreen(window);
    if (hide != island.hidden) {
        island.hidden = hide;
        if (hide) {
            island.tracking_mouse = false;
            change_expanded(window, false);
            ShowWindow(window, SW_HIDE);
        } else show_pill(window);
    }
    if (island.expanded && !island.hidden && island.view.page == PAGE_SYSTEM) {
        SystemGlance previous = island.view.system;
        sample_system(&island.sampler, &island.view.system, now);
        SystemGlance current = island.view.system;
        redraw = redraw || previous.cpu != current.cpu || previous.memory != current.memory ||
                 previous.drive != current.drive || previous.cpu_warming != current.cpu_warming;
    }
    if (redraw) InvalidateRect(window, NULL, FALSE);
}

static void show_page(HWND window, enum IslandPage page) {
    island.view.page = page;
    change_expanded(window, true);
    tick(window);
    InvalidateRect(window, NULL, FALSE);
}

static UINT WINAPI record_preview_media(UINT count, LPINPUT events, int event_size) {
    if (count != 2 || event_size != sizeof(INPUT)) return 0;
    island.preview_media = events[0].ki.wVk;
    return count;
}

static void choose(HWND window, enum IslandAction action) {
    if (action >= ACTION_MEDIA_PREVIOUS && action <= ACTION_MEDIA_NEXT) {
        MediaInput submit = island.preview_width ? record_preview_media : SendInput;
        bool failed = !send_media_command(action, submit);
        if (failed != island.view.media_failed) InvalidateRect(window, NULL, FALSE);
        island.view.media_failed = failed;
        return;
    }
    switch (action) {
    case ACTION_FOCUS:
        island.focus_until = island.view.focus_running ? 0 : GetTickCount64() + FOCUS_MINUTES * 60ull * 1000;
        tick(window);
        InvalidateRect(window, NULL, FALSE);
        break;
    case ACTION_NOTEPAD:
    case ACTION_CALCULATOR:
    case ACTION_YOUTUBE:
    case ACTION_SPOTIFY:
    case ACTION_LIKED_SONGS:
        launch_shortcut(window, action);
        break;
    case ACTION_CALENDAR:
    case ACTION_TODAY:
        island.view.month = (Month){island.view.time.wYear, island.view.time.wMonth};
        show_page(window, PAGE_CALENDAR);
        break;
    case ACTION_PREVIOUS_MONTH:
    case ACTION_NEXT_MONTH:
        island.view.month = month_offset(island.view.month, action == ACTION_PREVIOUS_MONTH ? -1 : 1);
        InvalidateRect(window, NULL, FALSE);
        break;
    case ACTION_SYSTEM:
        if (island.view.page != PAGE_SYSTEM) island.sampler = (SystemSampler){0};
        show_page(window, PAGE_SYSTEM);
        break;
    case ACTION_BACK:
        show_page(window, PAGE_NOW);
        break;
    case ACTION_QUIT:
        DestroyWindow(window);
        break;
    default:
        break;
    }
}

static LRESULT CALLBACK window_proc(HWND window, UINT message, WPARAM w, LPARAM l) {
    if (message == PREVIEW_MEDIA && island.preview_width) {
        int command = island.preview_media;
        island.preview_media = 0;
        return command;
    }
    switch (message) {
    case WM_MOUSEACTIVATE:
        return MA_NOACTIVATE;
    case WM_MOUSEMOVE:
        if (!island.tracking_mouse) {
            TRACKMOUSEEVENT track = {sizeof(track), TME_HOVER | TME_LEAVE, window, 130};
            island.tracking_mouse = TrackMouseEvent(&track);
        }
        return 0;
    case WM_MOUSEHOVER:
        change_expanded(window, true);
        return 0;
    case WM_MOUSELEAVE:
        island.tracking_mouse = false;
        change_expanded(window, false);
        return 0;
    case WM_LBUTTONUP: {
        if (!island.expanded) {
            change_expanded(window, true);
            return 0;
        }
        POINT point = {(short)LOWORD(l), (short)HIWORD(l)};
        RECT area;
        GetClientRect(window, &area);
        choose(window, action_at(area, island.view.dpi, island.view.page, point));
        return 0;
    }
    case WM_RBUTTONUP:
        choose(window, action_menu(window, island.view.focus_running));
        return 0;
    case WM_ERASEBKGND:
        return 1;
    case WM_PRINT:
    case WM_PRINTCLIENT:
    case WM_PAINT: {
        PAINTSTRUCT paint;
        HDC dc = message == WM_PAINT ? BeginPaint(window, &paint) : (HDC)w;
        RECT area;
        GetClientRect(window, &area);
        draw_island(dc, area, &island.view);
        if (message == WM_PAINT) EndPaint(window, &paint);
        return 0;
    }
    case SAVE_PREVIEW: {
        if (!island.preview_file) return FALSE;
        RECT area;
        if (!GetClientRect(window, &area)) return FALSE;
        return save_preview(island.preview_file, area, &island.view);
    }
    case WM_DPICHANGED:
        island.view.dpi = LOWORD(w);
        place(window);
        return 0;
    case WM_DISPLAYCHANGE:
    case WM_SETTINGCHANGE:
        place(window);
        return 0;
    case WM_TIMER:
        tick(window);
        return 0;
    case WM_DESTROY:
        KillTimer(window, CLOCK_TIMER);
        PostQuitMessage(0);
        return 0;
    }
    return DefWindowProcW(window, message, w, l);
}

static int run_island(void) {
    island.preview_width = read_preview_width(preview_path, ARRAYSIZE(preview_path));
    if (island.preview_width) island.preview_file = preview_path;
    /* This window thread draws the island and has no text entry controls. */
    ImmDisableIME(0);
    HINSTANCE instance = GetModuleHandleW(NULL);
    SetProcessDpiAwarenessContext(DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2);
    HANDLE guard = CreateMutexW(NULL, FALSE, L"Local\\DaisyNative.Preview");
    if (!guard) return 1;
    if (GetLastError() == ERROR_ALREADY_EXISTS) {
        CloseHandle(guard);
        return 0;
    }
    const wchar_t klass[] = L"DaisyNativeIsland";
    WNDCLASSW definition = {.lpfnWndProc = window_proc, .hInstance = instance,
                            .hCursor = LoadCursorW(NULL, IDC_ARROW), .lpszClassName = klass};
    if (!RegisterClassW(&definition)) {
        CloseHandle(guard);
        return 1;
    }
    HWND window = CreateWindowExW(WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE | WS_EX_TOPMOST, klass,
                                  L"Daisy Native", WS_POPUP, CW_USEDEFAULT, 0, PILL_WIDTH, PILL_HEIGHT,
                                  NULL, NULL, instance, NULL);
    if (!window) {
        CloseHandle(guard);
        return 1;
    }
    island.view.dpi = GetDpiForWindow(window);
    if (!island.view.dpi) island.view.dpi = 96;
    place(window);
    tick(window);
    if (!island.hidden && !island.preview_width) show_pill(window);
    if (!SetTimer(window, CLOCK_TIMER, 500, NULL)) {
        DestroyWindow(window);
        CloseHandle(guard);
        return 1;
    }
#ifdef DAISY_COMMAND_FIXTURE
    if (!island.preview_width) ExitProcess(17);
    HANDLE command = CreateThread(NULL, 0, probe_command, window, 0, NULL);
    if (!command) ExitProcess(18);
    CloseHandle(command);
#endif
    MSG message;
    BOOL result;
    while ((result = GetMessageW(&message, NULL, 0, 0)) > 0) {
        TranslateMessage(&message);
        DispatchMessageW(&message);
    }
    CloseHandle(guard);
    return result < 0 ? 1 : (int)message.wParam;
}

void WINAPI daisy_entry(void) {
#ifdef DAISY_COMMAND_FIXTURE
    if (!command_memory_limit()) ExitProcess(16);
#endif
    ExitProcess((UINT)run_island());
}
