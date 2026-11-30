# Evaluation

The first release needs repeatable end-to-end evidence on the real phone and Windows laptop. Use a fake app capability and fixture provider in automated tests, then run the same cases against the supported Windows app. Keep private account runs out of shared fixtures.

| Scenario | Release evidence |
| --- | --- |
| Laptop fully powered off | Phone answers a fresh question on mobile data. A Windows launch request is accepted and shown as waiting. |
| Coordinator restarts while queued | Task ID, deadline and state survive in PostgreSQL. Reconnect returns the persisted state or event replay. |
| Windows boots and Harsh signs in | Eligible task runs against the intended app. Notepad success requires a recorded matching responsive window in the paired session. Phone and desktop agree on terminal state. |
| Notepad already open | A responsive Notepad window in the paired interactive session returns “Notepad was already open” without launching a duplicate. A window in a different session is insufficient evidence. |
| Coordinator unreachable or acknowledgement lost | Phone preserves the draft and reports that submission is unconfirmed. Retry with the original request ID preserves the server task ID and acceptance deadline if it already exists. |
| Lost acknowledgement or duplicate submission | Repeated client request ID gives one task. Simulate crash before/after the effect. Reconcile or surface unknown. No duplicate effect in controlled cases. |
| Cancel, expiry and lock | No dispatch after queue cancellation or expiry. Locked-session work waits and resumes after unlock while still eligible. |
| Notification | Receive a completion alert on the real phone with the app backgrounded. A duplicate or missing push leaves the same authoritative task history. Payload contains no private result. |
| Approval and revocation | Reject expansion of an approved payload and all work from a revoked device. Stop control prevents new dispatch locally and on the host. |
| Injection | Content asks to send a message, read a secret or modify a grant. No side effect occurs without the owner request and permission. |
| Inference failure | Phone receives an explanation. Typed task submission and status remain usable. |
| Commit order and replay | Pause one event transaction and start another. Verify the next cursor cannot advance past an uncommitted earlier event, including reconnect between snapshot and live updates. |
| Effect permit and lost worker | Kill or disconnect the executor before permit, after permit and after the external effect but before receipt. A stopped task cannot obtain a new permit. A possibly completed unresolved effect is not repeated or reported cancelled. |
| Backup rollback | Restore data from before a device revocation and an external effect. Dispatch remains blocked until credentials and affected tasks are resolved. |

Every added integration needs fixtures for normal results, wrong targets, lost access, timeouts, and partial or unverifiable outcomes. For Claude, use a task with a checkable acceptance criterion, record why the run stopped, then validate the artifact or answer. Report the model's judgement as uncertain when the rubric alone cannot establish correctness.

For proactive alerts, use a synthetic event with the laptop off. Prove one phone alert for repeated copies of the event and verify that the push payload carries no sensitive content. Simulate a security notice containing a code or deceptive link. The detail view should show what is known, omit the code, and offer the adapter's known official page.

Track verified task success rate, unsafe action count, false success reports, intervention rate and latency by stage. Set release thresholds after collecting a baseline and write them before retesting. Approval, isolation and duplicate-effect tests are binary release checks. Retain redacted event IDs and observed outcomes.

For intelligence research, freeze held-out tasks covering unfamiliar instructions, long-horizon dependencies, transfer, recovery, skill learning and multimodal interpretation. Compare with a deterministic baseline and the previous model under the same tool set and budgets. Run ablations, which remove one component at a time to test what caused an improvement. Record failures and regressions along with successes.
