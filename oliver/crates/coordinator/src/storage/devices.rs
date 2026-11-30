use serde::{Deserialize, Serialize};
use sha2::{Digest, Sha256};
use sqlx::{PgConnection, types::Uuid};

use super::{ClientSession, TaskStore, lock_owner};

impl ClientSession<'_> {
    pub async fn executors(mut self) -> Result<Vec<Uuid>, sqlx::Error> {
        let executors = sqlx::query_scalar(
            "select device_id from oliver.devices
             where owner_id = $1 and role = 'windows_executor' and revoked_at is null
             order by device_id limit 50",
        )
        .bind(self.owner_id)
        .fetch_all(&mut *self.tx)
        .await?;
        self.tx.commit().await?;
        Ok(executors)
    }
}

#[derive(Clone, Copy, Deserialize, Serialize)]
#[serde(rename_all = "snake_case")]
pub enum DeviceRole {
    OwnerClient,
    WindowsExecutor,
}

impl DeviceRole {
    pub fn parse(value: &str) -> Option<Self> {
        match value {
            "owner_client" => Some(Self::OwnerClient),
            "windows_executor" => Some(Self::WindowsExecutor),
            _ => None,
        }
    }

    pub(super) fn as_str(self) -> &'static str {
        match self {
            Self::OwnerClient => "owner_client",
            Self::WindowsExecutor => "windows_executor",
        }
    }
}

pub struct DeviceToken {
    pub owner_id: Uuid,
    pub device_id: Uuid,
    secret: [u8; 32],
}

impl DeviceToken {
    pub(super) fn from_secret(owner_id: Uuid, device_id: Uuid, secret: [u8; 32]) -> Self {
        Self {
            owner_id,
            device_id,
            secret,
        }
    }

    pub fn parse(value: &str) -> Option<Self> {
        if value.len() != 138 {
            return None;
        }
        let (owner, rest) = value.split_once('.')?;
        let (device, encoded) = rest.split_once('.')?;
        let mut secret = [0; 32];
        hex::decode_to_slice(encoded, &mut secret).ok()?;
        Some(Self {
            owner_id: Uuid::parse_str(owner).ok()?,
            device_id: Uuid::parse_str(device).ok()?,
            secret,
        })
    }

    pub fn encode(&self) -> String {
        format!(
            "{}.{}.{}",
            self.owner_id,
            self.device_id,
            hex::encode(self.secret)
        )
    }

    fn digest(&self) -> [u8; 32] {
        Sha256::digest(self.secret).into()
    }
}

impl TaskStore {
    pub async fn enroll_device(
        &self,
        owner_id: Uuid,
        role: DeviceRole,
    ) -> Result<DeviceToken, sqlx::Error> {
        let secret = random_secret()?;
        let mut tx = self.owner_transaction(owner_id, false).await?;
        sqlx::query(
            "insert into oliver.owner_cursor (owner_id) values ($1) on conflict do nothing",
        )
        .bind(owner_id)
        .execute(&mut *tx)
        .await?;
        lock_owner(&mut tx, owner_id).await?;
        let device_id = insert_device(&mut tx, owner_id, role.as_str(), secret).await?;
        tx.commit().await?;
        Ok(DeviceToken {
            owner_id,
            device_id,
            secret,
        })
    }

    pub async fn revoke_device(
        &self,
        owner_id: Uuid,
        device_id: Uuid,
    ) -> Result<bool, sqlx::Error> {
        let mut tx = self.owner_transaction(owner_id, false).await?;
        if !lock_owner(&mut tx, owner_id).await? {
            return Ok(false);
        }
        let result = sqlx::query(
            "update oliver.devices set revoked_at = clock_timestamp()
             where owner_id = $1 and device_id = $2 and revoked_at is null",
        )
        .bind(owner_id)
        .bind(device_id)
        .execute(&mut *tx)
        .await?;
        if result.rows_affected() == 0 {
            return Ok(false);
        }
        sqlx::query(
            "delete from oliver.claude_push_devices where owner_id = $1 and device_id = $2",
        )
        .bind(owner_id)
        .bind(device_id)
        .execute(&mut *tx)
        .await?;
        let mut affected = sqlx::query_as::<_, (Uuid, String)>(
            "update oliver.tasks
             set state = case when state in ('executing', 'cancel_requested')
                              then 'outcome_unknown' else 'needs_input' end
             where owner_id = $1 and (origin_device_id = $2 or executor_id = $2)
             and (state in ('executing', 'cancel_requested')
                  or state in ('waiting_for_device', 'leased')
                  and expires_unix_ms > floor(extract(epoch from statement_timestamp()) * 1000))
             returning task_id, state",
        )
        .bind(owner_id)
        .bind(device_id)
        .fetch_all(&mut *tx)
        .await?;
        affected.sort_unstable();
        let mut session = ClientSession {
            tx,
            owner_id,
            device_id,
        };
        for (task_id, state) in affected {
            let event = if state == "outcome_unknown" {
                "outcome_unknown"
            } else {
                "blocked_device"
            };
            session.append_event(task_id, event).await?;
        }
        session.tx.commit().await?;
        Ok(true)
    }

    pub async fn open_client(
        &self,
        token: &DeviceToken,
        writable: bool,
    ) -> Result<Option<ClientSession<'_>>, sqlx::Error> {
        let mut tx = self.owner_transaction(token.owner_id, !writable).await?;
        if !verify_device(&mut tx, token, DeviceRole::OwnerClient).await? {
            return Ok(None);
        }
        if writable
            && (!lock_owner(&mut tx, token.owner_id).await?
                || !verify_device(&mut tx, token, DeviceRole::OwnerClient).await?)
        {
            return Ok(None);
        }
        Ok(Some(ClientSession {
            tx,
            owner_id: token.owner_id,
            device_id: token.device_id,
        }))
    }
}

pub(super) fn random_secret() -> Result<[u8; 32], sqlx::Error> {
    let mut secret = [0; 32];
    getrandom::fill(&mut secret).map_err(|_| std::io::Error::other("OS randomness unavailable"))?;
    Ok(secret)
}

pub(super) async fn insert_device(
    connection: &mut PgConnection,
    owner: Uuid,
    role: &str,
    secret: [u8; 32],
) -> Result<Uuid, sqlx::Error> {
    let digest: [u8; 32] = Sha256::digest(secret).into();
    sqlx::query_scalar(
        "insert into oliver.devices (owner_id, role, token_digest)
         values ($1, $2, $3) returning device_id",
    )
    .bind(owner)
    .bind(role)
    .bind(digest.as_slice())
    .fetch_one(connection)
    .await
}

pub(super) async fn verify_device(
    tx: &mut sqlx::Transaction<'_, sqlx::Postgres>,
    token: &DeviceToken,
    role: DeviceRole,
) -> Result<bool, sqlx::Error> {
    sqlx::query_scalar(
        "select exists (
             select 1 from oliver.devices where owner_id = $1 and device_id = $2
             and token_digest = $3 and role = $4 and revoked_at is null
         )",
    )
    .bind(token.owner_id)
    .bind(token.device_id)
    .bind(token.digest().as_slice())
    .bind(role.as_str())
    .fetch_one(&mut **tx)
    .await
}
