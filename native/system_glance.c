#include "island.h"

static ULONGLONG ticks(FILETIME value) {
    return ((ULONGLONG)value.dwHighDateTime << 32) | value.dwLowDateTime;
}

static BYTE percent_used(ULONGLONG used, ULONGLONG total) {
    if (!total || used > total) return GLANCE_UNAVAILABLE;
    return (BYTE)(100.0 * (double)used / (double)total + 0.5);
}

static void sample_cpu(SystemSampler *sampler, SystemGlance *view) {
    FILETIME idle_time, kernel_time, user_time;
    view->cpu = GLANCE_UNAVAILABLE;
    view->cpu_warming = FALSE;
    if (!GetSystemTimes(&idle_time, &kernel_time, &user_time)) {
        sampler->has_cpu_baseline = FALSE;
        return;
    }
    ULONGLONG idle = ticks(idle_time), kernel = ticks(kernel_time), user = ticks(user_time);
    if (sampler->has_cpu_baseline && idle >= sampler->last_idle &&
        kernel >= sampler->last_kernel && user >= sampler->last_user) {
        ULONGLONG total = (kernel - sampler->last_kernel) + (user - sampler->last_user);
        ULONGLONG idle_delta = idle - sampler->last_idle;
        if (idle_delta <= total) view->cpu = percent_used(total - idle_delta, total);
    }
    if (view->cpu == GLANCE_UNAVAILABLE) view->cpu_warming = TRUE;
    sampler->has_cpu_baseline = TRUE;
    sampler->last_idle = idle;
    sampler->last_kernel = kernel;
    sampler->last_user = user;
}

static BYTE system_drive_used(void) {
    wchar_t windows[MAX_PATH], root[MAX_PATH];
    UINT length = GetWindowsDirectoryW(windows, ARRAYSIZE(windows));
    if (!length || length >= ARRAYSIZE(windows) || !GetVolumePathNameW(windows, root, ARRAYSIZE(root)))
        return GLANCE_UNAVAILABLE;
    ULARGE_INTEGER total, free_bytes;
    if (!GetDiskFreeSpaceExW(root, NULL, &total, &free_bytes) || free_bytes.QuadPart > total.QuadPart)
        return GLANCE_UNAVAILABLE;
    return percent_used(total.QuadPart - free_bytes.QuadPart, total.QuadPart);
}

void sample_system(SystemSampler *sampler, SystemGlance *view, ULONGLONG now) {
    if (!sampler->last_sample || now - sampler->last_sample >= 1000) {
        sampler->last_sample = now;
        sample_cpu(sampler, view);
        MEMORYSTATUSEX memory = {.dwLength = sizeof(memory)};
        view->memory = GlobalMemoryStatusEx(&memory) && memory.dwMemoryLoad <= 100
            ? (BYTE)memory.dwMemoryLoad : GLANCE_UNAVAILABLE;
    }
    if (!sampler->last_drive || now - sampler->last_drive >= 5000) {
        sampler->last_drive = now;
        view->drive = system_drive_used();
    }
}
