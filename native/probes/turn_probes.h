#ifndef OLIVER_TURN_PROBES_H
#define OLIVER_TURN_PROBES_H

#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <stdbool.h>
#include <psapi.h>

typedef void (*ProbeText)(const char *text);
typedef void (*ProbeNumber)(ULONGLONG value);

/* A stage returns 0 or the probe's failure stage. It keeps its objects open until the
   matching close call, so a later stage and the final measurement see them resident. */
int speech_out_stage(const wchar_t *confirmation, ProbeText text, ProbeNumber number);
void speech_out_receipt(ProbeText text, ProbeNumber number);
void speech_out_close(void);

int brain_post_stage(const wchar_t *directory, ProbeText text, ProbeNumber number);
void brain_post_receipt(ProbeText text, ProbeNumber number);
void brain_post_close(void);

static inline bool stage_snapshot(PROCESS_MEMORY_COUNTERS_EX *usage) {
    usage->cb = sizeof(*usage);
    return K32GetProcessMemoryInfo(GetCurrentProcess(), (PROCESS_MEMORY_COUNTERS *)usage, sizeof(*usage));
}

static inline ULONGLONG stage_microseconds(LARGE_INTEGER start, LARGE_INTEGER end) {
    LARGE_INTEGER frequency;
    QueryPerformanceFrequency(&frequency);
    return (ULONGLONG)(end.QuadPart - start.QuadPart) * 1000000 / (ULONGLONG)frequency.QuadPart;
}

/* Peaks are process-wide, so a stage's peak includes everything that ran before it. */
static inline void stage_memory_receipt(const PROCESS_MEMORY_COUNTERS_EX *before,
                                        const PROCESS_MEMORY_COUNTERS_EX *after,
                                        ProbeText text, ProbeNumber number) {
    text(",\"peakWorkingBytes\":"); number(after->PeakWorkingSetSize);
    text(",\"peakPrivateCommitBytes\":"); number(after->PeakPagefileUsage);
    text(",\"privateBytesBefore\":"); number(before->PrivateUsage);
    text(",\"privateBytesAfter\":"); number(after->PrivateUsage);
    text(",\"stagePageFaults\":"); number(after->PageFaultCount - before->PageFaultCount);
}

#endif
