"""Exercise phone transcription through the paired HTTPS host and real speech worker."""

import argparse
from contextlib import closing
import http.client
import io
import json
import os
import re
import secrets
import socket
import ssl
import subprocess
import sys
import tempfile
import time
import uuid
import wave
from pathlib import Path

from private_transport import COORDINATOR, HIDDEN, ROOT, admin, api, certificates, child, pair, wait_listeners

TYPES = {".wav": "audio/wav", ".webm": "audio/webm", ".mp4": "audio/mp4", ".m4a": "audio/mp4"}
NOTEPAD = re.compile(r"(?:please )?open notepad[.!]?", re.IGNORECASE)


def audio_request(port, context, audio, media, expected, token=None):
    headers = {"Content-Type": media}
    if token:
        headers["Authorization"] = f"Bearer {token}"
    with closing(http.client.HTTPSConnection("127.0.0.1", port, timeout=25, context=context)) as connection:
        connection.request("POST", "/v1/voice/transcribe", body=audio, headers=headers)
        response = connection.getresponse()
        result = json.loads(response.read())
        assert response.status == expected, f"Voice returned {response.status}, expected {expected}."
        assert response.getheader("Cache-Control") == "no-store"
        return result


def silence(seconds=1):
    buffer = io.BytesIO()
    with wave.open(buffer, "wb") as audio:
        audio.setparams((1, 2, 16_000, 0, "NONE", "not compressed"))
        audio.writeframes(b"\0\0" * (16_000 * seconds))
    return buffer.getvalue()


def exercise(env, folder, clips, other_speech, speech):
    ca, cert, key = certificates(folder)
    context = ssl.create_default_context(cafile=str(ca))
    env.update(OLIVER_BIND_IP="127.0.0.1", OLIVER_HTTPS_PORT="0", OLIVER_WORKER_TLS_PORT="0",
               OLIVER_TLS_CERT_FILE=str(cert), OLIVER_TLS_KEY_FILE=str(key))
    env.pop("OLIVER_LOCAL_PORT", None)
    env.pop("OLIVER_LOCAL_WORKER_PORT", None)
    admin(env, "migrate")
    log = folder / "coordinator.log"
    with child(COORDINATOR, env, log) as coordinator:
        host, _ = wait_listeners(coordinator, log)
        owner = str(uuid.uuid4())
        _, client_id, client = pair(env, host, context, owner, "owner_client")
        _, worker_id, worker = pair(env, host, context, owner, "windows_executor")
        audio_request(host, context, silence(), "audio/wav", 401)
        audio_request(host, context, silence(), "audio/wav", 401, worker)
        audio_request(host, context, b"unsupported", "text/plain", 415, client)
        audio_request(host, context, b"x" * (512 * 1024 + 1), "audio/wav", 413, client)
        audio_request(host, context, silence(), "audio/wav", 422, client)
        audio_request(host, context, silence(13), "audio/wav", 422, client)
        for clip in clips:
            started = time.monotonic()
            result = audio_request(host, context, clip.read_bytes(), TYPES[clip.suffix], 200, client)
            assert NOTEPAD.fullmatch(result["text"]), result["text"]
            print(f"PASS: {TYPES[clip.suffix]} transcribed in {time.monotonic() - started:.2f}s.")
        for clip in other_speech:
            result = audio_request(host, context, clip.read_bytes(), TYPES[clip.suffix], 200, client)
            assert not NOTEPAD.fullmatch(result["text"]), "Unrelated speech became an Open Notepad command."
        assert api(host, context, "/v1/tasks", token=client) == []
        speech.terminate()
        speech.wait(timeout=8)
        audio_request(host, context, silence(), "audio/wav", 503, client)
        task = api(host, context, "/v1/tasks", token=client, payload={
            "request_id": str(uuid.uuid4()), "executor_id": worker_id, "kind": "open_notepad",
        }, expected=201)
        assert task["state"] == "waiting_for_device"
        admin(env, "revoke-device", owner, client_id)
        audio_request(host, context, silence(), "audio/wav", 401, client)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("clips", nargs="+", type=Path, help="Short clips that say 'Please open Notepad'.")
    parser.add_argument("--other-speech", action="append", type=Path, default=[],
                        help="Speech clips that should never become an Open Notepad command.")
    args = parser.parse_args()
    if any(not clip.is_file() or clip.suffix not in TYPES for clip in [*args.clips, *args.other_speech]):
        parser.error("Supply a WAV, M4A, MP4, or WebM audio recording.")
    if not os.environ.get("OLIVER_SPEECH_MODEL") or not os.environ.get("OLIVER_TEST_DATABASE_URL"):
        parser.error("Set OLIVER_SPEECH_MODEL and OLIVER_TEST_DATABASE_URL.")
    with socket.socket() as listener:
        listener.bind(("127.0.0.1", 0))
        port = listener.getsockname()[1]
    env = {**os.environ, "OLIVER_SPEECH_PORT": str(port), "OLIVER_SPEECH_SECRET": secrets.token_hex(32)}
    env["OLIVER_DATABASE_URL"] = env["OLIVER_TEST_DATABASE_URL"]
    speech_env = {key: value for key, value in env.items() if "DATABASE_URL" not in key}
    with tempfile.TemporaryDirectory(prefix="oliver-phone-voice-") as temp:
        folder = Path(temp)
        log_path = folder / "speech.log"
        with log_path.open("wb") as log, subprocess.Popen(
            [sys.executable, ROOT / "services/speech/server.py"], env=speech_env, stdout=log,
            stderr=subprocess.STDOUT, creationflags=HIDDEN,
        ) as speech:
            try:
                deadline = time.monotonic() + 15
                while "Oliver speech listening" not in log_path.read_text(encoding="utf-8", errors="replace"):
                    if speech.poll() is not None or time.monotonic() >= deadline:
                        raise RuntimeError("Speech worker failed to start. " + log_path.read_text(encoding="utf-8", errors="replace"))
                    time.sleep(0.05)
                exercise(env, folder, args.clips, args.other_speech, speech)
            finally:
                if speech.poll() is None:
                    speech.terminate()
                speech.wait(timeout=8)
    print("PASS: voice authorization, audio limits, speech outage fallback, and task queue with the Windows worker off.")


if __name__ == "__main__":
    main()
