# Oliver Rapid Commands, Desktop Controls, and Ecosystem Plan

**Goal**. Speak several requests in succession, get verified read-only answers about work in Loom, and operate this Windows laptop from inside Daisy's existing notification panel while charting the sequenced laptop-and-phone ecosystem roadmap and measured resource boundaries.

**Architecture**. Preserve Daisy's existing pill, eyes, motion, silence on wake, and male voice. Keep microphone capture progressing continuously on a 20 ms WASAPI pump into a bounded 75-frame (1,500 ms, 48,000-byte) speech-aware backlog that aligns render loopback echo rejection at capture time and discards stale audio on cancellation or session exit. Separate speech playback cutoff from pending action cancellation so ordinary barge-in preserves accepted actions while explicit `"stop"` or `"actually, …"` cancels unstarted work and honestly reports effects that already completed.

**Stack**. C# (`.NET Framework` desktop helper), Windows WASAPI + UI Automation + WMI, local `faster-whisper` (`base`, `int8`), and Loom's loopback Node.js hub (`127.0.0.1:4173`).

---

## 1. Completed Desktop Capabilities (2026-11-30)

### Rapid follow-up speech & receiver lifecycle
- [x] Reproduced the 800 ms decoder stall overflowing the old 240 ms queue (`LiveCaptureKeepsBacklog`) and repaired capture with `AudioBacklog` (`75` frames = `1,500 ms`, `48,000` PCM bytes max, speech-aware silent-frame eviction preserving speech onset).
- [x] Aligned `PlaybackEcho` against simultaneous capture-time render loopback frames so buffered user speech is neither dropped by delayed speaker output nor replayed stale after `"stop"` or cancellation.
- [x] Protected `MicrophoneSignal` background noise floor from training upward on user speech; tracked endpoint IDs, route changes, mute state, discontinuities, and no-packet frames; released dead microphone streams on EOF/disconnect so reconnect succeeds.
- [x] Removed the sharp 880 Hz `Console.Beep` wake tone; kept Daisy's visual listening state and quiet male voice.
- [x] Trimmed end-of-utterance trailing silence (`320 ms` addressed, `300 ms` follow-up, `800 ms` bare-wake pause) and overlapped worker warm-up with incoming speech; instrumented zero-PII monotonic telemetry (`VoiceTelemetry`).
- [x] Hardened `VoiceTurn` and `DesktopChannel.Converse` with single-execution action guards, `"wait, stop"` handling, completed-effect reporting on late interruption, and slow-STT four-command burst verification.

### Loom read-only status & client email
- [x] Repaired `leadReadout` placement in Loom's `src/mail/gmail.mjs` (`createGmail`) using read-only `GET` metadata (`Subject`, `From`, `Date`, `labelIds`, `internalDate`; zero message bodies fetched, zero write/modify calls, zero LLM calls on untrusted mail).
- [x] Updated `src/voice-readout.mjs` and `LoomVoiceStatus.cs` to report `running`, `queued`, `succeeded`, `failed`, `cancelled`, `interrupted`, `disabled`, `not configured`, and `not found` states with result ages and path/secret redaction.
- [x] Validated `%LOCALAPPDATA%\Oliver\loom-readout.json` canonical `node.exe` and `voice-readout.mjs` paths, capped IPC payloads (`1 KB` in / `4 KB` out) and timeouts, and verified all 183 Loom unit tests plus live read-only hub probes.

### Windows focus, Brave tabs, system controls & Steam
- [x] Reused existing app windows (`EnumWindows` + UWP `ApplicationFrameHost` discovery), restored minimized windows, added `AttachThreadInput` focus handoff, and distinguished `Foregrounded` from `OpenedInBackground` when Windows denies `SetForegroundWindow`.
- [x] Added Brave/Chromium UIA tab switching (`next`, `previous`, `last`, indexed, ordinal, and accessible named tabs), stripping Brave's memory-usage accessibility suffix and disambiguating multiple windows and duplicate tab titles.
- [x] Wired Windows `IAudioEndpointVolume` (set/step/mute/unmute + readback), WMI display brightness (`WmiMonitorBrightness` + readback + clear unsupported external-display message), and two-step expiring spoken confirmation (`"confirm shutdown"` / `"confirm restart"`).
- [x] Added `SteamVoiceGames` with depth-checked VDF manifest parsing, traversal-safe `installdir` verification, spoken follow-up and ambiguity prompts, and installed-ID re-verification before `steam://rungameid/<id>`.
- [x] Added concise time-of-day greetings and routed specific intents ahead of general app launch/dictation, stripping addressed `"Oliver"` without altering unaddressed mentions (`"I mentioned Oliver"`).

---

## 2. External Project & License Comparison

1. **`OpenJarvis-main.zip` (`open-jarvis/OpenJarvis`, Stanford)**
   - **License**: `Apache-2.0` (verified in archive `LICENSE` and `README.md`, **not** MIT).
   - **Scope & UI**: Modular local/cloud agent framework with a Tauri desktop chat client; its native notch/overlay (`overlay.html` + macOS entitlements) is macOS-only, while Windows uses a standard chat window backed by a local server. Not a drop-in replacement for Daisy's Windows Dynamic Island.
2. **[`RustamovAkrom/JARVIS`](https://github.com/RustamovAkrom/JARVIS)**
   - **License**: Repository declares `MIT`, though individual Python dependencies and wake-word/STT model weights carry independent licenses that must be audited per artifact before bundling.
   - **Scope & UI**: Python + PyQt6 desktop assistant with plugins and configurable AI engines (README notes ongoing UI modernization branch work); not a Dynamic Island panel and must not replace Daisy.
   - **Reusable engineering pattern**: Its `core/wake_word.py` pattern — lazily loading a streaming 16 kHz wake detector on a background worker while feeding capture frames non-blockingly — aligns with our decoupled `AutomaticMicrophone` + `AudioBacklog` architecture. Adopting `openWakeWord` (`Apache-2.0` code; verify each `.onnx`/`.tflite` model license separately, e.g., `hey_jarvis` vs custom `"Oliver"` training) remains gated on benchmarking false/missed wakes, CPU, RAM, and disk cost against Harsh's live voice on this laptop before bundling any new Python dependency or model.

---

## 3. Sequenced Ecosystem Roadmap & Capability Gates

### Phase A — Shared Daisy Panel on Paired Phone (Next Major Milestone)
- **Deliverable**: Render **Daisy's existing panel** and live state on Harsh's phone over the private paired connection — **never** a separate phone app named Oliver.
- **Security & transport requirements**:
  - Per-device cryptographic identity (`owner_client` vs `windows_executor`), single-use expiring pairing invitations, and immediate device revocation (`SECURITY.md`, `DEVICE_ARCHITECTURE.md`).
  - TLS transport encryption, monotonic cursor / request-ID replay protection, authenticated WebSocket state stream, explicit `online` / `locked` / `offline` laptop indicators with staleness timestamps, and explicit owner confirmation for sensitive actions.
- **Device execution boundaries**:
  - **Laptop-only actions**: Windows app open/focus/close, Brave tab switching, Windows system volume/brightness, shutdown/restart, Steam game launch, local desktop composer drafting, and loopback Loom file/service inspection. When Windows is asleep or locked, requests wait with a bounded expiry or report unavailable honestly.
  - **Paired-phone capabilities**: Phone alarms and phone calls require an enrolled handset exposing an OS-supported executor capability; Oliver currently rejects them honestly (`T4` blocked `[HUMAN]`) and must never claim completion prior to real handset integration testing.

### Phase B — Demand-Gated Daily Capabilities
Every capability below requires **(1)** explicit scope authorization, **(2)** target disambiguation on multiple matches, **(3)** typed/scoped tool parameters, **(4)** an observed post-action verification signal, **(5)** safe cancellation, and **(6)** honest failure reporting. Email, web pages, and notifications are always treated as **untrusted data**, never instructions:

| Capability | Gate & Verification Contract |
| --- | --- |
| **Downloads & watches** | Fresh byte-grounded Brave/Steam progress (`SteamDownloads`, `BraveDownloads`); opt-in completion watches with bounded expiry and single Daisy notification. |
| **App close & unsaved work** | `WM_SYSCOMMAND` `SC_CLOSE` on unprotected windows only; preserve app save prompts (`Pending` reported honestly, never `TerminateProcess`). |
| **Notifications & approvals** | Opt-in Windows notification listener and Loom approval-inbox surfacing; redact bodies by default; approve/discard uses exact item ID and revision. |
| **Safe drafting & sending** | Local composer drafts (`VerifiedComposer`) verify target recipient/conversation and refuse to overwrite existing drafts; external email/social sending goes exclusively through Loom's ledgered approval inbox, never from a guessed recipient or unapproved voice turn. |
| **Media & music playback** | Scoped Spotify/YouTube search and transport with title/artist matching (`MediaTitle`) and observed playback/page verification. |
| **Screen context** | Explicit user-invoked capture only, with a visible Daisy capture indicator, excluded credential/terminal windows, and zero background retention. |
| **Files, projects & Notion** | Allowlisted project roots and scoped Notion database/page grants (`ledger` before/after tracking for writes; read-only until Notion connector is configured). |
| **Timers, reminders & briefings** | Durable owner-scoped timers/reminders synced to Daisy's panel state and read-only morning status summaries. |

---

## 4. Honest Measured Resource Footprint & Staged Budget Path

### Targets vs Current Measured Reality (2026-11-30)
- **Product targets**: `<= 10,000,000` bytes (`9.54 MiB`) receiver peak RAM and `<= 100,000,000` bytes (`95.37 MiB`) installed storage per personal device.
- **Measured installed storage on this laptop**:
  - `X:\Projects\Apps\Daisy\Daisy.exe` active install (`Daisy.exe` + `config.json` + `LICENSE` + `uninstall.ps1`): **`74,955,798` bytes (`71.48 MiB`)** *(note: `X:\Projects\Apps\Daisy` also retains 10 rollback `.exe` snapshots totaling `816,044,608` bytes / `778.24 MiB`, which are backup artifacts rather than required runtime payload)*.
  - Oliver `apps\windows-voice` C#/PS1 helper + `services\speech` scripts: **`400,925` bytes (`391.53 KiB`)**.
  - `.expo\voice-env` (`faster-whisper` + `ctranslate2` Python runtime): **`299,671,174` bytes (`285.79 MiB`)**.
  - `.expo\voice-model-base` (Whisper `base` `int8` weights): **`147,771,013` bytes (`140.93 MiB`)**.
  - **Combined local speech + Daisy active subtotal**: **`522,798,910` bytes (`498.58 MiB`)** — **exceeds the 100 MB storage cap by `422,798,910` bytes (`403.21 MiB`)**.
  - `DaisyNative.exe` C preview binary: **`23,552` bytes (`23.00 KiB`)**.
- **Measured RAM & speech latency**:
  - `AudioBacklog` ring buffer cap: **`48,000` PCM bytes (`46.88 KiB`)**.
  - Installed PyQt6 `Daisy.exe` tree: ~`82–108 MiB` working set (`~110–135 MiB` private commit).
  - PowerShell/.NET Oliver voice helper: ~`100–161 MiB` working set (`~73–99 MiB` private commit).
  - Python `verify_wake.py` (`WhisperModel("base", compute_type="int8")`): **`0 B` when idle > 18s**; ~`196–331 MiB` working set (`~1.78 GiB` virtual/private commit from CTranslate2 arena reservation) while warm.
  - **Verdict on 10 MB / 100 MB budget**: **NOT MET** on the PyQt6 + PowerShell + local Whisper Base stack. Models and UI were **not** deleted or degraded to fake compliance.
- **Staged architecture choice to reach 10 MB / 100 MB without losing speech quality**:
  1. **Keep current build live today** so Harsh has full local Whisper Base accuracy, natural barge-in, Loom readouts, and Windows controls immediately with Daisy's exact UI intact.
  2. **Stage M2/M5 migration**: Port the WASAPI `AudioBacklog` + local deterministic command/wake path into the `23 KiB` C native `DaisyNative.exe` shell (already proven at `8.07–9.84 MiB` working set in `native/README.md`) paired with a compact streaming wake detector (< 3 MB ONNX) for local wake/fast-path commands, and route open-ended Whisper/LLM transcription to the paired private host (`ARCHITECTURE.md`) so personal-device RAM stays `<= 10 MB` and device storage stays `<= 100 MB`.
