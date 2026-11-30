"""Loopback-only speech service for Oliver's authenticated coordinator."""

import hmac
import io
import json
import os
import re
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path
from threading import Lock

import av
import numpy as np
from faster_whisper import WhisperModel

SAMPLE_RATE = 16_000
MAX_SAMPLES = 12 * SAMPLE_RATE
MAX_AUDIO_BYTES = 512 * 1024
FORMATS = {"audio/mp4": "mov", "audio/webm": "matroska", "audio/wav": "wav"}


def decode_audio(audio: bytes, container_format: str) -> np.ndarray:
    samples = []
    size = 0
    resampler = av.AudioResampler(format="s16", layout="mono", rate=SAMPLE_RATE)
    with av.open(io.BytesIO(audio), format=container_format, options={"protocol_whitelist": "pipe"}) as container:
        if len(container.streams.audio) != 1:
            raise ValueError("Expected one audio stream")
        for frame in container.decode(audio=0):
            for converted in resampler.resample(frame):
                size += converted.samples
                if size > MAX_SAMPLES:
                    raise ValueError("Audio is too long")
                samples.append(converted.to_ndarray().ravel())
    for converted in resampler.resample(None):
        size += converted.samples
        if size > MAX_SAMPLES:
            raise ValueError("Audio is too long")
        samples.append(converted.to_ndarray().ravel())
    if size < SAMPLE_RATE // 5:
        raise ValueError("Audio is too short")
    return np.concatenate(samples).astype(np.float32) / 32768


def make_handler(model: WhisperModel, authorization: bytes):
    slot = Lock()

    class SpeechHandler(BaseHTTPRequestHandler):
        def setup(self):
            self.request.settimeout(6)
            super().setup()

        def do_POST(self):
            received = self.headers.get("Authorization", "").encode("utf-8")
            if self.path != "/transcribe" or not hmac.compare_digest(received, authorization):
                return self.reply(401)
            media = FORMATS.get(self.headers.get("Content-Type"))
            if media is None:
                return self.reply(415)
            length = self.headers.get("Content-Length", "")
            if re.fullmatch(r"[0-9]{1,6}", length) is None or not 0 < int(length) <= MAX_AUDIO_BYTES:
                return self.reply(413)
            if not slot.acquire(blocking=False):
                return self.reply(429)
            try:
                audio = self.rfile.read(int(length))
                if len(audio) != int(length):
                    return self.reply(422)
                samples = decode_audio(audio, media)
                segments, _ = model.transcribe(
                    samples, language="en", beam_size=1, vad_filter=True,
                    condition_on_previous_text=False, max_new_tokens=100, hotwords="Notepad",
                )
                text = " ".join(" ".join(segment.text for segment in segments).split())
                return self.reply(200, {"text": text}) if 0 < len(text) <= 400 else self.reply(422)
            except (ValueError, av.FFmpegError):
                return self.reply(422)
            except OSError:
                self.close_connection = True
            except RuntimeError:
                return self.reply(503)
            finally:
                slot.release()

        def reply(self, status, response=None):
            body = json.dumps(response or {}).encode("utf-8")
            self.close_connection = True
            self.send_response(status)
            self.send_header("Content-Type", "application/json")
            self.send_header("Content-Length", str(len(body)))
            self.send_header("Cache-Control", "no-store")
            self.end_headers()
            self.wfile.write(body)

        def log_message(self, *_):
            return

    return SpeechHandler


def main():
    secret = os.environ.get("OLIVER_SPEECH_SECRET", "")
    if re.fullmatch(r"[0-9a-fA-F]{64}", secret) is None:
        raise SystemExit("Set OLIVER_SPEECH_SECRET to a random 64-character hex string.")
    model_dir = Path(os.environ.get("OLIVER_SPEECH_MODEL", ""))
    if not (model_dir / "tokenizer.json").is_file() or not (model_dir / "model.bin").is_file():
        raise SystemExit("Set OLIVER_SPEECH_MODEL to the downloaded local Whisper model directory.")
    port = int(os.environ.get("OLIVER_SPEECH_PORT", "17882"))
    if not 0 < port <= 65535:
        raise SystemExit("Set OLIVER_SPEECH_PORT to a valid nonzero port.")
    model = WhisperModel(str(model_dir.resolve()), device="cpu", compute_type="int8", cpu_threads=2, local_files_only=True)
    authorization = f"Bearer {secret}".encode("ascii")
    with ThreadingHTTPServer(("127.0.0.1", port), make_handler(model, authorization)) as server:
        print(f"Oliver speech listening on 127.0.0.1:{port}", flush=True)
        server.serve_forever()


if __name__ == "__main__":
    main()
