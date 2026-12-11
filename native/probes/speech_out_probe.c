#define COBJMACROS
#include "turn_probes.h"
#include <objbase.h>
#include <initguid.h>
#include <sapi.h>

enum { VOICE_ID_CAPACITY = 260, JSON_TEXT_CAPACITY = 1024, LCID_EN_GB = 0x809 };

static const wchar_t *const voice_roots[] = {
    L"SOFTWARE\\Microsoft\\Speech\\Voices\\Tokens",
    L"SOFTWARE\\Microsoft\\Speech_OneCore\\Voices\\Tokens",
};
static const char *const root_names[] = {"Speech", "Speech_OneCore"};

static ISpVoice *voice;
static bool apartment;
static HRESULT outcome;
static ULONGLONG setup_us, speak_us;
static PROCESS_MEMORY_COUNTERS_EX before, created, spoken;
static wchar_t requested[VOICE_ID_CAPACITY], used[VOICE_ID_CAPACITY];
static char utf8[JSON_TEXT_CAPACITY / 2], json[JSON_TEXT_CAPACITY];

/* Writes a registry name or token id as a JSON string. */
static void write_string(ProbeText text, const wchar_t *value) {
    if (WideCharToMultiByte(CP_UTF8, 0, value, -1, utf8, sizeof(utf8), NULL, NULL) <= 0) utf8[0] = 0;
    unsigned at = 0;
    json[at++] = '"';
    for (unsigned i = 0; utf8[i] && at + 3 < sizeof(json); ++i) {
        if (utf8[i] == '"' || utf8[i] == '\\') json[at++] = '\\';
        json[at++] = (unsigned char)utf8[i] < 0x20 ? ' ' : utf8[i];
    }
    json[at++] = '"';
    json[at] = 0;
    text(json);
}

/* SAPI stores a voice's languages as hexadecimal LCIDs separated by semicolons. */
static bool has_language(const wchar_t *languages, unsigned lcid) {
    unsigned value = 0;
    bool digits = false;
    for (const wchar_t *at = languages;; ++at) {
        const wchar_t c = *at;
        const int digit = c >= L'0' && c <= L'9' ? c - L'0' :
                          c >= L'a' && c <= L'f' ? c - L'a' + 10 :
                          c >= L'A' && c <= L'F' ? c - L'A' + 10 : -1;
        if (digit >= 0) {
            value = value * 16 + (unsigned)digit;
            digits = true;
            continue;
        }
        if (digits && value == lcid) return true;
        if (!c) return false;
        value = 0;
        digits = false;
    }
}

static void read_attribute(HKEY tokens, const wchar_t *token, const wchar_t *name,
                           wchar_t *value, DWORD capacity) {
    wchar_t path[160];
    DWORD bytes = capacity * sizeof(wchar_t);
    value[0] = 0;
    if (lstrlenW(token) + lstrlenW(L"\\Attributes") >= (int)ARRAYSIZE(path)) return;
    lstrcpyW(path, token);
    lstrcatW(path, L"\\Attributes");
    if (RegGetValueW(tokens, path, name, RRF_RT_REG_SZ, NULL, value, &bytes) != ERROR_SUCCESS) value[0] = 0;
}

static void list_voices(ProbeText text) {
    bool first = true;
    text("[");
    for (unsigned root = 0; root < ARRAYSIZE(voice_roots); ++root) {
        HKEY tokens;
        if (RegOpenKeyExW(HKEY_LOCAL_MACHINE, voice_roots[root], 0, KEY_READ, &tokens) != ERROR_SUCCESS) continue;
        wchar_t token[128], name[128], language[64];
        for (DWORD index = 0;; ++index) {
            DWORD length = ARRAYSIZE(token);
            if (RegEnumKeyExW(tokens, index, token, &length, NULL, NULL, NULL, NULL) != ERROR_SUCCESS) break;
            read_attribute(tokens, token, L"Name", name, ARRAYSIZE(name));
            read_attribute(tokens, token, L"Language", language, ARRAYSIZE(language));
            text(first ? "{\"root\":\"" : ",{\"root\":\"");
            first = false;
            text(root_names[root]);
            text("\",\"token\":"); write_string(text, token);
            text(",\"name\":"); write_string(text, name);
            text(",\"language\":"); write_string(text, language);
            text(has_language(language, LCID_EN_GB) ? ",\"enGB\":true}" : ",\"enGB\":false}");
        }
        RegCloseKey(tokens);
    }
    text("]");
}

/* DAISY_COMMAND_VOICE holds a full token id, for example a key under Speech_OneCore. */
static HRESULT choose_voice(void) {
    DWORD length = GetEnvironmentVariableW(L"DAISY_COMMAND_VOICE", requested, ARRAYSIZE(requested));
    if (!length) return S_OK;
    if (length >= ARRAYSIZE(requested)) return E_INVALIDARG;
    ISpObjectToken *token = NULL;
    HRESULT result = CoCreateInstance(&CLSID_SpObjectToken, NULL, CLSCTX_INPROC_SERVER,
                                      &IID_ISpObjectToken, (void **)&token);
    if (SUCCEEDED(result)) result = ISpObjectToken_SetId(token, NULL, requested, FALSE);
    if (SUCCEEDED(result)) result = ISpVoice_SetVoice(voice, token);
    if (token) ISpObjectToken_Release(token);
    return result;
}

static void record_voice(void) {
    ISpObjectToken *token = NULL;
    wchar_t *id = NULL;
    if (SUCCEEDED(ISpVoice_GetVoice(voice, &token)) && SUCCEEDED(ISpObjectToken_GetId(token, &id)) && id)
        lstrcpynW(used, id, ARRAYSIZE(used));
    CoTaskMemFree(id);
    if (token) ISpObjectToken_Release(token);
}

/* Same apartment setup as sapi_wake.c. Speak runs synchronously, so its duration
   is the time the confirmation took to play; a stall makes it longer. */
int speech_out_stage(const wchar_t *confirmation, ProbeText text, ProbeNumber number) {
    LARGE_INTEGER start, ready, done;
    if (!stage_snapshot(&before)) return 40;
    QueryPerformanceCounter(&start);
    outcome = CoInitializeEx(NULL, COINIT_APARTMENTTHREADED);
    apartment = SUCCEEDED(outcome);
    if (apartment) outcome = CoCreateInstance(&CLSID_SpVoice, NULL, CLSCTX_INPROC_SERVER,
                                              &IID_ISpVoice, (void **)&voice);
    if (SUCCEEDED(outcome)) outcome = choose_voice();
    QueryPerformanceCounter(&ready);
    if (SUCCEEDED(outcome) && !stage_snapshot(&created)) return 40;
    if (SUCCEEDED(outcome)) outcome = ISpVoice_Speak(voice, confirmation, SPF_IS_NOT_XML, NULL);
    QueryPerformanceCounter(&done);
    if (FAILED(outcome)) {
        text("Speech HRESULT: "); number((DWORD)outcome); text("\n");
        return 41;
    }
    setup_us = stage_microseconds(start, ready);
    speak_us = stage_microseconds(ready, done);
    if (!stage_snapshot(&spoken)) return 40;
    record_voice();
    return 0;
}

void speech_out_receipt(ProbeText text, ProbeNumber number) {
    text(",\"speech\":{\"hresult\":"); number((DWORD)outcome);
    text(",\"voiceRequested\":"); write_string(text, requested);
    text(",\"voiceUsed\":"); write_string(text, used);
    text(",\"setupUs\":"); number(setup_us);
    text(",\"speakUs\":"); number(speak_us);
    text(",\"setupPeakWorkingBytes\":"); number(created.PeakWorkingSetSize);
    text(",\"setupPeakPrivateCommitBytes\":"); number(created.PeakPagefileUsage);
    stage_memory_receipt(&before, &spoken, text, number);
    text(",\"voices\":"); list_voices(text);
    text("}");
}

void speech_out_close(void) {
    if (voice) ISpVoice_Release(voice);
    voice = NULL;
    if (apartment) CoUninitialize();
    apartment = false;
}
