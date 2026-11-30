use oliver_protocol::v1::{EffectOutcome, EffectPermit, EffectResult, StartEffectRequest};
use sqlx::types::Uuid;

use super::{DeviceToken, TaskStore, WorkerError};

const MAX_START_MS: i64 = 2_000;

#[derive(sqlx::FromRow)]
struct Attempt {
    task_id: Uuid,
    state: String,
    expires_unix_ms: i64,
    lease_until_unix_ms: i64,
    permit_id: Option<Uuid>,
    start_until_unix_ms: Option<i64>,
}

impl TaskStore {
    pub async fn issue_worker_permit(
        &self,
        token: &DeviceToken,
        coordinator_id: Uuid,
        request: StartEffectRequest,
    ) -> Result<EffectPermit, WorkerError> {
        let attempt_id = Uuid::parse_str(&request.attempt_id).map_err(|_| WorkerError::Invalid)?;
        let generation =
            i64::try_from(request.session_generation).map_err(|_| WorkerError::Invalid)?;
        if request.intent_revision != 1 {
            return Err(WorkerError::Invalid);
        }
        let mut scope = self.worker_scope(token).await?;
        let now = scope.now_ms().await?;
        let attempt = sqlx::query_as::<_, Attempt>(
            "select a.task_id, t.state, t.expires_unix_ms, a.lease_until_unix_ms,
                    a.permit_id, a.start_until_unix_ms
             from oliver.attempts a
             join oliver.tasks t on (t.owner_id, t.active_attempt_id) = (a.owner_id, a.attempt_id)
             join oliver.worker_sessions s on (s.owner_id, s.device_id) = (t.owner_id, t.executor_id)
             join oliver.devices origin on (origin.owner_id, origin.device_id) = (t.owner_id, t.origin_device_id)
             where a.owner_id = $1 and t.executor_id = $2 and a.attempt_id = $3
             and a.generation = $4 and s.generation = $4 and s.coordinator_id = $5
             and s.ready_until_unix_ms > $6 and t.expires_unix_ms > $6 and origin.revoked_at is null",
        )
        .bind(scope.owner_id)
        .bind(scope.device_id)
        .bind(attempt_id)
        .bind(generation)
        .bind(coordinator_id)
        .bind(now)
        .fetch_optional(&mut *scope.tx)
        .await?
        .ok_or(WorkerError::Ineligible)?;

        let (permit, budget) = match attempt.state.as_str() {
            "leased" if attempt.lease_until_unix_ms > now => {
                let until = (now + MAX_START_MS)
                    .min(attempt.expires_unix_ms)
                    .min(attempt.lease_until_unix_ms);
                let id: Uuid = sqlx::query_scalar(
                    "update oliver.attempts set permit_id = gen_random_uuid(), start_until_unix_ms = $3
                     where owner_id = $1 and attempt_id = $2 returning permit_id",
                )
                .bind(scope.owner_id)
                .bind(attempt_id)
                .bind(until)
                .fetch_one(&mut *scope.tx)
                .await?;
                sqlx::query("update oliver.tasks set state = 'executing' where owner_id = $1 and task_id = $2")
                    .bind(scope.owner_id)
                    .bind(attempt.task_id)
                    .execute(&mut *scope.tx)
                    .await?;
                scope.append_event(attempt.task_id, "started").await?;
                (id, until - now)
            }
            "executing" => {
                let id = attempt.permit_id.ok_or(WorkerError::Ineligible)?;
                let until = attempt
                    .start_until_unix_ms
                    .filter(|until| *until > now)
                    .ok_or(WorkerError::Ineligible)?;
                (id, until - now)
            }
            _ => return Err(WorkerError::Ineligible),
        };
        scope.tx.commit().await?;
        Ok(EffectPermit {
            permit_id: permit.to_string(),
            binding: Some(request),
            start_budget_ms: budget as u32,
        })
    }

    pub async fn record_worker_result(
        &self,
        token: &DeviceToken,
        receipt: EffectResult,
    ) -> Result<(), WorkerError> {
        let permit = Uuid::parse_str(&receipt.permit_id).map_err(|_| WorkerError::Invalid)?;
        let (outcome, needs_evidence) = match EffectOutcome::try_from(receipt.outcome) {
            Ok(EffectOutcome::Opened) => ("opened", true),
            Ok(EffectOutcome::AlreadyOpen) => ("already_open", true),
            Ok(EffectOutcome::Unknown) => ("outcome_unknown", false),
            Ok(EffectOutcome::NotStarted) => ("not_started", false),
            _ => return Err(WorkerError::Invalid),
        };
        let evidence = if needs_evidence {
            Some(Uuid::parse_str(&receipt.evidence_id).map_err(|_| WorkerError::Invalid)?)
        } else if receipt.evidence_id.is_empty() {
            None
        } else {
            return Err(WorkerError::Invalid);
        };
        let mut scope = self.worker_scope(token).await?;
        let stored = sqlx::query_as::<_, (Uuid, Option<String>, Option<Uuid>, String)>(
            "select a.task_id, a.outcome, a.evidence_id, t.state
             from oliver.attempts a join oliver.tasks t
                 on (t.owner_id, t.active_attempt_id) = (a.owner_id, a.attempt_id)
             where a.owner_id = $1 and a.permit_id = $2 and t.executor_id = $3",
        )
        .bind(scope.owner_id)
        .bind(permit)
        .bind(scope.device_id)
        .fetch_optional(&mut *scope.tx)
        .await?
        .ok_or(WorkerError::Ineligible)?;
        let (task_id, previous, previous_evidence, state) = stored;
        if let Some(previous) = previous {
            return if previous == outcome && previous_evidence == evidence {
                Ok(())
            } else {
                Err(WorkerError::Ineligible)
            };
        }
        let next = match outcome {
            "opened" | "already_open" => "succeeded",
            "not_started" if state == "cancel_requested" => "cancelled",
            "not_started" => "needs_input",
            _ => "outcome_unknown",
        };
        sqlx::query("update oliver.attempts set outcome = $3, evidence_id = $4 where owner_id = $1 and permit_id = $2")
            .bind(scope.owner_id)
            .bind(permit)
            .bind(outcome)
            .bind(evidence)
            .execute(&mut *scope.tx)
            .await?;
        sqlx::query(
            "update oliver.tasks set state = $3, result = $4 where owner_id = $1 and task_id = $2",
        )
        .bind(scope.owner_id)
        .bind(task_id)
        .bind(next)
        .bind(outcome)
        .execute(&mut *scope.tx)
        .await?;
        scope.append_event(task_id, next).await?;
        scope.tx.commit().await?;
        Ok(())
    }
}
