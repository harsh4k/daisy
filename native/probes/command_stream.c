#include "command_stream.h"

/* Besides its average over quiet frames, the noise floor follows the quietest 20 ms of the last
   1.6 s (eight 200 ms blocks), so steady sound such as music, a video or a fan lifts it and the
   words spoken over it still stand out. FLOOR_RISE and FLOOR_FALL are quarters of that quietest
   level; LOUD_FLOOR (level 64) lies well above a quiet room's floor. */
enum { FLOOR_BLOCK = 20, FLOOR_RISE = 7, FLOOR_FALL = 12, FLOOR_STEADY = 3, LOUD_FLOOR = 64 * 256 };

size_t command_stream_size(void) { return sizeof(CommandStream); }

static void restart(CommandStream *stream) {
    stream->length = stream->leading = stream->next = 0;
    stream->voiced = stream->quiet = stream->loudest = 0;
    stream->discarding = false;
}

void command_stream_reset(CommandStream *stream) {
    restart(stream);
    stream->used = stream->noise = stream->previous = 0;
    stream->low = stream->block = stream->slot = stream->blocks = 0;
}

static void discard(CommandStream *stream) {
    stream->length = stream->voiced = stream->quiet = stream->loudest = 0;
    stream->discarding = true;
}

static unsigned frame_level(const int16_t *frame) {
    int mean = 0;
    for (unsigned i = 0; i < COMMAND_FRAME; ++i) mean += frame[i];
    mean /= COMMAND_FRAME;
    unsigned total = 0;
    for (unsigned i = 0; i < COMMAND_FRAME; ++i) {
        int sample = frame[i] - mean;
        total += (unsigned)(sample < 0 ? -sample : sample);
    }
    return total / COMMAND_FRAME;
}

/* Moves the floor toward the room as it sounds now; returns true when it has just risen by more
   than a quarter. A quiet floor rises only to at least double, and only when the quietest moments
   of the eight blocks lie within FLOOR_STEADY of each other, as under music or a fan; in speech
   they differ several times over. A loud floor follows steady sound and holds while a word passes.
   A loud floor that falls, because the sound stopped, starts a wait for quiet. */
static bool follow_room(CommandStream *stream, unsigned level) {
    unsigned held = level > stream->previous ? level : stream->previous;
    stream->previous = level;
    if (!stream->block || held < stream->low) stream->low = held;
    if (++stream->block == FLOOR_BLOCK) {
        stream->lows[stream->slot] = stream->low;
        stream->slot = (stream->slot + 1) % COMMAND_FLOOR_BLOCKS;
        if (stream->blocks < COMMAND_FLOOR_BLOCKS) ++stream->blocks;
        stream->block = 0;
    }
    unsigned lowest = stream->low, highest = 0;
    for (unsigned i = 0; i < stream->blocks; ++i) {
        if (stream->lows[i] < lowest) lowest = stream->lows[i];
        if (stream->lows[i] > highest) highest = stream->lows[i];
    }
    unsigned fall = lowest * 64 * FLOOR_FALL, rise = lowest * 64 * FLOOR_RISE;
    bool loud = stream->noise >= LOUD_FLOOR;
    if (stream->noise > fall) {
        if (loud && !stream->length && !stream->discarding) {
            stream->discarding = true;
            stream->quiet = 0;
        }
        stream->noise = fall;
        loud = stream->noise >= LOUD_FLOOR;
    }
    if (stream->blocks < COMMAND_FLOOR_BLOCKS || stream->noise >= rise) return false;
    bool steady = highest <= lowest * FLOOR_STEADY;
    bool lift = loud ? steady || stream->noise >= rise / 2 : steady && stream->noise <= rise / 2;
    if (!lift) return false;
    bool sudden = rise / 5 > stream->noise / 4;
    stream->noise = rise;
    return sudden;
}

static void copy_frame(int16_t *destination, const int16_t *source) {
    for (unsigned i = 0; i < COMMAND_FRAME; ++i) destination[i] = source[i];
}

static void finish(CommandStream *stream, CommandCandidate candidate, void *context) {
    if (stream->voiced >= 9) {
        unsigned retained = stream->quiet > 8 ? (stream->quiet - 8) * COMMAND_FRAME : 0;
        unsigned length = stream->length - retained;
        if (stream->loudest < 192) {
            unsigned gain = 512 / stream->loudest;
            if (gain > 16) gain = 16;
            for (unsigned i = 0; i < length; ++i) {
                int value = stream->clip[i] * (int)gain;
                stream->clip[i] = (int16_t)(value < -27000 ? -27000 : value > 27000 ? 27000 : value);
            }
        }
        candidate(stream->clip, length, context);
    }
    stream->length = stream->voiced = stream->quiet = stream->loudest = 0;
}

static void process_frame(CommandStream *stream, CommandCandidate candidate, void *context) {
    unsigned level = frame_level(stream->frame);
    if (follow_room(stream, level) && stream->length) discard(stream);
    bool speaking = level >= 14 + stream->noise / 192;
    if (stream->discarding) {
        stream->quiet = speaking ? 0 : stream->quiet + 1;
        if (stream->quiet >= 52) restart(stream);
        return;
    }
    if (!stream->length && !speaking) {
        stream->noise = (31 * stream->noise + 256 * level) / 32;
        copy_frame(stream->history[stream->next], stream->frame);
        stream->next = (stream->next + 1) % COMMAND_PREROLL;
        if (stream->leading < COMMAND_PREROLL) ++stream->leading;
        return;
    }
    if (!stream->length) {
        unsigned oldest = (stream->next + COMMAND_PREROLL - stream->leading) % COMMAND_PREROLL;
        for (unsigned i = 0; i < stream->leading; ++i) {
            copy_frame(stream->clip + stream->length, stream->history[(oldest + i) % COMMAND_PREROLL]);
            stream->length += COMMAND_FRAME;
        }
        stream->leading = 0;
    }
    if (stream->length == COMMAND_MAX_SAMPLES) {
        discard(stream);
        return;
    }
    copy_frame(stream->clip + stream->length, stream->frame);
    stream->length += COMMAND_FRAME;
    if (speaking) {
        ++stream->voiced;
        if (level > stream->loudest) stream->loudest = level;
        stream->quiet = 0;
    } else {
        ++stream->quiet;
        unsigned span = stream->length / COMMAND_FRAME - stream->quiet;
        if (stream->quiet >= (span >= 120 ? 34u : 52u)) finish(stream, candidate, context);
    }
}

void command_stream_push(CommandStream *stream, const int16_t *samples, unsigned count,
                         CommandCandidate candidate, void *context) {
    for (unsigned i = 0; i < count; ++i) {
        stream->frame[stream->used++] = samples ? samples[i] : 0;
        if (stream->used != COMMAND_FRAME) continue;
        stream->used = 0;
        process_frame(stream, candidate, context);
    }
}
