use oliver_protocol::v1::{AppTarget, TaskLease};
use sqlx::types::Uuid;

use super::{
    ClientSession, DeviceRole, DeviceToken, TaskStore, devices::verify_device, lock_owner,
};

const READY_WINDOW_MS: i64 = 15_000;
const LEASE_MS: i64 = 15_000;

#[derive(Debug)]
pub enum WorkerError {
    Unauthorized,
    Ineligible,
    Invalid,
    Storage(sqlx::Error),
}

impl From<sqlx::Error> for WorkerError {
    fn from(value: sqlx::Error) -> Self {
        Self::Storage(value)
    }
}

#[derive(Clone, Copy)]
pub struct WorkerSessionKey {
    pub generation: i64,
    pub coordinator_id: Uuid,
}

impl TaskStore {
    pub async fn register_worker(
        &self,
        token: &DeviceToken,
        coordinator_id: Uuid,
    ) -> Result<WorkerSessionKey, WorkerError> {
        let mut scope = self.worker_scope(token).await?;
        scope.retire_worker_tasks(true, true, 0).await?;
        let generation = sqlx::query_scalar(
            "insert into oliver.worker_sessions (owner_id, device_id, generation, coordinator_id)
             values ($1, $2, 1, $3)
             on conflict (owner_id, device_id) do update
                 set generation = oliver.worker_sessions.generation + 1,
                     coordinator_id = excluded.coordinator_id, ready_until_unix_ms = 0
             returning generation",
        )
        .bind(scope.owner_id)
        .bind(scope.device_id)
        .bind(coordinator_id)
        .fetch_one(&mut *scope.tx)
        .await?;
        scope.tx.commit().await?;
        Ok(WorkerSessionKey {
            generation,
            coordinator_id,
        })
    }

    pub async fn worker_heartbeat(
        &self,
        token: &DeviceToken,
        key: WorkerSessionKey,
        ready: bool,
    ) -> Result<Option<TaskLease>, WorkerError> {
        let mut scope = self.worker_scope(token).await?;
        let now = scope.now_ms().await?;
        let updated = sqlx::query(
            "update oliver.worker_sessions set ready_until_unix_ms = $5
             where owner_id = $1 and device_id = $2 and generation = $3 and coordinator_id = $4",
        )
        .bind(scope.owner_id)
        .bind(scope.device_id)
        .bind(key.generation)
        .bind(key.coordinator_id)
        .bind(if ready { now + READY_WINDOW_MS } else { 0 })
        .execute(&mut *scope.tx)
        .await?;
        if updated.rows_affected() != 1 {
            return Err(WorkerError::Ineligible);
        }
        scope.retire_worker_tasks(false, !ready, now).await?;
        let lease = if ready {
            scope.lease_next(key.generation, now).await?
        } else {
            None
        };
        scope.tx.commit().await?;
        Ok(lease)
    }

    pub async fn disconnect_worker(
        &self,
        token: &DeviceToken,
        key: WorkerSessionKey,
    ) -> Result<(), WorkerError> {
        let mut scope = self.worker_scope(token).await?;
        let disconnected = sqlx::query(
            "update oliver.worker_sessions set ready_until_unix_ms = 0
             where owner_id = $1 and device_id = $2 and generation = $3 and coordinator_id = $4",
        )
        .bind(scope.owner_id)
        .bind(scope.device_id)
        .bind(key.generation)
        .bind(key.coordinator_id)
        .execute(&mut *scope.tx)
        .await?;
        if disconnected.rows_affected() == 1 {
            scope.retire_worker_tasks(true, true, 0).await?;
        }
        scope.tx.commit().await?;
        Ok(())
    }

    pub(super) async fn worker_scope(
        &self,
        token: &DeviceToken,
    ) -> Result<ClientSession<'_>, WorkerError> {
        let mut tx = self.owner_transaction(token.owner_id, false).await?;
        if !verify_device(&mut tx, token, DeviceRole::WindowsExecutor).await?
            || !lock_owner(&mut tx, token.owner_id).await?
            || !verify_device(&mut tx, token, DeviceRole::WindowsExecutor).await?
        {
            return Err(WorkerError::Unauthorized);
        }
        Ok(ClientSession {
            tx,
            owner_id: token.owner_id,
            device_id: token.device_id,
        })
    }
}

impl ClientSession<'_> {
    async fn retire_worker_tasks(
        &mut self,
        disconnected: bool,
        requeue_leased: bool,
        now: i64,
    ) -> Result<(), sqlx::Error> {
        let changed = sqlx::query_as::<_, (Uuid, String)>(
            "update oliver.tasks t
             set state = case when t.state = 'leased' then 'waiting_for_device' else 'outcome_unknown' end,
                 active_attempt_id = case when t.state = 'leased' then null else t.active_attempt_id end
             from oliver.attempts a
             where t.owner_id = $1 and t.executor_id = $2
             and (a.owner_id, a.attempt_id) = (t.owner_id, t.active_attempt_id)
             and (t.state = 'leased' and ($3 or $5 or a.lease_until_unix_ms <= $4)
                  or t.state in ('executing', 'cancel_requested')
                     and ($3 or a.start_until_unix_ms + 30000 <= $4))
             returning t.task_id, t.state",
        )
        .bind(self.owner_id)
        .bind(self.device_id)
        .bind(disconnected)
        .bind(now)
        .bind(requeue_leased)
        .fetch_all(&mut *self.tx)
        .await?;
        for (task_id, state) in changed {
            self.append_event(
                task_id,
                if state == "waiting_for_device" {
                    "requeued"
                } else {
                    "outcome_unknown"
                },
            )
            .await?;
        }
        Ok(())
    }

    async fn lease_next(
        &mut self,
        generation: i64,
        now: i64,
    ) -> Result<Option<TaskLease>, sqlx::Error> {
        let task = sqlx::query_as::<_, (Uuid, i64)>(
            "select t.task_id, t.expires_unix_ms from oliver.tasks t
             join oliver.devices d on (d.owner_id, d.device_id) = (t.owner_id, t.origin_device_id)
             where t.owner_id = $1 and t.executor_id = $2 and t.state = 'waiting_for_device'
             and t.expires_unix_ms > $3 and d.revoked_at is null
             and not exists (
                 select 1 from oliver.tasks current
                 where current.owner_id = $1 and current.executor_id = $2
                 and current.state in ('leased', 'executing', 'cancel_requested')
             )
             order by t.accepted_unix_ms, t.task_id limit 1",
        )
        .bind(self.owner_id)
        .bind(self.device_id)
        .bind(now)
        .fetch_optional(&mut *self.tx)
        .await?;
        let Some((task_id, expires)) = task else {
            return Ok(None);
        };
        let attempt_id: Uuid = sqlx::query_scalar(
            "insert into oliver.attempts (owner_id, task_id, generation, lease_until_unix_ms)
             values ($1, $2, $3, $4) returning attempt_id",
        )
        .bind(self.owner_id)
        .bind(task_id)
        .bind(generation)
        .bind(expires.min(now + LEASE_MS))
        .fetch_one(&mut *self.tx)
        .await?;
        sqlx::query(
            "update oliver.tasks set state = 'leased', active_attempt_id = $3
             where owner_id = $1 and task_id = $2",
        )
        .bind(self.owner_id)
        .bind(task_id)
        .bind(attempt_id)
        .execute(&mut *self.tx)
        .await?;
        self.append_event(task_id, "leased").await?;
        Ok(Some(TaskLease {
            task_id: task_id.to_string(),
            attempt_id: attempt_id.to_string(),
            intent_revision: 1,
            target: AppTarget::Notepad as i32,
            expires_unix_ms: expires as u64,
        }))
    }
}
