#include "turn_probes.h"
#include <winhttp.h>

enum { REPLY_CAPACITY = 16384, OLLAMA_PORT = 11434 };

/* Another program on this PC shares this model at num_ctx 8192, as Oliver's brain does. Ollama
   reloads the model (12-16 s) when a request's context differs, and an omitted num_ctx means 4096.
   No keep_alive, for the same reason. The question asks for a short spoken-style answer. */
static const char request_body[] =
    "{\"model\":\"qwen3.5:9b-q4_K_M\",\"stream\":false,\"think\":false,"
    "\"options\":{\"num_ctx\":8192},"
    "\"messages\":[{\"role\":\"user\",\"content\":"
    "\"In one short sentence, what is Notepad for?\"}]}";

/* WinHTTP loads only when this stage runs, so the other stages do not carry it. */
static struct {
    __typeof__(&WinHttpOpen) open;
    __typeof__(&WinHttpSetTimeouts) set_timeouts;
    __typeof__(&WinHttpConnect) connect;
    __typeof__(&WinHttpOpenRequest) open_request;
    __typeof__(&WinHttpSendRequest) send;
    __typeof__(&WinHttpReceiveResponse) receive;
    __typeof__(&WinHttpQueryHeaders) query;
    __typeof__(&WinHttpReadData) read;
    __typeof__(&WinHttpCloseHandle) close;
} http;

static HINTERNET session, connection, request;
static DWORD status, failure, received;
static ULONGLONG setup_us, answer_us, total_us;
static PROCESS_MEMORY_COUNTERS_EX before, after;
static char reply[REPLY_CAPACITY];

static bool bind(HMODULE library) {
#define BIND(field, name) (http.field = (__typeof__(http.field))(void *)GetProcAddress(library, name))
    return BIND(open, "WinHttpOpen") && BIND(set_timeouts, "WinHttpSetTimeouts") &&
           BIND(connect, "WinHttpConnect") && BIND(open_request, "WinHttpOpenRequest") &&
           BIND(send, "WinHttpSendRequest") && BIND(receive, "WinHttpReceiveResponse") &&
           BIND(query, "WinHttpQueryHeaders") && BIND(read, "WinHttpReadData") &&
           BIND(close, "WinHttpCloseHandle");
#undef BIND
}

static int fail(int stage, ProbeText text, ProbeNumber number) {
    failure = GetLastError();
    text("Brain request error: "); number(failure);
    text(" status: "); number(status); text("\n");
    return stage;
}

/* The raw reply goes to its own file, so a truncated or error body cannot spoil the receipt. */
static bool save_reply(const wchar_t *directory) {
    wchar_t path[600];
    if (lstrlenW(directory) + lstrlenW(L"\\brain-reply.json") >= (int)ARRAYSIZE(path)) return false;
    lstrcpyW(path, directory);
    lstrcatW(path, L"\\brain-reply.json");
    HANDLE file = CreateFileW(path, GENERIC_WRITE, 0, NULL, CREATE_ALWAYS, FILE_ATTRIBUTE_NORMAL, NULL);
    if (file == INVALID_HANDLE_VALUE) return false;
    DWORD written = 0;
    BOOL saved = WriteFile(file, reply, received, &written, NULL) && written == received;
    CloseHandle(file);
    return saved;
}

int brain_post_stage(const wchar_t *directory, ProbeText text, ProbeNumber number) {
    LARGE_INTEGER start, ready, answered, done;
    if (!stage_snapshot(&before)) return 50;
    QueryPerformanceCounter(&start);
    HMODULE library = LoadLibraryExW(L"winhttp.dll", NULL, LOAD_LIBRARY_SEARCH_SYSTEM32);
    if (!library || !bind(library)) return fail(51, text, number);
    session = http.open(L"DaisyOliverProbe/0.3", WINHTTP_ACCESS_TYPE_NO_PROXY,
                        WINHTTP_NO_PROXY_NAME, WINHTTP_NO_PROXY_BYPASS, 0);
    if (!session || !http.set_timeouts(session, 2000, 2000, 10000, 120000)) return fail(52, text, number);
    connection = http.connect(session, L"127.0.0.1", OLLAMA_PORT, 0);
    if (connection) request = http.open_request(connection, L"POST", L"/api/chat", NULL,
                                                WINHTTP_NO_REFERER, WINHTTP_DEFAULT_ACCEPT_TYPES, 0);
    if (!request) return fail(52, text, number);
    QueryPerformanceCounter(&ready);
    const DWORD length = sizeof(request_body) - 1;
    if (!http.send(request, L"Content-Type: application/json\r\n", (DWORD)-1L,
                   (void *)request_body, length, length, 0) ||
        !http.receive(request, NULL)) return fail(53, text, number);
    QueryPerformanceCounter(&answered);
    DWORD size = sizeof(status);
    if (!http.query(request, WINHTTP_QUERY_STATUS_CODE | WINHTTP_QUERY_FLAG_NUMBER,
                    WINHTTP_HEADER_NAME_BY_INDEX, &status, &size, WINHTTP_NO_HEADER_INDEX))
        return fail(54, text, number);
    for (DWORD read = 1; read; received += read) {
        if (received == sizeof(reply) || !http.read(request, reply + received, sizeof(reply) - received, &read))
            return fail(55, text, number);
    }
    QueryPerformanceCounter(&done);
    if (!stage_snapshot(&after)) return 50;
    setup_us = stage_microseconds(start, ready);
    answer_us = stage_microseconds(ready, answered);
    total_us = stage_microseconds(start, done);
    if (!save_reply(directory)) return fail(56, text, number);
    return status == 200 ? 0 : fail(57, text, number);
}

void brain_post_receipt(ProbeText text, ProbeNumber number) {
    text(",\"brain\":{\"status\":"); number(status);
    text(",\"replyBytes\":"); number(received);
    text(",\"setupUs\":"); number(setup_us);
    text(",\"answerUs\":"); number(answer_us);
    text(",\"totalUs\":"); number(total_us);
    stage_memory_receipt(&before, &after, text, number);
    text("}");
}

/* The library stays loaded until the process exits; WinHTTP may still own pool threads. */
void brain_post_close(void) {
    if (request) http.close(request);
    if (connection) http.close(connection);
    if (session) http.close(session);
    request = connection = session = NULL;
}
