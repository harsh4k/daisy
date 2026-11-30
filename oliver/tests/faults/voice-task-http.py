"""Exercise voice task retries, readout status, and redirect handling."""

import base64
import json
import os
import secrets
import subprocess
import threading
import uuid
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path


SCRIPT = r"""
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Speech
Add-Type -AssemblyName System.Net.Http
Add-Type -AssemblyName System.Web.Extensions
$sources = (Get-ChildItem -LiteralPath 'apps/windows-voice' -Filter '*.cs').FullName
Add-Type -Path $sources -ReferencedAssemblies 'System.Speech', 'System.Net.Http', 'System.Web.Extensions'
$tasks = [Oliver.Voice.VoiceTasks]::new($env:OLIVER_TEST_VOICE_ORIGIN, $env:OLIVER_TEST_VOICE_CLIENT, '')
$stopping = [System.Threading.CancellationToken]::None
try {
    $tasks.Connect($stopping)
    $unconfirmed = $tasks.Handle('Open Notepad', [Func[string, bool]]{
        param($review)
        if ($review -notlike 'Send Open Notepad*') { throw 'Expected new task review.' }
        return $true
    }, $stopping)
    if ($null -ne $unconfirmed) { throw 'An unconfirmed submission produced a result readout.' }
    $replayed = $tasks.Handle('Open Notepad', [Func[string, bool]]{
        param($review)
        if ($review -notlike 'Retry the previous Open Notepad request*') { throw 'Expected retry review.' }
        return $true
    }, $stopping)
    if ($replayed -ne 'Notepad was already open.') { throw 'The replay gave the wrong readout.' }
    $opened = $tasks.Handle('Open Notepad', [Func[string, bool]]{ $true }, $stopping)
    if ($opened -ne 'Notepad is open.') { throw 'The verified worker result gave the wrong readout.' }
    $unknown = $tasks.Handle('Open Notepad', [Func[string, bool]]{ $true }, $stopping)
    if ($unknown -ne 'Windows could not verify the outcome.') {
        throw 'An unknown worker result gave the wrong readout.'
    }
    try {
        $tasks.Connect($stopping)
        throw 'A redirect was accepted.'
    } catch {
        if ($_.Exception.InnerException.Message -notlike '*HTTP 307*') { throw }
    }
} finally { $tasks.Dispose() }
"""


def main():
    executor = str(uuid.uuid4())
    repeated_task, opened_task, unknown_task = (str(uuid.uuid4()) for _ in range(3))
    credential = f"{uuid.uuid4()}.{uuid.uuid4()}.{secrets.token_hex(32)}"
    submissions = []
    paths = []
    expected_body = {"executor_id": executor, "kind": "open_notepad"}

    class Host(BaseHTTPRequestHandler):
        def reply(self, status, payload):
            body = json.dumps(payload).encode()
            self.send_response(status)
            self.send_header("Content-Type", "application/json")
            self.send_header("Content-Length", str(len(body)))
            self.end_headers()
            self.wfile.write(body)

        def do_GET(self):
            paths.append(self.path)
            if self.headers.get("Authorization") != f"Bearer {credential}":
                self.reply(403, {})
            elif self.path == f"/v1/tasks/{opened_task}":
                self.reply(200, {"task_id": opened_task, "state": "succeeded", "result": "opened"})
            elif self.path != "/v1/executors":
                self.reply(404, {})
            elif len(submissions) == 4:
                self.send_response(307)
                self.send_header("Location", "/redirect-target")
                self.end_headers()
            else:
                self.reply(200, [executor])

        def do_POST(self):
            paths.append(self.path)
            if self.headers.get("Authorization") != f"Bearer {credential}" or self.path != "/v1/tasks":
                self.reply(403, {})
                return
            body = json.loads(self.rfile.read(int(self.headers["Content-Length"])))
            submissions.append(body)
            if len(submissions) == 1:
                self.send_response(201)
                self.send_header("Content-Type", "application/json")
                self.send_header("Content-Length", "80")
                self.end_headers()
                self.wfile.write(b"{")
                self.close_connection = True
            else:
                status, result = {
                    2: (200, {"task_id": repeated_task, "state": "succeeded", "result": "already_open"}),
                    3: (201, {"task_id": opened_task, "state": "waiting_for_device"}),
                    4: (201, {"task_id": unknown_task, "state": "outcome_unknown"}),
                }[len(submissions)]
                self.reply(status, result)

        def log_message(self, *_):
            pass

    with ThreadingHTTPServer(("127.0.0.1", 0), Host) as host:
        thread = threading.Thread(target=host.serve_forever, daemon=True)
        thread.start()
        try:
            env = {
                **os.environ,
                "OLIVER_TEST_VOICE_ORIGIN": f"http://127.0.0.1:{host.server_port}",
                "OLIVER_TEST_VOICE_CLIENT": credential,
            }
            command = base64.b64encode(SCRIPT.encode("utf-16-le")).decode("ascii")
            subprocess.run(
                ["powershell.exe", "-NoProfile", "-EncodedCommand", command],
                cwd=Path(__file__).resolve().parents[2], env=env, timeout=25, check=True,
            )
        finally:
            host.shutdown()
            thread.join()

    if paths != [
        "/v1/executors", "/v1/tasks", "/v1/tasks", "/v1/tasks",
        f"/v1/tasks/{opened_task}", "/v1/tasks", "/v1/executors",
    ]:
        raise AssertionError(f"Unexpected voice client request sequence: {paths}")
    if submissions[0] != submissions[1]:
        raise AssertionError("The voice retry changed the request.")
    for submission in submissions:
        request_id = submission.pop("request_id")
        if str(uuid.UUID(request_id)) != request_id or submission != expected_body:
            raise AssertionError("The request contained fields outside the task contract.")
    print("PASS: voice retried the same request, reported verified or unknown status, and refused a redirect.")


if __name__ == "__main__":
    main()
