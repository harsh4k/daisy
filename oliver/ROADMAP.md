# Roadmap

| Milestone | Deliverable | Exit evidence |
| --- | --- | --- |
| 0 · Validate the design | Review this design. Benchmark host compute and test the private connection from the real phone. Probe Windows login, lock and application observation. | Select a viable host and identify its operating cost and trust boundary. Capture inference latency and memory numbers. Confirm a Windows worker can verify a simple launch. |
| 1 · Phone-to-Windows loop | Rust coordinator, PostgreSQL, Windows worker, Expo phone UI, typed app launch and a local stop. Add task state, device pairing, persistence, cancellation and recovery. | Phone submits with Windows off, task survives a host restart, Windows later verifies the launch, and the phone receives status. |
| 2 · First usable release | Always-on answers through Oliver's inference service, Tauri desktop UI, background push and device revocation. Prove proactive alert delivery with a synthetic event. | Complete the real-device release cases in [evaluation](EVALUATION.md), including background phone alert and general answers with Windows off. |
| 3 · Claude workflow and voice | One authorized Claude surface, named run, stop/completion detection, output assessment and push-to-talk/readout. Add other AI accounts one adapter at a time. | Track a real run through completion and input-required cases. Prove the review criterion and read back the result. |
| 4 · Daily integrations | Scoped Notion, Spotify, Riot/Valorant, personal WhatsApp draft and notification feasibility. Expand to sending only after a supported route is proven. | Each integration verifies its effect and describes loss of access, missing features and ambiguous targets. |
| 5 · Maintenance and broader autonomy | Controlled updates, account-security alerts from supported sources, bounded model planning, richer memory and stronger evaluations. | Prove preview, scoped approval, version checks and recovery on test packages. Verify alert source and privacy. Compare planning to baseline. |

## Integration feasibility notes

- Notion supports appending blocks. The adapter needs access to the selected page and a stable block receipt or readback. [Notion append block children](https://developers.notion.com/reference/patch-block-children).
- Spotify's playback endpoint requires Premium and an eligible device. Test playlist resolution and device targeting separately from opening the app. [Spotify playback](https://developer.spotify.com/documentation/web-api/reference/start-a-users-playback).
- Meta's official Cloud API targets business phone numbers. Test an authorized personal-client draft and Windows notification visibility independently. Recheck the supported route before designing personal send automation. [Meta WhatsApp Business Platform](https://developers.facebook.com/documentation/business-messaging/whatsapp/overview).
- Claude chat, local Claude Code and cloud Claude Code have distinct lifecycle signals. Confirm access and reliability for one chosen surface. Local runs depend on the laptop. Use supported structured status or run events where available. [Claude Code cloud sessions](https://code.claude.com/docs/en/claude-code-on-the-web).
- WinGet handles matched packages. Treat Windows Update, drivers, Store and vendor updaters as separate coverage questions. Prefer a preview and exact package IDs over a blind bulk command. [Microsoft WinGet upgrade](https://learn.microsoft.com/en-us/windows/package-manager/winget/upgrade).
