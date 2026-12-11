#include "wake_fingerprint.h"
#include <limits.h>

static unsigned mean_amplitude(const int16_t *samples, unsigned length) {
    unsigned total = 0;
    for (unsigned i = 0; i < length; i++) {
        int sample = samples[i];
        total += (unsigned)(sample < 0 ? -sample : sample);
    }
    return total / length;
}

static unsigned log_energy(uint64_t value) {
    if (!value) return 0;
    unsigned order = 0;
    uint64_t leading = value;
    while (leading > 1) { leading >>= 1; ++order; }
    unsigned fraction = order >= 3 ? (unsigned)((value >> (order - 3)) & 7)
                                  : (unsigned)((value << (3 - order)) & 7);
    return order * 8 + fraction;
}

static void spectral_frame(const int16_t *samples, int8_t *feature) {
    // Q14 values of 2*cos(2*pi*f/16000), spaced more closely at speech formants.
    static const int16_t coefficients[WAKE_BANDS] = {
        32667, 32541, 32365, 32138, 31863, 31449, 30959, 30274, 29341, 28106, 26510, 24494,
        22006, 18999, 15447, 11221, 6393, 772, -5634, -12540, -19777, -26510, -31357
    };
    int16_t window[WAKE_WINDOW];
    int last = samples[0];
    for (unsigned i = 0; i < WAKE_WINDOW; i++) {
        int sample = samples[i];
        int emphasized = sample - last * 15 / 16;
        int envelope = (int)(i < WAKE_WINDOW / 2 ? i : WAKE_WINDOW - 1 - i);
        window[i] = (int16_t)(emphasized * envelope / WAKE_WINDOW);
        last = sample;
    }
    int logs[WAKE_BANDS], total = 0;
    for (unsigned band = 0; band < WAKE_BANDS; band++) {
        int previous = 0, older = 0;
        int coefficient = coefficients[band];
        for (unsigned i = 0; i < WAKE_WINDOW; i++) {
            int value = window[i] + (int)(((int64_t)coefficient * previous) >> 14) - older;
            older = previous;
            previous = value;
        }
        int64_t cross = (((int64_t)coefficient * previous) >> 14) * older;
        int64_t power = (int64_t)previous * previous + (int64_t)older * older - cross;
        logs[band] = (int)log_energy(power > 0 ? (uint64_t)power : 0);
        total += logs[band];
    }
    int mean = total / WAKE_BANDS;
    for (unsigned i = 0; i < WAKE_BANDS; i++) {
        int smooth = logs[i] * 2 + logs[i > 0 ? i - 1 : i] + logs[i + 1 < WAKE_BANDS ? i + 1 : i];
        feature[i] = (int8_t)((smooth / 4 - mean) / 3);
    }
}

static unsigned fingerprint(const int16_t *samples, unsigned length, WakeFingerprint *result,
                            unsigned feature_hop, unsigned duration_limit) {
    result->count = 0;
    if (length < WAKE_RATE / 5 || length > duration_limit) return 0;
    unsigned peak = 0, quietest = UINT_MAX;
    for (unsigned position = 0; position + WAKE_WINDOW <= length; position += WAKE_HOP) {
        unsigned level = mean_amplitude(samples + position, WAKE_WINDOW);
        if (level > peak) peak = level;
        if (level < quietest) quietest = level;
    }
    if (peak < 96) return 0;
    // Steady sound under the word (music, a fan) fills the whole clip, so the word is where the
    // clip rises well above its quietest window, as well as above a fraction of its peak.
    unsigned voiced = peak / 14 > quietest * 5 / 2 ? peak / 14 : quietest * 5 / 2;
    unsigned first = length, last = 0;
    for (unsigned position = 0; position + WAKE_WINDOW <= length; position += WAKE_HOP) {
        if (mean_amplitude(samples + position, WAKE_WINDOW) <= voiced) continue;
        if (first == length) first = position;
        last = position;
    }
    if (first == length) return 0;
    unsigned duration = last - first;
    unsigned count = duration / feature_hop + 1;
    if (duration < 18 * WAKE_HOP || count > WAKE_MAX_FRAMES) return 0;
    for (unsigned i = 0; i < count; i++) spectral_frame(samples + first + i * feature_hop, result->frame[i]);
    return result->count = count;
}

unsigned wake_fingerprint(const int16_t *samples, unsigned length, WakeFingerprint *result) {
    return fingerprint(samples, length, result, WAKE_HOP, WAKE_RATE * 2);
}

unsigned command_fingerprint(const int16_t *samples, unsigned length, WakeFingerprint *result) {
    return fingerprint(samples, length, result, WAKE_HOP * 3, WAKE_RATE * 4);
}

static unsigned minimum(unsigned a, unsigned b) { return a < b ? a : b; }

unsigned wake_distance(const WakeFingerprint *sample, const WakeFingerprint *example) {
    enum { UNREACHABLE = UINT_MAX / 4 };
    unsigned n = sample->count, m = example->count;
    if (!n || !m || n > WAKE_MAX_FRAMES || m > WAKE_MAX_FRAMES) return UINT_MAX;
    unsigned storage[2][WAKE_MAX_FRAMES + 1], *prior = storage[0], *next = storage[1];
    prior[0] = 0;
    for (unsigned j = 1; j <= m; j++) prior[j] = UNREACHABLE;
    for (unsigned i = 1; i <= n; i++) {
        next[0] = UNREACHABLE;
        for (unsigned j = 1; j <= m; j++) {
            int drift = (int)(i * m) - (int)(j * n);
            if ((unsigned)(drift < 0 ? -drift : drift) * 4 > n * m) {
                next[j] = UNREACHABLE;
                continue;
            }
            unsigned score = 0;
            for (unsigned band = 0; band < WAKE_BANDS; band++) {
                int difference = sample->frame[i - 1][band] - example->frame[j - 1][band];
                score += (unsigned)(difference < 0 ? -difference : difference);
            }
            next[j] = minimum(prior[j - 1] + 2 * score, minimum(prior[j], next[j - 1]) + score);
        }
        unsigned *exchange = prior;
        prior = next;
        next = exchange;
    }
    return prior[m] >= UNREACHABLE ? UINT_MAX : prior[m] / (n + m);
}
