use std::time::Duration;

use sqlx::{
    PgPool, Postgres, Transaction, migrate::MigrateError, postgres::PgPoolOptions, types::Uuid,
};

mod claude;
mod devices;
mod pairing;
mod push;
mod tasks;
mod worker;
mod worker_effect;

pub use claude::{
    ClaudeConversation, ClaudeResult, ClaudeRun, ClaudeState, Followup, MAX_CLAUDE_TURN,
};
pub use devices::{DeviceRole, DeviceToken};
pub use pairing::{PairingRequest, PairingResult};
pub(crate) use push::{PushAlert, PushResolution};
pub use tasks::{CancelResult, SubmitResult};
pub use worker::{WorkerError, WorkerSessionKey};

pub struct TaskStore(PgPool);

pub struct ClientSession<'a> {
    tx: Transaction<'a, Postgres>,
    owner_id: Uuid,
    device_id: Uuid,
}

impl TaskStore {
    fn pool_options() -> PgPoolOptions {
        PgPoolOptions::new()
            .max_connections(4)
            .acquire_timeout(Duration::from_secs(2))
    }

    pub async fn connect(url: &str) -> Result<Self, sqlx::Error> {
        Ok(Self(Self::pool_options().connect(url).await?))
    }

    pub fn connect_lazy(url: &str) -> Result<Self, sqlx::Error> {
        Ok(Self(Self::pool_options().connect_lazy(url)?))
    }

    pub async fn check_ready(&self) -> Result<(), sqlx::Error> {
        sqlx::query("select state from oliver.tasks limit 0")
            .execute(&self.0)
            .await?;
        sqlx::query("select 1 from oliver.devices limit 0")
            .execute(&self.0)
            .await?;
        sqlx::query("select 1 from oliver.pairing_invitations limit 0")
            .execute(&self.0)
            .await?;
        Ok(())
    }

    pub async fn migrate(&self) -> Result<(), MigrateError> {
        sqlx::migrate!("../../infra/postgres/migrations")
            .run(&self.0)
            .await
    }

    async fn owner_transaction(
        &self,
        owner_id: Uuid,
        consistent_read: bool,
    ) -> Result<Transaction<'_, Postgres>, sqlx::Error> {
        let mut tx = self.0.begin().await?;
        if consistent_read {
            sqlx::query("set transaction isolation level repeatable read read only")
                .execute(&mut *tx)
                .await?;
        }
        sqlx::query("select set_config('oliver.owner_id', $1, true)")
            .bind(owner_id.to_string())
            .execute(&mut *tx)
            .await?;
        Ok(tx)
    }
}

async fn lock_owner(tx: &mut Transaction<'_, Postgres>, owner: Uuid) -> Result<bool, sqlx::Error> {
    Ok(sqlx::query_scalar::<_, i64>(
        "select last_event from oliver.owner_cursor where owner_id = $1 for update",
    )
    .bind(owner)
    .fetch_optional(&mut **tx)
    .await?
    .is_some())
}
