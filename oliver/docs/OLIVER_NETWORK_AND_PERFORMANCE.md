# Oliver network and performance design

Revision 3 · 20 November 2026

The first release supports one owner, one phone and one Windows laptop. A Linux x86-64 host stays online independently of Windows. It accepts commands, serves model answers and holds task history. Windows execution waits for the paired user session. Hosting hardware and operating cost follow the benchmark and the owner's infrastructure choice.

## Structure and stack

| Boundary | Stack and responsibility |
| --- | --- |
| Host process | Rust with Tokio. Axum handles HTTPS commands and WebSocket events. Tonic and Prost implement versioned gRPC. One coordinator process shares policy, task transitions and scheduler state across these entry points. |
| Durable store | PostgreSQL with SQLx migrations and parameterized queries. Store task transitions, ordered events, grants, and the notification outbox. Index runnable work by target, state and due time. One writer transaction establishes an effect permit. |
| Windows executor | Rust with the Windows bindings and a per-user interactive worker. Its local SQLite journal records effect start and observed receipt. Protect credentials with user-scoped Windows credential storage. Local Stop uses authenticated user-session IPC or the worker's own control. |
| Desktop | Tauri 2, React, TypeScript and Vite. Keep privileged IPC narrow and separate from rendering. The UI is a client of the coordinator with a local emergency-stop route to the worker. |
| Phone | Expo and React Native, with TypeScript, platform secure storage for device credentials, and Expo Notifications for private-by-default push. Build and validate first on Harsh's actual phone platform. |
| Shared app client | A pnpm workspace shares API schemas, task/event types and reconnect logic. Desktop and mobile keep platform-specific presentation, credential storage and lifecycle handling. |
| Intelligence | Python with a thin gRPC service boundary and an independently hosted open-weight model. Benchmark a quantized CPU configuration and a GPU configuration where hardware is available. Use PyTorch in research and evaluation. Preserve the selected speech stack in [Voice](../VOICE.md). |
| Adapters | Each adapter owns preconditions, typed arguments and verification. Windows-native and supported platform APIs are preferred. Playwright runs as a separate, scoped browser worker when needed. |
| Operations | Docker Compose for local Linux/PostgreSQL fixtures. Supervised host processes and PostgreSQL backups for the private install. Rust tracing and bounded, redacted metrics. Defer Redis, pgvector indexing and multiple schedulers to evidence in the [algorithm review](OLIVER_ALGORITHM_REVIEW.md). |

Select supported toolchain versions, then record exact pins and licence decisions at bootstrap. The workstation probe found Rust and Cargo 1.99.1, Node 26.13.1, pnpm 11.25.0 and Python 3.12.10. Docker, PostgreSQL CLI, Protobuf compiler and Tailscale were absent from the executable path. Confirm MSVC, WebView2 and phone build prerequisites during bootstrap. [Tauri Windows requirements](https://tauri.app/start/prerequisites/).

```text
apps/
  desktop/                 Tauri IPC and desktop views
  mobile/                  phone views, secure storage, notifications
packages/
  client-contract/         API types, cursor rules, and shared fixtures
crates/
  coordinator/             api/, worker_rpc/, tasks/, policy/, storage/, push/
  protocol/                generated Rust types for worker and inference RPC
  windows-worker/          session/, adapters/, journal/, stop/
protocol/oliver/v1/        worker.proto and inference.proto
services/
  intelligence/            provider/, inference service, and benchmark fixtures
  browser-worker/          adapter sandbox and Playwright sessions
infra/
  postgres/migrations/     task, device, permit, event, and outbox tables
  local/                   reproducible service and fault test environment
tests/faults/              structured network/process failure harness
evals/                     model, voice, and integration evidence
```

These are ownership boundaries and planned paths. Keep HTTP, policy, task logic and storage as modules within the coordinator crate. Create each directory when its first feature needs it.

## Network decision

Use a Tailscale private network for the first two-device deployment. Prefer a spare Linux machine if it can stay on and meet the benchmark. Otherwise evaluate a rented Linux host once cost, operator trust and inference needs are known. Use a private test host to qualify the network route. Linux and Windows development fixtures can run locally without choosing a permanent host.

On the host, bind client HTTPS/WSS to the tailnet interface on TCP 443 and worker gRPC to the tailnet interface on TCP 8443. Permit only the phone and laptop node to reach 443, and only the laptop node to reach 8443. Verify that existing tailnet rules do not add wider access. The desktop app and worker share one network node, so separate Oliver credentials and endpoint roles enforce the difference. No inbound Windows listener, public port forwarding or public relay ingress is needed. Keep PostgreSQL, inference and diagnostics private to the host by default. [Tailscale grants](https://tailscale.com/docs/reference/syntax/grants).

```mermaid
flowchart LR
    Phone["Phone on Wi-Fi or mobile data"] -->|"Private HTTPS/WSS :443"| Client["Oliver client API"]
    Desktop["Desktop app"] -->|"Private HTTPS/WSS :443"| Client
    Worker["Windows worker"] -->|"Outbound TLS gRPC :8443"| Exec["Oliver worker API"]
    Client --> Core["Coordinator and policy"]
    Exec --> Core
    Core --> Data["Host-private PostgreSQL"]
    Core --> Model["Host-private inference"]
```

| Topology | Disposition |
| --- | --- |
| Laptop-only / home LAN | Useful for workstation development. Fails the laptop-off and mobile-data requirements. |
| Private overlay with independent host | Selected for first deployment. Qualify Wi-Fi, mobile data, direct and relayed paths, DNS, and foreground recovery after wake. |
| Public HTTPS with authenticated outbound executor | Separate proposal if the required phone network repeatedly fails private reachability or needs an incompatible VPN. Route failure never enables public exposure automatically. |

Use a neutral host name and a trusted certificate for its full private DNS name. If using a Tailscale-issued certificate, confirm the name can appear in Certificate Transparency before provisioning it. Give the Rust listeners read-only access to the certificate files. Renew out of band, validate name and expiry on staged files, then reload or perform a controlled restart. Reconnect must retain task state and reconcile any interrupted attempts. Clients fail closed on certificate expiry or mismatch. [Tailscale HTTPS certificates](https://tailscale.com/docs/how-to/set-up-https-certificates).

Qualify the actual phone on mobile data with Windows off. Repeat on Wi-Fi, across a Wi-Fi-to-mobile handoff, and through a verified relay path. Record the route type and user-visible outcome. Check whether an existing VPN must stay active on the real phone, and keep a failed route visible in the app. Reuse the existing task cursor and request ID after a route returns. [Tailscale connection types](https://tailscale.com/docs/reference/connection-types) · [Tailscale VPN compatibility](https://tailscale.com/docs/reference/faq/other-vpns).

### Contracts by lane

| Lane | Contract and recovery |
| --- | --- |
| Phone/desktop commands | HTTPS for `POST /v1/tasks`, `GET /v1/snapshot`, `GET /v1/tasks/{id}`, and task cancel. An owner-scoped client request ID survives response loss and returns the committed task; a changed intent with the same key conflicts. A client distinguishes submission pending from accepted by the host. |
| Phone/desktop events | The local HTTP replay endpoint is `GET /v1/events/replay`. For the live stream, use authenticated `POST /v1/event-tickets` to mint a short-lived, single-use bearer ticket for `/v1/events`. It inherits the issuing device identity and permissions. Redeem it atomically in the first frame within a handshake timeout and check the current device generation. Resume from the last applied durable cursor. Rotation or revocation invalidates outstanding tickets and closes that device's active stream. Keep tickets out of URLs and logs. Re-fetch a consistent snapshot if the cursor is outside retention. Duplicate events are ignored. A gap triggers replay. |
| Windows worker | Open an outbound authenticated gRPC stream for registration, heartbeats, assignments and evidence. Use a separate short unary call for requesting an effect permit so it has its own deadline and concurrency limit. Heartbeats include boot/session identity and lock state. A reconnect creates a new connection generation. Previous permits are reconciled before a repeat attempt. |
| Host intelligence | Use host-private gRPC with explicit deadlines, cancellation and admission limits. Stream ephemeral answer progress by task ID and persist the final text separately. Inference cannot issue worker permits or block task intake and Stop. |
| Background alerts | Store outbox entries transactionally, deliver generic push outside the foreground connection and resolve details only after app authentication. An alert can be delayed. The inbox records the event and provider delivery state independently. |

Use durable events for actions that change observable task state. Heartbeats, progress ticks and model tokens are ephemeral. Collapse intermediate progress on slow connections and disconnect a subscriber that exceeds limits, then let it resume. Fetch the active snapshot and resume cursor in one consistent database view. Paginate history independently. Use backoff with full jitter on reconnect to spread retries and reset only after a stable connection. Use application heartbeats to report executor readiness. Transport keepalive alone cannot establish that Windows is unlocked or safe to use. [gRPC keepalive](https://grpc.io/docs/guides/keepalive/).

Budget the unary permit call independently of the ordered worker stream. Propagate its request deadline to the server. The coordinator's effect expiry remains a separate constraint even when the RPC completes. Validate phone credential size and lifecycle on the real platform, including reinstall and device revocation. [Tonic request deadlines](https://github.com/grpc/grpc-rust/blob/master/tonic/src/transport/channel/endpoint.rs) · [Expo SecureStore](https://docs.expo.dev/versions/latest/sdk/securestore/).

## Optimization targets to test

These are acceptance targets for the v1 test profile. Track p95, the value met by 95% of samples. Publish sample counts, errors, and raw durations alongside the percentile. Keep cold and warm results, direct and relayed paths, and idle and model-saturated results separate. Record whether Windows was off, locked or available. A timeout is a failed sample.

| Metric | Initial gate or measurement |
| --- | --- |
| Task submit, status, and Stop | p95 at or below 750 ms on the qualified Wi-Fi and cellular routes. Measure 100 samples per operation per release profile and repeat under inference saturation. Measure to the durable result. Report Windows worker acknowledgement separately. |
| Reconnect and catch-up | p95 at or below 3 s from independently observed route recovery through current state rendered on the phone, with up to 100 missed durable events. Run at least 30 transitions per tested route. Demonstrate snapshot recovery outside retention. |
| Worker freshness | Start with a 5 s heartbeat and 15 s freshness limit. Show offline or locked independently of host availability. Invalidate readiness on Windows resume until a fresh observation. |
| Backpressure | Initially cap per-subscriber event buffering at 32 frames with separate payload-size and replay-page caps. Disconnect and resume on durable overflow. Leave a path for terminal updates and cancellation while inference is busy. |
| Independent inference | Compare portable open-weight configurations on 20 held-out, checkable text questions with at least 18 passing a fixed rubric. For warm requests capped at 128 output tokens, target p95 at or below 5 s to first token and 30 s to completion. Record cold start and peak RAM/VRAM. Allow one active generation and two pending requests initially. Reject excess work explicitly. Revisit the host choice if the configuration cannot meet quality and latency together. |
| Alert delivery | Record host event-to-outbox time, provider handoff and phone observation separately. Treat provider delay and denial as visible operational outcomes. |
| Host restart / restore | Target readiness within 30 s after a coordinator process restart with PostgreSQL already healthy. Persisted queue loses zero committed rows in this case. Run a separate backup restore with dispatch paused and report the measured recovery time and data loss window. |

Correlate timestamps by task ID, attempt ID and cursor across layers. Compare durations on a single clock or measure elapsed time on the receiving client. Avoid comparing raw phone and host wall-clock timestamps as if synchronized. Trace database claim latency, worker reconnect, reconciliation, queue depth and inference saturation without recording raw request text in routine telemetry.

Use SQLite and PostgreSQL with their own fixture data. Measure SQL claim and event replay on representative history before changing indexes or adding caches. Verify output evidence and action safety independently of timing. Keep phase-one benchmarks on loopback and use fault injection for packet delay, disconnects, and worker crashes. Treat only live runs on the target hardware as release evidence.
