"""Exercise TLS and host-confirmed pairing on a disposable database."""

import argparse
from concurrent.futures import ThreadPoolExecutor
import contextlib
import http.client
import json
import os
from pathlib import Path
import re
import secrets
import shutil
import socket
import ssl
import subprocess
import tempfile
import time
import uuid


ROOT = Path(__file__).resolve().parents[2]
SUFFIX = ".exe" if os.name == "nt" else ""
COORDINATOR = Path(os.environ.get("OLIVER_FIXTURE_COORDINATOR", ROOT / "target/debug" / f"oliver-coordinator{SUFFIX}"))
WORKER = ROOT / "target/debug" / f"oliver-windows-worker{SUFFIX}"
HIDDEN = subprocess.CREATE_NO_WINDOW if os.name == "nt" else 0


def openssl(*args):
    binary = os.environ.get("OLIVER_FIXTURE_OPENSSL") or shutil.which("openssl")
    if not binary:
        raise SystemExit("Set OLIVER_FIXTURE_OPENSSL to an OpenSSL executable.")
    subprocess.run([binary, *args], check=True, capture_output=True, timeout=25)


def certificates(folder):
    ca, ca_key = folder / "ca.pem", folder / "ca.key"
    cert, key = folder / "host.pem", folder / "host.key"
    csr, extensions = folder / "host.csr", folder / "host.ext"
    openssl(
        "req", "-x509", "-newkey", "rsa:2048", "-nodes", "-days", "1",
        "-subj", "/CN=Oliver test CA", "-keyout", str(ca_key), "-out", str(ca),
        "-addext", "basicConstraints=critical,CA:TRUE",
        "-addext", "keyUsage=critical,keyCertSign,cRLSign",
    )
    openssl("req", "-new", "-newkey", "rsa:2048", "-nodes", "-subj", "/CN=localhost",
            "-keyout", str(key), "-out", str(csr))
    extensions.write_text(
        "basicConstraints=critical,CA:FALSE\n"
        "keyUsage=critical,digitalSignature,keyEncipherment\n"
        "extendedKeyUsage=serverAuth\n"
        "subjectAltName=DNS:localhost,IP:127.0.0.1\n",
        encoding="ascii",
    )
    openssl(
        "x509", "-req", "-in", str(csr), "-CA", str(ca), "-CAkey", str(ca_key),
        "-CAcreateserial", "-out", str(cert), "-days", "1", "-extfile", str(extensions),
    )
    return ca, cert, key


def admin(env, *args, expected=0):
    result = subprocess.run([COORDINATOR, *args], env=env, capture_output=True,
                            timeout=10, text=True, creationflags=HIDDEN)
    if result.returncode != expected:
        raise AssertionError(f"Admin command {args[0]} returned {result.returncode}.")
    return result.stdout


@contextlib.contextmanager
def child(exe, env, output):
    with output.open("wb") as log, subprocess.Popen(
        [exe], env=env, stdout=log, stderr=subprocess.STDOUT, creationflags=HIDDEN
    ) as process:
        try:
            yield process
        finally:
            if process.poll() is None:
                process.terminate()
            process.wait(timeout=8)


def wait_listeners(process, output):
    deadline = time.monotonic() + 8
    while time.monotonic() < deadline:
        if process.poll() is not None:
            raise AssertionError("Coordinator exited before TLS listeners were ready.")
        match = re.search(
            r"Oliver listening on 127\.0\.0\.1:(\d+)\s+Oliver worker listening on 127\.0\.0\.1:(\d+)",
            output.read_text(encoding="utf-8", errors="replace"),
        )
        if match:
            return tuple(map(int, match.groups()))
        time.sleep(0.05)
    raise AssertionError("Coordinator never announced its TLS listeners.")


def api(port, context, path, *, payload=None, token=None, expected=200):
    headers = {"Content-Type": "application/json"}
    if token:
        headers["Authorization"] = f"Bearer {token}"
    connection = http.client.HTTPSConnection("127.0.0.1", port, timeout=5, context=context)
    try:
        connection.request("GET" if payload is None else "POST", path,
                           body=None if payload is None else json.dumps(payload), headers=headers)
        response = connection.getresponse()
        body = response.read()
        assert response.status == expected, f"{path} returned {response.status}, wanted {expected}"
        return json.loads(body)
    finally:
        connection.close()


def require_rejected_certificate(port, context, hostname):
    with socket.create_connection(("127.0.0.1", port), timeout=5) as stream:
        try:
            with context.wrap_socket(stream, server_hostname=hostname):
                raise AssertionError(f"Untrusted TLS identity for {hostname} was accepted.")
        except ssl.SSLCertVerificationError:
            pass


def pair(env, port, context, owner, role):
    claim_path = "/v1/pairing/claim"
    complete_path = "/v1/pairing/complete"
    invitation = json.loads(admin(env, "issue-pairing", owner, role))
    request = {**invitation, "claim_secret": secrets.token_hex(32)}
    admin(env, "approve-pairing", owner, invitation["invitation_id"], "000000000000", expected=1)
    api(port, context, complete_path, payload=request, expected=404)
    wrong_role = "windows_executor" if role == "owner_client" else "owner_client"
    api(port, context, claim_path, payload={**request, "role": wrong_role}, expected=404)
    claimed = api(port, context, claim_path, payload=request)
    assert api(port, context, claim_path, payload=request) == claimed
    other_claim = {**request, "claim_secret": secrets.token_hex(32)}
    api(port, context, claim_path, payload=other_claim, expected=404)
    api(port, context, complete_path, payload=request, expected=202)
    code = claimed["confirmation_code"]
    wrong_code = ("1" if code[0] == "0" else "0") + code[1:]
    admin(env, "approve-pairing", owner, invitation["invitation_id"], wrong_code, expected=1)
    admin(env, "approve-pairing", owner, invitation["invitation_id"], code)

    def complete():
        return api(port, context, complete_path, payload=request)

    with ThreadPoolExecutor(max_workers=2) as pool:
        first = pool.submit(complete)
        second = complete()
        assert first.result() == second
    assert second["state"] == "paired"
    api(port, context, complete_path, payload=other_claim, expected=404)
    return request, second["device_id"], second["credential"]


def verify_notepad(env, folder, port, grpc_port, context, ca, worker_token, worker_id, client):
    task = api(port, context, "/v1/tasks", token=client, payload={
        "request_id": str(uuid.uuid4()), "executor_id": worker_id, "kind": "open_notepad",
    }, expected=201)
    worker_env = {
        **env,
        "OLIVER_WORKER_TOKEN": worker_token,
        "OLIVER_WORKER_URL": f"https://127.0.0.1:{grpc_port}",
        "OLIVER_WORKER_CA_FILE": str(ca),
        "OLIVER_WORKER_DATA_DIR": str(folder / "worker-state"),
    }
    with child(WORKER, worker_env, folder / "worker.log") as worker:
        deadline = time.monotonic() + 22
        while time.monotonic() < deadline:
            status = api(port, context, f"/v1/tasks/{task['task_id']}", token=client)
            if status["state"] == "succeeded":
                assert status["result"] in ("opened", "already_open")
                print(f"PASS: paired client and TLS worker verified Notepad ({status['result']}).")
                return
            if worker.poll() is not None or status["state"] in ("outcome_unknown", "needs_input"):
                raise AssertionError(f"TLS worker could not verify Notepad ({status['state']}).")
            time.sleep(0.2)
    raise AssertionError("TLS worker did not finish the Notepad request.")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--verify-notepad", action="store_true",
                        help="also run the actual Windows worker, which may open Notepad")
    args = parser.parse_args()
    if args.verify_notepad and os.name != "nt":
        parser.error("--verify-notepad requires an interactive Windows session")
    database = os.environ.get("OLIVER_TEST_DATABASE_URL")
    if not database:
        parser.error("set OLIVER_TEST_DATABASE_URL to a disposable PostgreSQL database")
    with tempfile.TemporaryDirectory(prefix="oliver-tls-") as temp:
        folder = Path(temp)
        ca, cert, key = certificates(folder)
        env = {
            **os.environ, "OLIVER_DATABASE_URL": database,
            "OLIVER_BIND_IP": "127.0.0.1", "OLIVER_HTTPS_PORT": "0",
            "OLIVER_WORKER_TLS_PORT": "0", "OLIVER_TLS_CERT_FILE": str(cert),
            "OLIVER_TLS_KEY_FILE": str(key),
        }
        env.pop("OLIVER_LOCAL_PORT", None)
        env.pop("OLIVER_LOCAL_WORKER_PORT", None)
        admin(env, "migrate")
        result = subprocess.run([COORDINATOR], env={**env, "OLIVER_BIND_IP": "0.0.0.0"},
                                capture_output=True, timeout=5, creationflags=HIDDEN)
        assert result.returncode != 0 and b"tailnet address" in result.stderr
        context = ssl.create_default_context(cafile=str(ca))
        log = folder / "coordinator.log"
        with child(COORDINATOR, env, log) as coordinator:
            port, grpc_port = wait_listeners(coordinator, log)
            for listener in (port, grpc_port):
                require_rejected_certificate(listener, context, "wrong.invalid")
                require_rejected_certificate(listener, ssl.create_default_context(), "localhost")
            owner = str(uuid.uuid4())
            request, device_id, client = pair(env, port, context, owner, "owner_client")
            _, worker_id, worker = pair(env, port, context, owner, "windows_executor")
            api(port, context, "/v1/snapshot", token=worker, expected=401)
            assert api(port, context, "/v1/snapshot", token=client) == {"cursor": 0, "tasks": []}
            # The deployed protocol must not accept an action it cannot assign to a phone.
            for kind in ("set_phone_alarm", "place_phone_call"):
                api(port, context, "/v1/tasks", token=client, expected=422, payload={
                    "request_id": str(uuid.uuid4()), "executor_id": worker_id, "kind": kind,
                })
            assert api(port, context, "/v1/snapshot", token=client) == {"cursor": 0, "tasks": []}
            if args.verify_notepad:
                verify_notepad(env, folder, port, grpc_port, context, ca, worker, worker_id, client)
            admin(env, "revoke-device", owner, device_id)
            api(port, context, "/v1/snapshot", token=client, expected=401)
            api(port, context, "/v1/pairing/complete", payload=request, expected=404)
    print("PASS: verified TLS, role isolation, host approval, safe retry, revocation, and rejection of unsupported phone actions.")


if __name__ == "__main__":
    main()
