#include "island.h"

Month month_offset(Month month, int delta) {
    int index = (int)month.year * 12 + (int)month.month - 1 + delta;
    if (index < 1601 * 12 || index >= 10000 * 12) return month;
    return (Month){(unsigned)(index / 12), (unsigned)(index % 12 + 1)};
}

unsigned month_days(Month month) {
    const unsigned days[] = {31, 28, 31, 30, 31, 30, 31, 31, 30, 31, 30, 31};
    if (month.month < 1 || month.month > ARRAYSIZE(days)) return 0;
    bool leap = month.year % 4 == 0 && (month.year % 100 != 0 || month.year % 400 == 0);
    return days[month.month - 1] + (month.month == 2 && leap);
}

unsigned month_first_column(Month month, unsigned first_weekday) {
    SYSTEMTIME first = {.wYear = (WORD)month.year, .wMonth = (WORD)month.month, .wDay = 1};
    FILETIME date;
    if (!SystemTimeToFileTime(&first, &date) || !FileTimeToSystemTime(&date, &first)) return 0;
    return (first.wDayOfWeek + 7 - (first_weekday % 7)) % 7;
}

unsigned locale_first_weekday(void) {
    DWORD monday_based;
    if (!GetLocaleInfoEx(LOCALE_NAME_USER_DEFAULT, LOCALE_IFIRSTDAYOFWEEK | LOCALE_RETURN_NUMBER,
            (wchar_t *)&monday_based, sizeof(monday_based) / sizeof(wchar_t))) return 1;
    return (monday_based + 1) % 7;
}
