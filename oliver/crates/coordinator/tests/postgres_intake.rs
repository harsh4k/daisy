mod support;

use std::process::Command;

use oliver_coordinator::storage::{DeviceToken, TaskStore};
use serde_json::{Value, json};
use sqlx::{PgPool, types::Uuid};
use support::Server;

#[tokio::test]
#[ignore = "requires a disposable PostgreSQL database in OLIVER_TEST_DATABASE_URL"]
async fn authenticated_task_api_survives_restart_and_enforces_scope() {
    let url = std::env::var("OLIVER_TEST_DATABASE_URL").unwrap();
    let pool = PgPool::connect(&url).await.unwrap();
    let owner = random_id(&pool).await;
    let other_owner = random_id(&pool).await;
    let request_id = random_id(&pool).await;
    let unknown_executor = random_id(&pool).await;
    let owner_text = owner.to_string();

    admin(&url, &["migrate"]);
    let phone = admin(&url, &["enroll-device", &owner_text, "owner_client"]);
    let desktop = admin(&url, &["enroll-device", &owner_text, "owner_client"]);
    let worker = admin(&url, &["enroll-device", &owner_text, "windows_executor"]);
    let outsider = admin(
        &url,
        &["enroll-device", &other_owner.to_string(), "owner_client"],
    );
    let executor = DeviceToken::parse(&worker).unwrap().device_id;
    let body = submission(request_id, executor);

    let server = Server::start(Some(&url));
    server.assert_get("/readyz", "200 OK", "ready\n");
    assert_eq!(
        api(&server, "GET", "/v1/executors", &phone, "", 200),
        json!([executor])
    );
    assert_eq!(
        api(&server, "GET", "/v1/executors", &outsider, "", 200),
        json!([])
    );
    api(&server, "GET", "/v1/executors", &worker, "", 401);
    let (left, right) = std::thread::scope(|scope| {
        let left = scope.spawn(|| server.request("POST", "/v1/tasks", Some(&phone), &body));
        let right = server.request("POST", "/v1/tasks", Some(&phone), &body);
        (left.join().unwrap(), right)
    });
    let (new, replay) = if left.0.starts_with("HTTP/1.1 201 ") {
        (left, right)
    } else {
        (right, left)
    };
    assert_status(&new, 201);
    assert_status(&replay, 200);
    let accepted = value(&new);
    assert_eq!(accepted, value(&replay));
    assert_eq!(accepted["state"], "waiting_for_device");
    assert_eq!(
        accepted["expires_unix_ms"].as_i64().unwrap()
            - accepted["accepted_unix_ms"].as_i64().unwrap(),
        3_600_000
    );
    drop(server);

    let server = Server::start(Some(&url));
    let task_id = accepted["task_id"].as_str().unwrap();
    let task_path = format!("/v1/tasks/{task_id}");
    let cancel_path = format!("{task_path}/cancel");
    assert_eq!(
        api(&server, "POST", "/v1/tasks", &phone, &body, 200),
        accepted
    );
    assert_eq!(api(&server, "GET", &task_path, &desktop, "", 200), accepted);
    assert_status(&server.request("GET", &task_path, None, ""), 401);
    api(&server, "GET", &task_path, &worker, "", 401);
    api(&server, "GET", &task_path, &outsider, "", 404);
    api(&server, "POST", &cancel_path, &outsider, "", 404);
    api(
        &server,
        "POST",
        "/v1/tasks",
        &phone,
        &submission(request_id, unknown_executor),
        409,
    );
    api(
        &server,
        "POST",
        "/v1/tasks",
        &phone,
        &submission(random_id(&pool).await, unknown_executor),
        422,
    );
    api(
        &server,
        "POST",
        "/v1/tasks",
        &phone,
        &"x".repeat(2_049),
        413,
    );

    assert_eq!(
        api(&server, "GET", "/v1/snapshot", &phone, "", 200),
        json!({"cursor": 1, "tasks": [accepted]})
    );
    let cancelled = api(&server, "POST", &cancel_path, &desktop, "", 200);
    assert_eq!(cancelled["state"], "cancelled");
    assert_eq!(
        api(&server, "GET", "/v1/tasks", &desktop, "", 200),
        json!([cancelled])
    );
    assert_eq!(
        api(&server, "GET", "/v1/tasks", &outsider, "", 200),
        json!([])
    );
    assert_eq!(
        api(&server, "POST", &cancel_path, &phone, "", 200),
        cancelled
    );
    assert_eq!(
        api(&server, "GET", "/v1/events/replay?after=1", &phone, "", 200),
        json!([{"cursor": 2, "task_id": task_id, "kind": "cancelled"}])
    );
    assert_eq!(
        api(&server, "GET", "/v1/snapshot", &desktop, "", 200),
        json!({"cursor": 2, "tasks": []})
    );

    let store = TaskStore::connect(&url).await.unwrap();
    let desktop_credential = DeviceToken::parse(&desktop).unwrap();
    let snapshot_before_write = store
        .open_client(&desktop_credential, false)
        .await
        .unwrap()
        .unwrap();
    let new_body = submission(random_id(&pool).await, executor);
    let queued = api(&server, "POST", "/v1/tasks", &phone, &new_body, 201);
    let queued_id = queued["task_id"].as_str().unwrap();
    let prior_snapshot =
        serde_json::to_value(snapshot_before_write.snapshot().await.unwrap()).unwrap();
    assert_eq!(prior_snapshot, json!({"cursor": 2, "tasks": []}));
    assert_eq!(
        api(
            &server,
            "GET",
            "/v1/events/replay?after=2",
            &desktop,
            "",
            200
        ),
        json!([{"cursor": 3, "task_id": queued_id, "kind": "accepted"}])
    );
    let revoked_device = DeviceToken::parse(&phone).unwrap().device_id.to_string();
    admin(&url, &["revoke-device", &owner_text, &revoked_device]);
    api(&server, "POST", "/v1/tasks", &phone, &new_body, 401);
    let blocked = api(
        &server,
        "GET",
        &format!("/v1/tasks/{queued_id}"),
        &desktop,
        "",
        200,
    );
    assert_eq!(blocked["state"], "needs_input");
    assert_eq!(
        api(
            &server,
            "GET",
            "/v1/events/replay?after=3",
            &desktop,
            "",
            200
        ),
        json!([{"cursor": 4, "task_id": queued_id, "kind": "blocked_device"}])
    );
    assert_eq!(
        api(&server, "GET", "/v1/snapshot", &outsider, "", 200),
        json!({"cursor": 0, "tasks": []})
    );

    let mut tx = pool.begin().await.unwrap();
    sqlx::query("select set_config('oliver.owner_id', $1, true)")
        .bind(owner_text)
        .execute(&mut *tx)
        .await
        .unwrap();
    sqlx::query(
        "update oliver.tasks set accepted_unix_ms = 1, expires_unix_ms = 2 where task_id = $1",
    )
    .bind(Uuid::parse_str(queued_id).unwrap())
    .execute(&mut *tx)
    .await
    .unwrap();
    tx.commit().await.unwrap();
    assert_eq!(
        api(
            &server,
            "POST",
            &format!("/v1/tasks/{queued_id}/cancel"),
            &desktop,
            "",
            409
        )["state"],
        "expired"
    );
    assert_eq!(
        api(
            &server,
            "GET",
            "/v1/events/replay?after=4",
            &desktop,
            "",
            200
        ),
        json!([])
    );

    let outside_scope: i64 = sqlx::query_scalar("select count(*) from oliver.tasks")
        .fetch_one(&pool)
        .await
        .unwrap();
    assert_eq!(
        outside_scope, 0,
        "use a fixture role that does not bypass row policies"
    );
}

fn admin(url: &str, args: &[&str]) -> String {
    let output = Command::new(env!("CARGO_BIN_EXE_oliver-coordinator"))
        .env("OLIVER_DATABASE_URL", url)
        .args(args)
        .output()
        .unwrap();
    assert!(output.status.success(), "admin command {} failed", args[0]);
    String::from_utf8(output.stdout).unwrap().trim().to_owned()
}

fn api(server: &Server, method: &str, path: &str, token: &str, body: &str, status: u16) -> Value {
    let response = server.request(method, path, Some(token), body);
    assert_status(&response, status);
    assert!(response.0.contains("cache-control: no-store"));
    if status == 401 {
        assert!(response.0.contains("www-authenticate: Bearer"));
    }
    value(&response)
}

fn assert_status(response: &(String, String), status: u16) {
    assert!(
        response.0.starts_with(&format!("HTTP/1.1 {status} ")),
        "expected {status}, got {}\n{}",
        response.0,
        response.1,
    );
}

fn value(response: &(String, String)) -> Value {
    serde_json::from_str(&response.1).unwrap()
}

fn submission(request: Uuid, executor: Uuid) -> String {
    json!({"request_id": request, "executor_id": executor, "kind": "open_notepad"}).to_string()
}

async fn random_id(pool: &PgPool) -> Uuid {
    sqlx::query_scalar("select gen_random_uuid()")
        .fetch_one(pool)
        .await
        .unwrap()
}
