use oliver_coordinator::storage::{DeviceRole, PairingRequest, PairingResult, TaskStore};
use sqlx::PgPool;
use uuid::Uuid;

#[tokio::test]
#[ignore = "requires a disposable PostgreSQL database in OLIVER_TEST_DATABASE_URL"]
async fn expired_approved_claim_cannot_mint_a_credential() {
    let url = std::env::var("OLIVER_TEST_DATABASE_URL").unwrap();
    let store = TaskStore::connect(&url).await.unwrap();
    store.migrate().await.unwrap();
    let owner = Uuid::new_v4();
    let invitation = store
        .issue_invitation(owner, DeviceRole::OwnerClient)
        .await
        .unwrap();
    let request = PairingRequest {
        owner_id: owner,
        invitation_id: invitation.invitation_id,
        role: DeviceRole::OwnerClient,
        invitation_secret: invitation.invitation_secret,
        claim_secret: "a1".repeat(32),
    };
    let claim = store.claim_invitation(&request).await.unwrap().unwrap();
    assert!(
        store
            .approve_invitation(owner, request.invitation_id, &claim.confirmation_code)
            .await
            .unwrap()
    );

    let pool = PgPool::connect(&url).await.unwrap();
    let mut tx = pool.begin().await.unwrap();
    sqlx::query("select set_config('oliver.owner_id', $1, true)")
        .bind(owner.to_string())
        .execute(&mut *tx)
        .await
        .unwrap();
    let changed = sqlx::query("update oliver.pairing_invitations set expires_at = clock_timestamp() where invitation_id = $1")
        .bind(request.invitation_id).execute(&mut *tx).await.unwrap();
    assert_eq!(changed.rows_affected(), 1);
    tx.commit().await.unwrap();

    assert!(matches!(
        store.complete_invitation(&request).await.unwrap(),
        PairingResult::Rejected
    ));
    assert!(store.claim_invitation(&request).await.unwrap().is_none());
    assert!(
        !store
            .approve_invitation(owner, request.invitation_id, &claim.confirmation_code)
            .await
            .unwrap()
    );
}
