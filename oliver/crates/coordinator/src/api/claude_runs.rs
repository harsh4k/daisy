use std::{sync::Arc, time::Duration};

use axum::{
    Json, Router,
    extract::{DefaultBodyLimit, Path, State, rejection::JsonRejection},
    http::{HeaderMap, StatusCode},
    middleware,
    response::IntoResponse,
    routing::{get, post},
};
use serde::{Deserialize, Serialize};
use sha2::{Digest, Sha256};
use tokio::sync::{OwnedSemaphorePermit, Semaphore};
use uuid::Uuid;

use crate::{
    claude::ClaudeProvider,
    storage::{ClaudeConversation, ClaudeRun, ClaudeState, Followup, MAX_CLAUDE_TURN},
};

use super::{ApiError, ApiResult, Store, client, limit_request};

struct Context {
    store: Store,
    provider: Option<ClaudeProvider>,
    slots: Arc<Semaphore>,
}

pub fn claude_routes(store: Store) -> Router<Store> {
    let provider = ClaudeProvider::from_env().unwrap_or_else(|error| {
        eprintln!("Claude runs are disabled: {error}");
        None
    });
    routes(store, provider)
}

fn routes(store: Store, provider: Option<ClaudeProvider>) -> Router<Store> {
    Router::new()
        .route("/v1/claude/runs", get(list).post(submit))
        .route("/v1/claude/runs/{id}", get(status))
        .route("/v1/claude/runs/{id}/reply", post(reply))
        .layer(DefaultBodyLimit::max(16 * 1024))
        .layer(middleware::from_fn(limit_request))
        .with_state(Arc::new(Context {
            store,
            provider,
            slots: Arc::new(Semaphore::new(2)),
        }))
}

#[derive(Serialize)]
struct RunList {
    enabled: bool,
    runs: Vec<ClaudeRun>,
}

async fn list(State(context): State<Arc<Context>>, headers: HeaderMap) -> ApiResult {
    let runs = client(&context.store, &headers, false)
        .await?
        .recent_claude_runs()
        .await?;
    Ok(Json(RunList {
        enabled: context.provider.is_some(),
        runs,
    })
    .into_response())
}

async fn status(
    State(context): State<Arc<Context>>,
    headers: HeaderMap,
    Path(id): Path<Uuid>,
) -> ApiResult {
    let run = client(&context.store, &headers, false)
        .await?
        .claude_run(id)
        .await?
        .ok_or(ApiError(StatusCode::NOT_FOUND, "Claude run not found."))?;
    Ok(Json(run).into_response())
}

#[derive(Deserialize, Serialize)]
#[serde(deny_unknown_fields)]
struct RunRequest {
    request_id: Uuid,
    title: String,
    prompt: String,
    #[serde(default)]
    required_text: Option<String>,
}

impl RunRequest {
    fn normalize(mut self) -> Result<Self, ApiError> {
        self.title = self.title.trim().into();
        self.prompt = self.prompt.trim().into();
        self.required_text = self
            .required_text
            .map(|text| text.trim().to_owned())
            .filter(|text| !text.is_empty());
        if self.title.is_empty()
            || self.title.chars().count() > 80
            || self.title.chars().any(char::is_control)
            || self.prompt.is_empty()
            || self.prompt.chars().count() > 3000
            || self.prompt.contains('\0')
            || self.required_text.as_ref().is_some_and(|text| {
                text.chars().count() > 120 || text.chars().any(char::is_control)
            })
        {
            return Err(ApiError(
                StatusCode::UNPROCESSABLE_ENTITY,
                "Enter a title, a prompt, and an optional short required phrase.",
            ));
        }
        Ok(self)
    }
}

async fn submit(
    State(context): State<Arc<Context>>,
    headers: HeaderMap,
    payload: Result<Json<RunRequest>, JsonRejection>,
) -> ApiResult {
    let mut session = client(&context.store, &headers, true).await?;
    let Json(request) = payload
        .map_err(|rejection| ApiError(rejection.status(), "Enter a valid Claude request."))?;
    let request = request.normalize()?;
    let fingerprint =
        Sha256::digest(serde_json::to_vec(&request).expect("run request is serializable"));
    if let Some(run) = session.claude_request(request.request_id).await? {
        if run.request_fingerprint != fingerprint.as_slice() {
            return Err(ApiError(
                StatusCode::CONFLICT,
                "This request ID belongs to a different run.",
            ));
        }
        return Ok(Json(run).into_response());
    }
    let slot = reserve(&context)?;
    let (owner_id, run) = session
        .start_claude(request.request_id, fingerprint.as_slice(), &request.title)
        .await?
        .ok_or_else(busy)?;
    let conversation = ClaudeConversation::new(request.prompt, request.required_text);
    dispatch(context, slot, owner_id, &run, conversation);
    Ok((StatusCode::ACCEPTED, Json(run)).into_response())
}

#[derive(Deserialize, Serialize)]
#[serde(deny_unknown_fields)]
struct ReplyRequest {
    request_id: Uuid,
    turn: i32,
    answer: String,
}

async fn reply(
    State(context): State<Arc<Context>>,
    Path(id): Path<Uuid>,
    headers: HeaderMap,
    payload: Result<Json<ReplyRequest>, JsonRejection>,
) -> ApiResult {
    let mut session = client(&context.store, &headers, true).await?;
    let Json(mut request) =
        payload.map_err(|error| ApiError(error.status(), "Enter a valid clarification reply."))?;
    request.answer = request.answer.trim().into();
    if !(1..MAX_CLAUDE_TURN).contains(&request.turn)
        || request.answer.is_empty()
        || request.answer.chars().count() > 3000
        || request.answer.contains('\0')
    {
        return Err(ApiError(
            StatusCode::UNPROCESSABLE_ENTITY,
            "Enter a nonempty reply to the current question.",
        ));
    }
    let fingerprint = Sha256::digest(serde_json::to_vec(&request).expect("reply is serializable"));
    if let Some(replay) = session
        .claude_followup(id, request.request_id, fingerprint.as_slice())
        .await?
    {
        return followup_response(replay, None);
    }
    let slot = reserve(&context)?;
    let result = session
        .start_claude_followup(
            id,
            request.request_id,
            request.turn,
            fingerprint.as_slice(),
            request.answer,
        )
        .await?;
    followup_response(result, Some((context, slot)))
}

fn followup_response(
    result: Followup,
    worker: Option<(Arc<Context>, OwnedSemaphorePermit)>,
) -> ApiResult {
    match result {
        Followup::Started(owner, run, conversation) => {
            let (context, slot) = worker.expect("a new turn reserves a provider slot");
            dispatch(context, slot, owner, &run, conversation);
            Ok((StatusCode::ACCEPTED, Json(run)).into_response())
        }
        Followup::Replayed(run) => Ok(Json(run).into_response()),
        Followup::Missing => Err(ApiError(StatusCode::NOT_FOUND, "Claude run not found.")),
        Followup::Conflict | Followup::Unavailable => Err(ApiError(
            StatusCode::CONFLICT,
            "This run is no longer waiting for that reply.",
        )),
        Followup::Busy => Err(busy()),
    }
}

fn reserve(context: &Context) -> Result<OwnedSemaphorePermit, ApiError> {
    if context.provider.is_none() {
        return Err(ApiError(
            StatusCode::SERVICE_UNAVAILABLE,
            "Claude runs are unavailable on this host.",
        ));
    }
    context
        .slots
        .clone()
        .try_acquire_owned()
        .map_err(|_| busy())
}

fn dispatch(
    context: Arc<Context>,
    slot: OwnedSemaphorePermit,
    owner_id: Uuid,
    run: &ClaudeRun,
    mut conversation: ClaudeConversation,
) {
    let (run_id, turn) = (run.run_id, run.turn);
    tokio::spawn(async move {
        let _slot = slot;
        let (Some(store), Some(provider)) = (&context.store, &context.provider) else {
            return;
        };
        let result = provider.run(&conversation).await;
        let reply_context = if result.state == ClaudeState::NeedsInput && turn < MAX_CLAUDE_TURN {
            result.output.as_ref().map(|question| {
                conversation.question(question);
                serde_json::to_string(&conversation).expect("conversation is serializable")
            })
        } else {
            None
        };
        for delay in [0, 300, 800] {
            tokio::time::sleep(Duration::from_millis(delay)).await;
            if store
                .finish_claude(owner_id, run_id, turn, &result, reply_context.as_deref())
                .await
                .is_ok()
            {
                return;
            }
        }
        eprintln!("Could not persist the result of Claude run {run_id}");
    });
}

fn busy() -> ApiError {
    ApiError(
        StatusCode::TOO_MANY_REQUESTS,
        "A Claude run is already in progress. Try again after it finishes.",
    )
}

#[cfg(test)]
mod tests;
