# Claude runs

Oliver’s first Claude workflow uses the official Messages API for named text runs. The coordinator can finish tracking a run while the phone is disconnected or the Windows worker is offline. The paired app shows the most recent 20 runs. [Claude Messages API](https://platform.claude.com/docs/en/api/messages/create)

## Host setup

Apply the coordinator’s database migrations using its existing `migrate` command. Set `ANTHROPIC_API_KEY` and `OLIVER_CLAUDE_MODEL` in the coordinator’s process environment. Use a model on your API account that supports structured output. Keep the key on the host. Sending a prompt consumes the API account’s usage allowance. [Model overview](https://platform.claude.com/docs/en/about-claude/models/overview) · [Structured outputs](https://platform.claude.com/docs/en/build-with-claude/structured-outputs)

Start the coordinator with its existing private TLS setup. Use the **Claude** tab in the paired app. Enter a run name and prompt, and optionally specify a short phrase you expect in the answer. Tap **Send to Claude**. Claude receives the prompt. Oliver checks the required phrase itself using a case-insensitive match. The check says whether that phrase appears.

Tap **Record prompt** to dictate a prompt. Stop and transcribe the clip, then review or edit the text before tapping **Send to Claude**. The clip goes to your paired host’s speech service. Claude receives the text after you send it. [Phone speech setup](../VOICE.md#phone-push-to-talk)

In a configured phone build, open **Phone alerts** in the Claude tab and tap **Turn on alerts**. Oliver can send a private lock-screen alert when Claude finishes or needs input while the laptop is off. Tap it to open the run. [Phone alert setup](OLIVER_CLAUDE_ALERTS.md)

The app shows Claude’s answer or clarification question. Use **Reply to Claude** to type the missing details, or **Record reply** to dictate and edit them first. **Send reply** continues the same run. A run supports up to three clarification replies. When a run cannot accept another reply, start a new prompt with the missing details. **Read summary** speaks the status, phrase check, and a short excerpt.

## Status and recovery

| Status | Meaning |
| --- | --- |
| Running | Oliver recorded the run and is waiting for the provider response |
| Answer received | Claude returned a valid text answer |
| Needs input | The provider paused or Claude returned a clarification question |
| Incomplete | Generation reached a limit, or Oliver could not validate a complete answer |
| Failed | Claude refused or rejected the request |
| Outcome unknown | Oliver could not confirm a provider response, or the host stopped before saving a result |

If the app loses a submission response, **Retry run submission** or **Retry reply** uses the same request ID while the paired screen remains open. The host returns the original run for repeated IDs with matching inputs. A new reply must match the current question’s turn number. Check **Recent runs** after reopening the app or before discarding a retry.

The database stores the title, latest output, result state, provider message ID when available, and request fingerprints. When Claude asks a replyable question, Oliver also stores the prompt, clarification turns, and requested phrase in the owner’s run record so another paired device can answer. It clears that context when a reply starts and saves it again only if another replyable question arrives. One run per owner can be in progress. Each provider request has a 45-second deadline. The coordinator projects an interrupted turn as unknown after 70 seconds and keeps its request ID tied to the original run.

The paired API exposes list and submit on `/v1/claude/runs`, detail on `/v1/claude/runs/{id}`, and clarification replies on `/v1/claude/runs/{id}/reply`. Each uses the current paired client authorization. This integration uses a Claude API account for text conversations. [Claude’s Messages history format](https://platform.claude.com/docs/en/build-with-claude/working-with-messages)

## Verification

On a disposable PostgreSQL fixture run `cargo test --locked -p oliver-coordinator --lib durable_claude_runs -- --ignored`. The test uses a local simulated Messages endpoint and sends no requests to a live API account. [Fault test setup](../tests/faults/README.md)
