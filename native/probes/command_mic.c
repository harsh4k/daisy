#define COBJMACROS
#include "command_mic.h"
#include "wake_fingerprint.h"
#include <objbase.h>
#include <initguid.h>
#include <audioclient.h>
#include <mmdeviceapi.h>

enum { PROBE_WARMUP_FRAMES = 3 * WAKE_RATE };

static HRESULT activate(const wchar_t *endpoint, IAudioClient **client) {
    IMMDeviceEnumerator *enumerator = NULL;
    IMMDevice *device = NULL;
    HRESULT result = CoCreateInstance(&CLSID_MMDeviceEnumerator, NULL, CLSCTX_INPROC_SERVER,
                                      &IID_IMMDeviceEnumerator, (void **)&enumerator);
    if (SUCCEEDED(result)) {
        result = endpoint[0] ? IMMDeviceEnumerator_GetDevice(enumerator, endpoint, &device)
                             : IMMDeviceEnumerator_GetDefaultAudioEndpoint(enumerator, eCapture, eConsole, &device);
    }
    if (SUCCEEDED(result)) result = IMMDevice_Activate(device, &IID_IAudioClient, CLSCTX_INPROC_SERVER,
                                                      NULL, (void **)client);
    if (device) IMMDevice_Release(device);
    if (enumerator) IMMDeviceEnumerator_Release(enumerator);
    return result;
}

static void packet(CommandMic *capture, const BYTE *data, UINT32 frames, DWORD flags) {
    MicrophoneStats *stats = &capture->stats;
    ULONGLONG now = GetTickCount64();
    if (stats->packets) {
        unsigned gap = (unsigned)(now - stats->last_packet_ms);
        if (gap > stats->largest_gap_ms) stats->largest_gap_ms = gap;
    }
    bool discontinuity = stats->packets && (flags & AUDCLNT_BUFFERFLAGS_DATA_DISCONTINUITY);
    bool silent = !data || (flags & AUDCLNT_BUFFERFLAGS_SILENT);
    if (!silent) ++stats->non_silent_packets;
    if (discontinuity) ++stats->discontinuities;
    ++stats->packets;
    stats->last_packet_ms = now;
    stats->frames += frames;
    capture->audio(silent ? NULL : (const int16_t *)data, frames, discontinuity, capture->context);
    if (stats->frames >= PROBE_WARMUP_FRAMES && stats->frames - frames < PROBE_WARMUP_FRAMES) SetEvent(capture->buffered);
}

static HRESULT drain(CommandMic *capture, IAudioCaptureClient *input) {
    for (unsigned i = 0; i < 32; ++i) {
        UINT32 frames = 0;
        HRESULT result = IAudioCaptureClient_GetNextPacketSize(input, &frames);
        if (FAILED(result) || !frames) return result;
        BYTE *data = NULL;
        DWORD flags = 0;
        result = IAudioCaptureClient_GetBuffer(input, &data, &frames, &flags, NULL, NULL);
        if (FAILED(result) || !frames) return result;
        packet(capture, data, frames, flags);
        result = IAudioCaptureClient_ReleaseBuffer(input, frames);
        if (FAILED(result)) return result;
    }
    return S_OK;
}

static HRESULT listen(CommandMic *capture) {
    IAudioClient *client = NULL;
    IAudioCaptureClient *input = NULL;
    HANDLE packets = CreateEventW(NULL, FALSE, FALSE, NULL);
    if (!packets) return HRESULT_FROM_WIN32(GetLastError());
    HRESULT result = activate(capture->endpoint, &client);
    WAVEFORMATEX format = {.wFormatTag = WAVE_FORMAT_PCM, .nChannels = 1, .nSamplesPerSec = WAKE_RATE,
                           .nAvgBytesPerSec = 2 * WAKE_RATE, .nBlockAlign = 2, .wBitsPerSample = 16};
    if (SUCCEEDED(result)) result = IAudioClient_Initialize(client, AUDCLNT_SHAREMODE_SHARED,
        AUDCLNT_STREAMFLAGS_EVENTCALLBACK | AUDCLNT_STREAMFLAGS_AUTOCONVERTPCM, 1600000, 0, &format, NULL);
    if (SUCCEEDED(result)) result = IAudioClient_SetEventHandle(client, packets);
    if (SUCCEEDED(result)) result = IAudioClient_GetService(client, &IID_IAudioCaptureClient, (void **)&input);
    if (SUCCEEDED(result)) result = IAudioClient_Start(client);
    if (SUCCEEDED(result)) {
        HANDLE events[] = {capture->stop, packets};
        while (SUCCEEDED(result)) {
            DWORD ready = WaitForMultipleObjects(ARRAYSIZE(events), events, FALSE, 1000);
            if (ready == WAIT_OBJECT_0) break;
            result = ready == WAIT_OBJECT_0 + 1 ? drain(capture, input) :
                     HRESULT_FROM_WIN32(ready == WAIT_FAILED ? GetLastError() : ERROR_TIMEOUT);
        }
        IAudioClient_Stop(client);
    }
    if (input) IAudioCaptureClient_Release(input);
    if (client) IAudioClient_Release(client);
    CloseHandle(packets);
    return result;
}

static DWORD WINAPI microphone(void *argument) {
    CommandMic *capture = argument;
    HRESULT result = CoInitializeEx(NULL, COINIT_MULTITHREADED);
    if (SUCCEEDED(result)) {
        result = listen(capture);
        CoUninitialize();
    }
    capture->result = result;
    return 0;
}

bool command_mic_start(CommandMic *capture, const wchar_t *endpoint, MicrophoneAudio audio, void *context) {
    capture->endpoint = endpoint;
    capture->audio = audio;
    capture->context = context;
    capture->result = S_OK;
    capture->stop = CreateEventW(NULL, TRUE, FALSE, NULL);
    capture->buffered = CreateEventW(NULL, TRUE, FALSE, NULL);
    if (!capture->stop || !capture->buffered) {
        capture->result = E_OUTOFMEMORY;
        return false;
    }
    capture->thread = CreateThread(NULL, 0, microphone, capture, 0, NULL);
    if (!capture->thread) {
        capture->result = HRESULT_FROM_WIN32(GetLastError());
        return false;
    }
    HANDLE events[] = {capture->buffered, capture->thread};
    return WaitForMultipleObjects(ARRAYSIZE(events), events, FALSE, 5000) == WAIT_OBJECT_0;
}

bool command_mic_stop(CommandMic *capture) {
    if (capture->stop) SetEvent(capture->stop);
    if (capture->thread && WaitForSingleObject(capture->thread, 2500) != WAIT_OBJECT_0) return false;
    if (capture->thread) CloseHandle(capture->thread);
    if (capture->stop) CloseHandle(capture->stop);
    if (capture->buffered) CloseHandle(capture->buffered);
    capture->thread = capture->stop = capture->buffered = NULL;
    return SUCCEEDED(capture->result);
}
