"""Verify wake candidates and transcribe commands over local stdio."""

import base64
import binascii
import os
import re
import sys

import numpy as np
from faster_whisper import WhisperModel

MAX_LINE = 384 * 1024
COMMAND_PREFIX = b"command "
ADDRESS_PREFIX = b"address "
KEYWORD_ADDRESS_PREFIX = b"keyword_address "
REARM_PREFIX = b"rearm "
KEYWORD_REARM_PREFIX = b"keyword_rearm "
WAKE_WORD = ["oliver"]
WAKE_PHRASE = ["oliver", "wake", "up"]
SIMILAR_PHRASES = (["all", "over", "wake", "up"], ["olivia", "wake", "up"])
TRAILING_HALLUCINATION = re.compile(r"(?:\s+/{2,})+\s*$")
DIRECT_ADDRESS = re.compile(
    r"^[\s.,…–—-]*(?:(?:hey|hi|hello|okay|ok|yo|alright|so|and|well|uh|um)[,\s]+)?(?:oliver[,\s:.!?–—-]+)+(?P<request>[\w].{0,599})$",
    re.IGNORECASE | re.DOTALL,
)
TRAILING_ADDRESS = re.compile(
    r"^[\s.,…–—-]*(?P<request>[\w][^!?]{1,180}?)[,\s]+oliver[\s,.!?]*$",
    re.IGNORECASE | re.DOTALL,
)
BARE_ADDRESS = re.compile(
    r"^[\s.,…–—-]*(?:(?:hey|okay|ok|yo|alright|so|uh|um)[,\s]+)?(?:oliver(?:[,\s]+wake[,\s-]+up)?[\s,.!?]*)+$",
    re.IGNORECASE,
)
KEYWORD_MIC_CHECK = re.compile(
    r"^[\s.,…–—-]*(?:(?:hey|hi|hello)[,\s]+)?"
    r"(?:(?:all over|ollie|aliver|olver|oliver)[,\s:.!?–—-]+)?"
    r"(?:can you hear me|do you hear me|are you listening|mic check)[\s.!?]*$",
    re.IGNORECASE,
)
KEYWORD_BARE = re.compile(
    r"^[\s.,…–—-]*(?:(?:hey|hi|hello|okay|ok|yo)[,\s]+)?"
    r"(?:(?:oliver|all over|ollie|aliver|olver|olive)(?:[,\s.!?–—-]+(?:wake up|are you there))?"
    r"|wake up|are you there)[\s,.!?]*$",
    re.IGNORECASE,
)
RECENT_WAKE = re.compile(
    r"^[\s.,…–—-]*(?:(?:hey|hi|hello|okay|ok)[,\s]+)?"
    r"(?:(?:all over|all of her|ollie|aliver|olver|olive)[,\s.!?–—-]+)?"
    r"wake[,\s-]+up[\s,.!?]*$",
    re.IGNORECASE,
)
PHANTOM_HALLUCINATIONS = re.compile(
    r"^(?:thank you(?: very much| so much| for watching)?|thanks(?: for watching)?|please subscribe|subscribe|"
    r"you|you're welcome|bye(?: bye)?|okay|ok|yeah|hmm|uh|um|silence|subtitles?.*|mbc.*|\.+)$",
    re.IGNORECASE,
)


def clean_transcript(text: str, limit: int) -> str:
    cleaned = TRAILING_HALLUCINATION.sub("", text.strip())
    cleaned = re.sub(r"[\x00-\x1f\x7f]+", " ", cleaned)
    return re.sub(r"\s+", " ", cleaned).strip()[:limit]


def collect_spoken(segments, limit: int, *, filter_phantoms: bool = False) -> str:
    kept: list[str] = []
    probs: list[float] = []
    logprobs: list[float] = []
    scores: list[tuple[float, float]] = []
    for segment in segments:
        no_speech = float(getattr(segment, "no_speech_prob", 0.0) or 0.0)
        avg_logprob = float(getattr(segment, "avg_logprob", 0.0) or 0.0)
        scores.append((no_speech, avg_logprob))
        if filter_phantoms and (no_speech > 0.65 or avg_logprob < -1.15):
            continue
        piece = segment.text.strip()
        if piece:
            kept.append(piece)
            probs.append(no_speech)
            logprobs.append(avg_logprob)
    cleaned = clean_transcript(" ".join(kept), limit)
    if scores and os.environ.get("OLIVER_WORKER_METRICS") == "1":
        for name, values in zip(("no_speech_prob", "avg_logprob"), zip(*scores)):
            print(f"{name} {sum(values) / len(values):.4f}", file=sys.stderr, flush=True)
    if filter_phantoms and cleaned and PHANTOM_HALLUCINATIONS.fullmatch(cleaned.rstrip(".!?, ")):
        mean_no_speech = sum(probs) / len(probs) if probs else 0.0
        mean_logprob = sum(logprobs) / len(logprobs) if logprobs else 0.0
        if mean_no_speech > 0.30 or mean_logprob < -0.65:
            return ""
    return cleaned


def transcribe_wake(model: WhisperModel, audio: np.ndarray, hotwords: str | None = None,
                    *, addressed: bool = False) -> str:
    segments, _ = model.transcribe(
        audio, language="en", beam_size=2, temperature=0.0,
        condition_on_previous_text=False, max_new_tokens=60 if addressed else 20, hotwords=hotwords,
    )
    return collect_spoken(segments, 650 if addressed else 120, filter_phantoms=addressed)


def transcribe_command(model: WhisperModel, audio: np.ndarray) -> str:
    segments, _ = model.transcribe(
        audio, language="en", beam_size=2, temperature=0.0,
        condition_on_previous_text=False, max_new_tokens=110,
    )
    return collect_spoken(segments, 3000, filter_phantoms=True)


def addressed_reply(request: str) -> str:
    request = clean_transcript(request, 600)
    request = re.sub(r"^wake up[,\s:.!?–—-]+(?:and\s+)?", "", request, flags=re.IGNORECASE)
    return "address " + base64.b64encode(request.encode("utf-8")).decode("ascii")


def match_addressed(spoken: str, *, keyword: bool = False, recently_listening: bool = False) -> str | None:
    if BARE_ADDRESS.fullmatch(spoken):
        return "wake"
    if recently_listening and RECENT_WAKE.fullmatch(spoken):
        return "wake"
    if keyword and KEYWORD_BARE.fullmatch(spoken):
        return "wake"
    if keyword and KEYWORD_MIC_CHECK.fullmatch(spoken):
        return addressed_reply("Can you hear me?")
    if re.fullmatch(r"[\s.,…–—-]*(?:hi|hello)[,\s]+oliver[\s,.!?]*", spoken, re.IGNORECASE):
        return addressed_reply("Hi")
    direct = DIRECT_ADDRESS.fullmatch(spoken)
    if direct:
        return addressed_reply(direct["request"])
    trailing = TRAILING_ADDRESS.fullmatch(spoken)
    if trailing:
        req = trailing["request"].strip()
        if not re.search(r"\b(?:my friend|named|called|told|said|about|with)\b", req, re.IGNORECASE):
            return addressed_reply(req)
    return None


def main(model_path: str) -> None:
    model = WhisperModel(
        model_path, device="cpu", compute_type="int8", cpu_threads=min(4, os.cpu_count() or 1),
        local_files_only=True,
    )
    print("ready", flush=True)
    while line := sys.stdin.buffer.readline(MAX_LINE + 1):
        if len(line) > MAX_LINE:
            return
        if line.startswith(b"\xef\xbb\xbf"):
            line = line[3:]
        command = line.startswith(COMMAND_PREFIX)
        prefix = next((item for item in (KEYWORD_REARM_PREFIX, REARM_PREFIX, KEYWORD_ADDRESS_PREFIX,
                                        ADDRESS_PREFIX, COMMAND_PREFIX) if line.startswith(item)), b"")
        keyword = prefix in (KEYWORD_ADDRESS_PREFIX, KEYWORD_REARM_PREFIX)
        recently_listening = prefix in (REARM_PREFIX, KEYWORD_REARM_PREFIX)
        address = keyword or recently_listening or prefix == ADDRESS_PREFIX
        payload = line[len(prefix):]
        try:
            raw = base64.b64decode(payload.strip(), validate=True)
            max_bytes = (8 if command or address else 4) * 16000 * 2
            if len(raw) % 2 or not 0 < len(raw) <= max_bytes:
                raise ValueError("Invalid audio size")
            audio = np.frombuffer(raw, dtype="<i2").astype(np.float32) / 32768
            if command:
                transcript = transcribe_command(model, audio)
                print("text " + base64.b64encode(transcript.encode("utf-8")).decode("ascii"), flush=True)
                continue
            spoken = transcribe_wake(model, audio, addressed=address)
            if address:
                matched = match_addressed(spoken, keyword=keyword, recently_listening=recently_listening)
                if matched:
                    print(matched, flush=True)
                    continue
                if keyword and not spoken and audio.size <= 16000 * 3:
                    # A biased retry may confirm a wake, but cannot supply an inline task.
                    retried = transcribe_wake(model, audio, hotwords="Oliver, Oliver wake up", addressed=True)
                    if BARE_ADDRESS.fullmatch(retried):
                        print("wake", flush=True)
                        continue
            words = re.findall(r"[a-z]+", spoken.lower())
            if len(words) in (3, 4) and words[-2:] == WAKE_PHRASE[-2:] and words != WAKE_PHRASE and words not in SIMILAR_PHRASES:
                words = re.findall(r"[a-z]+", transcribe_wake(model, audio, hotwords="Oliver").lower())
            print("wake" if words in (WAKE_WORD, WAKE_PHRASE) else "other", flush=True)
        except (ValueError, binascii.Error):
            print("text " if command else "other", flush=True)


if __name__ == "__main__":
    main(sys.argv[1])
