# Daisy phone readiness audit

The requested phone surface is Daisy's existing notification panel. The current Expo preview runs the legacy Oliver console on the Windows loopback address. It has separate pairing, task, and Claude views. Daisy's panel has no authenticated publisher or phone viewer in this checkout. The Windows notification Inbox is local to Daisy.

## What the device contract does today

| Capability | Observed implementation | Readiness |
| --- | --- | --- |
| Pair a phone as a client | The TLS host issues an owner-client invitation. The host approves a device-specific claim, and the client uses the resulting credential to read tasks or submit supported work. | Exercised with an isolated client. No physical pairing observed. |
| See a Windows task | Owner clients can read the task list, snapshot, and replay after a cursor. The visible terminal state comes from the Windows executor's result. | Used by the existing protocol and the legacy console. |
| Set a phone alarm | The existing device roles are `owner_client` and `windows_executor`. The task API accepts only `open_notepad`, with a Windows executor. | No phone operation is available to dispatch or verify. |
| Place a phone call | No paired phone executor, call adapter, or available Phone Link installation was found on this Windows account. | No call was placed. |
| View Daisy on the phone | The paired console has no Daisy panel view, and the only current preview listener is Windows loopback. | Requires the agreed private panel surface and a real paired handset. |

The Windows session exposed no present USB handset or configured Android emulator. There was no running Oliver private host or tailnet listener. Tests used loopback and synthetic requests.

## Verification

- Five existing browser scenarios passed in a fresh headless context. They cover host approval, voice review, task cancellation and same-ID retry, spoken readout, Claude clarification, and opt-in alert handling. The browser uses a synthetic host and phone notification adapter.
- The existing coordinator binary passed the private TLS fixture against a disposable SCRAM-authenticated PostgreSQL database on loopback. The test checked certificate validation, approval, role isolation, safe retries, revocation, and HTTP `422` for both phone task types. The task snapshot stayed empty after the unsupported requests.
- The paired speech HTTP path passed against the existing coordinator, local Whisper model, disposable PostgreSQL, and loopback TLS. It transcribed a synthesized WAV in 0.34 seconds, excluded a synthesized close command from the supported Notepad action, and verified limits, revocation, speech outage behavior, and a task waiting while the Windows worker was offline. A handset microphone and human speech were outside this fixture.

## What a real paired-device test needs

- Pair the actual handset through the private route and verify Daisy's existing panel with a notification fixture. Check stale state and revocation before exposing private notification content.
- On Android, the alarm path needs a device-side handler with `SET_ALARM` permission. A successful request must be checked against the Clock application on that phone. [Android alarm intent documentation](https://developer.android.com/guide/components/intents-common#Clock)
- iOS telephone links require system confirmation. Windows Phone Link can place calls through an authorized Bluetooth pairing. Resolve the intended contact and require confirmation before the outgoing effect. [Apple Phone Links](https://developer.apple.com/library/archive/featuredarticles/iPhoneURLScheme_Reference/PhoneLinks/PhoneLinks.html) [Microsoft Phone Link calling](https://support.microsoft.com/en-us/windows/apps/make-and-receive-phone-calls-from-your-pc)
- Keep the shared panel and phone actions on the existing design. Record a request as completed only once the device itself returns verifiable evidence.
