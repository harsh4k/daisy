#ifndef OLIVER_COMMAND_STREAM_H
#define OLIVER_COMMAND_STREAM_H

#include <stdbool.h>
#include <stddef.h>
#include "wake_fingerprint.h"

enum { COMMAND_FRAME = WAKE_RATE / 100, COMMAND_PREROLL = 12, COMMAND_MAX_SAMPLES = WAKE_RATE * 4,
       COMMAND_FLOOR_BLOCKS = 8 };

typedef struct {
    unsigned used, length, leading, next, voiced, quiet, loudest, noise;
    unsigned previous, low, block, slot, blocks, lows[COMMAND_FLOOR_BLOCKS];
    bool discarding;
    int16_t frame[COMMAND_FRAME], history[COMMAND_PREROLL][COMMAND_FRAME], clip[COMMAND_MAX_SAMPLES];
} CommandStream;

typedef void (*CommandCandidate)(const int16_t *, unsigned, void *);

size_t command_stream_size(void);
void command_stream_reset(CommandStream *stream);
void command_stream_push(CommandStream *stream, const int16_t *samples, unsigned count,
                         CommandCandidate candidate, void *context);

#endif
