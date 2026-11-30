use std::time::Duration;

use axum::{
    extract::Request,
    http::{HeaderValue, StatusCode, header},
    middleware::Next,
    response::{IntoResponse, Response},
};
use tokio::sync::Semaphore;

use super::{ApiError, unavailable};

static REQUEST_SLOTS: Semaphore = Semaphore::const_new(16);

pub(super) async fn limit_request(request: Request, next: Next) -> Response {
    let mut response = match REQUEST_SLOTS.try_acquire() {
        Ok(_slot) => match tokio::time::timeout(Duration::from_secs(3), next.run(request)).await {
            Ok(response) => response,
            Err(_) => unavailable().into_response(),
        },
        Err(_) => ApiError(
            StatusCode::TOO_MANY_REQUESTS,
            "Oliver is busy. Retry with the same request ID.",
        )
        .into_response(),
    };
    response
        .headers_mut()
        .insert(header::CACHE_CONTROL, HeaderValue::from_static("no-store"));
    response.headers_mut().insert(
        header::X_CONTENT_TYPE_OPTIONS,
        HeaderValue::from_static("nosniff"),
    );
    response
}
