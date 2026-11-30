use axum::{
    Json, Router,
    extract::{DefaultBodyLimit, State, rejection::JsonRejection},
    http::StatusCode,
    middleware,
    response::IntoResponse,
    routing::post,
};
use tokio::sync::Semaphore;

use super::{ApiError, ApiResult, Store, limit_request, unavailable};
use crate::storage::{PairingRequest, PairingResult};

static PAIRING_SLOTS: Semaphore = Semaphore::const_new(2);

pub fn pairing_routes() -> Router<Store> {
    Router::new()
        .route("/v1/pairing/claim", post(claim_pairing))
        .route("/v1/pairing/complete", post(complete_pairing))
        .layer(DefaultBodyLimit::max(2048))
        .layer(middleware::from_fn(limit_request))
}

async fn claim_pairing(
    State(store): State<Store>,
    payload: Result<Json<PairingRequest>, JsonRejection>,
) -> ApiResult {
    let _slot = pairing_slot()?;
    let request = pairing_request(payload)?;
    let claim = store
        .as_ref()
        .ok_or_else(unavailable)?
        .claim_invitation(&request)
        .await?
        .ok_or_else(pairing_rejected)?;
    Ok(Json(claim).into_response())
}

async fn complete_pairing(
    State(store): State<Store>,
    payload: Result<Json<PairingRequest>, JsonRejection>,
) -> ApiResult {
    let _slot = pairing_slot()?;
    let request = pairing_request(payload)?;
    match store
        .as_ref()
        .ok_or_else(unavailable)?
        .complete_invitation(&request)
        .await?
    {
        PairingResult::Rejected => Err(pairing_rejected()),
        PairingResult::Pending => Ok((
            StatusCode::ACCEPTED,
            Json(serde_json::json!({
                "state": "awaiting_host_confirmation"
            })),
        )
            .into_response()),
        PairingResult::Completed(token) => Ok(Json(serde_json::json!({
            "state": "paired", "device_id": token.device_id, "credential": token.encode()
        }))
        .into_response()),
    }
}

fn pairing_slot() -> Result<tokio::sync::SemaphorePermit<'static>, ApiError> {
    PAIRING_SLOTS.try_acquire().map_err(|_| {
        ApiError(
            StatusCode::TOO_MANY_REQUESTS,
            "Pairing is busy. Try again in a moment.",
        )
    })
}

fn pairing_request(
    payload: Result<Json<PairingRequest>, JsonRejection>,
) -> Result<PairingRequest, ApiError> {
    payload
        .map(|Json(request)| request)
        .map_err(|error| ApiError(error.status(), "Invalid pairing request."))
}

fn pairing_rejected() -> ApiError {
    ApiError(
        StatusCode::NOT_FOUND,
        "This pairing invitation or claim is unavailable.",
    )
}
