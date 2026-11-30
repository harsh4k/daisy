"""Deterministic unit and HTTP contract tests for Oliver local speech services."""

import hmac
from http.client import HTTPConnection
import io
import os
from pathlib import Path
import secrets
import sys
from threading import Thread
import types
import unittest
import wave

import numpy as np

SPEECH_DIR = Path(__file__).resolve().parent
if str(SPEECH_DIR) not in sys.path:
    sys.path.insert(0, str(SPEECH_DIR))

import server  # noqa: E402
import verify_wake  # noqa: E402


class FakeSegment:
    def __init__(self, text: str, no_speech_prob: float = 0.05, avg_logprob: float = -0.25):
        self.text = text
        self.no_speech_prob = no_speech_prob
        self.avg_logprob = avg_logprob


class FakeWhisperModel:
    def __init__(self, reply: str = "Please open Notepad."):
        self.reply = reply

    def transcribe(self, samples, **_kwargs):
        if float(np.max(np.abs(samples))) < 1e-4:
            return [], None
        return [FakeSegment(self.reply)], None


def make_wav_bytes(duration_sec: float = 0.5, amplitude: int = 4000) -> bytes:
    buf = io.BytesIO()
    count = int(16_000 * duration_sec)
    t = np.arange(count, dtype=np.float32) / 16_000.0
    pcm = (np.sin(2.0 * np.pi * 440.0 * t) * amplitude).astype("<i2")
    with wave.open(buf, "wb") as wav_file:
        wav_file.setparams((1, 2, 16_000, count, "NONE", "not compressed"))
        wav_file.writeframes(pcm.tobytes())
    return buf.getvalue()


class SpeechPipelineTests(unittest.TestCase):
    def test_addressed_wake_and_third_person_rejection(self):
        self.assertEqual(verify_wake.match_addressed("Oliver"), "wake")
        self.assertEqual(verify_wake.match_addressed("Hey Oliver, wake up!"), "wake")
        self.assertIsNotNone(verify_wake.match_addressed("Oliver, switch to Spotify."))
        self.assertIsNotNone(verify_wake.match_addressed("Open Brave, Oliver."))
        self.assertIsNone(verify_wake.match_addressed("I told Oliver to open Calculator."))
        self.assertIsNone(verify_wake.match_addressed("Olivia wake up"))
        self.assertEqual(verify_wake.match_addressed("all over wake up", recently_listening=True), "wake")
        self.assertIsNone(verify_wake.match_addressed("all over wake up", recently_listening=False))

    def test_phantom_hallucination_filtering_preserves_confident_speech(self):
        low_conf_hallucination = [FakeSegment("Thank you for watching.", no_speech_prob=0.45, avg_logprob=-0.85)]
        self.assertEqual(verify_wake.collect_spoken(low_conf_hallucination, 300, filter_phantoms=True), "")

        very_noisy = [FakeSegment("Open Notepad", no_speech_prob=0.72, avg_logprob=-0.4)]
        self.assertEqual(verify_wake.collect_spoken(very_noisy, 300, filter_phantoms=True), "")

        confident_ok = [FakeSegment("Okay.", no_speech_prob=0.04, avg_logprob=-0.20)]
        self.assertEqual(verify_wake.collect_spoken(confident_ok, 300, filter_phantoms=True), "Okay.")

    def test_clean_transcript_strips_control_chars_and_trailing_slashes(self):
        self.assertEqual(verify_wake.clean_transcript("  Open\x00\nBrave   ///  ", 80), "Open Brave")

    def test_server_http_auth_media_limits_and_transcription(self):
        secret = secrets.token_hex(32)
        auth = f"Bearer {secret}".encode("ascii")
        model = FakeWhisperModel("Please open Notepad.")
        httpd = server.ThreadingHTTPServer(("127.0.0.1", 0), server.make_handler(model, auth))
        port = httpd.server_address[1]
        worker = Thread(target=httpd.serve_forever, daemon=True)
        worker.start()
        try:
            def post(body: bytes, media: str = "audio/wav", token: str | None = secret, extra_headers=None):
                headers = {"Content-Type": media}
                if token is not None:
                    headers["Authorization"] = f"Bearer {token}"
                if extra_headers:
                    headers.update(extra_headers)
                conn = HTTPConnection("127.0.0.1", port, timeout=5)
                try:
                    conn.request("POST", "/transcribe", body=body, headers=headers)
                    resp = conn.getresponse()
                    data = resp.read()
                    return resp.status, resp.getheader("Cache-Control"), data
                finally:
                    conn.close()

            wav_clip = make_wav_bytes(0.5, amplitude=4000)
            silent_clip = make_wav_bytes(0.5, amplitude=0)

            status, cache, _ = post(wav_clip, token=None)
            self.assertEqual(status, 401)
            self.assertEqual(cache, "no-store")

            status, _, _ = post(wav_clip, token="0" * 64)
            self.assertEqual(status, 401)

            status, _, _ = post(b"plain", media="text/plain")
            self.assertEqual(status, 415)

            status, _, _ = post(b"", extra_headers={"Content-Length": str(server.MAX_AUDIO_BYTES + 1)})
            self.assertEqual(status, 413)

            status, _, _ = post(silent_clip)
            self.assertEqual(status, 422)

            status, cache, raw = post(wav_clip)
            self.assertEqual(status, 200)
            self.assertEqual(cache, "no-store")
            self.assertIn(b"Please open Notepad.", raw)
        finally:
            httpd.shutdown()
            httpd.server_close()


if __name__ == "__main__":
    unittest.main()
