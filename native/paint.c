#include "island.h"
#include "number_text.h"

static const COLORREF ink = RGB(246, 246, 247);
static const COLORREF muted = RGB(167, 169, 176);
static const COLORREF accent = RGB(160, 174, 255);
static const COLORREF tile = RGB(29, 31, 35);

static void label(HDC dc, RECT box, const wchar_t *value, int size, UINT dpi,
                  COLORREF color, UINT align, int weight) {
    HFONT font = CreateFontW(-scale(size, dpi), 0, 0, 0, weight, 0, 0, 0, DEFAULT_CHARSET,
                             OUT_DEFAULT_PRECIS, CLIP_DEFAULT_PRECIS, CLEARTYPE_QUALITY,
                             DEFAULT_PITCH, L"Segoe UI");
    HGDIOBJ prior = font ? SelectObject(dc, font) : NULL;
    SetTextColor(dc, color);
    int length = lstrlenW(value), width = box.right - box.left;
    SIZE extent;
    if (length && GetTextExtentExPointW(dc, value, length, width, NULL, NULL, &extent) && extent.cx <= width) {
        int x = box.left;
        if (align == DT_CENTER) x += (width - extent.cx) / 2;
        if (align == DT_RIGHT) x = box.right - extent.cx;
        int y = box.top + (box.bottom - box.top - extent.cy) / 2;
        ExtTextOutW(dc, x, y, ETO_CLIPPED, &box, value, (UINT)length, NULL);
    } else if (length) {
        DrawTextW(dc, value, -1, &box, align | DT_VCENTER | DT_SINGLELINE | DT_NOPREFIX | DT_END_ELLIPSIS);
    }
    if (prior) SelectObject(dc, prior);
    if (font) DeleteObject(font);
}

static void rounded(HDC dc, RECT box, COLORREF color, int diameter) {
    HBRUSH brush = CreateSolidBrush(color);
    if (!brush) return;
    HGDIOBJ previous = SelectObject(dc, brush);
    HGDIOBJ pen = SelectObject(dc, GetStockObject(NULL_PEN));
    RoundRect(dc, box.left, box.top, box.right, box.bottom, diameter, diameter);
    SelectObject(dc, pen);
    SelectObject(dc, previous);
    DeleteObject(brush);
}

static void glance_tile(HDC dc, RECT box, UINT dpi, const wchar_t *title, const wchar_t *description) {
    rounded(dc, box, tile, scale(20, dpi));
    box.left += scale(14, dpi);
    box.right -= scale(14, dpi);
    box.top += scale(7, dpi);
    box.bottom = box.top + scale(22, dpi);
    label(dc, box, title, 14, dpi, ink, DT_LEFT, FW_SEMIBOLD);
    box.top = box.bottom - scale(2, dpi);
    box.bottom = box.top + scale(20, dpi);
    label(dc, box, description, 11, dpi, muted, DT_LEFT, FW_NORMAL);
}

static void draw_calendar(HDC dc, RECT area, const IslandView *view) {
    UINT dpi = view->dpi;
    int inset = scale(INSET, dpi), width = area.right - inset * 2;
    RECT previous = action_bounds(area, dpi, ACTION_PREVIOUS_MONTH);
    RECT next = action_bounds(area, dpi, ACTION_NEXT_MONTH);
    RECT month_box = {previous.right + scale(8, dpi), previous.top,
                      next.left - scale(8, dpi), next.bottom};
    rounded(dc, previous, tile, scale(16, dpi));
    rounded(dc, next, tile, scale(16, dpi));
    label(dc, previous, L"\x2039", 18, dpi, ink, DT_CENTER, FW_SEMIBOLD);
    label(dc, next, L"\x203a", 18, dpi, ink, DT_CENTER, FW_SEMIBOLD);
    SYSTEMTIME first = {.wYear = (WORD)view->month.year, .wMonth = (WORD)view->month.month, .wDay = 1};
    wchar_t month_name[80];
    if (!GetDateFormatEx(LOCALE_NAME_USER_DEFAULT, 0, &first, L"MMMM yyyy",
            month_name, ARRAYSIZE(month_name), NULL)) lstrcpyW(month_name, L"Calendar");
    label(dc, month_box, month_name, 14, dpi, ink, DT_CENTER, FW_SEMIBOLD);

    unsigned start_weekday = locale_first_weekday();
    unsigned first_column = month_first_column(view->month, start_weekday);
    unsigned days = month_days(view->month);
    for (unsigned column = 0; column < 7; ++column) {
        int left = inset + width * (int)column / 7, right = inset + width * (int)(column + 1) / 7;
        unsigned monday_based = (start_weekday + column + 6) % 7;
        wchar_t weekday[16];
        if (GetLocaleInfoEx(LOCALE_NAME_USER_DEFAULT, LOCALE_SABBREVDAYNAME1 + monday_based,
                weekday, ARRAYSIZE(weekday)))
            label(dc, (RECT){left, scale(91, dpi), right, scale(114, dpi)}, weekday, 11, dpi, muted,
                  DT_CENTER, FW_SEMIBOLD);
        for (unsigned row = 0; row < 6; ++row) {
            unsigned index = row * 7 + column;
            if (index < first_column || index - first_column >= days) continue;
            unsigned day = index - first_column + 1;
            bool today = view->month.year == view->time.wYear && view->month.month == view->time.wMonth
                && day == view->time.wDay;
            RECT cell = {left, scale(116 + (int)row * 19, dpi), right, scale(135 + (int)row * 19, dpi)};
            if (today) {
                int middle = (left + right) / 2, half = scale(14, dpi);
                rounded(dc, (RECT){middle - half, cell.top, middle + half, cell.bottom}, tile, scale(14, dpi));
            }
            wchar_t number[4];
            write_small_number(number, day);
            label(dc, cell, number, 12, dpi, today ? accent : ink, DT_CENTER, today ? FW_BOLD : FW_NORMAL);
        }
    }
}

static void metric(HDC dc, RECT area, UINT dpi, int y, const wchar_t *name, BYTE percent, bool sampling) {
    int inset = scale(INSET, dpi);
    RECT row = {inset, scale(y, dpi), area.right - inset, scale(y + 20, dpi)};
    wchar_t text[22];
    if (percent <= 100) write_percent(text, percent);
    else lstrcpyW(text, sampling ? L"Sampling" : L"Unavailable");
    label(dc, row, name, 12, dpi, ink, DT_LEFT, FW_SEMIBOLD);
    label(dc, row, text, 12, dpi, muted, DT_RIGHT, FW_NORMAL);
    RECT track = {row.left, row.bottom + scale(4, dpi), row.right, row.bottom + scale(10, dpi)};
    rounded(dc, track, tile, scale(6, dpi));
    if (percent > 0 && percent <= 100) {
        track.right = track.left + MulDiv(track.right - track.left, percent, 100);
        rounded(dc, track, accent, scale(6, dpi));
    }
}

static void draw_system(HDC dc, RECT area, const IslandView *view) {
    UINT dpi = view->dpi;
    metric(dc, area, dpi, 57, L"CPU", view->system.cpu, view->system.cpu_warming);
    metric(dc, area, dpi, 103, L"Memory", view->system.memory, false);
    metric(dc, area, dpi, 149, L"System drive", view->system.drive, false);
    int inset = scale(INSET, dpi);
    RECT footer = {inset, scale(199, dpi), area.right - inset, scale(233, dpi)};
    const wchar_t *power = view->ac_power == 1 ? L"Plugged in" :
                          view->ac_power == 0 ? L"On battery" : L"Power status unavailable";
    label(dc, footer, power, 12, dpi, muted, DT_LEFT, FW_NORMAL);
    if (view->battery <= 100) {
        wchar_t charge[13] = L"Battery ";
        write_percent(charge + 8, view->battery);
        label(dc, footer, charge, 12, dpi, muted, DT_RIGHT, FW_NORMAL);
    }
}

void draw_island(HDC dc, RECT area, const IslandView *view) {
    UINT dpi = view->dpi;
    FillRect(dc, &area, GetStockObject(BLACK_BRUSH));
    SetBkMode(dc, TRANSPARENT);
    wchar_t clock[6];
    write_clock(clock, view->time.wHour, view->time.wMinute);
    if (!view->expanded) {
        int dot = scale(8, dpi), left = scale(INSET, dpi);
        int middle = (area.bottom - area.top - dot) / 2;
        rounded(dc, (RECT){left, middle, left + dot, middle + dot}, accent, dot);
        if (view->focus_running)
            rounded(dc, (RECT){area.right - left - dot, middle, area.right - left, middle + dot}, accent, dot);
        label(dc, area, clock, 13, dpi, ink, DT_CENTER, FW_SEMIBOLD);
        return;
    }

    int inset = scale(INSET, dpi);
    RECT header = {inset, scale(7, dpi), area.right - inset, scale(43, dpi)};
    if (view->page == PAGE_NOW) {
        label(dc, header, L"Now", 15, dpi, ink, DT_LEFT, FW_SEMIBOLD);
    } else {
        label(dc, action_bounds(area, dpi, ACTION_BACK), L"\x2039 Now", 13, dpi, accent, DT_LEFT, FW_SEMIBOLD);
        label(dc, header, view->page == PAGE_CALENDAR ? L"Calendar" : L"System",
              15, dpi, ink, DT_CENTER, FW_SEMIBOLD);
    }
    if (view->page == PAGE_CALENDAR) {
        RECT today = action_bounds(area, dpi, ACTION_TODAY);
        rounded(dc, today, tile, scale(14, dpi));
        label(dc, today, L"Today", 11, dpi, accent, DT_CENTER, FW_SEMIBOLD);
    } else label(dc, header, clock, 13, dpi, ink, DT_RIGHT, FW_SEMIBOLD);
    RECT rule = {inset, scale(45, dpi), area.right - inset, scale(45, dpi) + 1};
    HBRUSH divider = CreateSolidBrush(tile);
    if (divider) {
        FillRect(dc, &rule, divider);
        DeleteObject(divider);
    }
    if (view->page == PAGE_CALENDAR) {
        draw_calendar(dc, area, view);
        return;
    }
    if (view->page == PAGE_SYSTEM) {
        draw_system(dc, area, view);
        return;
    }
    RECT description = {inset, scale(50, dpi), area.right - inset, scale(83, dpi)};
    wchar_t date[64], battery[24] = L"Battery ", focus[11] = L"Stop ";
    if (!GetDateFormatEx(LOCALE_NAME_USER_DEFAULT, 0, &view->time, L"ddd, d MMM", date, ARRAYSIZE(date), NULL))
        date[0] = L'\0';
    label(dc, description, date, 12, dpi, muted, DT_LEFT, FW_NORMAL);
    if (view->battery <= 100) write_percent(battery + 8, view->battery);
    else lstrcpyW(battery, L"Battery unavailable");
    label(dc, description, battery, 12, dpi, muted, DT_RIGHT, FW_NORMAL);
    if (view->focus_running)
        write_clock(focus + 5, view->focus_seconds / 60, view->focus_seconds % 60);
    const wchar_t *items[] = {view->focus_running ? focus : L"Focus 25 min", L"Notepad", L"Calculator"};
    const wchar_t *transport[] = {L"Previous", L"Play / pause", L"Next"};
    for (int i = ACTION_MEDIA_PREVIOUS; i <= ACTION_MEDIA_NEXT; ++i) {
        RECT target = action_bounds(area, dpi, (enum IslandAction)i);
        rounded(dc, target, tile, scale(16, dpi));
        label(dc, target, transport[i - ACTION_MEDIA_PREVIOUS], 12, dpi,
              i == ACTION_MEDIA_TOGGLE ? accent : ink, DT_CENTER, FW_SEMIBOLD);
    }
    for (int i = ACTION_FOCUS; i <= ACTION_CALCULATOR; ++i) {
        RECT target = action_bounds(area, dpi, (enum IslandAction)i);
        rounded(dc, target, tile, scale(16, dpi));
        label(dc, target, items[i - ACTION_FOCUS], 12, dpi, i == ACTION_FOCUS ? accent : ink,
              DT_CENTER, FW_SEMIBOLD);
    }
    glance_tile(dc, action_bounds(area, dpi, ACTION_CALENDAR), dpi, L"Calendar", L"Month view");
    glance_tile(dc, action_bounds(area, dpi, ACTION_SYSTEM), dpi, L"System", L"CPU, memory and drive");
    if (view->media_failed) {
        RECT feedback = {inset, scale(230, dpi), area.right - inset, scale(246, dpi)};
        label(dc, feedback, L"Could not send playback command", 11, dpi, muted, DT_CENTER, FW_NORMAL);
    }
}
