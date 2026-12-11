#include "island.h"

int read_preview_width(wchar_t *path, DWORD capacity) {
    wchar_t value[5];
    DWORD length = GetEnvironmentVariableW(L"DAISY_NATIVE_PREVIEW_WIDTH", value, ARRAYSIZE(value));
    if (length != 3 && length != 4) return 0;
    int width = 0;
    for (DWORD index = 0; index < length; ++index) {
        if (value[index] < L'0' || value[index] > L'9') return 0;
        width = width * 10 + (value[index] - L'0');
    }
    if (width < 320 || width > 7680) return 0;
    length = GetEnvironmentVariableW(L"DAISY_NATIVE_PREVIEW_FILE", path, capacity);
    return length && length < capacity ? width : 0;
}

bool save_preview(const wchar_t *path, RECT area, const IslandView *view) {
    BITMAPINFO bitmap = {.bmiHeader = {
        .biSize = sizeof(BITMAPINFOHEADER), .biWidth = area.right, .biHeight = -area.bottom,
        .biPlanes = 1, .biBitCount = 32, .biCompression = BI_RGB
    }};
    BITMAPFILEHEADER header = {.bfType = 0x4d42, .bfOffBits = sizeof(header) + sizeof(bitmap.bmiHeader)};
    DWORD byte_count = (DWORD)(area.right * area.bottom * 4);
    header.bfSize = header.bfOffBits + byte_count;
    HDC dc = CreateCompatibleDC(NULL);
    if (!dc) return false;
    void *pixels = NULL;
    HBITMAP dib = CreateDIBSection(dc, &bitmap, DIB_RGB_COLORS, &pixels, NULL, 0);
    if (!dib) {
        DeleteDC(dc);
        return false;
    }
    HGDIOBJ before = SelectObject(dc, dib);
    HBRUSH desktop = CreateSolidBrush(RGB(37, 40, 46));
    if (desktop) {
        FillRect(dc, &area, desktop);
        DeleteObject(desktop);
    }
    int radius = scale(view->expanded ? PANEL_RADIUS : COMPACT_RADIUS, view->dpi);
    HRGN corners = CreateRoundRectRgn(0, 0, area.right + 1, area.bottom + 1, radius * 2, radius * 2);
    if (corners) {
        SelectClipRgn(dc, corners);
        DeleteObject(corners);
    }
    draw_island(dc, area, view);
    GdiFlush();
    HANDLE file = CreateFileW(path, GENERIC_WRITE, 0, NULL, CREATE_ALWAYS, FILE_ATTRIBUTE_NORMAL, NULL);
    DWORD written;
    bool ok = false;
    if (file != INVALID_HANDLE_VALUE) {
        ok = WriteFile(file, &header, sizeof(header), &written, NULL) && written == sizeof(header) &&
             WriteFile(file, &bitmap.bmiHeader, sizeof(bitmap.bmiHeader), &written, NULL) &&
             written == sizeof(bitmap.bmiHeader) &&
             WriteFile(file, pixels, byte_count, &written, NULL) && written == byte_count;
        CloseHandle(file);
    }
    SelectObject(dc, before);
    DeleteObject(dib);
    DeleteDC(dc);
    return ok;
}
