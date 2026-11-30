use axum::{
    Json, Router,
    extract::{DefaultBodyLimit, State, rejection::JsonRejection},
    http::{HeaderMap, StatusCode},
    middleware,
    response::IntoResponse,
    routing::get,
};
use serde::{Deserialize, Serialize};
use uuid::Uuid;

use super::{ApiError, ApiResult, Store, client, limit_request};

#[derive(Clone)]
struct Context {
    store: Store,
    owner: Option<Uuid>,
}

#[derive(Serialize)]
struct PushStatus {
    available: bool,
    enabled: bool,
}

#[derive(Deserialize)]
#[serde(deny_unknown_fields, untagged)]
enum Setting {
    Enable { token: String },
    Disable { enabled: Disabled },
}

#[derive(Deserialize)]
enum Disabled {
    #[serde(rename = "off")]
    Off,
}

pub fn push_routes(store: Store, owner: Option<Uuid>) -> Router<Store> {
    Router::new()
        .route("/v1/claude/alerts", get(status).post(set))
        .layer(DefaultBodyLimit::max(512))
        .layer(middleware::from_fn(limit_request))
        .with_state(Context { store, owner })
}

async fn status(State(context): State<Context>, headers: HeaderMap) -> ApiResult {
    let session = client(&context.store, &headers, false).await?;
    Ok(Json(PushStatus {
        available: session.push_available(context.owner),
        enabled: session.push_enabled().await?,
    })
    .into_response())
}

async fn set(
    State(context): State<Context>,
    headers: HeaderMap,
    setting: Result<Json<Setting>, JsonRejection>,
) -> ApiResult {
    let session = client(&context.store, &headers, true).await?;
    let available = session.push_available(context.owner);
    let token = match setting
        .map_err(|error| ApiError(error.status(), "Invalid alert setting."))?
        .0
    {
        Setting::Enable { token } => {
            if !valid_token(&token) {
                return Err(ApiError(
                    StatusCode::UNPROCESSABLE_ENTITY,
                    "Invalid Expo push token.",
                ));
            }
            if !available {
                return Err(ApiError(
                    StatusCode::SERVICE_UNAVAILABLE,
                    "Phone alerts are disabled on this host.",
                ));
            }
            Some(token)
        }
        Setting::Disable {
            enabled: Disabled::Off,
        } => None,
    };
    session.set_push_token(token.as_deref()).await?;
    Ok(Json(PushStatus {
        available,
        enabled: token.is_some(),
    })
    .into_response())
}

fn valid_token(token: &str) -> bool {
    let value = token
        .strip_prefix("ExponentPushToken[")
        .or_else(|| token.strip_prefix("ExpoPushToken["))
        .and_then(|inner| inner.strip_suffix(']'));
    token.len() <= 128
        && value.is_some_and(|value| {
            value.len() >= 8
                && value
                    .bytes()
                    .all(|byte| byte.is_ascii_alphanumeric() || b"-_".contains(&byte))
        })
}
