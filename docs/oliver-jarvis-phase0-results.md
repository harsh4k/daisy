# Oliver Jarvis brain: Phase 0 results (2026-12-02 to 2026-12-04)

Plan: `C:/Users/harsh/Documents/ChatGPT/Oliver/docs/superpowers/plans/2026-12-02-oliver-jarvis-brain.md`
and its `-phase0.md`. Raw reports: `%LOCALAPPDATA%\Oliver\phase0\`. Every figure is measured unless
it says estimated. Memory figures are peaks; "commit" means private commit.

## Decisions

- **D1, adopted:** the shared Ollama service, which also runs Harsh's automation, sits outside the
  10 MB gate and is reported separately. With Qwen loaded it costs 3.26–3.36 GB working set,
  8.75 GB commit and about 3.5 GB of VRAM (T0.1, `/api/ps`). A cold load takes 13 s in probes and
  took 8.9 s in a live turn.
- **D2, decided by Harsh on 2026-12-04: (a) strict.** Voice is the wake word plus enrolled commands;
  open questions are typed in the panel. No speech-to-text engine ships.
- **D3, set 2026-12-04 by default (Harsh did not ask for David):** SAPI speaks in Oliver's own
  process with the Zira Desktop voice pinned (`TTS_MS_EN-US_ZIRA_11.0`). Of the three voices
  measured, it is the only one that keeps a full turn under 10 MB.
- **D4:** train only where an eval shows a gap. FT-B (the brain) is not feasible as planned. FT-A
  (the ear) is feasible with conditions and starts only if T0.2 misses its lines.

## T0.0 Checkpoint and gate

- `verify.mjs` in the Oliver repo fails: `pnpm` is missing, so lint, build and test cannot start.
  Enabling it (`corepack enable pnpm`) is a global change that waits for Harsh.

## T0.1 Today's stack and the shared service (2026-12-02)

| Run | Peak working set | Peak commit |
|---|---:|---:|
| Daisy and Oliver idle, 60 s, summed over their processes | 848.6 MB | 4,318.6 MB |
| Ollama idle | 12.6 MB | 79.6 MB |
| Ollama with Qwen loaded, 3 eval cases, 75 s (runs 3b and 3c) | 3,255–3,363 MB | 8,746–8,749 MB |

- Run 2 (Daisy active during one spoken question) was not run.

## T0.2 Wake word on Harsh's voice: UNVERIFIED

- The takes of 2026-12-03 are void: the recorder's capture lost 40–50% of the audio frames. They are
  quarantined in `%LOCALAPPDATA%\Oliver\voice-samples-INVALID-2026-12-03\`.
- The recorder is fixed (callback capture, a rate guard, a spoken mic check). The re-recorded
  questions of 2026-12-04 kept 0.997–1.007 of wall time.
- Next: Harsh runs `%LOCALAPPDATA%\Oliver\phase0\Record Oliver voice.cmd`, about 20 minutes at the
  mic plus an unattended hour. Pass line: test-quiet ≥ 29/30, test-playback ≥ 26/30, confusers
  0/30, background ≤ 1 false wake per hour. A miss triggers FT-A.
- Report: `%LOCALAPPDATA%\Oliver\phase0\t02-t04-report.md`.

## T0.3 Full turn in one native process (2026-12-04)

Native command fixture with the working-set cap on. "Full turn" is the Qwen request, then speech.

| Stage | Peak commit, capped | Peak working set, capped | Peak working set, uncapped |
|---|---:|---:|---:|
| Base (panel, capture, command, action) | 3,166,208 | 9,842,688 | 18,321,408 |
| Brain request | 3,751,936 | 9,838,592 | 20,733,952 |
| Full turn, Zira Desktop | **6,942,720** | 9,842,688 | 36,077,568 |
| Speech, OneCore Mark | 10,153,984 | 9,846,784 | 40,398,848 |
| Full turn, David Desktop (Windows default) | 11,673,600 | 9,850,880 | 46,059,520 |

- No capture discontinuities in any run. Capped speech took 1.013 times as long as uncapped, and
  Harsh heard no stutter in the capped Zira runs.
- The cap holds the working set but not commit, so commit decides the voice. No en-GB voice is
  installed. Raw data: `%LOCALAPPDATA%\Oliver\phase0\t03\summary.json`.
- OneCore David and Zira (`MSTTS_V110_enUS_DavidM`, `MSTTS_V110_enUS_ZiraM`) are installed but were
  not measured. OneCore Mark needed 10.15 MB for speech alone, so they are unlikely to fit (estimate).

## T0.4 Speech-to-text on Harsh's voice (2026-12-04, 20 questions, 112 words)

| Engine | WER | Median latency | Peak working set | Peak commit | Disk |
|---|---:|---:|---:|---:|---:|
| faster-whisper small.en (Oliver today) | 5.4% | 2.39 s | 726.5 MB | 3,256.8 MB | 845.8 MB |
| whisper.cpp base.en | 8.0% | 0.99 s | 314.1 MB | 826.8 MB | 159.6 MB |
| whisper.cpp base.en q5_1 | 11.6% | 0.99 s | 226.1 MB | 738.8 MB | 71.4 MB |
| whisper.cpp tiny.en (all variants) | 21.4–24.1% | 0.32–0.54 s | 136–200 MB | 667–712 MB | 44–89 MB |
| Windows dictation (SAPI) | 99.1% | 0.35 s | 100.0 MB | 29.4 MB | 0 |

- Every Whisper engine needs 0.67 GB of commit or more while it runs, and the one engine near the
  gate, Windows dictation, gets 99% of words wrong. Speech-to-text inside Ollama, D2 (c), was
  rejected. Under D2 (a) none of these ships.

## T0.5 Brain eval and request shape (2026-12-02 to 2026-12-03)

- Chosen: Ollama tools mode, `qwen3.5:9b-q4_K_M`, prompt v6 in Oliver's `brain/`, `num_ctx` 8192, no
  `keep_alive`, so requests match the automation's and never force a reload.
- Held-out gate, 30 cases at seeds 7, 11 and 23: action 45/45, must-not-act 0, parse 100%, style
  88/90, content 16/18, case pass 90.0–96.7%, total p50 2.42–2.59 s. Today's prompt on gemma3:4b:
  action 0/15, case pass 30.0%.
- Live in Daisy: first spoken turns on 2026-12-04 streamed as designed. First audio was 1.97 s warm,
  against the 1.5 s target, and 8.9 s cold.
- Details: `docs/superpowers/plans/2026-12-02-oliver-brain-phase1.md` in the Oliver repo.

## T0.6 Fine-tune feasibility (desk check)

- **FT-B, the brain: not feasible as planned.** QLoRA on a 9B model needs at least 6.5 GB against a
  6,144 MiB card. Ollama 0.40.19 cannot build adapter models. A merged model would evict the shared
  Qwen on every switch.
- **FT-A, the ear: feasible with conditions.** Models of this class are about 38.6 KB. It needs a
  hand-written C inference path and more recordings than T0.2 collects. Whether it passes T0.2's
  lines is unknown until tried.
- Details: `docs/brain-finetune-feasibility.md` in the Oliver repo.

## Open before Phase 2

- T0.2: Harsh's wake recording, then the score against the pass line.
- Phase 1 live check: 5 commands, 5 questions, 2 memory turns and a 20 s timer, with at least
  8 of 10 replies marked "sounds right".
- First audio is 0.47 s over the 1.5 s target.
- `%LOCALAPPDATA%\Oliver\voice-samples` stays until T0.2 is scored; deleting it needs Harsh's yes.
