#ifndef OLIVER_WAKE_FINGERPRINT_H
#define OLIVER_WAKE_FINGERPRINT_H

#include <stdint.h>

enum { WAKE_RATE = 16000, WAKE_HOP = 160, WAKE_WINDOW = 320, WAKE_BANDS = 23, WAKE_MAX_FRAMES = 124 };

typedef struct {
    unsigned count;
    int8_t frame[WAKE_MAX_FRAMES][WAKE_BANDS];
} WakeFingerprint;

unsigned wake_fingerprint(const int16_t *samples, unsigned length, WakeFingerprint *result);
unsigned command_fingerprint(const int16_t *samples, unsigned length, WakeFingerprint *result);
unsigned wake_distance(const WakeFingerprint *sample, const WakeFingerprint *example);

#endif
