"""Offline Oliver keyword detection with the upstream sherpa-onnx Zipformer."""

from pathlib import Path

import numpy as np

MODEL = "sherpa-onnx-kws-zipformer-gigaspeech-3.3M-2024-01-01"
MODEL_SUFFIX = "epoch-12-avg-2-chunk-16-left-64.int8.onnx"
RATE = 16000


def load_spotter(model: Path, *, full_phrase: bool = False):
    import sherpa_onnx

    return sherpa_onnx.KeywordSpotter(
        tokens=str(model / "tokens.txt"),
        encoder=str(model / f"encoder-{MODEL_SUFFIX}"),
        decoder=str(model / f"decoder-{MODEL_SUFFIX}"),
        joiner=str(model / f"joiner-{MODEL_SUFFIX}"),
        keywords_file=str(Path(__file__).with_name("wake_phrase_keywords.txt" if full_phrase else "wake_keywords.txt")),
        num_threads=1,
        max_active_paths=4,
        num_trailing_blanks=1,
    )


def detects_address(spotter, audio: np.ndarray, first_speech: int, *, full_phrase: bool = False) -> bool:
    stream = spotter.create_stream()
    # Only the first phrase can authorize wake. Ignore keywords later in a sentence.
    span = RATE * 5 // 2 if full_phrase else RATE * 5 // 4
    stream.accept_waveform(RATE, audio[:first_speech + span])
    stream.accept_waveform(RATE, np.zeros(RATE // 2, dtype=np.float32))
    stream.input_finished()
    while spotter.is_ready(stream):
        spotter.decode_stream(stream)
        # Reading the result consumes it, so sample keyword and timestamps together.
        result = spotter.keyword_spotter.get_result(stream)
        if result.keyword:
            accepted = ("OLIVER_WAKE_UP",) if full_phrase else ("OLIVER", "HEY_OLIVER")
            return bool(result.timestamps and result.keyword in accepted
                        and result.timestamps[0] <= first_speech / RATE + 0.48)
    return False
