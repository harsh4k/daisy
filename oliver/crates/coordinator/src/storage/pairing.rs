use serde::{Deserialize, Serialize};
use sha2::{Digest, Sha256};
use sqlx::{Postgres, Transaction, types::Uuid};

use super::{
    DeviceRole, DeviceToken, TaskStore,
    devices::{insert_device, random_secret},
    lock_owner,
};

#[derive(Serialize)]
pub struct Invitation {
    pub owner_id: Uuid,
    pub invitation_id: Uuid,
    pub role: DeviceRole,
    pub invitation_secret: String,
}

#[derive(Deserialize)]
#[serde(deny_unknown_fields)]
pub struct PairingRequest {
    pub owner_id: Uuid,
    pub invitation_id: Uuid,
    pub role: DeviceRole,
    pub invitation_secret: String,
    pub claim_secret: String,
}

#[derive(Serialize)]
pub struct PendingClaim {
    pub invitation_id: Uuid,
    pub confirmation_code: String,
}

pub enum PairingResult {
    Rejected,
    Pending,
    Completed(DeviceToken),
}

impl TaskStore {
    pub async fn issue_invitation(
        &self,
        owner_id: Uuid,
        role: DeviceRole,
    ) -> Result<Invitation, sqlx::Error> {
        let invitation_id = Uuid::new_v4();
        let secret = random_secret()?;
        let digest: [u8; 32] = Sha256::digest(secret).into();
        let mut tx = self.owner_transaction(owner_id, false).await?;
        sqlx::query(
            "insert into oliver.owner_cursor (owner_id) values ($1) on conflict do nothing",
        )
        .bind(owner_id)
        .execute(&mut *tx)
        .await?;
        lock_owner(&mut tx, owner_id).await?;
        sqlx::query("delete from oliver.pairing_invitations where owner_id = $1 and expires_at <= clock_timestamp()")
            .bind(owner_id)
            .execute(&mut *tx)
            .await?;
        sqlx::query(
            "insert into oliver.pairing_invitations
                (owner_id, invitation_id, role, invitation_digest, expires_at)
             values ($1, $2, $3, $4, clock_timestamp() + interval '10 minutes')",
        )
        .bind(owner_id)
        .bind(invitation_id)
        .bind(role.as_str())
        .bind(digest.as_slice())
        .execute(&mut *tx)
        .await?;
        tx.commit().await?;
        Ok(Invitation {
            owner_id,
            invitation_id,
            role,
            invitation_secret: hex::encode(secret),
        })
    }

    pub async fn claim_invitation(
        &self,
        request: &PairingRequest,
    ) -> Result<Option<PendingClaim>, sqlx::Error> {
        let Some((invite, claim, _)) = request.digests() else {
            return Ok(None);
        };
        let Some(mut tx) = self.pairing_transaction(request, &invite).await? else {
            return Ok(None);
        };
        let changed = sqlx::query(
            "update oliver.pairing_invitations set claim_digest = $5
             where owner_id = $1 and invitation_id = $2 and invitation_digest = $3
             and role = $4 and expires_at > clock_timestamp() and device_id is null
             and (claim_digest is null or claim_digest = $5)",
        )
        .bind(request.owner_id)
        .bind(request.invitation_id)
        .bind(invite.as_slice())
        .bind(request.role.as_str())
        .bind(claim.as_slice())
        .execute(&mut *tx)
        .await?;
        tx.commit().await?;
        Ok((changed.rows_affected() == 1).then(|| PendingClaim {
            invitation_id: request.invitation_id,
            confirmation_code: hex::encode(&claim[..6]),
        }))
    }

    pub async fn approve_invitation(
        &self,
        owner_id: Uuid,
        invitation_id: Uuid,
        displayed_code: &str,
    ) -> Result<bool, sqlx::Error> {
        if displayed_code.len() != 12 || !displayed_code.bytes().all(|c| c.is_ascii_hexdigit()) {
            return Ok(false);
        }
        let mut tx = self.owner_transaction(owner_id, false).await?;
        if !lock_owner(&mut tx, owner_id).await? {
            return Ok(false);
        }
        let changed = sqlx::query(
            "update oliver.pairing_invitations set approved_at = coalesce(approved_at, clock_timestamp())
             where owner_id = $1 and invitation_id = $2 and device_id is null
             and expires_at > clock_timestamp() and left(encode(claim_digest, 'hex'), 12) = $3",
        )
        .bind(owner_id)
        .bind(invitation_id)
        .bind(displayed_code.to_ascii_lowercase())
        .execute(&mut *tx)
        .await?;
        tx.commit().await?;
        Ok(changed.rows_affected() == 1)
    }

    pub async fn complete_invitation(
        &self,
        request: &PairingRequest,
    ) -> Result<PairingResult, sqlx::Error> {
        let Some((invite, claim, secret)) = request.digests() else {
            return Ok(PairingResult::Rejected);
        };
        let Some(mut tx) = self.pairing_transaction(request, &invite).await? else {
            return Ok(PairingResult::Rejected);
        };
        let row = sqlx::query_as::<_, (bool, Option<Uuid>)>(
            "select approved_at is not null, device_id
             from oliver.pairing_invitations where owner_id = $1 and invitation_id = $2
             and invitation_digest = $3 and role = $4 and claim_digest = $5
             and expires_at > clock_timestamp()",
        )
        .bind(request.owner_id)
        .bind(request.invitation_id)
        .bind(invite.as_slice())
        .bind(request.role.as_str())
        .bind(claim.as_slice())
        .fetch_optional(&mut *tx)
        .await?;
        let Some((approved, device_id)) = row else {
            return Ok(PairingResult::Rejected);
        };
        if !approved {
            return Ok(PairingResult::Pending);
        }
        let device_id = if let Some(device_id) = device_id {
            let active: bool = sqlx::query_scalar(
                "select exists (select 1 from oliver.devices where owner_id = $1 and device_id = $2 and revoked_at is null)",
            )
            .bind(request.owner_id)
            .bind(device_id)
            .fetch_one(&mut *tx)
            .await?;
            if !active {
                return Ok(PairingResult::Rejected);
            }
            device_id
        } else {
            let id =
                insert_device(&mut tx, request.owner_id, request.role.as_str(), secret).await?;
            sqlx::query("update oliver.pairing_invitations set device_id = $3 where owner_id = $1 and invitation_id = $2")
                .bind(request.owner_id)
                .bind(request.invitation_id)
                .bind(id)
                .execute(&mut *tx)
                .await?;
            id
        };
        tx.commit().await?;
        Ok(PairingResult::Completed(DeviceToken::from_secret(
            request.owner_id,
            device_id,
            secret,
        )))
    }

    async fn pairing_transaction(
        &self,
        request: &PairingRequest,
        invite: &[u8; 32],
    ) -> Result<Option<Transaction<'_, Postgres>>, sqlx::Error> {
        let mut tx = self.owner_transaction(request.owner_id, false).await?;
        let authentic: bool = sqlx::query_scalar(
            "select exists (select 1 from oliver.pairing_invitations
                             where owner_id = $1 and invitation_id = $2 and invitation_digest = $3
                               and role = $4 and expires_at > clock_timestamp())",
        )
        .bind(request.owner_id)
        .bind(request.invitation_id)
        .bind(invite.as_slice())
        .bind(request.role.as_str())
        .fetch_one(&mut *tx)
        .await?;
        if !authentic || !lock_owner(&mut tx, request.owner_id).await? {
            return Ok(None);
        }
        Ok(Some(tx))
    }
}

impl PairingRequest {
    fn digests(&self) -> Option<([u8; 32], [u8; 32], [u8; 32])> {
        let mut invitation = [0; 32];
        let mut claim = [0; 32];
        hex::decode_to_slice(&self.invitation_secret, &mut invitation).ok()?;
        hex::decode_to_slice(&self.claim_secret, &mut claim).ok()?;
        // Derivation allows the same client to safely retry a lost completion response.
        let mut device = Sha256::new();
        device.update(b"oliver.device.v1\0");
        device.update(self.owner_id.as_bytes());
        device.update(self.invitation_id.as_bytes());
        device.update(invitation);
        device.update(claim);
        Some((
            Sha256::digest(invitation).into(),
            Sha256::digest(claim).into(),
            device.finalize().into(),
        ))
    }
}
