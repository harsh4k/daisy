# Local task API

The development server listens on IPv4 loopback. These endpoints persist and track a Notepad request. The separate Windows worker performs the action in an unlocked interactive Windows session. Use the [disposable PostgreSQL fixture](../tests/faults/README.md) for development.

## Run it on Windows

Set `OLIVER_DATABASE_URL` to the fixture URL in both terminals. In the first terminal, migrate the disposable database and start the coordinator.

```powershell
cargo run --locked -p oliver-coordinator -- migrate
$env:OLIVER_LOCAL_WORKER_PORT = '17881'
cargo run --locked -p oliver-coordinator
```

In the second terminal, enroll the test client and worker under the same owner. The enrollment command returns the secret once. Store it in a shell variable for this test and keep it out of source control, URLs, and logs. Initialize separate test credentials for each role.

```powershell
$ownerId = [guid]::NewGuid().ToString()
$clientCredential = cargo run --quiet --locked -p oliver-coordinator -- enroll-device $ownerId owner_client
$workerCredential = cargo run --quiet --locked -p oliver-coordinator -- enroll-device $ownerId windows_executor
$executorId = ($workerCredential -split '\.')[1]
$headers = @{ Authorization = "Bearer $clientCredential" }
$base = 'http://127.0.0.1:17880'
$body = @{ request_id = [guid]::NewGuid().ToString(); executor_id = $executorId; kind = 'open_notepad' } | ConvertTo-Json -Compress
$task = Invoke-RestMethod "$base/v1/tasks" -Method Post -Headers $headers -ContentType 'application/json' -Body $body
Invoke-RestMethod "$base/v1/tasks/$($task.task_id)" -Headers $headers
```

Start the Windows worker in the second terminal. Poll the task ID from another approved client session or use the [Windows smoke test](../tests/faults/README.md) to watch completion automatically.

```powershell
$env:OLIVER_LOCAL_WORKER_PORT = '17881'
$env:OLIVER_WORKER_TOKEN = $workerCredential
cargo run --locked -p oliver-windows-worker
```

The worker keeps its per-device SQLite journal under `%LOCALAPPDATA%\Oliver`. Creating `worker.stop` in that folder blocks new local starts. Delete that marker yourself when you want to resume. The development credential comes from the current shell. Platform credential storage and private TLS are future deployment steps.

To cancel an active task from an authorized client:

```powershell
Invoke-RestMethod "$base/v1/tasks/$($task.task_id)/cancel" -Method Post -Headers $headers
```

Revoke a development credential with `cargo run --locked -p oliver-coordinator -- revoke-device $ownerId $deviceId`. The middle component of its token is the device ID. A pending request associated with a revoked device becomes `needs_input` and requires a new submission to run later. Revocation and task mutations serialize through the same owner row.

## HTTP contract

| Request | Result |
| --- | --- |
| `POST /v1/tasks` | `201` on a new request. Retrying the same request and executor returns the same task with `200`. Reusing the ID for a different executor returns `409`. Unknown or revoked executors are rejected on new submissions. |
| `GET /v1/tasks` | Up to 20 recent requests, including completed and expired ones, ordered by acceptance time. |
| `GET /v1/executors` | Up to 50 enrolled, unrevoked Windows executor IDs for this owner. Enrollment alone does not indicate readiness. |
| `GET /v1/tasks/{id}` | The current state and original deadline. Unknown and other-owner task IDs return `404`. |
| `POST /v1/tasks/{id}/cancel` | Cancels a waiting, blocked, or leased task if no start permission was issued. Returns `202` after issuance while the outcome is unresolved. Finished or expired tasks return `409` with their state. |
| `GET /v1/snapshot` | The owner's active tasks and the corresponding committed event cursor from one database snapshot. |
| `GET /v1/events/replay?after=0` | Up to 50 committed events after the supplied cursor. Use the last event's cursor for the next page. |

Task routes require an active `owner_client` credential and return `401` for a missing, revoked, invalid, or worker credential. The development queue holds up to 50 active requests per owner. The host projects expiry from the stored deadline until the worker scheduler can record expiry transitions. A timeout can leave the submission outcome unconfirmed. Retry with the same request ID.

The host requeues a disconnected executor's lease if the coordinator never issued start permission. Once permission was issued, even a lost reply can leave the result unknown. The reconnecting worker uploads completed journal entries or reports an interrupted effect as unknown. The host acknowledges identical duplicate receipts without adding another event.

Enrollment currently uses a local administrative command. Remote phone invitations, live WebSocket updates, and private networking follow in the [v1 implementation plan](superpowers/plans/2026-11-20-oliver-v1.md).
