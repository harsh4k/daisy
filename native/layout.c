#include "island.h"

int scale(int value, UINT dpi) { return MulDiv(value, (int)dpi, 96); }

RECT island_bounds(IslandLayout layout) {
    int width = scale(layout.expanded ? PANEL_WIDTH : PILL_WIDTH, layout.dpi);
    int height = scale(layout.expanded ? PANEL_HEIGHT : PILL_HEIGHT, layout.dpi);
    int available = layout.work.right - layout.work.left;
    int margin = scale(SCREEN_MARGIN, layout.dpi);
    if (available - 2 * margin < width) width = available - 2 * margin;
    if (width < 1) width = 1;
    int left = layout.work.left + (available - width) / 2;
    int top = layout.work.top + margin;
    return (RECT){left, top, left + width, top + height};
}

RECT action_bounds(RECT area, UINT dpi, enum IslandAction action) {
    int inset = scale(INSET, dpi), gap = scale(8, dpi);
    int width = area.right - area.left - inset * 2;
    int left = area.left + inset, right = area.right - inset;
    if (action >= ACTION_MEDIA_PREVIOUS && action <= ACTION_MEDIA_NEXT) {
        int slot = action - ACTION_MEDIA_PREVIOUS;
        int content = width - 2 * gap;
        return (RECT){left + slot * gap + slot * content / 3, scale(86, dpi),
                      left + slot * gap + (slot + 1) * content / 3, scale(120, dpi)};
    }
    if (action == ACTION_BACK)
        return (RECT){left, scale(7, dpi), left + scale(64, dpi), scale(43, dpi)};
    if (action == ACTION_TODAY)
        return (RECT){right - scale(54, dpi), scale(11, dpi), right, scale(38, dpi)};
    if (action == ACTION_CALENDAR || action == ACTION_SYSTEM) {
        int middle = left + (width - gap) / 2;
        int top = scale(174, dpi), bottom = scale(230, dpi);
        if (action == ACTION_CALENDAR) return (RECT){left, top, middle, bottom};
        return (RECT){middle + gap, top, right, bottom};
    }
    if (action == ACTION_PREVIOUS_MONTH || action == ACTION_NEXT_MONTH) {
        int top = scale(53, dpi), bottom = scale(86, dpi), button = scale(34, dpi);
        if (action == ACTION_PREVIOUS_MONTH) return (RECT){left, top, left + button, bottom};
        return (RECT){right - button, top, right, bottom};
    }
    int top = area.top + scale(130, dpi), bottom = top + scale(34, dpi);
    int focus_width = width * 38 / 100;
    int half = (width - focus_width - 2 * gap) / 2;
    if (action == ACTION_FOCUS) return (RECT){left, top, left + focus_width, bottom};
    left += focus_width + gap;
    if (action == ACTION_NOTEPAD) return (RECT){left, top, left + half, bottom};
    left += half + gap;
    return (RECT){left, top, area.right - inset, bottom};
}

enum IslandAction action_at(RECT area, UINT dpi, enum IslandPage page, POINT point) {
    for (int i = ACTION_FOCUS; i < ACTION_QUIT; ++i) {
        if ((page == PAGE_NOW && i > ACTION_MEDIA_NEXT) ||
            (page == PAGE_SYSTEM && i != ACTION_BACK) ||
            (page == PAGE_CALENDAR && i < ACTION_BACK)) continue;
        RECT target = action_bounds(area, dpi, (enum IslandAction)i);
        if (PtInRect(&target, point)) return (enum IslandAction)i;
    }
    return ACTION_NONE;
}
