# Oliver founding design

Draft for review · 20 November 2026

Oliver is one assistant accessible from Harsh's Windows laptop and phone. It must answer questions and accept tasks on the phone even when the laptop is off. It should then carry out authorized work where the appropriate apps or devices are available and show the evidence for its result.

## Approaches

| Approach | Consequence |
| --- | --- |
| Laptop hosts everything | Direct access to local apps and lowest operational overhead. Phone access stops when Windows is unavailable. |
| Always-on service stores a queue, laptop handles all inference | Phone can submit tasks and read status while Windows is off. General answers wait until Windows is available. |
| Always-on coordinator and independent inference with Windows execution | Phone answers and task intake stay available while Windows is off. Windows work waits for the appropriate signed-in session. This is the proposed design implementing Harsh's availability choice. |

The coordinator owns intent, plans, policies, task history and notifications. The Windows worker owns local app execution and authenticated sessions. Supported API actions can run on the host with a scoped connection. Browser and desktop actions remain tied to the environment hosting those sessions. Open-weight inference allows Oliver to answer independently of Harsh's third-party AI accounts.

The first end-to-end outcome is a phone request submitted with the laptop off, persisted through a coordinator restart, executed after Windows returns, then verified and shown on both devices. The first release also answers general questions and sends a private completion alert to the real phone.

The [reference reel](https://www.instagram.com/reel/Df0KciJK2RC/) adds a second interaction pattern. Oliver can notice an opt-in event and alert Harsh with a useful next step. For account security, prove the notification path with a synthetic event, then integrate supported sources. The proposed response links to the official account security controls for Harsh to review.

The hosting provider and spend remain open. Prove the design on private test infrastructure and size inference before an externally hosted setup is selected. Version one covers one owner and two devices. Additional device nodes, generalized computer control, richer learning and research are separate milestones.

For detailed requirements and remaining risks see [product](../../../JARVIS_SPEC.md), [architecture](../../../ARCHITECTURE.md), [decisions](../../../DECISIONS.md), [security](../../../SECURITY.md), [evaluation](../../../EVALUATION.md), and [roadmap](../../../ROADMAP.md). The [repository index](../../../README.md) links all subsystem documents.
