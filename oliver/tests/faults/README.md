# Oliver fault tests

Run the current local checkpoint from the repository root.

```powershell
cargo test --locked --workspace
```

The tests compile the worker contract, exercise invalid and delayed permit responses, and launch the actual coordinator executable. The process test connects to its ephemeral loopback port and expects `200 OK` from `/healthz`.

The PostgreSQL integration test requires a disposable database owned by a non-superuser with no bypass of row policies. Use an existing isolated database, or start the local Compose fixture once Docker is available.

```powershell
$env:OLIVER_FIXTURE_DB_ADMIN_PASSWORD = [guid]::NewGuid().ToString('N')
$env:OLIVER_FIXTURE_DB_PASSWORD = [guid]::NewGuid().ToString()
docker compose -f infra/local/compose.yaml up -d --wait
$env:OLIVER_TEST_DATABASE_URL = "postgres://oliver_fixture:${env:OLIVER_FIXTURE_DB_PASSWORD}@127.0.0.1:55432/oliver_fixture"
cargo test --locked -p oliver-coordinator --test postgres_intake --test worker_flow --test pairing_expiry -- --ignored
```

The fixture binds PostgreSQL to loopback port 55432. Reuse the same fixture passwords if restarting against the existing volume. Use `docker compose -f infra/local/compose.yaml stop` to stop the service while retaining its data.

The HTTP test migrates the fixture, starts the coordinator twice, and exercises authentication, retries, expiry, cancellation, snapshot and replay, isolation, and revocation. The gRPC test uses a controlled worker to verify the locked-session behavior, cancellation on both sides of the permit boundary, disconnect recovery, and duplicate receipt handling.

From an unlocked Windows session, run the live smoke test with the same fixture URL. This command may open a real Notepad window. It stops its coordinator and worker when the test ends.

```powershell
cargo build --locked --workspace
pwsh -NoProfile -File tests/faults/windows-launch.ps1
```

Add `-Voice` to the Windows smoke test to use synthesized speech through the real voice review and task client. It verifies that declining creates no task, that an approved task waits while the worker's Stop marker exists, and that the same task reaches verified Notepad execution after the marker is removed.

```powershell
pwsh -NoProfile -File tests/faults/windows-launch.ps1 -Voice
python tests/faults/voice-task-http.py
```

The HTTP fault test drops a submission acknowledgement and checks the retry uses the same request ID. It then checks readouts for verified, already-open, and unknown results. It also checks redirect handling and verifies the request body contains only the allowed task fields.

To exercise HTTPS, gRPC TLS, and host-confirmed pairing, use the same disposable database and an OpenSSL executable. The harness creates and removes an isolated one-day certificate authority. It leaves system trust configuration alone. Pass `--verify-notepad` to run the actual Windows worker over TLS in an unlocked session.

```powershell
cargo build --locked --workspace
$env:OLIVER_FIXTURE_OPENSSL = 'C:\Program Files\Git\usr\bin\openssl.exe'
python tests/faults/private_transport.py --verify-notepad
```

The Expo UI browser scenario is `tests/faults/mobile-ui.cjs`. Run it with the Playwright MCP browser against `pnpm dev` on port 19006. It captures 390, 768, and 1440 pixel layouts with a synthetic host and exercises host approval, cancellation, a verified result, and a lost submission acknowledgement. The fixture never sends commands to Windows.

The same browser scenario covers phone recording, discard and background cleanup, microphone denial, an empty transcript, and editing the draft before sending.

Run `tests/faults/mobile-readout.cjs` with the same Playwright MCP and web preview in a fresh browser tab. The fixture captures the text passed to the browser speech engine, checks verified, waiting, missing, and cached results, and exercises interruption, recording exclusion, and voice engine errors.

Run `tests/faults/mobile-auto-readout.cjs` in a fresh tab to check opt-in, typed task exclusion, foreground-only playback, the same-ID submission retry, and disabling automatic readout while a result is playing.

Run `tests/faults/mobile-claude.cjs` in a fresh tab to check Claude submission, results, clarification, and retry across tabs. The live database test uses a simulated provider and verifies owner isolation, one provider call per request, and distinct completion reasons. [Claude verification](../../docs/OLIVER_CLAUDE_RUNS.md#verification)

Use the phone transcription integration test with the [speech environment and model](../../VOICE.md#prepare-the-speech-service) and the disposable PostgreSQL and OpenSSL setup above. Pass one or more short recordings of “Please open Notepad,” with an optional `--other-speech` clip for a negative case. Set `OLIVER_SPEECH_MODEL` to the downloaded model path before running it.

```powershell
.\.expo\speech-env\Scripts\python.exe tests/faults/phone_voice.py command.wav command.m4a command.webm --other-speech close-notepad.wav
```

The test starts a real Whisper service behind a paired TLS coordinator. It checks supported formats, silence, duration and size limits, rejected credentials, and a speech outage. A task accepted with the Windows worker absent must wait for that worker.

Set `OLIVER_DATABASE_URL` to the migrated fixture's URL when booting the coordinator to exercise `/readyz`. Without a configured or reachable migrated database, `/healthz` still reports liveness and `/readyz` reports unavailable. The [v1 plan](../../docs/superpowers/plans/2026-11-20-oliver-v1.md) lists the remaining authenticated transport, worker crash, reconnect and real device tests.
