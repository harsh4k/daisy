use serde::Serialize;
use sqlx::types::Uuid;

use super::ClientSession;

const MAX_WAITING_TASKS: i64 = 50;
const NOTEPAD_TTL_MS: i64 = 3_600_000;

macro_rules! task_sql {
    ($start:literal, $end:literal) => {
        concat!(
            $start,
            " task_id, origin_device_id, executor_id, kind, accepted_unix_ms, expires_unix_ms, state, result ",
            $end
        )
    };
}

mod history;

#[derive(Clone, Copy, Debug, PartialEq, Eq, Serialize, sqlx::Type)]
#[serde(rename_all = "snake_case")]
#[sqlx(type_name = "text", rename_all = "snake_case")]
pub enum TaskState {
    WaitingForDevice,
    Leased,
    Executing,
    Cancelled,
    CancelRequested,
    NeedsInput,
    Expired,
    Succeeded,
    OutcomeUnknown,
}

#[derive(Debug, PartialEq, Eq, Serialize, sqlx::FromRow)]
pub struct Task {
    pub task_id: Uuid,
    pub origin_device_id: Uuid,
    pub executor_id: Uuid,
    pub kind: String,
    pub accepted_unix_ms: i64,
    pub expires_unix_ms: i64,
    pub state: TaskState,
    #[serde(skip_serializing_if = "Option::is_none")]
    pub result: Option<String>,
}

impl Task {
    fn at(mut self, now_ms: i64) -> Self {
        if matches!(
            self.state,
            TaskState::WaitingForDevice | TaskState::NeedsInput
        ) && self.expires_unix_ms <= now_ms
        {
            self.state = TaskState::Expired;
        }
        self
    }
}

pub enum SubmitResult {
    Accepted(Task),
    Replayed(Task),
    Conflict,
    InvalidExecutor,
    QueueFull,
}

pub enum CancelResult {
    Cancelled(Task),
    CancelRequested(Task),
    AlreadyFinished(Task),
    Expired(Task),
    NotFound,
}

#[derive(Serialize, sqlx::FromRow)]
pub struct TaskEvent {
    pub cursor: i64,
    pub task_id: Uuid,
    pub kind: String,
}

#[derive(Serialize)]
pub struct Snapshot {
    pub cursor: i64,
    pub tasks: Vec<Task>,
}

impl ClientSession<'_> {
    pub async fn submit_notepad(
        mut self,
        request_id: Uuid,
        executor_id: Uuid,
    ) -> Result<SubmitResult, sqlx::Error> {
        let now = self.now_ms().await?;
        if let Some(task) = sqlx::query_as::<_, Task>(task_sql!(
            "select",
            "from oliver.tasks where owner_id = $1 and request_id = $2"
        ))
        .bind(self.owner_id)
        .bind(request_id)
        .fetch_optional(&mut *self.tx)
        .await?
        {
            return Ok(if task.executor_id == executor_id {
                SubmitResult::Replayed(task.at(now))
            } else {
                SubmitResult::Conflict
            });
        }

        let executor_allowed: bool = sqlx::query_scalar(
            "select exists (select 1 from oliver.devices where owner_id = $1 and device_id = $2
                            and role = 'windows_executor' and revoked_at is null)",
        )
        .bind(self.owner_id)
        .bind(executor_id)
        .fetch_one(&mut *self.tx)
        .await?;
        if !executor_allowed {
            return Ok(SubmitResult::InvalidExecutor);
        }
        let waiting: i64 = sqlx::query_scalar(
            "select count(*) from oliver.tasks
             where owner_id = $1 and (
                 (state in ('waiting_for_device', 'needs_input') and expires_unix_ms > $2)
                 or state in ('leased', 'executing', 'cancel_requested')
             )",
        )
        .bind(self.owner_id)
        .bind(now)
        .fetch_one(&mut *self.tx)
        .await?;
        if waiting >= MAX_WAITING_TASKS {
            return Ok(SubmitResult::QueueFull);
        }
        let task = sqlx::query_as::<_, Task>(task_sql!(
            "insert into oliver.tasks
                 (owner_id, request_id, origin_device_id, executor_id, kind,
                  accepted_unix_ms, expires_unix_ms)
             values ($1, $2, $3, $4, 'open_notepad', $5, $6) returning",
            ""
        ))
        .bind(self.owner_id)
        .bind(request_id)
        .bind(self.device_id)
        .bind(executor_id)
        .bind(now)
        .bind(now + NOTEPAD_TTL_MS)
        .fetch_one(&mut *self.tx)
        .await?;
        self.append_event(task.task_id, "accepted").await?;
        self.tx.commit().await?;
        Ok(SubmitResult::Accepted(task))
    }

    pub async fn status(mut self, id: Uuid) -> Result<Option<Task>, sqlx::Error> {
        let now = self.now_ms().await?;
        let task = self.find(id).await?;
        self.tx.commit().await?;
        Ok(task.map(|task| task.at(now)))
    }

    pub async fn cancel(mut self, id: Uuid) -> Result<CancelResult, sqlx::Error> {
        let now = self.now_ms().await?;
        let Some(task) = self.find(id).await?.map(|task| task.at(now)) else {
            return Ok(CancelResult::NotFound);
        };
        let (next, event) = match task.state {
            TaskState::Expired => return Ok(CancelResult::Expired(task)),
            TaskState::Cancelled => return Ok(CancelResult::Cancelled(task)),
            TaskState::CancelRequested => return Ok(CancelResult::CancelRequested(task)),
            TaskState::Succeeded | TaskState::OutcomeUnknown => {
                return Ok(CancelResult::AlreadyFinished(task));
            }
            TaskState::Executing => (TaskState::CancelRequested, "cancel_requested"),
            TaskState::WaitingForDevice | TaskState::NeedsInput | TaskState::Leased => {
                (TaskState::Cancelled, "cancelled")
            }
        };
        let cancelled = sqlx::query_as::<_, Task>(task_sql!(
            "update oliver.tasks set state = $3
             where owner_id = $1 and task_id = $2 returning",
            ""
        ))
        .bind(self.owner_id)
        .bind(id)
        .bind(next)
        .fetch_one(&mut *self.tx)
        .await?;
        self.append_event(id, event).await?;
        self.tx.commit().await?;
        Ok(if next == TaskState::CancelRequested {
            CancelResult::CancelRequested(cancelled)
        } else {
            CancelResult::Cancelled(cancelled)
        })
    }

    pub async fn snapshot(mut self) -> Result<Snapshot, sqlx::Error> {
        let now = self.now_ms().await?;
        let cursor =
            sqlx::query_scalar("select last_event from oliver.owner_cursor where owner_id = $1")
                .bind(self.owner_id)
                .fetch_one(&mut *self.tx)
                .await?;
        let tasks = sqlx::query_as::<_, Task>(task_sql!(
            "select",
            "from oliver.tasks where owner_id = $1
             and ((state in ('waiting_for_device', 'needs_input') and expires_unix_ms > $2)
                  or state in ('leased', 'executing', 'cancel_requested'))
             order by accepted_unix_ms, task_id limit $3"
        ))
        .bind(self.owner_id)
        .bind(now)
        .bind(MAX_WAITING_TASKS)
        .fetch_all(&mut *self.tx)
        .await?;
        self.tx.commit().await?;
        Ok(Snapshot { cursor, tasks })
    }

    pub async fn events_after(mut self, cursor: i64) -> Result<Vec<TaskEvent>, sqlx::Error> {
        let events = sqlx::query_as(
            "select cursor, task_id, kind from oliver.task_events
             where owner_id = $1 and cursor > $2 order by cursor limit 50",
        )
        .bind(self.owner_id)
        .bind(cursor)
        .fetch_all(&mut *self.tx)
        .await?;
        self.tx.commit().await?;
        Ok(events)
    }

    async fn find(&mut self, id: Uuid) -> Result<Option<Task>, sqlx::Error> {
        sqlx::query_as::<_, Task>(task_sql!(
            "select",
            "from oliver.tasks where owner_id = $1 and task_id = $2"
        ))
        .bind(self.owner_id)
        .bind(id)
        .fetch_optional(&mut *self.tx)
        .await
    }

    pub(super) async fn now_ms(&mut self) -> Result<i64, sqlx::Error> {
        sqlx::query_scalar("select floor(extract(epoch from clock_timestamp()) * 1000)::bigint")
            .fetch_one(&mut *self.tx)
            .await
    }

    pub(super) async fn append_event(&mut self, task: Uuid, kind: &str) -> Result<(), sqlx::Error> {
        sqlx::query(
            "with advanced_cursor as (
                 update oliver.owner_cursor set last_event = last_event + 1
                 where owner_id = $1 returning last_event
             )
             insert into oliver.task_events (owner_id, cursor, task_id, kind)
             select $1, last_event, $2, $3 from advanced_cursor",
        )
        .bind(self.owner_id)
        .bind(task)
        .bind(kind)
        .execute(&mut *self.tx)
        .await?;
        Ok(())
    }
}
