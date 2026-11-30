use std::sync::atomic::{AtomicUsize, Ordering};

use axum::{http::Method, routing::post};
use serde_json::{Value, json};
use tokio::sync::Notify;

use super::*;
use crate::{
    storage::{DeviceRole, TaskStore},
    test_http::Fixture,
};
mod alerts;
mod followups;

fn draft(prompt: &str, required_text: Option<&str>) -> Value {
    json!({ "request_id": Uuid::new_v4(), "title": "Draft a note", "prompt": prompt, "required_text": required_text })
}

#[tokio::test]
#[ignore = "requires a disposable OLIVER_TEST_DATABASE_URL"]
async fn durable_claude_runs_use_one_provider_request_and_report_distinct_outcomes() {
    let database = std::env::var("OLIVER_TEST_DATABASE_URL").unwrap();
    let store = Arc::new(TaskStore::connect(&database).await.unwrap());
    store.migrate().await.unwrap();
    let owner_id = Uuid::new_v4();
    let owner_device = store
        .enroll_device(owner_id, DeviceRole::OwnerClient)
        .await
        .unwrap();
    let owner = owner_device.encode();
    let foreign = store
        .enroll_device(Uuid::new_v4(), DeviceRole::OwnerClient)
        .await
        .unwrap()
        .encode();
    let worker = store
        .enroll_device(owner_id, DeviceRole::WindowsExecutor)
        .await
        .unwrap()
        .encode();
    let local = Some(store.clone());
    let calls = Arc::new(AtomicUsize::new(0));
    let release = Arc::new(Notify::new());
    let provider = Fixture::serve(Router::new().route("/v1/messages", post({
        let calls = calls.clone();
        let release = release.clone();
        move |headers: HeaderMap, Json(body): Json<Value>| {
            let calls = calls.clone();
            let release = release.clone();
            async move {
                calls.fetch_add(1, Ordering::SeqCst);
                assert_eq!(headers["x-api-key"], "fixture");
                assert_eq!(headers["anthropic-version"], "2023-06-01");
                assert_eq!(body["output_config"]["format"]["type"], "json_schema");
                assert_eq!(body["max_tokens"], 800);
                assert!(body.get("tools").is_none() && body.get("required_text").is_none());
                let prompt = body["messages"][0]["content"].as_str().unwrap();
                if prompt == "wait" { release.notified().await; }
                let (stop, kind, text) = match prompt {
                    "clarify" => ("end_turn", "needs_input", "Who is the audience?"),
                    "truncated" => ("max_tokens", "answer", "partial"),
                    "paused" => ("pause_turn", "answer", "partial"),
                    "refused" => ("refusal", "answer", "partial"),
                    "unavailable" => return (StatusCode::BAD_GATEWAY, Json(json!({}))),
                    _ => ("end_turn", "answer", "Your draft includes the launch date."),
                };
                (StatusCode::OK, Json(json!({
                    "id": "msg_fixture", "stop_reason": stop,
                    "content": [{ "type": "text", "text": json!({ "kind": kind, "text": text }).to_string() }]
                })))
            }
        }
    }))).await;
    let server = Fixture::serve(
        routes(
            local.clone(),
            Some(ClaudeProvider::fixture(provider.address)),
        )
        .with_state(local),
    )
    .await;
    let path = "/v1/claude/runs";
    let request = draft("wait", Some("LAUNCH DATE"));
    assert_eq!(
        server
            .call(Method::POST, path, None, request.clone())
            .await
            .0,
        StatusCode::UNAUTHORIZED
    );
    assert_eq!(
        server
            .call(Method::POST, path, Some(&worker), request.clone())
            .await
            .0,
        StatusCode::UNAUTHORIZED
    );
    assert_eq!(
        server
            .call(Method::POST, path, Some(&owner), draft(" ", None))
            .await
            .0,
        StatusCode::UNPROCESSABLE_ENTITY
    );
    let (status, accepted) = server
        .call(Method::POST, path, Some(&owner), request.clone())
        .await;
    assert_eq!(status, StatusCode::ACCEPTED);
    assert_eq!(accepted["state"], "running");
    let (status, repeated) = server
        .call(Method::POST, path, Some(&owner), request.clone())
        .await;
    assert_eq!(status, StatusCode::OK);
    assert_eq!(accepted["run_id"], repeated["run_id"]);
    let mut changed = request.clone();
    changed["prompt"] = json!("different prompt");
    assert_eq!(
        server
            .call(Method::POST, path, Some(&owner), changed)
            .await
            .0,
        StatusCode::CONFLICT
    );
    assert_eq!(
        server
            .call(Method::POST, path, Some(&owner), draft("other", None))
            .await
            .0,
        StatusCode::TOO_MANY_REQUESTS
    );
    let foreign_detail = format!("{path}/{}", accepted["run_id"].as_str().unwrap());
    assert_eq!(
        server
            .call(Method::GET, &foreign_detail, Some(&foreign), Value::Null)
            .await
            .0,
        StatusCode::NOT_FOUND
    );
    assert_eq!(
        server
            .call(Method::GET, path, Some(&foreign), Value::Null)
            .await
            .1["runs"],
        json!([])
    );
    release.notify_one();
    let answer = server.result(&owner, &accepted["run_id"]).await;
    assert_eq!(answer["state"], "completed");
    assert_eq!(answer["assessment"], true);
    assert_eq!(answer["provider_message_id"], "msg_fixture");
    let replayed = server
        .call(Method::POST, path, Some(&owner), request)
        .await
        .1;
    assert_eq!(replayed, answer);
    assert_eq!(calls.load(Ordering::SeqCst), 1);

    for (prompt, expected, reason, assessment) in [
        ("clarify", "needs_input", Value::Null, Value::Null),
        (
            "truncated",
            "incomplete",
            json!("generation_limit"),
            Value::Null,
        ),
        (
            "paused",
            "needs_input",
            json!("provider_paused"),
            Value::Null,
        ),
        ("refused", "failed", json!("provider_refused"), Value::Null),
        (
            "unavailable",
            "outcome_unknown",
            json!("provider_unreachable"),
            Value::Null,
        ),
        ("finish", "completed", Value::Null, json!(false)),
    ] {
        let (status, run) = server
            .call(
                Method::POST,
                path,
                Some(&owner),
                draft(prompt, Some("missing phrase")),
            )
            .await;
        assert_eq!(status, StatusCode::ACCEPTED);
        let response = server.result(&owner, &run["run_id"]).await;
        assert_eq!(response["state"], expected);
        assert_eq!(response["reason"], reason);
        assert_eq!(response["assessment"], assessment);
        if prompt == "clarify" {
            assert_eq!(response["output"], "Who is the audience?");
        }
    }

    assert_eq!(calls.load(Ordering::SeqCst), 7);

    let orphaned = draft("wait", None);
    let (_, run) = server
        .call(Method::POST, path, Some(&owner), orphaned.clone())
        .await;
    let run_id = Uuid::parse_str(run["run_id"].as_str().unwrap()).unwrap();
    let fixture_db = sqlx::PgPool::connect(&database).await.unwrap();
    let mut tx = fixture_db.begin().await.unwrap();
    sqlx::query("select set_config('oliver.owner_id', $1, true)")
        .bind(owner_id.to_string())
        .execute(&mut *tx)
        .await
        .unwrap();
    sqlx::query(
        "update oliver.claude_runs set started_unix_ms = 1, deadline_unix_ms = 2 where run_id = $1",
    )
    .bind(run_id)
    .execute(&mut *tx)
    .await
    .unwrap();
    tx.commit().await.unwrap();
    let expired = server.result(&owner, &run["run_id"]).await;
    assert_eq!(expired["reason"], "host_interrupted");
    assert_eq!(expired["state"], "outcome_unknown");
    release.notify_one();
    tokio::time::sleep(Duration::from_millis(100)).await;
    let replay = server
        .call(Method::POST, path, Some(&owner), orphaned)
        .await;
    assert_eq!(replay.0, StatusCode::OK);
    assert_eq!(replay.1, expired);
    assert_eq!(calls.load(Ordering::SeqCst), 8);

    let (next_status, next_run) = server
        .call(Method::POST, path, Some(&owner), draft("finish", None))
        .await;
    assert_eq!(next_status, StatusCode::ACCEPTED);
    let _ = server.result(&owner, &next_run["run_id"]).await;
    let mut check_tx = fixture_db.begin().await.unwrap();
    sqlx::query("select set_config('oliver.owner_id', $1, true)")
        .bind(owner_id.to_string())
        .execute(&mut *check_tx)
        .await
        .unwrap();
    let stored_state: String =
        sqlx::query_scalar("select state from oliver.claude_runs where run_id = $1")
            .bind(run_id)
            .fetch_one(&mut *check_tx)
            .await
            .unwrap();
    assert_eq!(stored_state, "outcome_unknown");
    check_tx.commit().await.unwrap();

    store
        .revoke_device(owner_id, owner_device.device_id)
        .await
        .unwrap();
    assert_eq!(
        server
            .call(Method::GET, path, Some(&owner), Value::Null)
            .await
            .0,
        StatusCode::UNAUTHORIZED
    );
}
