use std::sync::{
    Mutex,
    atomic::{AtomicUsize, Ordering},
};

use axum::{
    Json, Router,
    http::{HeaderMap, Method},
    routing::post,
};
use sqlx::{PgPool, Postgres, Transaction};

use crate::{
    api::push_routes,
    storage::{ClaudeResult, DeviceRole, DeviceToken},
    test_http::Fixture,
};

use super::*;

const ALERTS: &str = "/v1/claude/alerts";
const TOKEN: &str = "ExpoPushToken[fixture_phone_token]";

async fn start_run(store: &TaskStore, token: &DeviceToken) -> Uuid {
    let (_, run) = store
        .open_client(token, true)
        .await
        .unwrap()
        .unwrap()
        .start_claude(Uuid::new_v4(), &[0; 32], "Private run title")
        .await
        .unwrap()
        .unwrap();
    run.run_id
}

async fn finish(store: &TaskStore, owner: Uuid, run: Uuid, turn: i32, state: ClaudeState) {
    store
        .finish_claude(
            owner,
            run,
            turn,
            &ClaudeResult {
                state,
                output: Some("Private Claude response".into()),
                provider_message_id: Some("msg_private".into()),
                reason: None,
                assessment: None,
            },
            None,
        )
        .await
        .unwrap();
}

async fn owner_tx(pool: &PgPool, owner: Uuid) -> Transaction<'_, Postgres> {
    let mut tx = pool.begin().await.unwrap();
    sqlx::query("select set_config('oliver.owner_id', $1, true)")
        .bind(owner.to_string())
        .execute(&mut *tx)
        .await
        .unwrap();
    tx
}

async fn make_due(pool: &PgPool, owner: Uuid) {
    let mut tx = owner_tx(pool, owner).await;
    sqlx::query("update oliver.claude_push_outbox set available_at = statement_timestamp()")
        .execute(&mut *tx)
        .await
        .unwrap();
    tx.commit().await.unwrap();
}

async fn register(store: &TaskStore, phone: &DeviceToken, token: Option<&str>) {
    store
        .open_client(phone, true)
        .await
        .unwrap()
        .unwrap()
        .set_push_token(token)
        .await
        .unwrap();
}

#[tokio::test]
#[ignore = "requires a disposable OLIVER_TEST_DATABASE_URL"]
async fn claude_alerts_resume_retry_and_revoke_invalid_tokens() {
    let database = env::var("OLIVER_TEST_DATABASE_URL").unwrap();
    let pool = PgPool::connect(&database).await.unwrap();
    let store = Arc::new(TaskStore::connect(&database).await.unwrap());
    store.migrate().await.unwrap();
    let owner = Uuid::new_v4();
    let phone = store
        .enroll_device(owner, DeviceRole::OwnerClient)
        .await
        .unwrap();
    let phone_key = phone.encode();
    let other_phone = store
        .enroll_device(owner, DeviceRole::OwnerClient)
        .await
        .unwrap();
    let other_key = other_phone.encode();
    let foreign = store
        .enroll_device(Uuid::new_v4(), DeviceRole::OwnerClient)
        .await
        .unwrap()
        .encode();
    let executor = store
        .enroll_device(owner, DeviceRole::WindowsExecutor)
        .await
        .unwrap()
        .encode();
    let api = Fixture::serve(push_routes(Some(store.clone()), Some(owner)).with_state(None)).await;
    let change = |key, payload| api.call(Method::POST, ALERTS, Some(key), payload);
    assert_eq!(
        change(&executor, json!({ "token": TOKEN })).await.0,
        StatusCode::UNAUTHORIZED
    );
    assert_eq!(
        change(&foreign, json!({ "token": TOKEN })).await.0,
        StatusCode::SERVICE_UNAVAILABLE
    );
    assert_eq!(
        change(&phone_key, json!({ "token": "https://example.com" }))
            .await
            .0,
        StatusCode::UNPROCESSABLE_ENTITY
    );
    assert_eq!(
        change(&phone_key, json!({ "token": TOKEN, "owner_id": owner }))
            .await
            .0,
        StatusCode::UNPROCESSABLE_ENTITY
    );
    let getter = |key| api.call(Method::GET, ALERTS, Some(key), Value::Null);
    assert_eq!(
        getter(&phone_key).await.1,
        json!({ "available": true, "enabled": false })
    );
    for _ in 0..2 {
        assert_eq!(
            change(&phone_key, json!({ "token": TOKEN })).await.1,
            json!({ "available": true, "enabled": true })
        );
    }
    assert_eq!(getter(&other_key).await.1["enabled"], false);

    let run = start_run(&store, &phone).await;
    assert!(store.claim_push(owner).await.unwrap().is_none());
    finish(&store, owner, run, 1, ClaudeState::Completed).await;
    finish(&store, owner, run, 1, ClaudeState::Completed).await;
    // A different worker can process the event after the submitting process is gone.
    let sends = Arc::new(Mutex::new(Vec::<Value>::new()));
    let receipts = Arc::new(AtomicUsize::new(0));
    let provider = Fixture::serve(Router::new()
        .route(SEND_PATH, post({
            let sends = sends.clone();
            move |headers: HeaderMap, Json(body): Json<Value>| async move {
                assert_eq!(headers[header::AUTHORIZATION], "Bearer fixture");
                let mut sends = sends.lock().unwrap();
                sends.push(body);
                if sends.len() == 1 { (StatusCode::SERVICE_UNAVAILABLE, Json(json!({}))) }
                else { (StatusCode::OK, Json(json!({ "data": { "status": "ok", "id": "fixture-receipt" } }))) }
            }
        }))
        .route(RECEIPTS_PATH, post({
            let receipts = receipts.clone();
            move |Json(body): Json<Value>| async move {
                assert_eq!(body, json!({ "ids": ["fixture-receipt"] }));
                if receipts.fetch_add(1, Ordering::SeqCst) == 0 { Json(json!({ "data": {} })) }
                else { Json(json!({ "data": { "fixture-receipt": { "status": "error", "details": { "error": "DeviceNotRegistered" } } } })) }
            }
        }))).await;
    let worker = PushWorker {
        owner,
        endpoint: Endpoint::Fixture(provider.address),
        authorization: HeaderValue::from_static("Bearer fixture"),
    };
    assert!(worker.deliver_one(&store).await.unwrap());
    assert!(!worker.deliver_one(&store).await.unwrap());
    make_due(&pool, owner).await;
    assert!(worker.deliver_one(&store).await.unwrap());
    assert!(!worker.deliver_one(&store).await.unwrap());
    for _ in 0..2 {
        make_due(&pool, owner).await;
        assert!(worker.deliver_one(&store).await.unwrap());
        assert!(!worker.deliver_one(&store).await.unwrap());
    }
    assert_eq!(receipts.load(Ordering::SeqCst), 2);
    {
        let body = sends.lock().unwrap();
        assert_eq!(body.len(), 2);
        assert_eq!(body[0]["collapseId"], body[1]["collapseId"]);
        assert!(body[1]["ttl"].as_i64().unwrap() <= body[0]["ttl"].as_i64().unwrap());
        let alert = &body[0];
        assert_eq!(
            alert["data"],
            json!({ "kind": "claude_run", "run_id": run })
        );
        assert_eq!(
            alert["body"],
            "Claude finished a run. Open Oliver to review it."
        );
        assert_eq!(alert["to"], TOKEN);
        assert_eq!(alert["collapseId"], alert["tag"]);
        assert!(!alert.to_string().contains("Private"));
    }
    assert_eq!(getter(&phone_key).await.1["enabled"], false);
    assert!(store.claim_push(owner).await.unwrap().is_none());
}

#[tokio::test]
#[ignore = "requires a disposable OLIVER_TEST_DATABASE_URL"]
async fn claude_alerts_drop_stale_and_opted_out_deliveries() {
    let database = env::var("OLIVER_TEST_DATABASE_URL").unwrap();
    let pool = PgPool::connect(&database).await.unwrap();
    let store = TaskStore::connect(&database).await.unwrap();
    store.migrate().await.unwrap();
    let owner = Uuid::new_v4();
    let phone = store
        .enroll_device(owner, DeviceRole::OwnerClient)
        .await
        .unwrap();
    let second = store
        .enroll_device(owner, DeviceRole::OwnerClient)
        .await
        .unwrap();
    register(&store, &phone, Some(TOKEN)).await;
    let run = start_run(&store, &phone).await;
    finish(&store, owner, run, 1, ClaudeState::NeedsInput).await;
    let (first, second_claim) = tokio::join!(store.claim_push(owner), store.claim_push(owner));
    let (first, second_claim) = (first.unwrap(), second_claim.unwrap());
    assert!(first.is_some() ^ second_claim.is_some());
    let clarification = first.or(second_claim).unwrap();
    assert_eq!(clarification.kind, ClaudeState::NeedsInput);
    let mut tx = owner_tx(&pool, owner).await;
    sqlx::query("update oliver.claude_runs set state = 'running', turn = 2, output = null where run_id = $1")
        .bind(run).execute(&mut *tx).await.unwrap();
    tx.commit().await.unwrap();
    make_due(&pool, owner).await;
    assert!(store.claim_push(owner).await.unwrap().is_none());

    // Re-pairing moves the token; a stale provider response cannot remove the new registration.
    register(&store, &second, Some(TOKEN)).await;
    store
        .resolve_push(owner, &clarification, PushResolution::Unregistered)
        .await
        .unwrap();
    assert!(
        !store
            .open_client(&phone, false)
            .await
            .unwrap()
            .unwrap()
            .push_enabled()
            .await
            .unwrap()
    );
    assert!(
        store
            .open_client(&second, false)
            .await
            .unwrap()
            .unwrap()
            .push_enabled()
            .await
            .unwrap()
    );
    finish(&store, owner, run, 2, ClaudeState::Completed).await;
    register(&store, &second, None).await;
    assert!(store.claim_push(owner).await.unwrap().is_none());

    register(&store, &phone, Some(TOKEN)).await;
    let run = start_run(&store, &phone).await;
    finish(&store, owner, run, 1, ClaudeState::NeedsInput).await;
    assert!(store.revoke_device(owner, phone.device_id).await.unwrap());
    assert!(store.claim_push(owner).await.unwrap().is_none());
    let mut tx = owner_tx(&pool, owner).await;
    let remaining: i64 = sqlx::query_scalar("select count(*) from oliver.claude_push_outbox")
        .fetch_one(&mut *tx)
        .await
        .unwrap();
    assert_eq!(remaining, 0);
}
