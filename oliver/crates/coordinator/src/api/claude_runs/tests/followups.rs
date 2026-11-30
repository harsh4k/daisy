use std::sync::atomic::{AtomicUsize, Ordering};

use axum::{
    Json, Router,
    http::{Method, StatusCode},
    routing::post,
};
use serde_json::{Value, json};
use uuid::Uuid;

use super::{Arc, Fixture, draft, routes};
use crate::{
    claude::ClaudeProvider,
    storage::{DeviceRole, TaskStore},
};

#[tokio::test]
#[ignore = "requires a disposable OLIVER_TEST_DATABASE_URL"]
async fn durable_claude_runs_follow_up_in_same_run() {
    let database = std::env::var("OLIVER_TEST_DATABASE_URL").unwrap();
    let store = Arc::new(TaskStore::connect(&database).await.unwrap());
    store.migrate().await.unwrap();
    let owner_id = Uuid::new_v4();
    let owner = store
        .enroll_device(owner_id, DeviceRole::OwnerClient)
        .await
        .unwrap()
        .encode();
    let second_device = store
        .enroll_device(owner_id, DeviceRole::OwnerClient)
        .await
        .unwrap()
        .encode();
    let foreign = store
        .enroll_device(Uuid::new_v4(), DeviceRole::OwnerClient)
        .await
        .unwrap()
        .encode();
    let calls = Arc::new(AtomicUsize::new(0));
    let provider = Fixture::serve(Router::new().route("/v1/messages", post({
        let calls = calls.clone();
        move |Json(body): Json<Value>| {
            let calls = calls.clone();
            async move {
                calls.fetch_add(1, Ordering::SeqCst);
                let messages = body["messages"].as_array().unwrap();
                assert_eq!(messages[0], json!({"role": "user", "content": "Plan a trip."}));
                assert!(body.get("required_text").is_none());
                let (kind, text) = match messages.len() {
                    1 => ("needs_input", "Where are you going?"),
                    3 => {
                        assert_eq!(messages[1]["role"], "assistant");
                        let prior: Value = serde_json::from_str(messages[1]["content"].as_str().unwrap()).unwrap();
                        assert_eq!(prior["text"], "Where are you going?");
                        assert_eq!(messages[2], json!({"role": "user", "content": "Delhi."}));
                        ("needs_input", "How many days?")
                    }
                    5 => {
                        assert_eq!(messages[4], json!({"role": "user", "content": "Three."}));
                        ("needs_input", "When do you leave?")
                    }
                    7 => {
                        assert_eq!(messages[6], json!({"role": "user", "content": "Tomorrow."}));
                        ("answer", "Three days in Delhi, leaving tomorrow.")
                    }
                    other => panic!("unexpected conversation length {other}"),
                };
                Json(json!({"id": "msg_fixture", "stop_reason": "end_turn",
                    "content": [{"type": "text", "text": json!({"kind": kind, "text": text}).to_string()}]}))
            }
        }
    }))).await;
    let local = Some(store);
    let server = Fixture::serve(
        routes(
            local.clone(),
            Some(ClaudeProvider::fixture(provider.address)),
        )
        .with_state(local),
    )
    .await;
    let (status, first) = server
        .call(
            Method::POST,
            "/v1/claude/runs",
            Some(&owner),
            draft("Plan a trip.", Some("Delhi")),
        )
        .await;
    assert_eq!(status, StatusCode::ACCEPTED);
    let id = &first["run_id"];
    let question = server.result(&second_device, id).await;
    assert_eq!(question["can_reply"], true);
    assert_eq!(question["turn"], 1);
    assert!(question.get("reply_context").is_none());
    let path = format!("/v1/claude/runs/{}/reply", id.as_str().unwrap());
    let reply =
        |turn, answer| json!({"request_id": Uuid::new_v4(), "turn": turn, "answer": answer});
    let first_reply = reply(1, "Delhi.");
    let response = server
        .call(Method::POST, &path, Some(&foreign), first_reply.clone())
        .await;
    assert_eq!(response.0, StatusCode::NOT_FOUND);
    let (status, second) = server
        .call(
            Method::POST,
            &path,
            Some(&second_device),
            first_reply.clone(),
        )
        .await;
    assert_eq!(status, StatusCode::ACCEPTED);
    assert_eq!(second["run_id"], *id);
    assert_eq!(second["turn"], 2);
    assert_eq!(second["can_reply"], false);
    assert_eq!(server.result(&owner, id).await["output"], "How many days?");
    let (status, replay) = server
        .call(Method::POST, &path, Some(&owner), first_reply.clone())
        .await;
    assert_eq!(status, StatusCode::OK);
    assert_eq!(replay["turn"], 2);
    let mut changed = first_reply.clone();
    changed["answer"] = json!("Mumbai.");
    assert_eq!(
        server
            .call(Method::POST, &path, Some(&owner), changed)
            .await
            .0,
        StatusCode::CONFLICT
    );
    assert_eq!(
        server
            .call(Method::POST, &path, Some(&owner), reply(1, "Stale."))
            .await
            .0,
        StatusCode::CONFLICT
    );
    assert_eq!(calls.load(Ordering::SeqCst), 2);
    assert_eq!(
        server
            .call(Method::POST, &path, Some(&owner), reply(2, "Three."))
            .await
            .0,
        StatusCode::ACCEPTED
    );
    assert_eq!(
        server.result(&owner, id).await["output"],
        "When do you leave?"
    );
    assert_eq!(
        server
            .call(Method::POST, &path, Some(&owner), reply(3, "Tomorrow."))
            .await
            .0,
        StatusCode::ACCEPTED
    );
    let answer = server.result(&owner, id).await;
    assert_eq!(answer["turn"], 4);
    assert_eq!(answer["state"], "completed");
    assert_eq!(answer["assessment"], true);
    assert_eq!(answer["can_reply"], false);
    assert_eq!(
        server
            .call(Method::POST, &path, Some(&owner), first_reply)
            .await
            .1,
        answer
    );
    assert_eq!(calls.load(Ordering::SeqCst), 4);
}
