#define COBJMACROS
#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <objbase.h>
#include <initguid.h>
#include <audioclient.h>
#include <mmdeviceapi.h>
#include <psapi.h>
#ifdef DAISY_WAKE_WORKLOAD
#include "wake_workload.h"
#endif

static void emit(const char *text) {
    DWORD written;
    WriteFile(GetStdHandle(STD_OUTPUT_HANDLE), text, (DWORD)lstrlenA(text), &written, NULL);
}

static void number(ULONGLONG value) {
    char digits[24];
    unsigned pos = sizeof(digits) - 1;
    digits[pos] = 0;
    do { digits[--pos] = '0' + value % 10; } while (value /= 10);
    emit(digits + pos);
}

static void report(const char *stage, HRESULT result, unsigned packets, unsigned frames,
                   UINT32 rate, UINT32 channels, ULONGLONG millis) {
    PROCESS_MEMORY_COUNTERS_EX usage = {.cb = sizeof(usage)};
    if (!K32GetProcessMemoryInfo(GetCurrentProcess(), (PROCESS_MEMORY_COUNTERS *)&usage, sizeof(usage))) return;
    emit(stage);
    emit(" status="); number((DWORD)result);
    emit(" peakWorking="); number(usage.PeakWorkingSetSize);
    emit(" peakCommit="); number(usage.PeakPagefileUsage);
    emit(" packets="); number(packets);
    emit(" frames="); number(frames);
    emit(" rate="); number(rate);
    emit(" channels="); number(channels);
    emit(" elapsedMs="); number(millis);
    emit("\n");
}

static struct {
    IActivateAudioInterfaceCompletionHandler callback;
    HANDLE complete;
} activation;

static HRESULT STDMETHODCALLTYPE query(IActivateAudioInterfaceCompletionHandler *self, REFIID id, void **out) {
    const GUID unknown = {0, 0, 0, {0xc0,0,0,0,0,0,0,0x46}};
    const GUID agile = {0x94ea2b94, 0xe9cc, 0x49e0, {0xc0,0xff,0xee,0x64,0xca,0x8f,0x5b,0x90}};
    *out = NULL;
    if (!IsEqualIID(id, &unknown) && !IsEqualIID(id, &agile) &&
        !IsEqualIID(id, &IID_IActivateAudioInterfaceCompletionHandler)) return E_NOINTERFACE;
    *out = self;
    return S_OK;
}

static ULONG STDMETHODCALLTYPE addref(IActivateAudioInterfaceCompletionHandler *self) { (void)self; return 2; }
static ULONG STDMETHODCALLTYPE release(IActivateAudioInterfaceCompletionHandler *self) { (void)self; return 1; }

static HRESULT STDMETHODCALLTYPE completed(IActivateAudioInterfaceCompletionHandler *self,
                                           IActivateAudioInterfaceAsyncOperation *operation) {
    (void)self;
    (void)operation;
    return SetEvent(activation.complete) ? S_OK : HRESULT_FROM_WIN32(GetLastError());
}

static HRESULT activate_async(IAudioClient3 **audio) {
    static IActivateAudioInterfaceCompletionHandlerVtbl callbacks = {query, addref, release, completed};
    HMODULE modules = LoadLibraryExW(L"mmdevapi.dll", NULL, LOAD_LIBRARY_SEARCH_SYSTEM32);
    if (!modules) return HRESULT_FROM_WIN32(GetLastError());
    __typeof__(&ActivateAudioInterfaceAsync) activate = (void *)GetProcAddress(modules, "ActivateAudioInterfaceAsync");
    if (!activate) return HRESULT_FROM_WIN32(GetLastError());
    activation.callback.lpVtbl = &callbacks;
    activation.complete = CreateEventW(NULL, TRUE, FALSE, NULL);
    if (!activation.complete) return HRESULT_FROM_WIN32(GetLastError());
    IActivateAudioInterfaceAsyncOperation *operation = NULL;
    HRESULT result = activate(L"{2EEF81BE-33FA-4800-9670-1CD474972C3F}", &IID_IAudioClient3,
                              NULL, &activation.callback, &operation);
    if (SUCCEEDED(result)) {
        if (WaitForSingleObject(activation.complete, 2000) != WAIT_OBJECT_0) ExitProcess(9);
        HRESULT activation_result;
        IUnknown *object = NULL;
        result = IActivateAudioInterfaceAsyncOperation_GetActivateResult(operation, &activation_result, &object);
        if (SUCCEEDED(result)) result = activation_result;
        if (SUCCEEDED(result) && object)
            result = IUnknown_QueryInterface(object, &IID_IAudioClient3, (void **)audio);
        if (object) IUnknown_Release(object);
        IActivateAudioInterfaceAsyncOperation_Release(operation);
    }
    CloseHandle(activation.complete);
    return result;
}

static HRESULT activate_endpoint(IAudioClient3 **audio) {
    IMMDeviceEnumerator *enumerator = NULL;
    IMMDevice *endpoint = NULL;
    HRESULT result = CoCreateInstance(&CLSID_MMDeviceEnumerator, NULL, CLSCTX_INPROC_SERVER,
                                     &IID_IMMDeviceEnumerator, (void **)&enumerator);
    if (SUCCEEDED(result)) result = IMMDeviceEnumerator_GetDefaultAudioEndpoint(enumerator, eCapture, eConsole, &endpoint);
    if (SUCCEEDED(result)) result = IMMDevice_Activate(endpoint, &IID_IAudioClient3, CLSCTX_INPROC_SERVER, NULL, (void **)audio);
    if (endpoint) IMMDevice_Release(endpoint);
    if (enumerator) IMMDeviceEnumerator_Release(enumerator);
    return result;
}

static HRESULT drain(IAudioCaptureClient *capture, const WAVEFORMATEX *format, unsigned *packets,
                     unsigned *frames, unsigned *discontinuities) {
    for (unsigned i = 0; i < 32; i++) {
        UINT32 count = 0;
        HRESULT result = IAudioCaptureClient_GetNextPacketSize(capture, &count);
        if (FAILED(result) || !count) return result;
        BYTE *packet = NULL;
        DWORD flags;
        result = IAudioCaptureClient_GetBuffer(capture, &packet, &count, &flags, NULL, NULL);
        if (FAILED(result)) return result;
        if (packet && !(flags & AUDCLNT_BUFFERFLAGS_SILENT))
            for (UINT32 sample = 0; sample < count * format->nBlockAlign; sample += 64)
                (void)*(volatile const BYTE *)(packet + sample);
        result = IAudioCaptureClient_ReleaseBuffer(capture, count);
        if (FAILED(result)) return result;
        if (*packets && (flags & AUDCLNT_BUFFERFLAGS_DATA_DISCONTINUITY)) ++*discontinuities;
        *frames += count;
        ++*packets;
    }
    return S_OK;
}

static unsigned capture_duration(void) {
    wchar_t value[3];
    DWORD length = GetEnvironmentVariableW(L"DAISY_AUDIO_PROBE_SECONDS", value, ARRAYSIZE(value));
    if (!length || length >= ARRAYSIZE(value)) return 5000;
    unsigned seconds = 0;
    for (DWORD i = 0; i < length; i++) {
        if (value[i] < L'0' || value[i] > L'9') return 5000;
        seconds = seconds * 10 + value[i] - L'0';
    }
    return seconds >= 5 && seconds <= 45 ? seconds * 1000 : 5000;
}

static DWORD page_faults(void) {
    PROCESS_MEMORY_COUNTERS usage = {.cb = sizeof(usage)};
    return K32GetProcessMemoryInfo(GetCurrentProcess(), &usage, sizeof(usage)) ? usage.PageFaultCount : 0;
}

DWORD WINAPI probe_audio(void *unused) {
    (void)unused;
    wchar_t route[12] = {0};
    GetEnvironmentVariableW(L"DAISY_AUDIO_PROBE_ROUTE", route, ARRAYSIZE(route));
    report("baseline", S_OK, 0, 0, 0, 0, 0);
    if (!lstrcmpW(route, L"off")) {
        Sleep(3000);
        report("visible", S_OK, 0, 0, 0, 0, 3000);
        ExitProcess(0);
    }
    HRESULT result = CoInitializeEx(NULL, COINIT_MULTITHREADED);
    if (FAILED(result)) ExitProcess(1);
    IAudioClient3 *audio = NULL;
    IAudioCaptureClient *capture = NULL;
    WAVEFORMATEX *format = NULL;
    HANDLE event = NULL;
    result = lstrcmpW(route, L"interface") ? activate_endpoint(&audio) : activate_async(&audio);
    if (SUCCEEDED(result) && !audio) result = E_UNEXPECTED;
    report("activated", result, 0, 0, 0, 0, 0);
    if (SUCCEEDED(result) && !lstrcmpW(route, L"raw")) {
        AudioClientProperties properties = {.cbSize = sizeof(properties), .eCategory = AudioCategory_Other,
                                           .Options = AUDCLNT_STREAMOPTIONS_RAW};
        result = IAudioClient3_SetClientProperties(audio, &properties);
    }
    if (SUCCEEDED(result)) result = IAudioClient3_GetMixFormat(audio, &format);
    UINT32 use = 0, fundamental, minimum, maximum;
    if (SUCCEEDED(result)) result = IAudioClient3_GetSharedModeEnginePeriod(audio, format, &use, &fundamental, &minimum, &maximum);
    if (SUCCEEDED(result))
        result = IAudioClient3_InitializeSharedAudioStream(audio, AUDCLNT_STREAMFLAGS_EVENTCALLBACK, use, format, NULL);
    if (SUCCEEDED(result)) {
        event = CreateEventW(NULL, FALSE, FALSE, NULL);
        result = event ? IAudioClient3_SetEventHandle(audio, event) : HRESULT_FROM_WIN32(GetLastError());
    }
    if (SUCCEEDED(result)) result = IAudioClient3_GetService(audio, &IID_IAudioCaptureClient, (void **)&capture);
    report("initialized", result, 0, 0, 0, 0, 0);
#ifdef DAISY_WAKE_WORKLOAD
    if (SUCCEEDED(result) && !prepare_wake_workload()) result = E_FAIL;
    unsigned evaluations = 0, checksum = 0;
#endif
    unsigned duration = capture_duration();
    ULONGLONG start = GetTickCount64();
    LONGLONG last_packet = 0, largest_gap = 0;
    LARGE_INTEGER frequency;
    QueryPerformanceFrequency(&frequency);
    DWORD first_faults = page_faults();
    unsigned packets = 0, frames = 0, discontinuities = 0;
    if (SUCCEEDED(result)) result = IAudioClient3_Start(audio);
    if (SUCCEEDED(result)) {
        while (GetTickCount64() - start < duration && SUCCEEDED(result)) {
            DWORD wait = WaitForSingleObject(event, 1000);
            unsigned before = packets;
            result = wait == WAIT_OBJECT_0 ? drain(capture, format, &packets, &frames, &discontinuities)
                                          : HRESULT_FROM_WIN32(ERROR_TIMEOUT);
            if (packets != before) {
                LARGE_INTEGER now;
                QueryPerformanceCounter(&now);
                if (last_packet && now.QuadPart - last_packet > largest_gap) largest_gap = now.QuadPart - last_packet;
                last_packet = now.QuadPart;
            }
#ifdef DAISY_WAKE_WORKLOAD
            if (packets >= (evaluations + 1) * 25) {
                checksum += run_wake_workload();
                ++evaluations;
            }
#endif
        }
        IAudioClient3_Stop(audio);
    }
    report("capture", result, packets, frames, format ? format->nSamplesPerSec : 0,
           format ? format->nChannels : 0, GetTickCount64() - start);
    emit("stream faults="); number(page_faults() - first_faults);
    emit(" discontinuities="); number(discontinuities);
    ULONGLONG ticks_per_second = (ULONGLONG)frequency.QuadPart;
    emit(" largestGapMs="); number(((ULONGLONG)largest_gap * 1000 + ticks_per_second - 1) / ticks_per_second);
    emit("\n");
#ifdef DAISY_WAKE_WORKLOAD
    emit("detector evaluations="); number(evaluations);
    emit(" checksum="); number(checksum);
    emit("\n");
#endif
    if (capture) IAudioCaptureClient_Release(capture);
    if (audio) IAudioClient3_Release(audio);
    if (event) CloseHandle(event);
    CoTaskMemFree(format);
    CoUninitialize();
    ExitProcess(FAILED(result) || !frames);
}
