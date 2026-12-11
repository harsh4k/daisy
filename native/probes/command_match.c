#include "command_match.h"
#include <limits.h>

static unsigned nearest(const WakeFingerprint *sample, const WakeFingerprint *examples, unsigned count) {
    unsigned best = UINT_MAX;
    for (unsigned i = 0; i < count; ++i) {
        unsigned score = wake_distance(sample, &examples[i]);
        if (score < best) best = score;
    }
    return best;
}

bool command_matches(const WakeFingerprint *sample, const WakeFingerprint *positive, unsigned positives,
                     const WakeFingerprint *negative, unsigned negatives) {
    enum { SCORE_CEILING = 270, SEPARATION = 10 };
    if (!sample->count || !positives || !negatives) return false;
    unsigned target = nearest(sample, positive, positives);
    return target <= SCORE_CEILING && target + SEPARATION < nearest(sample, negative, negatives);
}
