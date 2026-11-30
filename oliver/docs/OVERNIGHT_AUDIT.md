# Daisy and Oliver overnight audit

The audit covers the installed Windows voice entry point, microphone selection, browser navigation, app composition, the private coordinator, the existing phone client, dependencies, and the measured resource limits. The user-facing design remains governed by Daisy’s existing design.

## Findings and changes

| Priority | Finding | Working change or release requirement |
| --- | --- | --- |
| High | The automatic listener preferred the Windows default input even when a second input carried speech. | Choose an audible input, hold the current active input when levels are comparable, and use the Windows default during quiet periods. A constant electrical offset no longer wins input selection. |
| High | A soft, slow request could be split immediately after “Oliver,” losing the action. | Preserve a longer pause after a short address, retain softer speech within the turn, and condition quiet and loud input. The deployed classifier still needs evaluation with Harsh’s live voice. |
| High | A follow-up search could create a separate tab. | Use a known site’s selected tab and verify its identity and requested search destination. A combined open-and-search request can go directly to its results. |
| High | Windows exposed a hidden Calculator surface alongside its visible app window. | Ignore cloaked surfaces and keep the visible host when Windows moves the same content into it. The close request still uses the app’s normal close path. |
| High | Claude drafting previously put the body in an app launch URL and treated a process launch as proof. | Verify the app or canonical Claude conversation, identify a unique writable composer, protect any existing draft, and read back the inserted text. Named Discord drafts also require a verified recipient. |
| High | Phone alarm and call requests have no device executor. | The coordinator rejects unsupported work without adding a task. A paired handset with OS-supported actions is required. See the [phone audit](DAISY_PHONE_AUDIT.md). |
| High | Oliver’s Windows runtime has no Notion workspace connection. | Voice can explain the missing connection. Editing needs an actual workspace grant and a narrow capability for the selected page. |
| High | The complete Windows voice stack has exceeded both resource caps. | Keep the native migration separate from the installed design. Earlier diagnostics measured 445 MB working set and a 447 MB storage subtotal for the reference speech stack. The 9.84 MB capped native fixture covers microphone streaming and a single verified replay action. |
| Medium | Transitive browser build tooling and the Rust URL parser had published advisories. | Resolve Expo’s `minimatch` to 11.0.1, update Rust `url` to 2.5.9, use the maintained Rustls PEM reader, and update the speech test environment’s package installer. The post-change npm and OSV scans reported no advisories across the versions they queried. [npm advisory](https://github.com/advisories/GHSA-g3hv-75wg-m249) [Rust URL advisory](https://rustsec.org/advisories/RUSTSEC-2026-0592.html) [Rustls maintenance advisory](https://rustsec.org/advisories/RUSTSEC-2025-0134.html) |

## Evidence boundaries

- Daisy’s installed executable and settings matched after reloading the Windows voice helper. The helper reported ready. The installed helper still measured around 100 MiB on its own after reload.
- Quiet and loud Windows speech tests use synthetic voices and real Windows capture checks. The fixtures separately cover paired input selection and cancellation without storing microphone recordings.
- The isolated Brave run kept the exact tab ID through YouTube and Netflix searches. The Windows launch fixture opened and closed Calculator twice. A second desktop fixture verified that an app can veto a close and remain open. The Discord and Claude composer fixtures verified the written text and protected existing drafts. The Claude fixture also observed zero send events. Signed-in app behavior and externally visible sends remain separate acceptance work.
- The private transport fixture uses local TLS and a disposable PostgreSQL database. Phone browser tests simulate the paired client. They establish protocol behavior and guardrails. Physical alarms, calls, and Daisy panel mirroring require a real handset.
- The full release requires a reliable real-voice demo, the existing Daisy panel on a real paired phone, and combined 10 MB RAM and 100 MB installed measurements while both devices do real work.
