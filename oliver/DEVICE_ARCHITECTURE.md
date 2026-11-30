# Device architecture

The always-on host is the authority for one Oliver identity. The phone and desktop UI are clients. The Windows worker is a separately paired executor, even on the same laptop as the desktop client.

## Connection and pairing

1. Bootstrap the owner locally on the host. Issue an expiring, single-use pairing invitation for an exact role. Initial enrollment and recovery use the host admin console. The owner confirms the requesting device and role there before final credential issuance. Reject wrong roles, expired invites and replay.
2. Give each phone, desktop, and worker an independent credential stored with platform protection. Clients get the `owner_client` role. The executor gets `windows_executor` and can only operate its assigned Windows session. Both roles authenticate to Oliver over TLS, including on the private network.
3. Devices announce protocol version and capabilities. Heartbeats provide observed availability. A stale heartbeat is shown as offline. An awake worker with no usable desktop is shown as locked or waiting for sign-in when evidence supports that state.
4. Reconnect using a consistent snapshot and event cursor. A worker reconnect receives a new session generation. Check persisted work against current authorization and deadline before dispatch. Revocation prevents new effect permits for that device. Pending work requested by a revoked client requires a fresh submission from a still-authorized client. Revoking an executor leaves its work blocked. The coordinator never silently substitutes a different executor. Reconcile any already issued permit whose effect is unknown.

| Laptop state | Phone questions and task intake | Windows work |
| --- | --- | --- |
| Awake and signed in | Available while the host is reachable | Eligible actions run within permissions. |
| Awake but locked | Available | Desktop tasks wait for unlock. Background actions require a supported worker and explicit capability. |
| Off, asleep, or disconnected | Available | Requests wait with an expiry and can be cancelled. |
| Host unreachable | Show last known state and reconnect | Local stop remains available. New remote actions need host authorization. |

Wake-on-LAN and automatic login are outside the v1 availability contract. The first Notepad action expires one hour after durable acceptance, using the host clock. Display the deadline in the client's local time. A submission retry keeps that deadline. When the laptop returns after expiry, require a fresh request before launching. If an effect might already have happened, reconcile before reporting a completed outcome.

## Phone notifications

Store completion events on the host and deliver live updates while the app is active. Use provider push for background delivery with a generic label and an opaque event ID. The app fetches private details after authentication. Push is a prompt to check the app. Task history remains the record if delivery is delayed, duplicated, or disabled. Test on Harsh's actual phone. [Expo push overview](https://docs.expo.dev/push-notifications/overview/).

Use this delivery path for opt-in alerts as well as task completion. For a security event from a host-accessible source, raise a generic alert promptly, deduplicate repeated events, and show the source, time and suggested action after authentication. Add voice or a call as a later opt-in escalation if push proves insufficient.

Windows notification mirroring is a separate opt-in capability. Spike the required manifest capability, consent flow and real WhatsApp notifications on the target Windows build. Filter by app before forwarding. On approval, allow sender names on selected devices. Hidden message contents stay hidden. [Microsoft notification listener](https://learn.microsoft.com/en-us/windows/apps/develop/notifications/app-notifications/notification-listener).
