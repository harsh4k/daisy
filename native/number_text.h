#ifndef DAISY_NUMBER_TEXT_H
#define DAISY_NUMBER_TEXT_H

/* The caller supplies storage for the two digits or the given string literal. */
static inline void write_pair(wchar_t *out, unsigned value) {
    out[0] = (wchar_t)(L'0' + value / 10);
    out[1] = (wchar_t)(L'0' + value % 10);
}

static inline wchar_t *write_small_number(wchar_t *out, unsigned value) {
    if (value == 100) {
        *out++ = L'1';
        *out++ = L'0';
        *out++ = L'0';
    } else if (value >= 10) {
        write_pair(out, value);
        out += 2;
    } else *out++ = (wchar_t)(L'0' + value);
    *out = L'\0';
    return out;
}

static inline void write_percent(wchar_t *out, unsigned value) {
    out = write_small_number(out, value);
    *out++ = L'%';
    *out = L'\0';
}

static inline void write_clock(wchar_t out[6], unsigned first, unsigned second) {
    write_pair(out, first);
    out[2] = L':';
    write_pair(out + 3, second);
    out[5] = L'\0';
}

#endif
