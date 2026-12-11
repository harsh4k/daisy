// Windows dictation over a WAV file, so a C child measures the recognizer's own memory (T0.4).
// DAISY_DICTATION_FILE names a 16 kHz mono 16-bit WAV. Prints "text=<UTF-8 transcript>", then
// one line with the status, load and recognition times, and this process's peak memory.
#define COBJMACROS
#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <objbase.h>
#include <initguid.h>
#include <sapi.h>
#include <psapi.h>

enum { TEXT_LIMIT = 8192, TIMEOUT_MS = 60000 };
static char text[TEXT_LIMIT];
static int text_length;

static void emit(const char *value) {
    DWORD written;
    WriteFile(GetStdHandle(STD_OUTPUT_HANDLE), value, (DWORD)lstrlenA(value), &written, NULL);
}

static void number(ULONGLONG value) {
    char digits[24];
    unsigned at = sizeof(digits) - 1;
    digits[at] = 0;
    do { digits[--at] = (char)('0' + value % 10); } while (value /= 10);
    emit(digits + at);
}

static void append(const wchar_t *phrase) {
    if (text_length && text_length < TEXT_LIMIT - 1) text[text_length++] = ' ';
    int written = WideCharToMultiByte(CP_UTF8, 0, phrase, -1, text + text_length,
                                      TEXT_LIMIT - text_length, NULL, NULL);
    if (written > 0) text_length += written - 1;
    text[text_length] = 0;
    for (int i = 0; i < text_length; ++i)
        if (text[i] == '\r' || text[i] == '\n') text[i] = ' ';
}

static void release(SPEVENT *event) {
    if (event->elParamType == SPET_LPARAM_IS_OBJECT || event->elParamType == SPET_LPARAM_IS_TOKEN)
        IUnknown_Release((IUnknown *)event->lParam);
    if (event->elParamType == SPET_LPARAM_IS_POINTER || event->elParamType == SPET_LPARAM_IS_STRING)
        CoTaskMemFree((void *)event->lParam);
}

static HRESULT listen(ISpRecoContext *context) {
    const ULONGLONG start = GetTickCount64();
    while (GetTickCount64() - start < TIMEOUT_MS) {
        HRESULT result = ISpRecoContext_WaitForNotifyEvent(context, 500);
        if (FAILED(result)) return result;
        SPEVENT event;
        ULONG seen;
        while (ISpRecoContext_GetEvents(context, 1, &event, &seen) == S_OK && seen) {
            BOOL ended = event.eEventId == SPEI_END_SR_STREAM;
            if (event.eEventId == SPEI_RECOGNITION && event.elParamType == SPET_LPARAM_IS_OBJECT) {
                wchar_t *phrase = NULL;
                if (SUCCEEDED(ISpRecoResult_GetText((ISpRecoResult *)event.lParam, SP_GETWHOLEPHRASE,
                                                    SP_GETWHOLEPHRASE, TRUE, &phrase, NULL)) && phrase)
                    append(phrase);
                CoTaskMemFree(phrase);
            }
            release(&event);
            if (ended) return S_OK;
        }
    }
    return HRESULT_FROM_WIN32(ERROR_TIMEOUT);
}

void WINAPI dictation_entry(void) {
    wchar_t path[1024];
    DWORD length = GetEnvironmentVariableW(L"DAISY_DICTATION_FILE", path, ARRAYSIZE(path));
    if (!length || length >= ARRAYSIZE(path)) ExitProcess(2);
    const ULONGLONG begin = GetTickCount64();
    HRESULT result = CoInitializeEx(NULL, COINIT_APARTMENTTHREADED);
    if (FAILED(result)) ExitProcess(1);
    ISpRecognizer *recognizer = NULL;
    ISpRecoContext *context = NULL;
    ISpRecoGrammar *grammar = NULL;
    ISpStream *stream = NULL;
    result = CoCreateInstance(&CLSID_SpInprocRecognizer, NULL, CLSCTX_INPROC_SERVER, &IID_ISpRecognizer,
                              (void **)&recognizer);
    if (SUCCEEDED(result)) result = ISpRecognizer_SetRecoState(recognizer, SPRST_INACTIVE);
    if (SUCCEEDED(result)) result = ISpRecognizer_CreateRecoContext(recognizer, &context);
    if (SUCCEEDED(result)) result = ISpRecoContext_CreateGrammar(context, 1, &grammar);
    if (SUCCEEDED(result)) result = ISpRecoGrammar_LoadDictation(grammar, NULL, SPLO_STATIC);
    if (SUCCEEDED(result)) result = CoCreateInstance(&CLSID_SpStream, NULL, CLSCTX_INPROC_SERVER, &IID_ISpStream,
                                                     (void **)&stream);
    if (SUCCEEDED(result)) result = ISpStream_BindToFile(stream, path, SPFM_OPEN_READONLY, NULL, NULL, 0);
    if (SUCCEEDED(result)) result = ISpRecognizer_SetInput(recognizer, (IUnknown *)stream, TRUE);
    if (SUCCEEDED(result)) result = ISpRecoContext_SetNotifyWin32Event(context);
    const ULONGLONG events = SPFEI(SPEI_RECOGNITION) | SPFEI(SPEI_END_SR_STREAM);
    if (SUCCEEDED(result)) result = ISpRecoContext_SetInterest(context, events, events);
    if (SUCCEEDED(result)) result = ISpRecoGrammar_SetDictationState(grammar, SPRS_ACTIVE);
    const ULONGLONG ready = GetTickCount64();
    if (SUCCEEDED(result)) result = ISpRecognizer_SetRecoState(recognizer, SPRST_ACTIVE);
    if (SUCCEEDED(result)) result = listen(context);
    const ULONGLONG done = GetTickCount64();
    PROCESS_MEMORY_COUNTERS_EX usage = {.cb = sizeof(usage)};
    K32GetProcessMemoryInfo(GetCurrentProcess(), (PROCESS_MEMORY_COUNTERS *)&usage, sizeof(usage));
    emit("text="); emit(text); emit("\n");
    emit("status="); number((DWORD)result);
    emit(" loadMs="); number(ready - begin);
    emit(" recognizeMs="); number(done - ready);
    emit(" peakWorking="); number(usage.PeakWorkingSetSize);
    emit(" peakCommit="); number(usage.PeakPagefileUsage);
    emit("\n");
    if (grammar) ISpRecoGrammar_Release(grammar);
    if (context) ISpRecoContext_Release(context);
    if (recognizer) ISpRecognizer_Release(recognizer);
    if (stream) ISpStream_Release(stream);
    CoUninitialize();
    ExitProcess(FAILED(result));
}
