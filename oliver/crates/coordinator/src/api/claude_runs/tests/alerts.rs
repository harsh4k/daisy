use std::sync::Arc;
use std::time::Duration;

use axum::{
    Json, Router,
    http::{HeaderMap, Method, StatusCode, header},
    routing::post,
};
use serde_json::{Value, json};
use tokio::{
    sync::{Semaphore, mpsc},
    time::timeout,
};
use uuid::Uuid;

use super::{Fixture, routes};
use crate::{
    api::{push_routes, task_routes},
    claude::ClaudeProvider,
    push::PushWorker,
    storage::{DeviceRole, TaskStore},
};

const TEST_TOKEN: &str = "ExpoPushToken[fixture_acceptance_phone]";
const QUESTION: &str = "Which office should this plan cover?";
const ANSWER: &str = "The plan covers the north office.";

#[tokio::test]
#[ignore = "requires a disposable OLIVER_TEST_DATABASE_URL"]
async fn claude_phone_alerts_from_submission_without_windows_worker() {
    let database = std::env::var("OLIVER_TEST_DATABASE_URL").unwrap();
    let store = Arc::new(TaskStore::connect(&database).await.unwrap());
    store.migrate().await.unwrap();
    let owner_id = Uuid::new_v4();
    let phone = store
        .enroll_device(owner_id, DeviceRole::OwnerClient)
        .await
        .unwrap()
        .encode();
    let foreign = store
        .enroll_device(Uuid::new_v4(), DeviceRole::OwnerClient)
        .await
        .unwrap()
        .encode();

    let (alerts, mut delivered) = mpsc::channel(4);
    let expo = Fixture::serve(Router::new().route(
        "/--/api/v2/push/send",
        post(move |headers: HeaderMap, Json(payload): Json<Value>| {
            let alerts = alerts.clone();
            async move {
                assert_eq!(headers[header::AUTHORIZATION], "Bearer fixture");
                let ticket = payload["collapseId"].clone();
                alerts.send(payload).await.unwrap();
                Json(json!({"data": {"status": "ok", "id": ticket}}))
            }
        }),
    ))
    .await;

    let release_claude = Arc::new(Semaphore::new(0));
    let provider = Fixture::serve(Router::new().route(
        "/v1/messages",
        post({
            let release_claude = release_claude.clone();
            move |Json(payload): Json<Value>| {
                let release_claude = release_claude.clone();
                async move {
                    let messages = payload["messages"].as_array().unwrap();
                    assert_eq!(messages[0]["content"], "Make a plan for the office.");
                    let (kind, text) = match messages.len() {
                        1 => ("needs_input", QUESTION),
                        3 => {
                            assert_eq!(messages[2]["content"], "The north office.");
                            ("answer", ANSWER)
                        }
                        count => panic!("unexpected Claude conversation length {count}"),
                    };
                    release_claude.acquire().await.unwrap().forget();
                    let reply = json!({ "kind": kind, "text": text }).to_string();
                    Json(json!({ "id": "msg_acceptance", "stop_reason": "end_turn",
                    "content": [{ "type": "text", "text": reply }] }))
                }
            }
        }),
    ))
    .await;

    let local = Some(store.clone());
    let host = Fixture::serve(
        routes(
            local.clone(),
            Some(ClaudeProvider::fixture(provider.address)),
        )
        .merge(push_routes(local.clone(), Some(owner_id)))
        .merge(task_routes())
        .with_state(local),
    )
    .await;
    let push = PushWorker::fixture(owner_id, expo.address);

    tokio::select! {
        _ = push.run(store) => panic!("push worker stopped"),
        _ = async {
            assert_eq!(
                host.call(Method::GET, "/v1/executors", Some(&phone), Value::Null).await,
                (StatusCode::OK, json!([]))
            );
            assert_eq!(
                host.call(Method::POST, "/v1/claude/alerts", Some(&phone), json!({ "token": TEST_TOKEN })).await,
                (StatusCode::OK, json!({ "available": true, "enabled": true }))
            );
            let (status, accepted) = host.call(
                Method::POST, "/v1/claude/runs", Some(&phone),
                json!({ "request_id": Uuid::new_v4(), "title": "Private office plan", "prompt": "Make a plan for the office.",
                    "required_text": "north office" })
            ).await;
            assert_eq!(status, StatusCode::ACCEPTED);
            let run_id = accepted["run_id"].as_str().unwrap();
            let run_path = format!("/v1/claude/runs/{run_id}");

            // The paired client makes no requests between releasing Claude and receiving the push.
            release_claude.add_permits(1);
            let clarification = receive_alert(&mut delivered, run_id, "Claude needs your input. Open Oliver to review the run.").await;
            assert_eq!(host.call(Method::GET, &run_path, Some(&foreign), Value::Null).await.0, StatusCode::NOT_FOUND);
            let (status, question) = host.call(Method::GET, &run_path, Some(&phone), Value::Null).await;
            assert_eq!(status, StatusCode::OK);
            assert_eq!(question["output"], QUESTION);
            assert_eq!(question["can_reply"], true);

            let (status, accepted) = host.call(
                Method::POST, &format!("{run_path}/reply"), Some(&phone),
                json!({ "request_id": Uuid::new_v4(), "turn": question["turn"], "answer": "The north office." })
            ).await;
            assert_eq!(status, StatusCode::ACCEPTED);
            assert_eq!(accepted["run_id"], run_id);

            release_claude.add_permits(1);
            let completion = receive_alert(&mut delivered, run_id, "Claude finished a run. Open Oliver to review it.").await;
            assert_ne!(clarification["collapseId"], completion["collapseId"]);
            let (status, completed) = host.call(Method::GET, &run_path, Some(&phone), Value::Null).await;
            assert_eq!(status, StatusCode::OK);
            assert_eq!(completed["state"], "completed");
            assert_eq!(completed["turn"], 2);
            assert_eq!(completed["output"], ANSWER);
            assert_eq!(completed["assessment"], true);
        } => {}
    }
}

async fn receive_alert(
    delivered: &mut mpsc::Receiver<Value>,
    run_id: &str,
    message: &str,
) -> Value {
    let payload = timeout(Duration::from_secs(12), delivered.recv())
        .await
        .expect("coordinator did not send the alert in two polling intervals")
        .expect("Expo fixture closed");
    assert!(matches!(payload["ttl"].as_u64(), Some(1..=900)));
    assert!(Uuid::parse_str(payload["collapseId"].as_str().unwrap()).is_ok());
    assert_eq!(
        payload,
        json!({
            "to": TEST_TOKEN, "title": "Oliver", "body": message,
            "ttl": payload["ttl"], "channelId": "claude-runs", "sound": "default",
            "collapseId": payload["collapseId"], "tag": payload["collapseId"],
            "data": { "kind": "claude_run", "run_id": run_id }
        })
    );
    payload
}
