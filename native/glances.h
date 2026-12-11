#ifndef DAISY_GLANCES_H
#define DAISY_GLANCES_H

typedef struct { unsigned year, month; } Month;

Month month_offset(Month month, int delta);
unsigned month_days(Month month);
unsigned month_first_column(Month month, unsigned first_weekday);
unsigned locale_first_weekday(void);

enum { GLANCE_UNAVAILABLE = 255 };
typedef struct {
    BYTE cpu, memory, drive;
    BOOL cpu_warming;
} SystemGlance;

typedef struct {
    ULONGLONG last_idle, last_kernel, last_user;
    ULONGLONG last_sample, last_drive;
    BOOL has_cpu_baseline;
} SystemSampler;

void sample_system(SystemSampler *sampler, SystemGlance *view, ULONGLONG now);

#endif
