# Daisy native preview

The desktop runtime budget is 10,000,000 bytes. The install ceiling is
100,000,000 bytes. Development tools and build caches stay outside the install.
An app passes the runtime gate only when both peak private commit and peak
working set stay below the cap. Include helpers for every enabled feature.
Track graphics memory separately. A child process or Windows speech broker
does not make the memory cost disappear.

This preview uses one native Win32 process and GDI drawing. It contains Daisy's
clock pill, the centered hover transition, battery status, a focus timer,
Windows playback controls and app shortcuts, a month calendar and a System page. The preview runs
without Python, Qt, PowerShell, a browser runtime or an AI model. The existing
Daisy install remains the reference for feature parity.

The executable starts through the Windows entry point and has no direct
C runtime import. Single line labels use GDI text drawing. Labels that exceed
their box use the Windows ellipsis renderer. The display thread has no text
entry and opts out of Windows text composition. Put future text entry windows
on a thread with composition enabled.

## Build and check

From this directory, run `./build.ps1 -Zig C:/path/to/zig.exe` on Windows with
Zig 0.15.2. Run `powershell -NoProfile -File ./check.ps1` to build, check
layout and sample the process.
Open `../dist/native/DaisyNative.exe` for the standalone preview.
Right-click the pill for controls. Hover it to expand.
Use **Previous**, **Play / pause** and **Next** in Now to control playback.
Daisy sends the same dedicated Windows media keys as a physical keyboard. The player
Windows selects handles them. The preview has no track metadata, timeline,
or player selector. The regular checks verify the key pairs without sending
them to the desktop.
For a live check, run `python ./check_player.py ../dist/native/DaisyNative.exe`
with the legacy development environment. It verifies delivery to a muted
test player, and runs only when Windows has no other media sessions.
Open **Calendar** to browse months or return to **Today**. Open **System**
to see CPU, memory, system drive and power. Daisy samples CPU and memory
once a second on that page and refreshes the drive every five seconds.

The shortcut menu opens **YouTube** in Brave and **Spotify** or **Liked Songs**
in the desktop player. If Daisy cannot launch the desktop Spotify handler,
it opens the Spotify destination in Brave. These shortcuts open the selected
page. The playback controls in **Now** act on the player selected by Windows.

## Microphone and wake-word benchmark

Close the native preview before measuring and leave the desktop visible.
The benchmark uses the same native pill and opens the default Windows input
in shared mode for five seconds per usable capture route. It discards the mic
samples. `-Wake` uses synthetic clips from installed English Windows voices
and keeps the microphone closed. Logs and the results go under
`dist/native-audio-probe`. The scripts compile separate test executables.

```powershell
powershell.exe -NoProfile -File ./probes/measure_audio.ps1
powershell.exe -NoProfile -File ./probes/measure_audio.ps1 -Routes endpoint -Arch x86
powershell.exe -NoProfile -File ./probes/measure_audio.ps1 -Routes endpoint -SuppressText
powershell.exe -NoProfile -File ./probes/measure_audio.ps1 -Wake
```

| Probe on Harsh’s laptop | Peak working set | Result |
| --- | ---: | --- |
| 64-bit event-driven capture | 11.22–12.58 MB | Received 499–500 packets over five seconds |
| 64-bit raw event-driven capture | 11.24–11.30 MB | Received 498–500 packets |
| 32-bit event-driven capture | 11.65–11.75 MB | Received 500–501 packets |
| 64-bit capture with label drawing suppressed | 11.05–11.79 MB | Received 499–500 packets |
| Direct default-interface activation | 11.26 MB | The stream setup returned `E_NOTIMPL` |
| Windows recognizer with an “Oliver” grammar and two similar phrases | 41.0 MB | Recognized 1 of 4 wake clips and rejected all 4 similar-phrase clips |

The 64-bit endpoint path already exceeded the cap during activation, before
it read a single packet. A smaller wake-word model could reduce the
recognizer cost, and capture would still need more headroom. The
synthetic clips test basic recognition and similar phrases. Microphone
switching and recognition of the owner’s voice require separate live checks.
See [Windows shared audio streams](https://learn.microsoft.com/en-us/windows/win32/api/audioclient/nf-audioclient-iaudioclient3-initializesharedaudiostream)
and [microWakeWord](https://github.com/OHF-Voice/micro-wake-word).

### Combined capture and detector workload

These commands run the visible pill for 30 seconds, open and close its
System and Calendar views, and count capture packets, discontinuities and
page faults. The second run also applies Windows’ hard resident-memory limit
before the window starts and evaluates the native fingerprint detector on
synthetic clips during capture. Results use the peak working set and peak
private commit reported by Windows. The limit lets Windows evict idle
pages and can increase page faults. [Windows working-set controls](https://learn.microsoft.com/en-us/windows/win32/api/memoryapi/nf-memoryapi-setprocessworkingsetsizeex)

```powershell
powershell.exe -NoProfile -File ./probes/measure_audio.ps1 -Routes endpoint -CaptureSeconds 30 -ExercisePanel
powershell.exe -NoProfile -File ./probes/measure_audio.ps1 -Routes endpoint -CaptureSeconds 30 -ExercisePanel -LimitResidentMemory -WakeWorkload
```

| 30-second test | Peak working set | Capture packets | Discontinuities | Panel cycles |
| --- | ---: | ---: | ---: | ---: |
| Capture with the native panel | 12.12 MB | 3,000 | 0 | 45 |
| Capped capture, native panel and 120 detector evaluations | 9.83 MB | 3,000 | 0 | 45 |

The second run peaked at 2.08 MB private commit. The longest interval
between processed packets was 16 ms. Each acoustic fingerprint takes
2,856 bytes. Dynamic time warping aligns the parts of the word when the
same phrase is spoken at different speeds. [Spoken-word template alignment](https://doi.org/10.1109/TASSP.1978.1163055)

To reproduce the separate synthetic recognition check, build the detector
as a test DLL and run the Python harness. The harness needs only the Python
standard library.

```powershell
$test = Join-Path $PWD.Path '../dist/native-audio-probe/fingerprint'
$null = New-Item -ItemType Directory -Path $test -Force
$zig = Join-Path $env:LOCALAPPDATA 'DaisyNativeTools/zig-x86_64-windows-0.15.2/zig.exe'
$dll = Join-Path $test 'wake_fingerprint.dll'
& $zig cc -target x86_64-windows-gnu -Os -shared '-Wl,--export-all-symbols' ./probes/wake_fingerprint.c -o $dll
powershell.exe -NoProfile -File ./probes/wake_fixtures.ps1 -OutDir (Join-Path $test 'synthetic')
python ./probes/check_wake_fingerprint.py $dll (Join-Path $test 'synthetic') (Join-Path $test 'results.json')
```

With a reference from the same synthetic voice, the detector recognized
all 6 quiet or speed-varied wake clips and rejected all 48 negative clips.
With a reference from the other voice, it recognized 3 of 8 wake clips and
falsely accepted 1 of 64 negative clips. The workload test uses synthetic
audio for the detector while live mic packets are discarded. Real speech,
background audio and device switching still need separate tests before the
detector can wake the installed app.

### Native command and verified action

The opt-in command fixture recognizes three variants of an addressed Notepad
request in prerecorded 16 kHz audio. It compares small acoustic templates
against both command and confusable speech examples, and only opens the fixed
Windows Notepad executable. It opens a uniquely named test document, verifies
the document title and process in Windows, and checks the pill's position
before and after the action. Python and PowerShell prepare and check the fixture.
The measured runtime is one native Daisy process.

```powershell
powershell.exe -NoProfile -File ./probes/check_command_action.ps1 -ReportDir "$env:TEMP/daisy-command-unforced"
powershell.exe -NoProfile -File ./probes/check_command_action.ps1 -ReportDir "$env:TEMP/daisy-command-capped" -LimitResidentMemory -EnforceBudget
```

| Notepad action with the native panel | Unforced | Windows resident limit |
| --- | ---: | ---: |
| Peak working set after preparing input | 8.33 MB | 8.33 MB |
| Peak working set after rendering feedback | 9.31 MB | 9.31 MB |
| Peak working set after the action | 15.96 MB | 9.84 MB |
| Peak private commit | 2.54 MB | 2.53 MB |
| From available PCM to feedback | 4.04 ms | 4.44 ms |
| From available PCM to verified Notepad | 381 ms | 327 ms |
| Turn page faults | 2,054 | 2,752 |

The executable and acoustic profile contain 82,652 bytes combined. Two
synthetic voices supplied the examples. Testing the same voices at separately
generated speeds and quiet levels recognized 15 of 18 requests, with no
launch decisions in 54 negative cases. One accepted clip ran the live Notepad
action. Using the other voice as the sole reference recognized only 2 of 18
requests, so this fixture cannot establish speaker-independent recognition.
Test the live microphone, quiet human speech, and spoken readout together to
determine whether the full runtime can meet the cap.

### Live microphone and command stream

The opt-in fixture can open the Windows default input or a named capture
device. The native capture thread passes 16 kHz mono samples to the same
streaming segmenter and classifier used by the replay. It stores only counts
and timings in the report. The Notepad action starts from the prerecorded
fixture while the physical mic remains open. Live matches report counts in this
test build.

```powershell
powershell.exe -NoProfile -File ./probes/check_command_action.ps1 -ReportDir "$env:TEMP/daisy-live-mic" -LiveCapture -InputName 'Microphone Array' -LimitResidentMemory -EnforceBudget
```

| Input | Packets | Discontinuities | Largest observed gap | Peak working set |
| --- | ---: | ---: | ---: | ---: |
| Realtek Jack Mic with resident limit | 341 | 0 | 16 ms | 9.84 MB |
| Built-in microphone array with resident limit | 340 | 0 | 16 ms | 9.84 MB |
| Built-in microphone array, unforced | 343 | 0 | 16 ms | 18.13 MB |

The two capped runs verified Notepad in 374–376 ms after the prerecorded PCM
was available. The executable and acoustic profile totaled 86,748 bytes. The
replay check accepted 16 of 18 commands, including all six attenuated quiet
clips, and rejected 54 negatives. Using the other voice as the only reference
accepted 2 of 18. Initial real-speech accuracy, Bluetooth input, device switching,
spoken readout and the audio service's incremental memory remain to be tested.

## Oliver brain and voice budget (Phase 0, 2026-12-02 to 2026-12-04)

Oliver's brain is Harsh's local Qwen (`qwen3.5:9b-q4_K_M`) in the shared Ollama service, which
also runs his automation. That service is the one exception to the runtime gate (D1): report it
separately on every run, never inside the totals. With Qwen loaded it peaked at 3.26–3.36 GB
working set and 8.75 GB private commit, and Qwen held about 3.5 GB of VRAM. Idle, it used 12.6 MB
and 79.6 MB. For comparison, today's Daisy and Oliver peaked at 848.6 MB working set and 4.32 GB
private commit summed over their processes while idle.

Of the voices measured, only in-process SAPI with the Zira Desktop voice keeps a full Oliver turn
in one native process under the gate (D3). OneCore David and Zira are installed but were not
measured. With the working-set cap on, the command fixture peaked at 3.17 MB private
commit at base, 3.75 MB with the Qwen request and 6.94 MB for a full turn with Zira. David Desktop,
the Windows default, reached 11.67 MB and OneCore Mark 10.15 MB, so select
`TTS_MS_EN-US_ZIRA_11.0` explicitly and never the default voice. The cap holds the working set at
9.85 MB or less but does not lower private commit. No capture discontinuities were seen.

Voice input is the wake word plus enrolled commands; open questions are typed in the panel (D2,
Harsh, 2026-12-04). Every Whisper engine needed 0.67 GB of private commit or more on Harsh's
voice, and Windows dictation got 99% of words wrong. The wake detector's accuracy on Harsh's real
voice is not measured yet. Results: `../docs/oliver-jarvis-phase0-results.md`.

## Migration

- Keep the compact and expanded hover geometry anchored to one monitor center.
  Exercise narrow displays, DPI changes, fullscreen windows and repeated hover.
- Port media details, notification and permission flows, then settings,
  tasks and the calendar agenda, weather, mode recovery and the file shelf.
  Check each feature against its legacy behavior and the process budget before
  enabling it. The optimized shell peaked at 6.91 MB visible and 7.56 MB
  during the screenshot checks. Factory activation alone underestimated the
  real cost. The visible shell reached 15.90 MB asking Windows for the current
  media session even when the session was empty. Checking the notification
  listener's access status reached 10.98 MB without reading notifications.
  Running both operations reached 16.66 MB. These probes are outside the
  shipped preview.
- The native music shortcuts and menu peaked at 8.66 MB of working set
  across the checked states. Native UI Automation reached 16.27 MB finding
  a YouTube result. Microsoft Active Accessibility reached 12.17 MB without
  finding a playable result. Song selection stays on the installed voice path
  while the native preview reaches the destination pages through app launches.
- Measure capture, a small dedicated “Oliver” wake detector, speech recognition
  and readout separately. An isolated keyword recognizer and free dictation
  require different models. On this laptop, Windows Speech API reached
  16.36 MB of working set loading dictation before opening a microphone.
  WinMM reached 11.85 MB while capturing a 100 ms frame, and direct Core
  Audio capture reached 10.86 MB even when built without the C runtime.
  With the optimized shell, opening Core Audio and discarding one capture
  packet reached 11.10 MB visible. Those measurements precede any wake or
  speech recognition. Check a lighter audio path with the shell before
  enabling wake detection.
- Keep local app actions deterministic: fixed commands run before the brain is
  asked. The only language model is the shared local Qwen above. Do not
  enable a network speech provider by default; it needs the owner's choice
  because voice data would leave the PC.
- Migrate settings and replace the installed app only after feature parity,
  budget checks for active states and an install rollback check.

References inspected: [Loadbar](https://github.com/Vorta/Loadbar) draws and
samples on demand. [WinNetMeter](https://github.com/pyed/WinNetMeter) uses a
native overlay and yields to fullscreen windows. [Micro Speech](https://github.com/tensorflow/tflite-micro/tree/main/tensorflow/lite/micro/examples/micro_speech)
demonstrates small keyword models. No reference code or model is bundled.
