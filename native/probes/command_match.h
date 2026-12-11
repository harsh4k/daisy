#ifndef OLIVER_COMMAND_MATCH_H
#define OLIVER_COMMAND_MATCH_H

#include <stdbool.h>
#include "wake_fingerprint.h"

bool command_matches(const WakeFingerprint *sample, const WakeFingerprint *positive, unsigned positives,
                     const WakeFingerprint *negative, unsigned negatives);

#endif
