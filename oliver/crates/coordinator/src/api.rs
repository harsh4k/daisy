use std::sync::Arc;

use axum::{
    Json, Router,
    extract::{DefaultBodyLimit, Path, Query, State, rejection::JsonRejection},
    http::{HeaderMap, HeaderValue, StatusCode, header},
    middleware,
    response::{IntoResponse, Response},
    routing::{get, post},
};
use serde::{Deserialize, Serialize};
use sqlx::types::Uuid;

use crate::storage::{CancelResult, ClientSession, DeviceToken, SubmitResult, TaskStore};

mod claude_runs;
mod pairing;
mod push;
mod request_limit;
mod voice;

pub use claude_runs::claude_routes;
pub use pairing::pairing_routes;
pub use push::push_routes;
use request_limit::limit_request;
pub use voice::{SpeechWorker, voice_routes};

type Store = Option<Arc<TaskStore>>;
type ApiResult = Result<Response, ApiError>;

pub fn task_routes() -> Router<Store> {
    Router::new()
        .route("/v1/tasks", get(recent_tasks).post(submit))
        .route("/v1/executors", get(executors))
        .route("/v1/tasks/{id}", get(status))
        .route("/v1/tasks/{id}/cancel", post(cancel))
        .route("/v1/snapshot", get(snapshot))
        .route("/v1/events/replay", get(events))
        .layer(DefaultBodyLimit::max(2048))
        .layer(middleware::from_fn(limit_request))
}

async fn recent_tasks(State(store): State<Store>, headers: HeaderMap) -> ApiResult {
    let tasks = client(&store, &headers, false)
        .await?
        .recent_tasks()
        .await?;
    Ok(Json(tasks).into_response())
}

async fn executors(State(store): State<Store>, headers: HeaderMap) -> ApiResult {
    let executors = client(&store, &headers, false).await?.executors().await?;
    Ok(Json(executors).into_response())
}

#[derive(Deserialize)]
#[serde(deny_unknown_fields)]
struct TaskRequest {
    request_id: Uuid,
    executor_id: Uuid,
    kind: TaskKind,
}

#[derive(Deserialize)]
#[serde(rename_all = "snake_case")]
enum TaskKind {
    OpenNotepad,
}

#[derive(Deserialize)]
#[serde(deny_unknown_fields)]
struct ReplayQuery {
    #[serde(default)]
    after: i64,
}

async fn submit(
    State(store): State<Store>,
    headers: HeaderMap,
    payload: Result<Json<TaskRequest>, JsonRejection>,
) -> ApiResult {
    let Json(request) = payload.map_err(|rejection| {
        ApiError(
            rejection.status(),
            "Submit a request ID, executor ID, and supported action.",
        )
    })?;
    let session = client(&store, &headers, true).await?;
    let result = match request.kind {
        TaskKind::OpenNotepad => {
            session
                .submit_notepad(request.request_id, request.executor_id)
                .await?
        }
    };
    match result {
        SubmitResult::Accepted(task) => Ok((StatusCode::CREATED, Json(task)).into_response()),
        SubmitResult::Replayed(task) => Ok(Json(task).into_response()),
        SubmitResult::Conflict => Err(ApiError(
            StatusCode::CONFLICT,
            "This request ID is already associated with another executor.",
        )),
        SubmitResult::InvalidExecutor => Err(ApiError(
            StatusCode::UNPROCESSABLE_ENTITY,
            "Choose an enrolled Windows executor.",
        )),
        SubmitResult::QueueFull => Err(ApiError(
            StatusCode::TOO_MANY_REQUESTS,
            "The task queue is full.",
        )),
    }
}

async fn status(State(store): State<Store>, headers: HeaderMap, Path(id): Path<Uuid>) -> ApiResult {
    let task = client(&store, &headers, false)
        .await?
        .status(id)
        .await?
        .ok_or_else(not_found)?;
    Ok(Json(task).into_response())
}

async fn cancel(State(store): State<Store>, headers: HeaderMap, Path(id): Path<Uuid>) -> ApiResult {
    match client(&store, &headers, true).await?.cancel(id).await? {
        CancelResult::Cancelled(task) => Ok(Json(task).into_response()),
        CancelResult::CancelRequested(task) => {
            Ok((StatusCode::ACCEPTED, Json(task)).into_response())
        }
        CancelResult::Expired(task) | CancelResult::AlreadyFinished(task) => {
            Ok((StatusCode::CONFLICT, Json(task)).into_response())
        }
        CancelResult::NotFound => Err(not_found()),
    }
}

async fn snapshot(State(store): State<Store>, headers: HeaderMap) -> ApiResult {
    let snapshot = client(&store, &headers, false).await?.snapshot().await?;
    Ok(Json(snapshot).into_response())
}

async fn events(
    State(store): State<Store>,
    headers: HeaderMap,
    Query(query): Query<ReplayQuery>,
) -> ApiResult {
    if query.after < 0 {
        return Err(ApiError(StatusCode::BAD_REQUEST, "Invalid event cursor."));
    }
    let events = client(&store, &headers, false)
        .await?
        .events_after(query.after)
        .await?;
    Ok(Json(events).into_response())
}

async fn client<'a>(
    store: &'a Store,
    headers: &HeaderMap,
    writable: bool,
) -> Result<ClientSession<'a>, ApiError> {
    let mut values = headers.get_all(header::AUTHORIZATION).iter();
    let token = values
        .next()
        .and_then(|value| value.to_str().ok())
        .and_then(|value| value.split_once(' '))
        .filter(|(scheme, _)| scheme.eq_ignore_ascii_case("Bearer"))
        .and_then(|(_, value)| DeviceToken::parse(value))
        .filter(|_| values.next().is_none())
        .ok_or_else(unauthorized)?;
    store
        .as_ref()
        .ok_or_else(unavailable)?
        .open_client(&token, writable)
        .await?
        .ok_or_else(unauthorized)
}

struct ApiError(StatusCode, &'static str);

#[derive(Serialize)]
struct ErrorBody {
    error: &'static str,
}

impl IntoResponse for ApiError {
    fn into_response(self) -> Response {
        let mut response = (self.0, Json(ErrorBody { error: self.1 })).into_response();
        if self.0 == StatusCode::UNAUTHORIZED {
            response
                .headers_mut()
                .insert(header::WWW_AUTHENTICATE, HeaderValue::from_static("Bearer"));
        }
        response
    }
}

impl From<sqlx::Error> for ApiError {
    fn from(_: sqlx::Error) -> Self {
        unavailable()
    }
}

fn unavailable() -> ApiError {
    ApiError(
        StatusCode::SERVICE_UNAVAILABLE,
        "Task storage is unavailable. Retry with the same request ID.",
    )
}

fn unauthorized() -> ApiError {
    ApiError(
        StatusCode::UNAUTHORIZED,
        "A valid client credential is required.",
    )
}

fn not_found() -> ApiError {
    ApiError(StatusCode::NOT_FOUND, "Task not found.")
}
