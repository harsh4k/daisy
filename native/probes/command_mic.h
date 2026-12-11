#ifndef OLIVER_COMMAND_MIC_H
#define OLIVER_COMMAND_MIC_H

#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <stdbool.h>
#include <stdint.h>

typedef void (*MicrophoneAudio)(const int16_t *samples, unsigned count, bool discontinuity, void *context);

typedef struct {
    unsigned frames, packets, non_silent_packets, discontinuities, largest_gap_ms;
    ULONGLONG last_packet_ms;
} MicrophoneStats;

typedef struct {
    HANDLE thread, stop, buffered;
    const wchar_t *endpoint;
    MicrophoneAudio audio;
    void *context;
    HRESULT result;
    MicrophoneStats stats;
} CommandMic;

bool command_mic_start(CommandMic *capture, const wchar_t *endpoint, MicrophoneAudio audio, void *context);
bool command_mic_stop(CommandMic *capture);

#endif
