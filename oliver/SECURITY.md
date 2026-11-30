# Security

The main trust boundary is between requests from a paired owner device and content observed in apps, webpages, notifications or model output. Observations are data. They cannot authorize an action, widen a capability, or approve their own execution. The runtime checks every action against the authenticated identity and current policy before dispatch, and the worker validates the operation again.

| Capability | Proposed default |
| --- | --- |
| Read or launch | Allow only enabled app, device and resource scopes. Opening an app needs no confirmation within its grant. |
| Draft | Allow inside an enabled scope, with an unambiguous recipient or target. |
| Modify | Use a narrow page or workspace grant for reversible actions. Preview broader or destructive changes. |
| Communicate | Approve the exact recipient and message before sending. |
| Install / restart | Approve exact package source, IDs and versions, and approve a restart separately. Follow OS elevation and restart prompts. |
| Execute / control | Prefer named, typed actions using allowlisted targets. Shell execution and general screen control require a later design and separate capability grants. |

Approval applies to an exact normalized payload, target, intent revision, policy generation and expiration. Replanning that changes an approved field requires new approval. The coordinator rechecks authorization when issuing a short-lived effect permit. The worker validates its session, local stop state and permit window before starting. Rate-limit pairing and task submission.

Separate network reachability from Oliver authorization. A client credential cannot issue an executor report or request a permit. A worker credential cannot submit an owner request, read the owner inbox, or pair devices. Store credential verifiers on the host and secrets in platform storage. Record the issuing device on a task. Enforce current origin, executor, session generation and policy on the permit transition. Re-pair after loss of a device credential.

Serialize Stop, revocation and permit issuance through the same owner-scoped database lock and check expiry after acquiring it. Before a permit commits, Stop or revocation denies it. After a permit commits, mark uncertain work for reconciliation. The worker measures its start budget from before sending the permit request so a delayed reply cannot extend it. After lock, sleep/resume or session change, invalidate that local start and re-establish readiness. Keep local Stop independent of the network and require an explicit local reset.

Keep Windows browser sessions on Windows. Use a dedicated, manually signed-in profile per integration boundary. The account adapter handles session data. The model gets a limited task view, with cookies, tokens and unrelated page data excluded. Store authorized host connector credentials on the host under a dedicated service identity. Treat session state as a credential. [Playwright authentication](https://playwright.dev/docs/auth).

The phone sends general requests to the host for inference. Label any connector or screen operation that requires sharing an excerpt beyond the laptop and allow it only within a configured data-transfer scope. Avoid raw notification bodies, screenshots, audio and prompts in routine logs. Audit who requested an action, the target, policy decision, time, outcome and a redacted evidence reference.

For account-security monitoring, accept only opted-in event sources and treat their contents as untrusted. Keep passwords and one-time codes out of model input, memory, logs, and alerts. Direct the owner to a known official security page for password changes and revoking account sessions. Link destinations come from the enabled adapter, independently of any text in the alert.

Expose an owner stop control on both clients and a local stop on Windows. The UI distinguishes an unconfirmed Stop, a host-confirmed Stop, and a worker acknowledgement. A host-confirmed Stop can coexist with an already issued effect. A lost phone also invalidates its event tickets and push registration. Stop and revocation cannot recall notifications or data already in flight.

Restore backups with dispatch paused. Replace the overall authentication generation with a fresh value and require every client and worker to pair again. Rotate or reauthorize restored connector credentials and reconcile outstanding effects before reopening dispatch. Pairing, duplicate execution and content injection have release tests in [evaluation](EVALUATION.md).
