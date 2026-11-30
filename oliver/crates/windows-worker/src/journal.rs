use std::{path::Path, time::Duration};

use oliver_protocol::v1::{EffectOutcome, EffectResult};
use sqlx::sqlite::{SqliteConnectOptions, SqlitePool, SqlitePoolOptions, SqliteSynchronous};

pub struct Journal(SqlitePool);

impl Journal {
    pub async fn close(self) {
        self.0.close().await;
    }

    pub async fn open(file: &Path) -> Result<Self, sqlx::Error> {
        let options = SqliteConnectOptions::new()
            .filename(file)
            .create_if_missing(true)
            .synchronous(SqliteSynchronous::Full)
            .busy_timeout(Duration::from_secs(1));
        let pool = SqlitePoolOptions::new()
            .max_connections(1)
            .connect_with(options)
            .await?;
        sqlx::query(
            "create table if not exists effects (
                permit_id text primary key,
                outcome integer,
                evidence_id text not null default '',
                acknowledged integer not null default 0
            ) strict",
        )
        .execute(&pool)
        .await?;
        Ok(Self(pool))
    }

    pub async fn begin(&self, permit_id: &str) -> Result<bool, sqlx::Error> {
        let result = sqlx::query(
            "insert into effects (permit_id) values (?1) on conflict (permit_id) do nothing",
        )
        .bind(permit_id)
        .execute(&self.0)
        .await?;
        Ok(result.rows_affected() == 1)
    }

    pub async fn finish(&self, receipt: &EffectResult) -> Result<(), sqlx::Error> {
        let changed = sqlx::query(
            "update effects set outcome = ?2, evidence_id = ?3 where permit_id = ?1 and outcome is null",
        )
        .bind(&receipt.permit_id)
        .bind(receipt.outcome)
        .bind(&receipt.evidence_id)
        .execute(&self.0)
        .await?;
        if changed.rows_affected() != 1 {
            return Err(sqlx::Error::RowNotFound);
        }
        Ok(())
    }

    pub async fn pending(&self) -> Result<Vec<EffectResult>, sqlx::Error> {
        let rows = sqlx::query_as::<_, (String, Option<i32>, String)>(
            "select permit_id, outcome, evidence_id from effects
             where acknowledged = 0 order by rowid limit 32",
        )
        .fetch_all(&self.0)
        .await?;
        Ok(rows
            .into_iter()
            .map(|(permit_id, outcome, evidence_id)| EffectResult {
                permit_id,
                outcome: outcome.unwrap_or(EffectOutcome::Unknown as i32),
                evidence_id,
            })
            .collect())
    }

    pub async fn acknowledge(&self, permit_id: &str) -> Result<(), sqlx::Error> {
        sqlx::query("update effects set acknowledged = 1 where permit_id = ?1")
            .bind(permit_id)
            .execute(&self.0)
            .await?;
        Ok(())
    }
}
