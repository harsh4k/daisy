# Oliver product specification

Oliver is one persistent assistant for Harsh. A request issued on either device has one task ID and one history. Oliver should interpret the goal, perform enabled actions, verify the outcome, and show or speak the result. It should explain what is blocking a task and what Harsh can do about it.

Oliver should also act on specific events Harsh has opted into monitoring. It can surface important events without waiting for a question, explain what it observed, and offer a next action. An account security alert can reach Harsh's phone while the laptop is off if its source is available to the host. The [reference reel](https://www.instagram.com/reel/Df0KciJK2RC/) illustrates the proactive notification and follow-up experience.

## First usable release

1. The phone can ask a text question and get an answer from Oliver's own inference service with the laptop powered off.
2. The phone can submit “Open Notepad on my laptop” while the laptop is off. It displays a waiting state and expiry, supports cancellation, and keeps the request through an Oliver restart.
3. If Windows returns before expiry, Oliver can complete the request from a verified Notepad window in the paired interactive session. Existing windows and fresh launches have distinct results. The laptop and phone show the same outcome. The phone receives a completion notification under its configured privacy settings.
4. Harsh can stop new actions, revoke a phone, and inspect what Oliver did from a connected device. The laptop has a local stop control for its worker.

## Capabilities

| Request | Execution target | Proof or honest fallback |
| --- | --- | --- |
| Ask a question or check a task | Always-on host | Answer through Oliver's own model, or show an inference error while task intake stays available. |
| Open Riot or Valorant | Windows | First ship a simple app launch. Add Riot and Valorant using the installed launcher and an observable readiness signal. Distinguish launched, updating, ready, and blocked. |
| Ask Claude and read its answer | Windows browser, or a separately authorized remote surface | Submit to the selected account, track the correct turn, assess it against the request, and speak the answer or a summary. Report uncertainty when the quality is subjective. |
| Keep Claude working and tell me | Where the Claude run lives | Track a named run, watch for completion or input required, check the result and notify. Local Claude work pauses or stops with the laptop. A supported remotely hosted run can continue independently. |
| Write on a Notion page | Host if the connector is enabled there | Resolve the permitted page and preview the content when required. Confirm the change by reading the affected block. |
| Play my Spotify playlist | Spotify account and intended playback device | Resolve the library playlist and output device. Confirm playback from client or API state. Report Premium or device constraints when applicable. |
| Draft or send a WhatsApp message | Supported signed-in client | Resolve the exact recipient and prepare a draft. Sending requires explicit approval of the recipient and body. Keep draft, submitted, and delivered status distinct. |
| Tell me who messaged me | Windows notification worker where available | Relay only fields that Windows exposes and Harsh has enabled. Default phone alert hides contents. No live laptop notification stream while the laptop is off. |
| Tell me about a suspicious login | Host when a supported, authorized source is available | Report the source and what it observed. Offer a route to the official account security settings for owner review. A login verification alert alone does not establish that someone signed in. |
| Update my laptop software | Windows | Inventory supported updates, preview exact packages, install the authorized set, and check installed versions. Report unmanaged items and any required restart separately. |

## Scope over time

Start with typed commands and text answers, then add voice and more adapters. Use supported interfaces before screen interaction and treat each account as a separate connection. Login challenges and elevated prompts go to Harsh.

Longer term, Oliver should improve at planning unfamiliar tasks, adapting to failure, using multimodal input and reusing learned procedures. Additional operating systems, devices and physical integrations come after their own design and evaluation. The [evaluation plan](EVALUATION.md) defines how research progress will be measured.
