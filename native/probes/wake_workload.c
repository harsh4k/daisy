#define WIN32_LEAN_AND_MEAN
#include "wake_workload.h"
#include "wake_fingerprint.h"
#include <limits.h>

enum { TEST_SAMPLES = 2 * WAKE_RATE };
static BYTE wav[2 * TEST_SAMPLES + 2048];
static int16_t fixture[TEST_SAMPLES];
static unsigned fixture_samples;
static WakeFingerprint templates[6];

static DWORD u32(const BYTE *p) {
    return (DWORD)p[0] | ((DWORD)p[1] << 8) | ((DWORD)p[2] << 16) | ((DWORD)p[3] << 24);
}

static unsigned load_clip(wchar_t *path) {
    HANDLE file = CreateFileW(path, GENERIC_READ, FILE_SHARE_READ, NULL, OPEN_EXISTING, FILE_ATTRIBUTE_NORMAL, NULL);
    if (file == INVALID_HANDLE_VALUE) return 0;
    DWORD length = GetFileSize(file, NULL), read = 0;
    BOOL read_ok = length <= sizeof(wav) && ReadFile(file, wav, length, &read, NULL) && length == read;
    CloseHandle(file);
    if (!read_ok || length < 12 || u32(wav) != 0x46464952 || u32(wav + 8) != 0x45564157) return 0;
    BOOL format = FALSE;
    for (unsigned position = 12; position + 8 <= length;) {
        DWORD kind = u32(wav + position), size = u32(wav + position + 4);
        position += 8;
        if (size > length - position) return 0;
        const BYTE *chunk = wav + position;
        if (kind == 0x20746d66 && size >= 16)
            format = u32(chunk) == 0x00010001 && u32(chunk + 4) == WAKE_RATE && u32(chunk + 12) == 0x00100002;
        if (kind == 0x61746164 && format && size % 2 == 0 && size / 2 <= TEST_SAMPLES) {
            for (unsigned i = 0; i < size / 2; i++)
                fixture[i] = (int16_t)((unsigned)chunk[i * 2] | ((unsigned)chunk[i * 2 + 1] << 8));
            return size / 2;
        }
        position += size + (size & 1);
    }
    return 0;
}

BOOL prepare_wake_workload(void) {
    static const wchar_t *const training[] = {
        L"0-oliver-normal.wav", L"0-olivia-normal.wav", L"0-allover-normal.wav",
        L"0-olive-normal.wav", L"0-ollie-normal.wav", L"0-deliver-normal.wav"
    };
    wchar_t path[1024];
    DWORD root = GetEnvironmentVariableW(L"DAISY_WAKE_FIXTURE_DIR", path, ARRAYSIZE(path));
    if (!root || root > ARRAYSIZE(path) - 40) return FALSE;
    path[root++] = L'\\';
    for (unsigned i = 0; i < ARRAYSIZE(training); i++) {
        lstrcpyW(path + root, training[i]);
        if (!wake_fingerprint(fixture, load_clip(path), &templates[i])) return FALSE;
    }
    lstrcpyW(path + root, L"1-oliver-normal.wav");
    fixture_samples = load_clip(path);
    return fixture_samples != 0;
}

unsigned run_wake_workload(void) {
    WakeFingerprint sample;
    if (!wake_fingerprint(fixture, fixture_samples, &sample)) return 0;
    unsigned result = UINT_MAX;
    for (unsigned i = 0; i < ARRAYSIZE(templates); i++) {
        unsigned distance = wake_distance(&sample, &templates[i]);
        if (distance < result) result = distance;
    }
    return result == UINT_MAX ? 0 : result + 1;
}
