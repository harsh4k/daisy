# Oliver voice repair plan (Windows + Android)

Owner: Harsh. Executor: Codex. Written 2026-12-02.

## Goal

Oliver must **hear Harsh reliably** on his Windows laptop and Nothing phone, and
**tell the truth about its state**: whether it started, whether the microphone is
really delivering audio, whether it heard the wake phrase, whether the command
worked, and what to do when something failed. A user must manage this without
developer help.

The earlier plan covered the second half (honest status) well but treated
recognition quality as an optional later step with no baseline. Recognition is
the main complaint, so this plan makes it a first-class track, measured on real
recordings of Harsh's voice before and after every change.

## What is already known (source inspection only, nothing has been run)

Every item below comes from reading code on 2026-12-02. None is proven by a test
or device run yet. Phase 1 must confirm or reject each one.

### Checkouts in play

| Path | What it is | Notes |
| --- | --- | --- |
| `C:\Users\harsh\Documents\ChatGPT\Oliver` | Oliver source, branch `codex/oliver-preview` | **12 uncommitted modified files**, including `AutomaticMicrophone.cs`, `InputEndpoint.cs`, `LocalWakeVerifier.cs`, `VoiceConversation.cs`. Line numbers below come from this dirty tree. |
| `X:\Projects\Apps\Oliver\preview-fbf77a4` | Unversioned snapshot, `version.txt` = `Daisy fbf77a4 / Oliver 6920539` | Contains its own `apps\windows-voice\Start-OliverVoice.ps1`. |
| `X:\Projects\daisy-android\oliver` | Third vendored copy used by the Android asset script | `android\scripts\prepare-assets.ps1` copies keyword files from here. |
| `X:\Projects\daisy` | Daisy desktop (Python/Qt) | Launches whichever `Start-OliverVoice.ps1` the user picked (`oliver_bridge.py:66`). |
| `X:\Projects\daisy-android` | Daisy Android (Kotlin) | Wake service and command capture. |

Which copy the installed Daisy actually runs is **unknown**. `X:\Apps\Daisy\config.json` does not record the helper path.

### Android: likely cause of poor command recognition

- `android/app/src/main/kotlin/app/daisy/oliver/wake/SherpaCommandRecognizer.kt:40-47` builds the **command** recognizer from the same `kws/encoder|decoder|joiner-epoch-12-avg-2-chunk-16-left-64.int8.onnx` files as the **wake** detector (`SherpaWakeDetector.kt:65-71`).
- `android/scripts/prepare-assets.ps1:31-46` downloads only `sherpa-onnx-kws-zipformer-gigaspeech-3.3M-2024-01-01`. No general speech recognition model ships.
- **Leading hypothesis:** a 3.3M-parameter keyword-spotting model is decoding free-form commands, which would explain garbled transcripts. Measure this in Phase 1 before changing it.
- Speech detection during command capture is a fixed band-peak threshold (`peak > 0.14f`, line 142), not a voice activity detector (VAD), and does not adapt to room noise.
- `OliverVoiceController.kt:138-144` sends audio to the host's Whisper only when the local transcript does **not** parse as an action. A wrong transcript that happens to parse is acted on without a second check, and the remote fallback needs the host to be reachable.

### Android: silent failures in the wake service

`android/app/src/main/kotlin/app/daisy/oliver/wake/OliverWakeService.kt`:

- Lines 76-78: no mic permission → `stopSelf()`, with nothing reported to the UI.
- Lines 91-93: `startForeground` failed → `stopSelf()`, with nothing reported.
- Lines 107-109: wake model unavailable → `stopSelf()`, with nothing reported.
- Line 116: `minBuf <= 0` → bare `return`. The foreground notification stays up but no wake loop runs.
- Lines 131-134: `AudioRecord` not initialized → release, sleep 1 s, retry forever, with nothing reported.
- Lines 154-156: capture `IllegalStateException` → log only.
- Line 45: `runCatching { context.startForegroundService(intent) }` hides a background-start refusal from the caller.
- The setup switch reads a preference plus the permission, not the service's real state.

### Windows: status and capture

- `apps/windows-voice/DesktopConversationChannel.cs:33` and `DesktopVoice.cs:98` emit `ready` at the top of each loop before `AwaitStart`.
- `AutomaticMicrophone` completes its constructor once device discovery finishes (`AutomaticMicrophone.cs:150`). That is before any audio frame is proven to arrive. So `ready` means "devices were listed", not "audio is flowing".
- `DesktopConversationChannel.cs:45` catches `IOException` during a conversation and records only a telemetry mark. The UI is not told.
- `DesktopVoice.cs:44-45` maps different failures onto two generic messages.
- Daisy trusts `ready` directly: `X:\Projects\daisy\oliver_bridge.py:198-206` shows Ready.
- Counters that can prove usable input already exist: `ActiveInputs`, `MutedInputs`, `RouteChanges`, `Discontinuities`, `NoPacketFrames` (`AutomaticMicrophone.cs:50-58`). There are also `VoiceDiagnostics.cs` and `VoiceTelemetry.cs`.

### Windows: hearing pipeline (several stages, each of which can miss)

- Wake uses the Windows `System.Speech` recognizer with confidence ≥ 0.85 (`OliverVoice.cs:14`). It is verified by a local Whisper **base** worker (`LocalWakeVerifier.cs`, `services/speech/verify_wake.py`). Optional sherpa keyword spotting comes from `Install-OpenWakeDetector.ps1`.
- The Whisper worker loads during the utterance and exits after 12 s idle (`VOICE.md`). A cold start may cost latency or opening words.
- Capture is raw WASAPI by default. Windows noise suppression is opt-in through `OLIVER_CAPTURE_EFFECTS=1`.
- The microphone switches automatically when another input is "substantially louder". A switch in the middle of an utterance may cut words.
- The existing regression check (`tests/faults/windows-voice.ps1`) uses **synthesized Windows voices**, not Harsh's voice or room. It cannot show real-world accuracy.
- `services/speech/server.py:72` passes `hotwords="Notepad"` only.

## Ground rules for Codex

1. **Before anything else in the Oliver checkout:** run `git status`, then commit or stash the 12 dirty files onto a checkpoint branch, and record the commit hash. Never discard them.
2. Phase 0 decides which Oliver checkout is the source of truth. Make all Oliver edits there, then sync the other copies by a documented step. Never hand-edit three copies.
3. Use one phase per change set and the smallest change that works. Do not refactor unrelated code. Keep files under 300 lines.
4. Never push, tag, publish or deploy. Do not touch payment code.
5. Voice recordings are personal data. Store them in a git-ignored folder (`.expo/voice-corpus/`), never commit them, and never upload them. Diagnostic traces exclude audio and transcripts by default.
6. Mark every claim in reports as **source**, **synthetic test**, **corpus replay** or **device run**. Report an unrun check as UNVERIFIED.

## Phase 0: Find the live runtime (half a day)

- Find which `Start-OliverVoice.ps1` the installed Daisy launches. Check Daisy's settings store (QSettings or the registry) and the running process command line.
- Find which Oliver copy and commit built the Android assets.
- Write the answer and a sync procedure into this file under "Runtime map".
- Run the existing focused tests and record the results:
  - Daisy: `tests/test_oliver_*.py`
  - Oliver: `tests/faults/windows-voice.ps1` and `services/speech` tests
  - Android: `./gradlew test`

**Done when:** each installed UI maps to one checkout and commit, and the baseline test results are recorded.

## Phase 1: Real-voice corpus and replay harness (the measuring stick)

Everything after this phase is judged against it.

1. **Record** Harsh on each input: laptop array, wired headset, Bluetooth earbuds if used, and the Nothing phone. Use 16 kHz mono WAV. Extend `tests/faults/windows-mic-probe.py` on Windows and add a debug-only capture screen on Android.
   - 30 wake phrases ("Oliver", "Hi Oliver", "Oliver, wake up") at varied distance and loudness.
   - 40 commands with expected text and action, built from the three anchor commands below plus the app names Harsh really uses.
   - 15 near-miss phrases ("Olivia", "all of her").
   - At least 30 min of unaddressed audio (talking, YouTube, music, a call) to count false wakes.
   - Each set in two conditions: quiet, and with playback from the same device.
2. **Write a manifest** (`manifest.json`) with the file, device, condition, expected wake (yes/no), expected transcript and expected action for each clip.
3. **Build the replay harness.** It feeds each WAV through the same code path the product uses and outputs a scored report.
   - Windows: the `System.Speech` wake, Whisper verify and command recognition stages, each scored separately so you can see which stage misses.
   - Android: the same sherpa models and config through sherpa-onnx's Python bindings on the PC, plus one instrumented on-device run to confirm the PC replay matches the phone.
4. **Metrics** per device and condition:
   - wake miss rate
   - false wakes per hour
   - opening-word loss (first word missing from the transcript)
   - command word error rate
   - **action accuracy** (correct action, or correctly refused)
   - wake-to-feedback latency
5. **Commit the harness and the empty manifest schema, not the audio.**

**Done when:** a baseline report exists for every device and condition, and it confirms or rejects the Android model hypothesis and names the worst Windows stage.

## Phase 2: Honest status contract (runtime side)

This phase can run in parallel with Phase 3, because it touches different files.

1. **Define one status vocabulary** shared by Windows and Android:
   - `starting{stage: devices|models|capture}`
   - `ready`
   - `listening`
   - `working`
   - `result{verified: bool}`
   - `error{code}`
   - `mic_lost`
   - `host_offline`
2. **Define `ready`** as: the selected input has delivered at least 500 ms of frames in this runtime instance, and those frames are not all exact zeros. This is not a speech check, so a quiet room still counts as ready.
   - Windows: build it from `NoPacketFrames` and the frame pump.
   - Android: build it from the `AudioRecord.read` results.
3. **Heartbeat:** if frames stop or go all-zero for 2 s, emit `mic_lost` with a reason. Android silences capture when another app takes the microphone. Report that as `mic_busy`.
4. **Failure codes**, each with one user message and one recovery action:

   | Code | Message | Recovery action |
   | --- | --- | --- |
   | `mic_denied` | Oliver can't use the microphone. | Open microphone settings |
   | `mic_busy` | Another app is using the microphone. | Try again |
   | `no_device` | No microphone found. | Open sound settings |
   | `model_missing` | Voice files are missing. | Repair voice setup |
   | `model_load_failed` | Voice engine didn't start. | Restart Oliver |
   | `runtime_missing` | Oliver helper not found. | Choose helper |
   | `runtime_outdated` | Oliver helper needs an update. | Show update steps |
   | `startup_timeout{stage}` | Oliver is stuck at {stage}. | Restart Oliver |
   | `host_offline` | Laptop offline. Phone commands still work. | Retry connection |

5. **Protocol:**
   - Bump the frame version to `v=2` and add `code`, `stage`, `epoch` (a random ID per runtime launch) and `runtime_version`.
   - Daisy must drop frames from an old epoch.
   - Daisy must show `runtime_outdated` when it receives `v=1`.
6. **Replace every silent exit** listed above with a published state:
   - `OliverWakeService.kt` lines 45, 76, 91, 107, 116, 131, 154
   - `DesktopConversationChannel.cs:45`
   - `DesktopVoice.cs:44-45`
7. **Diagnostic trace:** a local rolling file (1 MB cap) that records stage timings and codes. It never records audio or transcripts.

**Tests:** permission denied, device removed mid-session, all-zero input, model file missing, startup timeout at each stage, and a stale `epoch` frame after restart.

## Phase 3: Hearing fixes, each measured against the Phase 1 baseline

Change one thing at a time. Re-run the corpus after each change and keep a change only if the action accuracy and miss rate improve without a worse false-wake rate.

**Android, in order:**

1. If Phase 1 confirms the hypothesis, give command capture a real streaming speech recognition model.
   - Choose from sherpa-onnx's published streaming models: check its current model list, don't pick from memory.
   - Record each candidate's size, licence, latency on the Nothing phone, and corpus scores.
   - Keep the 3.3M model for wake only.
2. Replace the fixed `0.14` peak threshold with a VAD (sherpa-onnx ships Silero VAD) or an adaptive noise floor.
3. Gate actions: execute a local transcript directly only for a fixed set of harmless commands at high confidence. Anything else goes to the host's Whisper when reachable, otherwise to on-screen review.
4. Compare the `VOICE_RECOGNITION` audio source with and without the platform `NoiseSuppressor`/`AutomaticGainControl` on the Nothing phone.

**Windows, driven by whichever stage Phase 1 shows is worst:**

1. Compare raw capture with `OLIVER_CAPTURE_EFFECTS=1` on each input.
2. Measure route changes during utterances. If they cost words, hold the route for the whole session, not just 1 s.
3. Measure the Whisper worker's cold-start cost. If it loses words or latency, keep it warm while the listener is armed, and record the memory cost.
4. Tune the wake confidence and verifier thresholds on the corpus, not by feel.
5. Extend `hotwords` to the anchor commands and the app names actually used.
6. Only if the wake stage is still the worst after steps 1-5: evaluate a dedicated wake model (openWakeWord or sherpa keyword spotting as the primary detector) on the same corpus.

**Escalation rule:** if, after Phase 3, a platform is still below target, write a one-page comparison of three options with corpus numbers. The options are: replace that platform's recognizer, adopt a reference project's pipeline, or build a new runtime. Do not start a rewrite without Harsh's approval.

## Phase 4: UI that renders the truth

- **Daisy Windows** (`oliver_bridge.py`, `oliver_panel.py`, `oliver_wiring.py`, tray):
  - map every state and code from Phase 2 to the text below
  - show the recovery button
  - show a persistent health line in the tray or setup screen
  - add a "Copy diagnostics" action
- **Daisy Android:**
  - drive the setup switch and status from the service's published state, not the preference
  - show the same messages, with "Laptop offline" separate from phone readiness
- **Pill:** stays compact, shows activity only when relevant, keeps the existing waveform, and allows one command per wake.

| Situation | What Oliver shows |
| --- | --- |
| Starting | Starting Oliver… (shows the stage if it takes over 2 s) |
| Ready proven | Ready. Say "Oliver" |
| Wake accepted | Listening for one command (waveform) |
| Mic problem | Named problem plus one recovery button |
| Laptop unreachable | Laptop offline. Phone commands still work |
| Command done | Verified result, or "Couldn't confirm it worked" |

## Phase 5: Device proof

On Harsh's laptop and Nothing phone, then on a clean Windows user account and a freshly installed APK:

- From setup to the first verified command, with no developer steps. Time it.
- Deny the mic, unplug the headset mid-session, start a call that takes the mic, disconnect the laptop, and sleep and resume the phone and the laptop (including battery optimisation on Nothing OS).
- A fresh tester recovers from a denied mic and from a disconnected laptop using only the app's own messages.
- Re-run the corpus on both devices and report the final metrics against the baseline.

## Anchor commands

1. "What time is it": local and harmless, on both devices.
2. "Open Notepad" or "Open Calculator": a laptop action with a verifiable result, sent from the phone too to test "Laptop offline".
3. "Set volume to 30": a phone or laptop action whose result is read back and verified.

## Targets (proposed, Harsh to confirm before Phase 3)

These numbers are proposals, not measured facts. Adjust them after the Phase 1 baseline.

| Metric | Proposed target |
| --- | --- |
| Wake miss rate, quiet | ≤ 5% |
| Wake miss rate, with playback | ≤ 15% |
| False wakes | ≤ 1 per hour of unaddressed audio |
| Action accuracy on anchor commands | ≥ 95% (a wrong action counts worse than a refusal) |
| Wake to first feedback | ≤ 500 ms |
| Command end to result | ≤ 2 s for local actions |
| Status honesty | 0 cases of Ready shown without proven frames in the tests |

## Report format (after every phase)

DONE · VERIFIED (with evidence class) · FAILED/UNVERIFIED · CURRENT · NEXT, plus the
corpus metric table whenever recognition was touched.

## Runtime map

### Phase 0 findings (2026-12-02)

| Surface | Verified mapping | Remaining evidence |
| --- | --- | --- |
| Installed Windows Daisy | X:/Projects/Apps/Daisy/Daisy.exe is byte-identical to X:/Projects/daisy-android/dist/Daisy.exe (SHA-256 23cb068970162d10d3b7eb204b567e352865a8276d8f6d406d7a49aca0e3a3a0). The package lacks oliver_bridge, oliver_panel, oliver_pill, oliver_wiring, and oliver_process. It therefore cannot launch Oliver through that bridge. | The older backup contains all five modules and matches X:/Projects/daisy/dist/Daisy.exe. The backed-up helper path has not been proven in a live process. |
| Windows Daisy source | Use X:/Projects/daisy, feat/daisy-oliver-desktop, base e1b8ce04c9b40ad2ce9d70238c713a3f4f1089ec. The worktree has local modifications. | A new build needs a feature check for the desktop bridge and the previously requested Inbox removal. |
| Windows Oliver source | Use C:/Users/harsh/Documents/ChatGPT/Oliver, codex/oliver-preview, base 6920539. Preserved all 18 tracked working changes on codex/oliver-voice-repair-checkpoint-20261202 at d2ced57655f4df07680a1415883709071a7e5feb. The working branch and files stay in place. | The versioned preview snapshot identifies Daisy fbf77a4 and Oliver 6920539. That label alone does not map an installed helper process. |
| Android build | Use X:/Projects/daisy-android, feat/daisy-android, base fbf77a4f9405c80799def21779bae63cb7dd5f67. The APK hash is 2e2f5fb4fa5c54d8e46d60ffa2a9f105e2c8f4b239b8d8007748094644db7c03. Its two packaged wake keyword files match the vendored Oliver copy byte for byte. | Android files are untracked on this branch, so the base commit alone cannot reproduce the APK. ADB starts but lists no connected handset. The installed APK hash remains unverified. |

### Sync procedure

1. Make Oliver runtime and shared keyword edits in the canonical Oliver checkout. Record its exact commit and any explicitly approved local changes consumed by a build.
2. Build Windows Daisy from X:/Projects/daisy. Point its helper configuration at the versioned Oliver build or snapshot generated from that source. Check that the executable includes the bridge modules and that the packaged UI can start the selected helper. Check in the same package that the removed Inbox stays gone.
3. Sync the two shared keyword files into the Android worktree's vendored Oliver path from the recorded Oliver source. Run Android prepare-assets.ps1 and compare the files inside the APK with the recorded originals. Record the APK hash and the Android source revision before installing.
4. Keep the staged packages and previous working binaries available for rollback. Approve the cutover separately after checking the packaged flows.

### Baseline results

- **Synthetic test, pass.** All 11 Windows Daisy tests matching test_oliver_*.py passed. These exercise the bridge and UI with fixtures.
- **Synthetic test, fail.** The Windows wake suite accepted the decoy “all over wake up” in Microsoft David Desktop. The suite stopped there.
- **Synthetic test, pass.** Android Gradle test completed for debug and release. The debug result was up to date and the release tests ran.
- **Source and package verification.** Hash and archive checks identify the installed Windows package mismatch and match the built Android APK keyword files to the vendored source.
- **Synthetic test, pass.** The four speech pipeline tests passed using the existing .expo/voice-env. The default Python environment lacked av.
- **Synthetic test, pass.** The automatic microphone suite passed after running with normal Windows PowerShell access. It covered routing, packet order, and wake on synthetic audio.
- **Synthetic test, pass.** The full Daisy verification gate passed with normal Windows access. The first attempt inside the sandbox failed on local approval bridge tests.
- **Unverified.** Live handset and recorded-voice accuracy checks remain open.

Phase 0 has started. Finish the package map before relying on installed results. The synthetic false wake establishes a case to include in the private corpus. It does not measure how often Harsh’s devices falsely wake.

### Windows staging result (2026-12-02)

- Staged from the canonical Daisy working tree at base `e1b8ce04c9b40ad2ce9d70238c713a3f4f1089ec` with its local Oliver changes and the separately staged Inbox removal patch. The installed Daisy executable was left in place for the cutover decision.
- Artifact: `C:/Users/harsh/.codex/visualizations/2026/12/02/01a2350d-cf9d-7963-8ca2-0d3c93ccbbd7/daisy-windows-staging/dist/Daisy.exe`. SHA-256: `5cc7c8317ca863898736a5089da4356b3d694b6ed45115226cc4e5a19da23e19`.
- Stage verification passed compilation and the full Python unit test suite. All 16 checks against the executable's embedded code passed, including the Inbox regression and the Oliver desktop tests.
- The same embedded bridge started the existing `preview-fbf77a4` helper through its normal PowerShell entry point, reached `ready`, and disconnected on shutdown. This handshake used wake and listen disabled. The executable boot path, real audio flow, wake accuracy, spoken commands, Android installed APK identity, and cutover remain open.

### Windows cutover and handset identity (2026-12-02)

- The idle Windows pill shows two centered eyes. The compact clock and legacy idle icon picker were removed from the pill, tray menu, and Settings. Playback and an active focus timer still show their activity. The Inbox remains removed. The canonical Daisy source matches the staged source.
- Installed X:/Projects/Apps/Daisy/Daisy.exe, SHA-256 6543958c52b6954446906434fa63e5cd154305aee7f8603cf32817d9ac53b647. The app reported startup_ready in session 58d8085a48c5. Rollback is X:/Projects/Apps/Daisy/Daisy.before-eyes-20261202-155132.exe. The earlier staged package is archived as Daisy-before-eyes.exe beside the staging folder.
- Full Python verification and 19 packaged checks passed. The package started and stopped the preview helper in isolation. The installed app uses its existing configured helper from the canonical Oliver checkout at C:/Users/harsh/Documents/ChatGPT/Oliver/apps/windows-voice/Start-OliverVoice.ps1, verified from the running PowerShell process with wake enabled.
- The installed handset base APK matches Daisy-v1.0.0-nothing4b.apk, SHA-256 2e2f5fb4fa5c54d8e46d60ffa2a9f105e2c8f4b239b8d8007748094644db7c03.
- The existing Oliver diagnostic independently verified live Windows audio frame delivery from two capture inputs, buffering during decoding, and recognizer cancellation. A real spoken-command result and the scored corpus baseline remain open.

### Windows microphone routing incident (2026-12-02)

- Oliver’s saved input selected the Realtek Jack Mic. Automatic wake reached the address check and rejected the earlier candidates. Two manually started Listen sessions returned to Ready without a speech event or reply.
- A 25-second simultaneous live probe detected 0.00 seconds of speech on Realtek Jack Mic and 14.72 seconds on the Intel Microphone Array. The probe saved only signal statistics.
- Changed only Oliver's saved input to the active Intel array. The previous input was backed up under LocalAppData/Oliver as voice-input.before-array-20261202-161937.txt. Restarted Daisy and confirmed the new array in Oliver's own mic_route event. The Windows input default was left in place.
- The existing Windows voice suite passed against the installed helper's source, including local wake verification, similar-speech rejection, one-turn command fixtures, and synthesized readout. These fixtures do not measure Harsh's live recognition.
- After the switch, Oliver repeatedly detected live speech on the array. Its automatic wake checks still returned rejected_address, with no reply_start or post-switch manual Listen session observed. Test manual Listen with a known spoken command before changing wake rules.

### Wake rejection diagnosis (2026-12-02, after the array switch)

- **Ruled out: input level.** The Intel array endpoint is unmuted at 0.97. After the switch, Oliver's own `rms_peak` reached 5,000–7,900 in windows that still ended in `rejected_address`. Level is not the blocker.
- **Capture code: cleared by a later A/B.** The first independent capture played into the default Headphones endpoint and proved nothing. See "Capture A/B and model swap" below.
- **Cause: the `base` Whisper model mishears far-field "Oliver".** It returns "All of her", "All of them" or "Hey, all of us". `DIRECT_ADDRESS` needs a literal "oliver", so real requests are rejected. A hotword retry on near-miss openings recovered none of the targets, so the wake rules were left unchanged.
- **Candidate fix: `voice-model-small-en`, already present under Oliver/.expo.** On a single synthetic take per phrase in RAW capture, it woke on 3 of 4 targets and 0 of 4 decoys. Decoys included "All of her friends came over yesterday" and "It was all over the news". `base` woke on 0 of 4 offline. Live `base` woke about 3 times in about 18 speaker playbacks. Median wake decode is 2,175 ms for `small.en` and 756 ms for `base` on the i7-13650HX, both above the 500 ms feedback target. The 7,000 ms worker reply timeout still holds. The model path is hardcoded in `LocalWakeVerifier.cs:57`.
- **Not decided: the model swap.** The playback proxy scores easier than Harsh's live candidates: no-speech 0.04–0.20, against 0.3–0.55 for his. The scratchpad `voice-check.ps1` records 20 s of RAW array audio, scores both models on each utterance, then deletes the recording. One run with Harsh's voice decides the swap.
- **Separate open issue.** A `windows_sapi` wake at 10:36:52 ended its listen session 190 ms later, with no command captured.

### Capture A/B and model swap (2026-12-02)

- **Harsh's voice, 20 s RAW take, three requested utterances.** `base` woke on none. `small.en` woke once ("Oliver, Oliver, what time is it?") and misheard once ("or whatever, what time is it?").
- **Three-way capture A/B on four target clips played on Speakers:**

  | Arm | `base` wakes | `small.en` wakes |
  | --- | --- | --- |
  | Oliver `InputEndpoint` as is | 2 of 4 | 3 of 4 |
  | Plus the resampler quality flag `0x08000000` | 2 of 4 | 3 of 4 |
  | Independent ffmpeg dshow at 16 kHz | 1 of 4 | 3 of 4 |

  The capture code and the resampler flag are not the cause.
- **Keyword spotter.** On clean TTS it detected 4 of 4 targets, plus a false hit on "Olive oil". On array audio it detected 0 to 2 of 4. It does not rescue far-field wake.
- **Rejected: hotword bias.** `hotwords="Oliver"` on `small.en` added no wakes and made a false wake ("Olive oil" became "Oliver is good").
- **Changed: `LocalWakeVerifier.Find` now prefers `.expo/voice-model-small-en`** and falls back to `voice-model-base` when the folder is missing.
  - Worker boot is about 1.6 s, against the 5,000 ms limit.
  - A warm addressed check takes about 2.8 s end to end, against the 7,000 ms reply limit.
  - The first, cold check takes about 7.1 s.
  - The real verifier woke on two target clips with the correct request and rejected both decoys ("All of her friends…", "It was all over the news…").
  - Storage grows by 464 MB on disk.
- **Verification.**
  - Speech pipeline unit tests: 4 passed.
  - `tests/faults/windows-voice.ps1` still stops on the pre-existing SAPI decoy "all over wake up". That path never loads the Whisper verifier.
  - The Oliver `verify.mjs` gate could not run: it selected the Node stack, and `pnpm` is missing.
- **Live state.** Daisy restarted at 11:25:42 UTC. The helper loaded `small-en` and routed to the Intel array. Live wake on Harsh's voice is verified once. At 11:31:30 UTC the log shows `address`, then `wake_detected: addressed`, then `reply_start`. Warm checks took 1.1–1.6 s. Four `rejected_address` candidates came in the 17 s before it. Their sources are unknown, so the per-attempt hit rate is unmeasured. Expected result: improved, not reliable.

### Early session end and mic route flapping (2026-12-02)

- **Early end: not reproduced.** At 11:10:54 a wake ended 90 ms after `voice_thinking`, with no `reply_start` and no `vad: error`. `RunCore` always marks `reply_start`, so `reply()` was cancelled. Mid-conversation, only Daisy's `cancel` control cancels that token. Possible Daisy triggers:
  - `_show_voice_activity` while a dialog, task edit or Valorant is active;
  - Esc, scroll or hover-away;
  - a stale `_discard` flag.

  Six hands-off speaker wakes from 11:45 to 11:48 produced two sessions. Both replied and none ended early. Oliver now marks `ui_ack: cancelled` when it receives Daisy's cancel, in `DesktopVoice.ReadControls`. The next early end will show whether Daisy sent it.
- **Route flapping: found.** The logs hold 74 `mic_route` changes between `e6602900` (Intel array) and `9e409166` (Realtek Jack Mic). `MicrophoneRouting.PreferDefaultSpeech` sends the route to the Windows default capture device, still the Jack Mic, whenever that device shows activity with RMS ≥ 80. This overrides the saved array pin. A 3 s sounddevice capture of the Jack Mic peaked at 2,854 RMS with no playback (median 36), and at 3,377 with Headphones playback. Speech spoken while the route sits on the jack is lost.
- **Fixed in code, as Harsh chose.** An explicit `voice-input.txt` pin now outranks the Windows default capture device. `MicrophoneRouting.PreferDefaultSpeech` was replaced by `HonorPin`, and `AutomaticMicrophone` applies it after the speech hold. Without a pin, activity-based routing is unchanged. The Windows default device was left as it was. Trade-off: a newly plugged headset no longer takes over while a pin exists; change the pin to use it. `tests/faults/windows-automatic-mics.ps1` passed all six checks, with its default-headset case rewritten for the pin rule. After the Daisy restart at 11:52:28 UTC, Oliver emitted one `mic_route` (`e6602900`, the array) in about 110 s, covering Headphones playback and Oliver's own replies. Before the change the route flipped every few seconds. A speaker wake at 11:53:33 replied.

## Oliver Jarvis brain, Phase 0 (2026-12-02 to 2026-12-04)

Results per task and decisions D1–D4 (D2: strict 10 MB with typed questions; D3: the Zira Desktop voice) are in `oliver-jarvis-phase0-results.md`.
