# Daisy and Oliver ecosystem implementation plan

## Product goal

Daisy is the existing notification panel across Harsh's devices. On Windows, keep Daisy's pill, eyes, motion, music waveform and expanded view. On the phone, show that same panel and its live state over a private connection. Oliver is the assistant inside the panel.

Use Alexa and Jarvis as behavior references. Alexa sets the bar for wake, natural follow-ups and short spoken replies. Jarvis sets the bar for understanding a goal, assembling the steps, acting across apps and telling Harsh what happened. Daisy's design, data and name stay its own.

The first milestone is a real daily workflow. Harsh can speak at his usual volume, say an app or goal naturally, interrupt or refine the request and see the verified result from either device. Netflix is an acceptance case for a reusable capability. Each new example should expose a missing capability, context or verification rule in the same assistant.

## Experience contract

| Moment | Expected behavior | Evidence |
| --- | --- | --- |
| “Oliver, open Netflix on my browser.” | Accept the whole utterance, resolve Netflix, prefer the current supported browser and verify the Netflix page in that browser. | Test the exact phrase, two paraphrases and an already-running browser. |
| “Actually, use Edge.” | Keep the destination from the previous turn. Identify Edge by name and route the new action there when available. | Test correction after planning, while work is pending and after the first action finished. |
| “Open that project again.” | Resolve the active or saved project, remember only the items Harsh chose to save and ask which project when several match. | Test a retained project, a reset profile and two ambiguous matches. |
| “Wait, stop.” | Cut off the voice and stop any steps that have not started. Report effects that have already happened. | Interrupt a long reply and an action waiting for an app. |
| “What just happened on my laptop?” from the phone | Show the same Daisy activity with results tied to their device. Say when the laptop has disconnected and mark old status with its timestamp. | Compare both views and simulate sleep, reconnect and stale data. |
| “Let me know when the download finishes.” | Create an explicit watch with a stop condition. Send a Daisy notification after observing completion and retire the watch. | Test completion, cancellation, failure and expiry. |
| “Go ahead and send it.” | Resolve the active reviewed draft and invoke the named send capability only after Harsh's explicit confirmation. | Test an edited draft, the wrong conversation, expired review and a retry. |

### Voice and conversation

- Listen locally for the wake phrase when feasible. Support one-breath requests, a short pause after “Oliver,” follow-ups, corrections, interruption and normal resting volume.
- Show listening as soon as the wake is confirmed. Keep the quiet male voice and silent wake. Preserve the audio stream across reply boundaries. Test speakers, headphones, earbuds and the laptop mic with switching and disconnects.
- Give immediate visual feedback as soon as each state is known. Measure the last word to the first visible response, the first audible response and the verified effect separately. Record cold and warm median and 95th-percentile timings. Text rendering, speech decoding, model planning and the app's own startup have individual timing spans.
- Initial responsiveness targets are 150 ms from confirmed wake to the listening state, 500 ms from the end of a clear request to the first feedback for a warm local action, and 200 ms from detected interruption to stopped playback. Measure at the 95th percentile. For requests that depend on a network or another app, give early feedback once work starts and report verified completion separately.
- Carry context for “it,” “there,” “the same thing” and “on my laptop” within a conversation. Retain saved defaults and projects only through an explicit setting or instruction, with a way to see or remove them.
- Test Harsh's own casual wording, names, background audio and mixed Hindi and English where used. Build the phrase set from real work habits with his approval. Keep generated and volunteered test speech separate from everyday microphone use.

### Daily action coverage

| Area | Initial capability family | Workflows to validate |
| --- | --- | --- |
| Desktop and browsing | Discover, open, focus, close and verify a named destination | Brave or Edge reuse, Netflix, YouTube, Figma and a work project, closing the foreground window and preserving save prompts. |
| Media | Resolve media, select the player, play, pause, skip and report playback | Named songs or playlists, Spotify Liked Songs, choosing between same-title videos, truthful playback confirmation. |
| Writing | Find the intended composer, format text and create an editable draft | Claude prompts, Discord and WhatsApp replies, new paragraphs, labelled fields and composer changes. |
| Downloads and work status | Read source state, track a job and report a verified result | Brave download size, Steam download versus patching, build outcomes, Loom automation status and approvals where connected. |
| Projects and files | Open configured projects and authorized file locations, find selected items and summarize them | Start a design session, find the latest brief, bring up a selected file on the appropriate device. |
| Productivity | Create explicitly requested reminders, timers and reusable routines | A client work routine, joining a meeting link, checking scheduled work across laptop and phone. |
| Shared Daisy panel | Share the panel's current state and receive supported requests from paired devices | Same notification ID, time and read status, same task result, availability and action state. |

## System design

1. **Daisy shell.** The native Windows panel owns drawing, focus behavior, notification presentation, sound routing and media display. Daisy exposes a small snapshot and change stream of the panel state for the phone. The phone shows the same panel from a private, paired route and reports stale state if the connection drops. Device permissions decide what the panel can control.
2. **Oliver conversation.** Audio input, endpoint detection, transcription, intent, action execution and readout are separate boundaries. Keep one active conversation per device, plus a minimal session record containing selected device, app or object and current request. Speech always has a path to stop.
3. **Capability catalog.** Every action has a stable ID, typed parameters, target device, required permissions, cancellation behavior and a check for success. Examples are OpenWebsite, FocusWindow, CloseWindow, DraftInComposer, ReadDownload and WatchTask. Each adapter exposes observed state separately from proposed work. Start with the current Windows helper as a behavioral reference and move budget-critical device actions to the native path.
4. **Goal planning.** Use a fast path when an intent and target are unambiguous. The AI planner handles paraphrases, references and multi-step work by selecting catalog actions and filling typed inputs. Align it to what Harsh permits and what devices report. Resolve uncertainty with a short question, verify prerequisites and recompute a bounded plan when a step fails. Treat content from apps, notifications and websites as data for the requested goal.
5. **Device routing and activity.** Reuse the private paired-host contract. Send work to the explicitly named device or the device that owns the selected app, file or workflow. Device discovery exposes current capabilities, connection and lock state. Keep a durable request ID and state transitions through accepted, waiting, running, verified, failed or cancelled. A reconnect may refresh state or resume an eligible step, with expiry and duplicate protection.
6. **Memory and privacy.** Keep live microphone audio in bounded buffers. Share only the context a requested action needs, using an authenticated session. Store useful preferences and task receipts with a delete path. Status access is read-only by default. Actions that send, publish, delete, spend or change device permissions use a distinct confirmation.
7. **Host decision.** The leading candidate is a native device path paired to a private host for open-ended speech and reasoning. Compare it with a local-only prototype using the same tests and show the host's separate cost, latency, privacy and availability. Harsh approves the hosting boundary before any remote model receives personal audio or app data. Common local actions continue through the local path where supported.

### Resource contract

The combined ceilings for Daisy and Oliver are 10,000,000 bytes of peak RAM and 100,000,000 bytes of installed storage on each personal device. Count every enabled local helper plus runtime assets, caches, dependencies and models owned by the product. Measure peak working set and peak private commit with child processes, device services activated for the feature and incremental phone viewer memory. Report graphics memory and paging behavior alongside the numbers. Measure a separate host as a separate deployment by agreement.

Use release hardware and the same idle and active scenarios for each design. Include boot, wake listening, soft voice, overlapping media and speech, opening the expanded view, an app action and live phone mirroring. Show the full release measurement before declaring the target met.

Last measured Windows reference data has the helper near 99 MiB working set and the packaged Daisy executable at 74,951,228 bytes. The native pilot measured 12.12 MB while capturing audio and 9.83 MB in a capped detector experiment. The native experiment leaves full voice, planning and shared-panel performance open.

## Milestones and acceptance

### M0 — Recover the agreed scope and record the baseline

- Reverse the standalone phone prototype changes in the current working tree, preserving the existing pairing work and installed Windows Daisy settings.
- Map the source and launch path of the installed panel, helper, speech worker and existing device pairing. Use prior benchmarks as historical context and record the current running process tree and install bytes before changing the executable.
- Add or confirm an isolated scenario for each existing feature promised by the plan. Keep the current package available while measuring the replacement. Record existing gate failures and their cause.

Exit with a reviewed baseline and a changed-file list scoped to the agreed product.

### M1 — Prove an everyday action through the assistant

- Implement trusted website navigation through the existing voice path. Route Netflix and related destinations through the same typed website capability and reuse the existing browser resolver.
- Test ordinary wording, named browser selection, unknown or negative requests, a protected destination allowlist and a browser failure. Verify the tab in an isolated signed-out browser profile. Leave an auditable result for opening, failure or an unverified page.
- Keep this slice usable in the installed helper while the native replacement is developed. Record the helper's measurements against the release target.

Exit when “Oliver, open Netflix on my browser” and its paraphrases traverse voice intent, browser routing and observed result.

### M2 — Prove the native panel and voice budget together

- Port the validated shell from the current native preview and compare the compact and expanded states with the installed design at multiple display scales.
- Run stable hover, the actual playback spectrum, one complete voice turn, interruption and a verified website action alongside the core notification panel. Sample both memory counters during the complete workload.
- Keep wake detection and the listening state on the native device path. Benchmark a native wake-to-action path for common local actions before choosing how to handle open-ended speech. Run the original and candidate speech paths on the same quiet, noisy, one-breath and interruption fixtures. Measure physical microphone, speaker and Bluetooth behavior on real devices before rollout.
- Treat scope reduction as a product decision, including any change to the voice quality, visuals, memory limit or feasible offline behavior.

Exit with measured resource and visual parity evidence or measured constraints that need an architecture decision.

### M3 — Build contextual planning and daily workflows

- Build a small provider-independent interface for intent and plans. Test against a fixture and a held-out phrase set. Require exact capability, target and evidence in the planner output.
- Implement context for the active app, project and recent result. Add the action families in order of actual frequency. Validate the matched browser/media title, the destination composer and progress freshness as separate checks.
- Add step cancellation, waiting, interrupted actions and retries. Run mixed-tool workflows with missing apps, ambiguous contacts, multiple browser windows and partial failures.

Exit when new phrasings and tested multi-app workflows work through reusable actions with truthful reports.

### M4 — Share the panel on a real phone

- Bring the existing view to a paired handset via the private route. Verify dimensions, readability, live updates, connection state and matching notifications side by side with the Windows panel.
- Enable requests from the panel using device availability and capabilities. Verify phone-to-laptop and laptop-to-phone actions that the devices actually support. Test queued requests while a device is asleep, locked sessions, reconnect, expiry and revocation.
- Measure incremental memory and storage on the actual phone with the panel visible and during an action.

Exit when the same Daisy panel and verified work appear on both devices and the device budget evidence passes.

### M5 — Release and continue by capability

- Run the full repository gate, runtime checks, screenshot comparison, resource profiles and device workflow suite. The repository gate previously stopped at missing link.exe and must be rerun with a working linker.
- Replace the local release only after the complete feature set passes the caps and daily tests. Keep rollback evidence and known limitations with each release. Add new capabilities by measuring, validating and shipping one working family at a time.

## Project map

- Daisy's Windows panel and native prototype are in the Daisy project. Start with native/README.md for resource evidence and known gaps.
- Oliver's voice and Windows adapters are in apps/windows-voice. The voice fixtures are in tests/faults. COGNITION.md, DEVICE_ARCHITECTURE.md and MODEL_STRATEGY.md describe the existing planning and pairing boundaries.
- The general assistant and the native budget are separate acceptance gates for one product. A feature can be verified on the current build while the replacement is measured against the release ceilings.

## Resumption checkpoint

- Restored the source files changed by the standalone phone prototype and kept the installed Windows settings. The shared panel still needs a test on a paired handset.
- Reloaded the installed Daisy with the updated helper. The spoken Netflix fixture passed, the browser correction retained the destination, and a signed-out Brave session opened and verified Netflix in its original window.
- The existing native panel peaked at 8,110,080 bytes across its headless playback, hover, calendar and system checks. The current installed helper alone showed 100.6 MiB of working set after reload. Measure the native panel and a full voice turn together next.

### Combined Windows baseline

Four real-time synthetic turns used the native preview, current local speech model, spoken acknowledgment rendered to a wave stream and a verified tab in an isolated Brave profile. The pill expanded around the same center and returned to the original bounds each time. The harness samples concurrently every 50 ms. Physical audio, Brave, test compilation, GPU memory and detached OS services are outside this baseline.

| Measure | Observed |
| --- | ---: |
| Native panel peak working set | 8,065,024 bytes |
| Python recognizer peak working set | 330,706,944 bytes |
| Combined sampled peak working set | 445,472,768 bytes |
| Combined sampled peak private commit | 2,049,355,776 bytes |
| Install subtotal | 447,197,479 bytes |
| Last spoken sample to feedback | 1,039–1,196 ms |
| Last spoken sample to verified browser tab | 2,383–3,218 ms |

Both budget gates fail. The recognizer dominates memory and takes 702–836 ms after the input segment ends. The native window redraw takes 2–4 ms once wake and transcription are available. Prioritize moving wake and common local actions off the PowerShell and Python speech stack. Retain this benchmark as the reference for response time and verified action behavior.

From the Oliver checkout, run the fixture against a built Daisy native preview. The report is written even when the budget check fails.

```powershell
python.exe ./tests/faults/windows-native-voice-budget.py 'X:/Projects/daisy/dist/native/DaisyNative.exe' "$env:TEMP/daisy-oliver-budget.json" --enforce-budget
```

### Native Notepad action pilot

The native panel and acoustic matcher opened and verified a disposable Notepad document. The fixture accepted 15 of 18 command clips from two synthetic voices and rejected all 54 negative clips. The executable and acoustic profile used 82,652 bytes. The unforced test reached 15,958,016 bytes of working set during Windows app launch. The opt-in Windows working-set limit held the same fixture to 9,838,592 bytes with 2,531,328 bytes of peak private commit. In that run, available PCM reached rendered feedback in 4.44 ms and a verified Notepad window in 327 ms. These timings start after the clip is available.

Using only the other synthetic voice as reference recognized 2 of 18 requests. Next, connect real microphone capture to the native matcher, then add readout and test the whole active turn under the same resource gate. Compare speaker-independent recognition and local enrollment against varied human speech and background audio before enabling continuous wake. Keep the Python and PowerShell reference path available during the migration.

### Live Windows capture checkpoint

Connected the Windows capture stream to the native matcher. The Realtek Jack Mic and built-in microphone array each delivered over three seconds of PCM without a discontinuity while a prerecorded command drove and verified Notepad. Peak resident memory with the Windows limit was 9,842,688 bytes across the two named cases. The unforced microphone-array run reached 18,132,992 bytes. The benchmark counts the prototype process. Incremental memory in Windows audio services remains unmeasured.

Streaming replay accepted 16 of 18 commands, including all six quiet clips, with no false actions in 54 negatives. An unfamiliar synthetic voice still reached only 2 of 18. Before enabling live actions, benchmark a small speaker-independent recognition path or local enrollment against ordinary human speech. Verify real microphone-to-readout latency, device changes and Bluetooth in the full voice loop.

### 2026-11-30 Desktop receiver, Loom bridge and Windows controls checkpoint

- Repaired the live Windows receiver (`AudioBacklog`, 75 frames / 1,500 ms / 48,000 PCM bytes) with speech-aware silent-frame eviction, capture-time render loopback echo alignment, speech-protected background noise estimation, silent wake transitions, and single-execution barge-in/correction/stop handling (`docs/superpowers/plans/2026-11-30-oliver-rapid-commands-and-controls.md`).
- Connected read-only Loom automation and client/lead Gmail metadata summaries (`LoomVoiceStatus`, `X:/Projects/loom/src/voice-readout.mjs`), foreground-verified app activation, Brave multi-window/tab switching, Windows audio/brightness/confirmed-power controls, and Steam manifest-validated game selection.
- Measured active install subtotal at 522,798,910 bytes (74,955,798 B Daisy active install + 400,925 B helper scripts + 299,671,174 B `.expo/voice-env` + 147,771,013 B `.expo/voice-model-base`), leaving the 10 MB RAM / 100 MB storage release gate open for the M2/M5 native-shell + private-host split while keeping Daisy's visual design and local Whisper accuracy intact.

