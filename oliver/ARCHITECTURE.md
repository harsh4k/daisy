# Architecture

One Rust coordinator runs continuously on a host independent of the laptop. It owns task state, scheduling, authorization, the device registry and the public application interface. A Rust Windows worker executes laptop capabilities as the signed-in user. The coordinator owns the global task record. Windows owns its local credentials and the evidence for Windows effects.

```mermaid
flowchart LR
    Phone[Expo phone] -->|HTTPS / WebSocket| Host[Rust coordinator]
    Desktop[Tauri desktop] -->|HTTPS / WebSocket| Host
    Windows[Rust Windows worker] -->|Outbound authenticated stream| Host
    Host --> DB[(PostgreSQL)]
    Host -->|Protobuf RPC| Model[Python inference worker]
    Host --> API[Scoped application APIs]
    Host --> Push[Phone push transport]
    Windows --> Native[Windows apps and OS]
    Windows --> Browser[Playwright browser worker]
```

## Process and storage

The host runs a Rust process, PostgreSQL, and a supervised Python service for inference. Keep scheduling and permission logic in Rust modules in the same process. The database persists tasks, attempts, events, grants and the durable notification outbox. Defer pgvector indexing until semantic retrieval proves useful. Defer Redis until a measured coordination or caching need.

The Windows executor runs in the interactive user session and stays alive when the Tauri window is closed. Begin with a separately startable worker and test the login lifecycle before packaging it. Windows services cannot directly interact with the user's desktop. [Microsoft interactive services](https://learn.microsoft.com/en-us/windows/win32/services/interactive-services).

Use a single coordinator in v1. It recovers after a restart from PostgreSQL and uses bounded leases for in-progress execution. A separately supervised inference process can fail without taking task intake down. A private inference server on a different always-on machine is an option if co-location fails the hardware benchmark.

## Interfaces

The contracts below are proposed boundaries. Encode host/worker and host/inference contracts in versioned Protobuf at implementation. Use gRPC streaming for the worker's outbound connection. Desktop and mobile use HTTPS for commands and state snapshots, and WebSockets for live events.

| Contract | Inputs | Outputs |
| --- | --- | --- |
| Submit task | Authenticated device, client request ID, intent text, optional target | Task ID and current state. Repeat submission with the same ID and payload returns the original task. A changed payload conflicts. |
| Control task | Task ID, cancel or scoped approval, current revision | Updated state or stale revision / unauthorized response. |
| Observe tasks | Last-seen event cursor, authorized device scope | Ordered events after cursor, or full state if the cursor has expired. |
| Register worker / heartbeat | Device identity, session ID, protocol version, capability versions, lock state | Connection status and eligible work. Coordinator timestamps freshness. |
| Lease step | Task and step ID, attempt ID, worker session, capability version, validated arguments, expiry | Progress plus a typed result, evidence reference, blocker, or inconclusive outcome. |
| Start effect | Attempt ID, worker session and validated intent revision | Short-lived, single-use effect permit or rejection based on current policy, state and deadline. |
| Infer | Request ID, task context, permitted tool schemas, output schema, deadline | Structured proposal or answer, model version, and timing. No execution authority. |

Durable tables begin with devices, tasks, steps, attempts and task events. Commit each task state transition, its matching event and any notification outbox entry together. Serialize event appends per owner using a row-locked cursor, and read snapshots with the cursor from one consistent database view. A worker stores a local journal so it can reconcile effects that happened before the host received a result.

A lease reserves one worker attempt. Before an external effect the current attempt needs a separate start permit. The worker records the permit as started before executing and reconciles issued permits after interruptions. A stale attempt cannot overwrite the current task state. Its evidence can still be checked during reconciliation. See the [algorithm review](docs/OLIVER_ALGORITHM_REVIEW.md) for the failure traces.

## Task lifecycle

`accepted → waiting_for_device / waiting_for_approval / ready → running → verifying → succeeded`

Tasks can also reach `needs_input`, `outcome_unknown`, `failed`, `cancel_requested`, `cancelled`, or `expired`. History records why the state changed. An interrupted send, edit or install requires reconciliation before retry unless the provider offers a verified safe retry. A cancel request prevents new permits and asks a running worker to stop at its next safe boundary. After a permit was issued, report `cancel_requested` until Oliver establishes the outcome. A partially completed task preserves verified effects in its result.

**Example.** The phone requests an app launch. The coordinator records it and emits `waiting_for_device`. Windows reconnects with a compatible, fresh capability announcement. The coordinator checks the current grant and deadline before leasing the step. The worker confirms the expected window or process state, the coordinator records evidence and completion, and the phone receives a generic push alert with details available in Oliver.

## Current monorepo layout

```text
apps/
  mobile/                  Expo (React Native + Web) paired client, voice clip capture, readout, and Claude console
  windows-voice/           Windows desktop voice helper (.NET/WASAPI, Daisy stdio bridge, local desktop adapters, Ollama Q&A)
crates/
  coordinator/             Rust HTTPS task/Claude/push/voice coordinator and PostgreSQL ledger
  windows-worker/          Rust interactive Windows executor (gRPC session, effect permits, SQLite journal)
  protocol/                Shared Protobuf types and PermitWindow budget validation
services/
  speech/                  Local Python faster-whisper HTTP worker, Silero VAD, and sherpa-onnx keyword spotter
protocol/oliver/v1/        Protobuf worker service definitions
infra/
  host/                    Systemd service and coordinator environment template
  local/                   Disposable PostgreSQL Compose fixture
  postgres/migrations/     Owner-scoped RLS schema and migrations (0001..0008)
tests/faults/              End-to-end Windows voice, browser, composer, transport, and mobile Playwright fault suites
docs/                      Design, security, pairing, overnight audit, and implementation plans
```

The remote paired pipeline (`apps/mobile` ↔ `crates/coordinator` ↔ `crates/windows-worker`) currently scopes remote Windows execution to `open_notepad` alongside multi-turn Claude runs, push alerts, and `/v1/voice/transcribe`. Local desktop voice capabilities (app/tab switching, media, verified Claude/Discord/WhatsApp composer drafts, system controls, Steam launches, and read-only Loom/Gmail readouts) execute directly inside `apps/windows-voice` behind Daisy's local stdio bridge. Create additional directories only as later milestones require them.
