# Oliver

Oliver is a developer preview of a personal assistant for Windows and a paired phone. A separately hosted coordinator can accept requests while the laptop is off. Windows tasks wait for the paired worker, which reports the result after execution. The web app is a layout and interaction preview. Physical handset acceptance and the native desktop resource targets remain open in the [release checklist](docs/OVERNIGHT_AUDIT.md).

The local Rust foundation includes the loopback coordinator, authenticated PostgreSQL task intake, and a Windows worker that can open and verify Notepad. Start the coordinator from the repository root with Rust and the Windows MSVC build tools installed. Optional settings are listed in the [local configuration example](infra/local/coordinator.env.example).

```powershell
cargo run --locked -p oliver-coordinator
```

Open `http://127.0.0.1:17880/healthz` or request it from a second terminal. Use `cargo test --locked --workspace` to check startup, the worker contract and its local journal. See the [local task API](docs/OLIVER_LOCAL_TASK_API.md) to enroll development credentials and run a Notepad task. [Fault tests](tests/faults/README.md) explain how to verify disconnect recovery and run the Windows smoke test against a disposable PostgreSQL database.

## Phone app

```powershell
pnpm install --frozen-lockfile
pnpm --filter @oliver/mobile start --lan
```

Open the project on a compatible Expo client on the same development network. Pair the app with the host's HTTPS address and an `owner_client` invitation from the [private pairing guide](docs/OLIVER_PRIVATE_PAIRING.md). Pair a Windows worker to run laptop commands. The app stores access in platform secure storage, shows the last 20 requests, and checks for updates while it is open.

Tap **Record voice command** to record up to 10 seconds. Stop, transcribe, then review or edit the text before sending. Phone voice requires the speech service on your paired host. [Phone voice setup](VOICE.md#phone-push-to-talk)

Tap **Read aloud** on a recent task to hear its status. Use **Stop reading** to interrupt. [Phone readout](VOICE.md#hear-a-task-result)

Turn on **Auto-read voice results** under **Recent tasks** to hear the results of new voice requests while Oliver is open.

Use the **Claude** tab to submit a named text run and check its status, answer, or clarification question. The coordinator needs its own Claude API configuration. [Claude run setup](docs/OLIVER_CLAUDE_RUNS.md)

`pnpm dev` starts the web layout preview at `http://localhost:19006`. Browser credentials are kept in memory. The browser checks use synthetic responses, while the native app connects directly to the TLS host. Expo's development server is only for loading the development app. Running independently of the laptop requires an installed phone build and a separately reachable host.

Use the [always-on host guide](docs/OLIVER_CLOUD_HOST.md) to prepare a small cloud server for the Android pilot.

## Windows wake word

From the repository root in a Windows terminal, run:

```powershell
powershell.exe -NoProfile -File .\apps\windows-voice\Start-OliverVoice.ps1
```

Say **“Oliver, wake up”** (or address **“Oliver, …”** directly in Daisy conversation mode), then speak your request. Run with `-TaskMode` to confirm **Open Notepad** with **Y** and hear the result from your enrolled Windows worker, or connect Daisy to `apps\windows-voice\Start-OliverVoice.ps1` (`-DaisyBridge -Conversation -Wake`) for live 7-band mic feedback, app/tab switching, media, verified composer drafts, read-only Loom/mail status, and local Ollama Q&A. Add `-Quiet` for text-only results in console mode. Press **Ctrl+C** to stop the listener. See the [voice guide](VOICE.md) for setup and environment flags.

Start with the [design for review](docs/superpowers/specs/2026-11-20-oliver-design.md), then read the [product spec](JARVIS_SPEC.md) and [roadmap](ROADMAP.md). The spec keeps its original filename for traceability to the founding brief.

| Document | Scope |
| --- | --- |
| [Architecture](ARCHITECTURE.md) | Runtime layout, contracts, task state, and monorepo |
| [Decisions](DECISIONS.md) | Confirmed requirements, design proposals, and open decisions |
| [Algorithm review](docs/OLIVER_ALGORITHM_REVIEW.md) | Three rounds of adversarial design review, counterexamples, and checks |
| [Network and performance](docs/OLIVER_NETWORK_AND_PERFORMANCE.md) | Selected stack, workspace boundaries, transport, and measurement targets |
| [Private transport and pairing](docs/OLIVER_PRIVATE_PAIRING.md) | TLS settings, Windows connection, and the device pairing protocol |
| [v1 implementation plan](docs/superpowers/plans/2026-11-20-oliver-v1.md) | Revision 3, release benchmarks, live demo, and implementation checkpoints |
| [Devices](DEVICE_ARCHITECTURE.md) | Pairing, connection, offline behavior, and notifications |
| [Security](SECURITY.md) | Trust boundaries, credentials, and action approval |
| [Cognition](COGNITION.md) | Goals, planning, skills, and verification |
| [Memory](MEMORY.md) | Task history, world state, and user memory |
| [Model strategy](MODEL_STRATEGY.md) | Independent inference and model selection |
| [Voice](VOICE.md) | Push-to-talk, readout, and wake word |
| [Evaluation](EVALUATION.md) | Acceptance cases and long-term research measures |
