#include "island.h"
#include "command_match.h"
#include "command_mic.h"
#include "command_stream.h"
#include "turn_probes.h"
#include <psapi.h>

enum { PROFILE_MAGIC = 0x3143564f, MAX_EXAMPLES = 24, MAX_SAMPLES = 4 * WAKE_RATE };

static wchar_t directory[540];
static wchar_t note[80];
static struct {
    DWORD magic, positives, negatives;
    WakeFingerprint example[MAX_EXAMPLES];
} profile;
static int16_t samples[MAX_SAMPLES];
static CommandStream mic_stream, fixture_stream;
static CommandMic capture;
static wchar_t endpoint[140];
static unsigned mic_candidates, mic_matches;

bool command_memory_limit(void) {
    wchar_t setting[2];
    if (GetEnvironmentVariableW(L"DAISY_COMMAND_LIMIT_RESIDENT", setting, ARRAYSIZE(setting)) != 1 ||
        setting[0] != L'1') return true;
    const SIZE_T cap = 9830400;
    HANDLE process = GetCurrentProcess();
    SIZE_T minimum, maximum;
    DWORD flags;
    return SetProcessWorkingSetSizeEx(process, 1024 * 1024, cap, QUOTA_LIMITS_HARDWS_MAX_ENABLE) &&
           GetProcessWorkingSetSizeEx(process, &minimum, &maximum, &flags) &&
           maximum <= cap && (flags & QUOTA_LIMITS_HARDWS_MAX_ENABLE);
}

static void emit(const char *text) {
    DWORD written;
    WriteFile(GetStdHandle(STD_OUTPUT_HANDLE), text, (DWORD)lstrlenA(text), &written, NULL);
}

static void number(ULONGLONG value) {
    char digits[24];
    unsigned at = sizeof(digits) - 1;
    digits[at] = 0;
    do { digits[--at] = '0' + value % 10; } while (value /= 10);
    emit(digits + at);
}

static void absolute(wchar_t *path, const wchar_t *name) {
    lstrcpyW(path, directory);
    lstrcatW(path, L"\\");
    lstrcatW(path, name);
}

static DWORD read_fixture(const wchar_t *name, void *data, DWORD capacity) {
    wchar_t path[640];
    absolute(path, name);
    HANDLE file = CreateFileW(path, GENERIC_READ, FILE_SHARE_READ, NULL, OPEN_EXISTING, FILE_ATTRIBUTE_NORMAL, NULL);
    if (file == INVALID_HANDLE_VALUE) return 0;
    DWORD size = GetFileSize(file, NULL), read = 0;
    BOOL ok = size <= capacity && ReadFile(file, data, size, &read, NULL) && read == size;
    CloseHandle(file);
    return ok ? read : 0;
}

static bool load_profile(void) {
    DWORD bytes = read_fixture(L"command-profile.bin", &profile, sizeof(profile));
    const unsigned positives = profile.positives, negatives = profile.negatives;
    if (profile.magic != PROFILE_MAGIC || !positives || positives > MAX_EXAMPLES ||
        !negatives || negatives > MAX_EXAMPLES - positives ||
        bytes != 3 * sizeof(DWORD) + (positives + negatives) * sizeof(WakeFingerprint)) return false;
    for (unsigned i = 0; i < positives + negatives; ++i)
        if (!profile.example[i].count || profile.example[i].count > WAKE_MAX_FRAMES) return false;
    return true;
}

static bool matches(const int16_t *pcm, unsigned count) {
    WakeFingerprint mark;
    return command_fingerprint(pcm, count, &mark) &&
           command_matches(&mark, profile.example, profile.positives, profile.example + profile.positives, profile.negatives);
}

static void classify_mic(const int16_t *pcm, unsigned count, void *context) {
    (void)context;
    ++mic_candidates;
    if (matches(pcm, count)) ++mic_matches;
}

static void read_mic(const int16_t *pcm, unsigned count, bool interrupted, void *context) {
    if (interrupted) command_stream_reset(&mic_stream);
    command_stream_push(&mic_stream, pcm, count, classify_mic, context);
}

static void classify_fixture(const int16_t *pcm, unsigned count, void *result) {
    if (matches(pcm, count)) ++*(unsigned *)result;
}

static unsigned decide(DWORD bytes) {
    unsigned accepted = 0;
    command_stream_reset(&fixture_stream);
    command_stream_push(&fixture_stream, NULL, 3200, classify_fixture, &accepted);
    command_stream_push(&fixture_stream, samples, bytes / sizeof(samples[0]), classify_fixture, &accepted);
    command_stream_push(&fixture_stream, NULL, 8800, classify_fixture, &accepted);
    return accepted;
}

static bool signal(HWND window, UINT message) {
    DWORD_PTR result;
    return SendMessageTimeoutW(window, message, 0, 0, SMTO_ABORTIFHUNG, 1000, &result) &&
           (message != WM_APP + 1 || result);
}

static bool contains_title(const wchar_t *title) {
    int length = lstrlenW(title), marker = lstrlenW(note);
    for (int i = 0; i + marker <= length; ++i)
        if (CompareStringOrdinal(title + i, marker, note, marker, TRUE) == CSTR_EQUAL) return true;
    return false;
}

static BOOL CALLBACK find_note(HWND window, LPARAM data) {
    wchar_t title[164];
    if (!IsWindowVisible(window) || !GetWindowTextW(window, title, ARRAYSIZE(title)) || !contains_title(title)) return TRUE;
    DWORD pid = 0;
    GetWindowThreadProcessId(window, &pid);
    HANDLE process = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, FALSE, pid);
    if (!process) return TRUE;
    wchar_t image[640];
    DWORD capacity = ARRAYSIZE(image);
    BOOL found = QueryFullProcessImageNameW(process, 0, image, &capacity);
    CloseHandle(process);
    const wchar_t name[] = L"\\Notepad.exe";
    if (!found || capacity < ARRAYSIZE(name) - 1 || lstrcmpiW(image + capacity - ARRAYSIZE(name) + 1, name)) return TRUE;
    *(HWND *)data = window;
    return FALSE;
}

static HWND observed_note(void) {
    HWND found = NULL;
    EnumWindows(find_note, (LPARAM)&found);
    return found;
}

/* This file argument is only used by the fixture so it can identify its own Notepad window. */
static bool open_note(void) {
    wchar_t app[MAX_PATH], document[640], command[910];
    UINT length = GetSystemDirectoryW(app, ARRAYSIZE(app));
    if (!length || length + ARRAYSIZE(L"\\notepad.exe") > ARRAYSIZE(app)) return false;
    lstrcpyW(app + length, L"\\notepad.exe");
    absolute(document, note);
    lstrcatW(document, L".txt");
    if (GetFileAttributesW(document) == INVALID_FILE_ATTRIBUTES) return false;
    lstrcpyW(command, L"\"");
    lstrcatW(command, app);
    lstrcatW(command, L"\" \"");
    lstrcatW(command, document);
    lstrcatW(command, L"\"");
    STARTUPINFOW startup = {.cb = sizeof(startup)};
    PROCESS_INFORMATION process;
    if (!CreateProcessW(app, command, NULL, NULL, FALSE, 0, NULL, NULL, &startup, &process)) return false;
    CloseHandle(process.hThread);
    CloseHandle(process.hProcess);
    return true;
}

static ULONGLONG elapsed(LARGE_INTEGER start, LARGE_INTEGER end, LARGE_INTEGER frequency) {
    return (ULONGLONG)(end.QuadPart - start.QuadPart) * 1000000 / (ULONGLONG)frequency.QuadPart;
}

static bool measure(PROCESS_MEMORY_COUNTERS_EX *usage) {
    usage->cb = sizeof(*usage);
    return K32GetProcessMemoryInfo(GetCurrentProcess(), (PROCESS_MEMORY_COUNTERS *)usage, sizeof(*usage));
}

static bool enabled(const wchar_t *name) {
    wchar_t setting[2];
    return GetEnvironmentVariableW(name, setting, ARRAYSIZE(setting)) == 1 && setting[0] == L'1';
}

static int run(HWND panel) {
    DWORD length = GetEnvironmentVariableW(L"DAISY_COMMAND_FIXTURE_DIR", directory, ARRAYSIZE(directory));
    DWORD marker = GetEnvironmentVariableW(L"DAISY_COMMAND_FIXTURE_NOTE", note, ARRAYSIZE(note));
    if (!length || length >= ARRAYSIZE(directory) || !marker || marker >= ARRAYSIZE(note) || !load_profile()) return 20;
    for (DWORD i = 0; i < marker; ++i)
        if (!((note[i] >= L'a' && note[i] <= L'z') || (note[i] >= L'0' && note[i] <= L'9') || note[i] == L'-')) return 21;
    wchar_t live[2];
    bool microphone = GetEnvironmentVariableW(L"DAISY_COMMAND_LIVE_CAPTURE", live, ARRAYSIZE(live)) == 1 && live[0] == L'1';
    if (microphone) {
        if (GetEnvironmentVariableW(L"DAISY_COMMAND_CAPTURE_ENDPOINT", endpoint, ARRAYSIZE(endpoint)) >= ARRAYSIZE(endpoint)) return 31;
        if (!command_mic_start(&capture, endpoint, read_mic, NULL)) return 31;
    }
    DWORD bytes = read_fixture(L"reject.pcm", samples, sizeof(samples));
    if (!bytes || bytes % sizeof(samples[0]) || decide(bytes) || observed_note()) return 22;
    bytes = read_fixture(L"accept.pcm", samples, sizeof(samples));
    if (!bytes || bytes % sizeof(samples[0])) return 23;
    PROCESS_MEMORY_COUNTERS_EX ready, feedback, launched, usage;
    if (!measure(&ready)) return 30;
    LARGE_INTEGER frequency, start, decided, painted, verified;
    if (!QueryPerformanceFrequency(&frequency) || !QueryPerformanceCounter(&start)) return 24;
    if (decide(bytes) != 1) return 25;
    QueryPerformanceCounter(&decided);
    RECT compact, expanded, restored;
    if (!GetWindowRect(panel, &compact) || !signal(panel, WM_MOUSEHOVER) ||
        !GetWindowRect(panel, &expanded) || !signal(panel, WM_APP + 1) ||
        expanded.top != compact.top || expanded.bottom <= compact.bottom ||
        expanded.left + expanded.right - compact.left - compact.right > 1 ||
        compact.left + compact.right - expanded.left - expanded.right > 1) return 26;
    QueryPerformanceCounter(&painted);
    if (!measure(&feedback)) return 30;
    if (!open_note()) return 27;
    if (!measure(&launched)) return 30;
    ULONGLONG deadline = GetTickCount64() + 5000;
    HWND window = NULL;
    do {
        window = observed_note();
        if (window) break;
        Sleep(25);
    } while (GetTickCount64() < deadline);
    if (!window) return 28;
    QueryPerformanceCounter(&verified);
    /* The brain and speech stages follow the verified action, so the timings above keep their meaning. */
    const bool ask_brain = enabled(L"DAISY_COMMAND_ASK_BRAIN"), speak = enabled(L"DAISY_COMMAND_SPEAK");
    int stage = ask_brain ? brain_post_stage(directory, emit, number) : 0;
    if (!stage && speak) stage = speech_out_stage(L"Notepad is open, and your test document is ready to edit.", emit, number);
    if (stage) return stage;
    if (!signal(panel, WM_MOUSELEAVE) || !GetWindowRect(panel, &restored) ||
        !EqualRect(&compact, &restored)) return 29;
    DWORD note_pid = 0;
    GetWindowThreadProcessId(window, &note_pid);
    if (microphone && !command_mic_stop(&capture)) return 32;
    if (!note_pid || !measure(&usage)) return 30;
    emit("{\"peakWorkingBytes\":"); number(usage.PeakWorkingSetSize);
    emit(",\"peakPrivateCommitBytes\":"); number(usage.PeakPagefileUsage);
    emit(",\"readyPeakWorkingBytes\":"); number(ready.PeakWorkingSetSize);
    emit(",\"feedbackPeakWorkingBytes\":"); number(feedback.PeakWorkingSetSize);
    emit(",\"launchPeakWorkingBytes\":"); number(launched.PeakWorkingSetSize);
    emit(",\"turnPageFaults\":"); number(usage.PageFaultCount - ready.PageFaultCount);
    emit(",\"recognitionUs\":"); number(elapsed(start, decided, frequency));
    emit(",\"feedbackUs\":"); number(elapsed(start, painted, frequency));
    emit(",\"verifiedUs\":"); number(elapsed(start, verified, frequency));
    emit(",\"notepadPid\":"); number(note_pid);
    emit(",\"micPackets\":"); number(capture.stats.packets);
    emit(",\"micFrames\":"); number(capture.stats.frames);
    emit(",\"micNonSilent\":"); number(capture.stats.non_silent_packets);
    emit(",\"micDiscontinuities\":"); number(capture.stats.discontinuities);
    emit(",\"micGapMs\":"); number(capture.stats.largest_gap_ms);
    emit(",\"micCandidates\":"); number(mic_candidates);
    emit(",\"micMatches\":"); number(mic_matches);
    if (ask_brain) brain_post_receipt(emit, number);
    if (speak) speech_out_receipt(emit, number);
    emit(",\"verified\":true}\n");
    brain_post_close();
    speech_out_close();
    return 0;
}

DWORD WINAPI probe_command(void *panel) {
    int result = run((HWND)panel);
    if (result) {
        command_mic_stop(&capture);
        emit("Capture HRESULT: "); number((DWORD)capture.result); emit("\n");
    }
    ExitProcess((UINT)result);
}
