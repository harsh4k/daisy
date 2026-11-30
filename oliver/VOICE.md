# Voice

## Windows wake word

Run from a Windows terminal:

```powershell
powershell.exe -NoProfile -File .\apps\windows-voice\Start-OliverVoice.ps1
```

Say **“Oliver, wake up”**, pause for the tone, then speak one request. The console shows **Listening for one request** if the tone is inaudible. Oliver displays the draft transcript, closes the request window after one utterance or eight seconds, and goes back to waiting. Press **Ctrl+C** to stop the listener. The console keeps the displayed transcript in its scrollback.

The listener uses the installed offline Windows desktop English speech recognizer. It checks the active microphone inputs exposed by Windows and switches when another input is substantially louder or the current one disconnects. This lets you move between the laptop microphone, a wired headset, and Bluetooth earbuds that Windows exposes as an input. Check **Settings → Time & language → Language & region** for an English language pack with Speech, and **Settings → Privacy & security → Microphone** for desktop app microphone access. The listener writes no audio files. Audio and transcripts stay on the laptop until you explicitly send a reviewed prompt.

## Send a voice task

Start the coordinator and Windows worker, and enroll a separate `owner_client` credential for this terminal under the same owner as the worker. The [local task API guide](docs/OLIVER_LOCAL_TASK_API.md) has the enrollment and startup commands.

```powershell
powershell.exe -NoProfile -File .\apps\windows-voice\Start-OliverVoice.ps1 -TaskMode
```

Paste the owner-client credential at the masked prompt. Oliver uses the only enrolled Windows executor if there is one. If it lists multiple IDs, restart with `-ExecutorId <id>`. For a private host, add `-TaskOrigin https://<your-oliver-host>` and use its trusted HTTPS address.

Say **“Oliver, wake up”**, wait for the tone, then say **“Open Notepad.”** Review the transcript and executor. Press **Y** to send, or **N** or **Esc** to discard. The review expires after 15 seconds. The host receives only the action and IDs. Oliver checks briefly for a verified result, and the paired phone shows the same request in recent tasks. **Ctrl+C** stops listening. Manage any task already sent in the paired task interface.

Oliver shows the result in the terminal and reads it aloud with the default Windows voice. It reports when Notepad opened or was already open. If it is still waiting for the worker, it reads the last known status. Add `-Quiet` for text-only results. The microphone stays closed during the readout. **Ctrl+C** interrupts playback and ends the listener.

If submission is unconfirmed, repeat **“Open Notepad”** and approve the retry in the same terminal session. Oliver reuses the request ID so the host can return the original task instead of making another. Check recent tasks before resubmitting from a new session.

## Daisy desktop pilot

In an Oliver-enabled Daisy build, open **Oliver → Choose helper…** and choose
this checkout's [Start-OliverVoice.ps1](apps/windows-voice/Start-OliverVoice.ps1).
With **Wake phrase** on, say “Oliver.” The compact pill shows when Oliver is
listening, thinking, or speaking. Continue speaking after the reply. Say
“stop listening” or pause to return to waiting for the wake word. You can say
“wait” while Oliver speaks, or interrupt with a new request. Daisy and the
console listener share one microphone session. Stop the console listener before
opening Daisy's.
Oliver uses the Windows default input during quiet periods and follows clear
speech from another available microphone. It keeps the active input when
signals are comparable and checks for connected devices once a second.

When the local Windows voice environment and Whisper Base model are available
at `.expo/voice-env` and `.expo/voice-model-base`, Oliver checks speech for its
name and transcribes Daisy commands on this PC. Say “Hi Oliver” for a spoken
greeting, or say “Oliver, can you open Calculator for me?” in one sentence.
Oliver processes the request as soon as you finish speaking. The speech worker
starts loading during the utterance and exits after 12 seconds of inactivity.
Windows speech is available as a fallback. Oliver asks a spoken follow-up when
it needs more detail during a conversation. The desktop listener adapts to
background levels, preserves softer words after “Oliver,” and adjusts quiet
and loud speech before transcription. Daisy uses
Microsoft David at a gentler rate and volume when that voice is installed.
The Daisy pill shows when the mic is ready. Continue speaking after Oliver's
reply to give another request in the same conversation.

Oliver acknowledges direct app requests aloud and then opens the matching app.
Say “close Brave” or “close this window” to ask Windows to close a window.
If several Brave windows are open, Oliver can close the one in front. Apps
still show their normal save prompts if a window has unsaved work.
General chat is paused during the desktop memory rebuild. Desktop requests in
this mode do not start a local language model.

Say “open Brave, then open YouTube and play Moonlight Sonata” to play a video,
or say “Oliver, play Sunflower on YouTube on browser” to route the title to
YouTube in Brave in one turn. You can also say “I’d like to hear Sunflower on
YouTube through Brave.” Add the artist to distinguish songs with the same name.
For an unqualified YouTube request, Oliver uses the foreground Brave, Chrome,
or Edge window when available, then looks for a running browser.
Say “Oliver, open Netflix on my browser” or “pull up Netflix.” Oliver uses
the current supported browser and checks for the Netflix page after opening
the tab. Follow with “actually, use Edge” to open the same site in Edge.
Say “open YouTube and search for the channel Veritasium” or “find Stranger
Things on Netflix.” If the site is already selected in a supported browser,
Oliver verifies the search in that tab. A combined open-and-search request
can open directly to the results. Say “open Instagram” to open the site.
Say “open YouTube” and name the song in your next turn. Say “put on Bohemian
Rhapsody on Spotify” to play an exact match in Spotify. “Open Spotify and play
my library” plays Liked Songs. If you say “play this music” without a recent
search, Oliver asks what to play. You can also say “next track” or “previous
track” to control the active Windows player. If Oliver can open the results but
cannot verify a playable match, it says so aloud.

Say “open Claude and draft a prompt: explain tides” to fill an empty verified
Claude composer. Say “open Discord and text Jordan,” then dictate the message
when Oliver verifies the chat. An existing draft stays available for review.
Say “write a WhatsApp message: I'll be there at six” with the right chat open. Use “type”
followed by your draft in a focused writing field. Say “new line” or “new
paragraph” to format the draft. Review the draft in the app before sending.
The separate “ask Claude to” command submits to the configured Oliver host and
reads the result aloud.

Phone alarms, phone calls, and Notion edits need an enabled connection for the
selected device or workspace. [Phone readiness audit](docs/DAISY_PHONE_AUDIT.md)

Say “what's still downloading?” to hear progress from Brave and Steam, or ask
about either app by name. Ask “how much is left now?” in the same conversation
to refresh the answer. Oliver uses the latest reported byte counts and
distinguishes Steam downloads from patching, verification, and pauses.
If Brave's Downloads page isn't already visible, Oliver opens it in a tab in
the running browser to read live progress.

To enable requests to your existing Oliver host, run this in an interactive
Windows terminal and enter an enrolled owner-client credential at the masked
prompt. Add the executor ID if the owner has more than one Windows worker.

```powershell
powershell.exe -NoProfile -File .\apps\windows-voice\Start-OliverVoice.ps1 -ConfigureDaisy
```

For a private host pass `-TaskOrigin https://<your-oliver-host>`. Daisy starts
the helper without a credential on its command line. Oliver reads an encrypted
Windows credential in the current user's profile. Microphone audio is processed
on the laptop. Only a confirmed Claude prompt goes to the paired host.
[Local Windows task setup](docs/OLIVER_LOCAL_TASK_API.md) ·
[Claude provider setup](docs/OLIVER_CLAUDE_RUNS.md)

## Phone push-to-talk

In the paired phone app, tap **Record voice command** and say “Open Notepad.” Tap **Stop recording** or let the 10-second limit stop capture. Tap **Transcribe recording** to send the clip to your paired Oliver host, or **Discard recording** to clear it locally. Edit the draft if needed, then tap **Send task**. The transcription request never creates a task by itself.

The app discards an in-progress capture when it goes into the background. Android and iOS use a temporary cache file while recording and remove it when capture finishes. The host processes the clip in memory and returns the English transcript. When the speech service is unavailable, type the command instead. An always-on host can transcribe and accept tasks while the Windows laptop is off. Those tasks wait for Windows to reconnect.

### Hear a task result

Under **Recent tasks**, tap **Read aloud** on a task to hear its status. A waiting task reads as waiting, and cached results start with “Last known status” when the host is unreachable. Tap **Stop reading** to interrupt. Playback also stops when you leave the app and stays separate from recording.

Readout uses your device’s English speech engine, with no request to the Oliver host. On iPhone, check that Silent Mode is off if you can’t hear speech. The written status remains on screen. [Expo Speech documentation](https://docs.expo.dev/versions/v58.0.0/sdk/speech/)

Turn on **Auto-read voice results** under **Recent tasks** to hear the outcome of new requests that start as voice transcripts, including transcripts you edit before sending. The switch starts off. The phone saves it with the pairing and keeps track of eligible tasks if an acknowledgement is lost or the app closes. An outcome can play when you return to the Windows tab and it receives a fresh host update.

Automatic readout waits while you’re recording or another readout is playing. Each eligible result gets one automatic playback attempt. **Read aloud** remains available if you miss it. Turning the switch off stops automatic playback and clears queued readouts. The web preview keeps these choices only while the page is open, and its browser may block automatic speech.

### Prepare the speech service

Run the coordinator and the speech service on the same always-on host. Install the speech dependencies and download the MIT-licensed English Whisper model during setup. On Linux, from the repository root, run:

```bash
python3 -m venv .expo/speech-env
.expo/speech-env/bin/python -m pip install -r services/speech/requirements.txt
.expo/speech-env/bin/python -c "from faster_whisper.utils import download_model; download_model('tiny.en', output_dir='.expo/speech-model')"
```

On Windows use the same commands with `python` for the first line and `.\.expo\speech-env\Scripts\python.exe` for the other two. The service loads the downloaded model locally with two CPU threads and a single active transcription. A vocabulary hint helps it spell the supported app name **Notepad**. Review the transcript before sending.

Set the following environment variables in the relevant service processes. Generate the shared secret with `python -c "import secrets; print(secrets.token_hex(32))"` and keep it out of source control.

| Setting | Process | Value |
| --- | --- | --- |
| `OLIVER_SPEECH_PORT` | Coordinator and speech service | Same nonzero loopback port, for example `17882` |
| `OLIVER_SPEECH_SECRET` | Coordinator and speech service | Same random 64-character hex secret |
| `OLIVER_SPEECH_MODEL` | Speech service | Absolute path to the downloaded model directory |

Start the speech process with `.expo/speech-env/bin/python services/speech/server.py` on Linux or the virtual environment's Windows interpreter. Start the coordinator with the shared speech settings and your existing private TLS configuration. The speech listener binds to `127.0.0.1`. The phone talks to the coordinator over its verified HTTPS connection. [Private host setup](docs/OLIVER_PRIVATE_PAIRING.md)

## Optional Windows keyword detection & environment settings

Once the local Windows voice environment is ready, run
`powershell.exe -NoProfile -File apps/windows-voice/Install-OpenWakeDetector.ps1`
and reload Daisy's helper. This adds [sherpa-onnx and its pretrained English
Zipformer keyword model](https://k2-fsa.github.io/sherpa/onnx/kws/pretrained_models/index.html)
under `.expo`. Both are Apache 2.0 licensed and run offline after setup.
Sherpa checks for the name close to the start of a speech segment and screens
out unaddressed speaker bleed during TTS playback so the Whisper worker stays warm.
The command transcript still needs an explicit address before Oliver can act on
an inline request. The compact pill opens at confirmed wake and meters the active mic.

| Variable | Default | Purpose |
| --- | --- | --- |
| `OLIVER_CAPTURE_EFFECTS` | Unset (`RAW` stream) | Set to `1` to opt into Windows `SpeechCategory` + APO noise suppression instead of raw WASAPI capture |
| `OLIVER_OLLAMA_URL` | `http://127.0.0.1:11434` | Local Ollama HTTP origin for conversational Q&A |
| `OLIVER_OLLAMA_MODEL` | `gemma3:4b` | Local Ollama model used for conversational answers |
| `OLIVER_DISABLE_LOCAL_LLM` | Unset | Set to `1` to disable local Ollama Q&A in conversation mode |
| `OLIVER_DESKTOP_VOICE` | `Microsoft David Desktop` | Preferred installed Windows TTS voice name |

## Voice checks

To compare the laptop array and headset directly, install `sounddevice==0.5.6`
in the Windows voice environment and run the following after installing the
keyword model. Speak once at your normal pace and make an ordinary voice sound.
The probe reports signal, detected speech duration, and wake counts per device.

```powershell
.expo/voice-env/Scripts/python.exe -B tests/faults/windows-mic-probe.py --seconds 20
```

Run the audio regression check with:

```powershell
powershell.exe -NoProfile -File .\tests\faults\windows-voice.ps1
```

The check synthesizes clips with installed Windows English voices and passes them through the same recognizer. It checks the wake phrase, similar phrases such as “Olivia, wake up,” request transcripts, silence, wake detection after silence, and interruptible readout. The [fault test guide](tests/faults/README.md) covers task review, submission retries, and real Windows execution. Test the live microphone in the intended room and with ordinary background sound to assess missed wakes and false wakes.

## Voice roadmap

Extend the shared task flow to additional voice commands as their actions are implemented. Add push-to-talk on desktop and evaluate Chatterbox Turbo for speech output. Benchmark phone transcription with Harsh’s live voice and the deployment host before choosing a model for release.

Text remains available if either audio service fails. Let Harsh switch between a readout and a concise spoken summary. Use an original or properly licensed British-style voice. Aim for calm pacing and clear pronunciation of app names. Keep assistant speech interruptible, and respect quiet hours, headphones and notification privacy settings.

Evaluate a dedicated openWakeWord model against the Windows listener before changing the detector. Compare false activations, missed phrases, and audio overlap using real microphone samples. Check background permissions per platform before adding phone wake behavior. Sensitive actions still require approval through the paired task interface. Retain audio only for a specific owner-enabled purpose.
