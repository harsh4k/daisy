# Decisions

## Confirmed requirements

| Decision | Why |
| --- | --- |
| One Oliver for Windows and phone | Harsh wants shared context and task history across devices. |
| Phone availability while laptop is off | Harsh selected this for v1. The always-on host must provide both task intake and independent inference. |
| Free hosting for the Android pilot | Harsh selected the free tier. The starting configuration is an Oracle Always Free Arm64 VM. [Host setup](docs/OLIVER_CLOUD_HOST.md) |
| Founding stack and independent intelligence | Rust runtime, Python and PyTorch for AI work, Tauri desktop, Expo mobile, PostgreSQL and pgvector, Redis when needed, Protobuf/gRPC, WebSockets, Playwright and Windows-native controls. External AI accounts are optional work targets. |

## Proposed design choices for review

The [network and performance design](docs/OLIVER_NETWORK_AND_PERFORMANCE.md) records the stack and Revision 2 private network decision. The [v1 plan](docs/superpowers/plans/2026-11-20-oliver-v1.md) records the three review rounds before execution.

- Use an independently hosted Rust coordinator with one PostgreSQL database, a supervised inference worker and an outbound Windows executor. This keeps account sessions on Windows while preserving phone availability.
- Start with private reachability, scoped pairing and generic push alerts. Use one user and a single coordinator before considering multi-user access or redundancy.
- Keep phase one to one app launch and a deterministic execution path. Add independent answers and phone push to the v1 release. Preserve the full integration roadmap.
- Store only data needed for task continuity and verification by default. Enable access to private account context by scope.
- Treat an attempt lease and permission to start an effect as separate states. Use conservative reconciliation after a lost receipt, ordered per-owner event cursors, and explicit evidence gates before introducing DAG planning, approximate search, or broader computer control. See the [algorithm review](docs/OLIVER_ALGORITHM_REVIEW.md).

## Decisions and evidence still needed

| Question | Resolve by | Impact |
| --- | --- | --- |
| Is the selected free host available in Harsh’s region? | Confirm an Always Free shape is available in the account’s home region. Verify capacity and unattended operation on the provisioned instance. | Determines pilot availability and whether the VM can co-host speech. |
| Which open-weight model and deployment profile meet the bar? | Benchmark candidate models and record licence, latency, memory and evaluation outcomes. | Determines host requirements and quality of laptop-off answers. |
| Android or iOS first? | Select the platform of Harsh's actual phone before setting up builds and push credentials. | Determines device testing, push setup and packaging. |
| Does the chosen private route work reliably on Harsh's phone? | Test cellular, Wi-Fi handoff, relaying, and any required existing VPN on the real device. Consider a separate ingress proposal only if this fails. | Affects deployment reachability and pairing UX. |
| Which Claude workflow opens the integration phase? | Select Claude chat, local Claude Code or cloud Claude Code based on the work Harsh wants monitored. Probe supported status and account access first. | Affects host placement, protocol and what continues with Windows off. |
| Can Windows expose personal WhatsApp notification metadata and a stable draft surface? | Probe permissions and real notifications. Decide supported fields and app route from observations. | Determines viable notification and messaging scope. |

The review decision is the host/worker architecture and v1 behavior. Hosting purchases, deployment, personal credentials and implementation require their own authorized stage.
