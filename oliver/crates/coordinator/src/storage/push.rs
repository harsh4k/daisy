use sqlx::types::Uuid;

use super::{ClientSession, TaskStore, claude::ClaudeState, lock_owner};

#[derive(sqlx::FromRow)]
pub(crate) struct PushAlert {
    pub alert_id: Uuid,
    pub lease_id: Uuid,
    pub run_id: Uuid,
    pub token: String,
    pub kind: ClaudeState,
    pub receipt: Option<String>,
    pub attempts: i32,
    pub ttl_seconds: i32,
}

pub(crate) enum PushResolution {
    Accepted(String),
    Retry,
    Done,
    Unregistered,
}

impl ClientSession<'_> {
    pub(crate) fn push_available(&self, owner: Option<Uuid>) -> bool {
        owner == Some(self.owner_id)
    }

    pub(crate) async fn push_enabled(mut self) -> Result<bool, sqlx::Error> {
        let enabled = sqlx::query_scalar(
            "select exists (select 1 from oliver.claude_push_devices
             where owner_id = $1 and device_id = $2)",
        )
        .bind(self.owner_id)
        .bind(self.device_id)
        .fetch_one(&mut *self.tx)
        .await?;
        self.tx.commit().await?;
        Ok(enabled)
    }

    pub(crate) async fn set_push_token(mut self, token: Option<&str>) -> Result<(), sqlx::Error> {
        if let Some(token) = token {
            // Re-pairing can produce the same Expo token. Move it off the former device.
            sqlx::query(
                "delete from oliver.claude_push_devices where owner_id = $1
                 and ((device_id = $2 and token <> $3) or (device_id <> $2 and token = $3))",
            )
            .bind(self.owner_id)
            .bind(self.device_id)
            .bind(token)
            .execute(&mut *self.tx)
            .await?;
            sqlx::query(
                "insert into oliver.claude_push_devices (owner_id, device_id, token)
                 values ($1, $2, $3) on conflict (owner_id, device_id) do nothing",
            )
            .bind(self.owner_id)
            .bind(self.device_id)
            .bind(token)
            .execute(&mut *self.tx)
            .await?;
        } else {
            sqlx::query(
                "delete from oliver.claude_push_devices where owner_id = $1 and device_id = $2",
            )
            .bind(self.owner_id)
            .bind(self.device_id)
            .execute(&mut *self.tx)
            .await?;
        }
        self.tx.commit().await
    }
}

impl TaskStore {
    pub(crate) async fn claim_push(&self, owner: Uuid) -> Result<Option<PushAlert>, sqlx::Error> {
        let mut tx = self.owner_transaction(owner, false).await?;
        if !lock_owner(&mut tx, owner).await? {
            return Ok(None);
        }
        sqlx::query(
            "delete from oliver.claude_push_outbox
             where owner_id = $1 and (expires_at <= statement_timestamp()
                  or (attempts >= 5 and available_at <= statement_timestamp()))",
        )
        .bind(owner)
        .execute(&mut *tx)
        .await?;
        let alert = sqlx::query_as::<_, PushAlert>(
            "with pending as (
                select queued.alert_id, push.token
                from oliver.claude_push_outbox queued
                join oliver.claude_push_devices push using (owner_id, device_id)
                join oliver.devices device using (owner_id, device_id)
                join oliver.claude_runs run using (owner_id, run_id)
                where queued.owner_id = $1 and queued.available_at <= statement_timestamp()
                  and queued.expires_at > statement_timestamp() and queued.attempts < 5
                  and device.revoked_at is null and device.role = 'owner_client'
                  and (queued.receipt is not null or (run.turn = queued.turn and run.state = queued.kind))
                order by queued.available_at, queued.alert_id limit 1
             )
             update oliver.claude_push_outbox queued set lease_id = gen_random_uuid(),
                available_at = statement_timestamp() + interval '45 seconds',
                attempts = queued.attempts + 1
             from pending where queued.owner_id = $1 and queued.alert_id = pending.alert_id
             returning queued.alert_id, queued.lease_id, queued.run_id, pending.token,
                queued.kind, queued.receipt, queued.attempts,
                floor(extract(epoch from (queued.expires_at - statement_timestamp())))::integer as ttl_seconds",
        )
        .bind(owner)
        .fetch_optional(&mut *tx)
        .await?;
        tx.commit().await?;
        Ok(alert)
    }

    pub(crate) async fn resolve_push(
        &self,
        owner: Uuid,
        alert: &PushAlert,
        resolution: PushResolution,
    ) -> Result<(), sqlx::Error> {
        let mut tx = self.owner_transaction(owner, false).await?;
        lock_owner(&mut tx, owner).await?;
        match resolution {
            PushResolution::Accepted(receipt) => {
                sqlx::query(
                    "update oliver.claude_push_outbox set receipt = $4, attempts = 0, lease_id = null,
                     available_at = statement_timestamp() + interval '15 minutes',
                     expires_at = statement_timestamp() + interval '4 hours'
                     where owner_id = $1 and alert_id = $2 and lease_id = $3",
                )
                .bind(owner).bind(alert.alert_id).bind(alert.lease_id).bind(receipt)
                .execute(&mut *tx).await?;
            }
            PushResolution::Retry if alert.attempts < 5 => {
                let delay = 15 * (1 << (alert.attempts - 1));
                sqlx::query(
                    "update oliver.claude_push_outbox set lease_id = null,
                     available_at = statement_timestamp() + make_interval(secs => $4)
                     where owner_id = $1 and alert_id = $2 and lease_id = $3",
                )
                .bind(owner)
                .bind(alert.alert_id)
                .bind(alert.lease_id)
                .bind(f64::from(delay))
                .execute(&mut *tx)
                .await?;
            }
            PushResolution::Unregistered => {
                sqlx::query(
                    "delete from oliver.claude_push_devices push
                     using oliver.claude_push_outbox queued
                     where queued.owner_id = $1 and queued.alert_id = $2 and queued.lease_id = $3
                     and push.owner_id = queued.owner_id and push.device_id = queued.device_id",
                )
                .bind(owner)
                .bind(alert.alert_id)
                .bind(alert.lease_id)
                .execute(&mut *tx)
                .await?;
            }
            PushResolution::Done | PushResolution::Retry => {
                sqlx::query(
                    "delete from oliver.claude_push_outbox
                     where owner_id = $1 and alert_id = $2 and lease_id = $3",
                )
                .bind(owner)
                .bind(alert.alert_id)
                .bind(alert.lease_id)
                .execute(&mut *tx)
                .await?;
            }
        }
        tx.commit().await
    }
}
