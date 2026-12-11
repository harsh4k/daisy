#define COBJMACROS
#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <objbase.h>
#include <initguid.h>
#include <sapi.h>
#include <psapi.h>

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

static void report(const char *stage, HRESULT result, BOOL wake, ULONGLONG elapsed) {
    PROCESS_MEMORY_COUNTERS_EX usage = {.cb = sizeof(usage)};
    if (!K32GetProcessMemoryInfo(GetCurrentProcess(), (PROCESS_MEMORY_COUNTERS *)&usage, sizeof(usage))) return;
    emit(stage);
    emit(" status="); number((DWORD)result);
    emit(" peakWorking="); number(usage.PeakWorkingSetSize);
    emit(" peakCommit="); number(usage.PeakPagefileUsage);
    emit(" wake="); number(wake);
    emit(" elapsedMs="); number(elapsed);
    emit("\n");
}

static HRESULT grammar_rule(ISpRecoGrammar *grammar, const wchar_t *name, DWORD id,
                            const wchar_t *phrase) {
    SPSTATEHANDLE state = NULL;
    HRESULT result = ISpRecoGrammar_GetRule(grammar, name, id,
        SPRAF_TopLevel | SPRAF_Active | SPRAF_Dynamic, TRUE, &state);
    if (SUCCEEDED(result)) result = ISpRecoGrammar_AddWordTransition(grammar,
        state, NULL, phrase, L" ", SPWT_LEXICAL, 1.0f, NULL);
    return result;
}

static HRESULT run_clip(ISpRecoContext *context, BOOL *wake) {
    const ULONGLONG start = GetTickCount64();
    while (GetTickCount64() - start < 3500) {
        HRESULT result = ISpRecoContext_WaitForNotifyEvent(context, 200);
        if (FAILED(result)) return result;
        SPEVENT event;
        ULONG seen;
        while (ISpRecoContext_GetEvents(context, 1, &event, &seen) == S_OK && seen) {
            if (event.eEventId == SPEI_RECOGNITION && event.elParamType == SPET_LPARAM_IS_OBJECT) {
                ISpRecoResult *recognition = (ISpRecoResult *)event.lParam;
                SPPHRASE *phrase = NULL;
                if (SUCCEEDED(ISpRecoResult_GetPhrase(recognition, &phrase)) && phrase && phrase->Rule.ulId == 1)
                    *wake = TRUE;
                CoTaskMemFree(phrase);
            }
            if (event.elParamType == SPET_LPARAM_IS_OBJECT || event.elParamType == SPET_LPARAM_IS_TOKEN)
                IUnknown_Release((IUnknown *)event.lParam);
            if (event.elParamType == SPET_LPARAM_IS_POINTER || event.elParamType == SPET_LPARAM_IS_STRING)
                CoTaskMemFree((void *)event.lParam);
            if (event.eEventId == SPEI_END_SR_STREAM) return S_OK;
        }
    }
    return HRESULT_FROM_WIN32(ERROR_TIMEOUT);
}

DWORD WINAPI probe_audio(void *unused) {
    (void)unused;
    wchar_t path[1024];
    DWORD length = GetEnvironmentVariableW(L"DAISY_WAKE_PROBE_FILE", path, ARRAYSIZE(path));
    if (!length || length >= ARRAYSIZE(path)) ExitProcess(2);
    report("baseline", S_OK, FALSE, 0);
    HRESULT result = CoInitializeEx(NULL, COINIT_APARTMENTTHREADED);
    if (FAILED(result)) ExitProcess(1);
    ISpRecognizer *recognizer = NULL;
    ISpStream *stream = NULL;
    ISpRecoContext *context = NULL;
    ISpRecoGrammar *grammar = NULL;
    result = CoCreateInstance(&CLSID_SpInprocRecognizer, NULL, CLSCTX_INPROC_SERVER, &IID_ISpRecognizer, (void **)&recognizer);
    if (SUCCEEDED(result)) result = ISpRecognizer_SetRecoState(recognizer, SPRST_INACTIVE);
    if (SUCCEEDED(result)) result = ISpRecognizer_CreateRecoContext(recognizer, &context);
    if (SUCCEEDED(result)) result = ISpRecoContext_CreateGrammar(context, 1, &grammar);
    report("recognizer", result, FALSE, 0);
    if (SUCCEEDED(result)) result = grammar_rule(grammar, L"wake", 1, L"Oliver");
    if (SUCCEEDED(result)) result = grammar_rule(grammar, L"almost", 2, L"Olivia");
    if (SUCCEEDED(result)) result = grammar_rule(grammar, L"similar", 3, L"all over");
    if (SUCCEEDED(result)) result = ISpRecoGrammar_Commit(grammar, 0);
    report("keyword grammar", result, FALSE, 0);
    if (SUCCEEDED(result)) result = CoCreateInstance(&CLSID_SpStream, NULL, CLSCTX_INPROC_SERVER, &IID_ISpStream, (void **)&stream);
    if (SUCCEEDED(result)) result = ISpStream_BindToFile(stream, path, SPFM_OPEN_READONLY, NULL, NULL, 0);
    if (SUCCEEDED(result)) result = ISpRecognizer_SetInput(recognizer, (IUnknown *)stream, TRUE);
    if (SUCCEEDED(result)) result = ISpRecoContext_SetNotifyWin32Event(context);
    const ULONGLONG events = SPFEI(SPEI_RECOGNITION) | SPFEI(SPEI_END_SR_STREAM);
    if (SUCCEEDED(result)) result = ISpRecoContext_SetInterest(context, events, events);
    if (SUCCEEDED(result)) result = ISpRecoGrammar_SetRuleState(grammar, NULL, NULL, SPRS_ACTIVE);
    const ULONGLONG start = GetTickCount64();
    if (SUCCEEDED(result)) result = ISpRecognizer_SetRecoState(recognizer, SPRST_ACTIVE);
    BOOL wake = FALSE;
    if (SUCCEEDED(result)) result = run_clip(context, &wake);
    report("processed fixture", result, wake, GetTickCount64() - start);
    if (grammar) ISpRecoGrammar_Release(grammar);
    if (context) ISpRecoContext_Release(context);
    if (recognizer) ISpRecognizer_Release(recognizer);
    if (stream) ISpStream_Release(stream);
    CoUninitialize();
    ExitProcess(FAILED(result));
}
