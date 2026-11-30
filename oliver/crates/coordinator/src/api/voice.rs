use std::{env, io, net::Ipv4Addr, time::Duration};

use axum::{
    Json, Router,
    body::{Body, Bytes, to_bytes},
    extract::{Request, State},
    http::{HeaderValue, StatusCode, header},
    middleware::{self, Next},
    response::{IntoResponse, Response},
    routing::post,
};
use hyper_util::rt::TokioIo;
use serde::{Deserialize, Serialize};
use tokio::{net::TcpStream, sync::Semaphore, time::timeout};

use super::{ApiError, ApiResult, Store, client};

const AUDIO_LIMIT: usize = 512 * 1024;
static VOICE_AUTH_SLOTS: Semaphore = Semaphore::const_new(4);
static VOICE_SLOT: Semaphore = Semaphore::const_new(1);

pub struct SpeechWorker {
    port: u16,
    authorization: HeaderValue,
}

impl SpeechWorker {
    pub fn from_env() -> io::Result<Option<Self>> {
        let port = env::var("OLIVER_SPEECH_PORT");
        let secret = env::var("OLIVER_SPEECH_SECRET");
        let port = port.as_deref().ok().filter(|value| !value.is_empty());
        let secret = secret.as_deref().ok().filter(|value| !value.is_empty());
        match (port, secret) {
            (None, None) => Ok(None),
            (Some(port), Some(secret))
                if secret.len() == 64 && secret.bytes().all(|byte| byte.is_ascii_hexdigit()) =>
            {
                let port = port
                    .parse::<u16>()
                    .ok()
                    .filter(|port| *port != 0)
                    .ok_or_else(|| io::Error::other("Invalid OLIVER_SPEECH_PORT"))?;
                let mut authorization =
                    HeaderValue::from_str(&format!("Bearer {secret}")).map_err(io::Error::other)?;
                authorization.set_sensitive(true);
                Ok(Some(Self {
                    port,
                    authorization,
                }))
            }
            _ => Err(io::Error::other(
                "Set OLIVER_SPEECH_PORT and a 64-character hex OLIVER_SPEECH_SECRET together",
            )),
        }
    }

    async fn transcribe(&self, audio: Bytes, media: &'static str) -> Result<Transcript, ApiError> {
        let stream = TcpStream::connect((Ipv4Addr::LOCALHOST, self.port))
            .await
            .map_err(|_| unavailable())?;
        let (mut sender, connection) = hyper::client::conn::http1::handshake(TokioIo::new(stream))
            .await
            .map_err(|_| unavailable())?;
        tokio::spawn(async move {
            let _ = connection.await;
        });
        let mut request = Request::new(Body::from(audio));
        *request.method_mut() = axum::http::Method::POST;
        *request.uri_mut() = axum::http::Uri::from_static("/transcribe");
        let headers = request.headers_mut();
        headers.insert(header::HOST, HeaderValue::from_static("127.0.0.1"));
        headers.insert(header::AUTHORIZATION, self.authorization.clone());
        headers.insert(header::CONTENT_TYPE, HeaderValue::from_static(media));
        headers.insert(header::CONNECTION, HeaderValue::from_static("close"));
        let response = sender
            .send_request(request)
            .await
            .map_err(|_| unavailable())?;
        match response.status() {
            StatusCode::OK => {}
            StatusCode::UNPROCESSABLE_ENTITY => return Err(no_speech()),
            StatusCode::TOO_MANY_REQUESTS => return Err(busy()),
            _ => return Err(unavailable()),
        }
        let reply = to_bytes(Body::new(response.into_body()), 4096)
            .await
            .map_err(|_| unavailable())?;
        let transcript: Transcript = serde_json::from_slice(&reply).map_err(|_| unavailable())?;
        if transcript.text.trim().is_empty() || transcript.text.chars().count() > 400 {
            return Err(no_speech());
        }
        Ok(transcript)
    }
}

#[derive(Deserialize, Serialize)]
struct Transcript {
    text: String,
}

struct VoiceContext {
    store: Store,
    worker: Option<SpeechWorker>,
}

pub fn voice_routes(store: Store, worker: Option<SpeechWorker>) -> Router<Store> {
    Router::new()
        .route("/v1/voice/transcribe", post(transcribe))
        .layer(middleware::from_fn(private_response))
        .with_state(std::sync::Arc::new(VoiceContext { store, worker }))
}

async fn private_response(request: Request, next: Next) -> Response {
    let mut response = match timeout(Duration::from_secs(20), next.run(request)).await {
        Ok(response) => response,
        Err(_) => unavailable().into_response(),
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

async fn transcribe(
    State(context): State<std::sync::Arc<VoiceContext>>,
    request: Request,
) -> ApiResult {
    let auth_slot = VOICE_AUTH_SLOTS.try_acquire().map_err(|_| busy())?;
    drop(client(&context.store, request.headers(), false).await?);
    drop(auth_slot);
    let worker = context.worker.as_ref().ok_or_else(unavailable)?;
    let media = request
        .headers()
        .get(header::CONTENT_TYPE)
        .and_then(|header| header.to_str().ok());
    let media = match media
        .and_then(|value| value.split(';').next())
        .map(str::trim)
    {
        Some("audio/mp4" | "audio/m4a" | "audio/x-m4a") => "audio/mp4",
        Some("audio/webm") => "audio/webm",
        Some("audio/wav") => "audio/wav",
        _ => {
            return Err(ApiError(
                StatusCode::UNSUPPORTED_MEDIA_TYPE,
                "Use an Oliver voice recording.",
            ));
        }
    };
    if request
        .headers()
        .get(header::CONTENT_LENGTH)
        .and_then(|value| value.to_str().ok())
        .and_then(|value| value.parse::<usize>().ok())
        .is_some_and(|len| len > AUDIO_LIMIT)
    {
        return Err(ApiError(
            StatusCode::PAYLOAD_TOO_LARGE,
            "The recording is too large.",
        ));
    }
    let _slot = VOICE_SLOT.try_acquire().map_err(|_| busy())?;
    let audio = timeout(
        Duration::from_secs(5),
        to_bytes(request.into_body(), AUDIO_LIMIT),
    )
    .await
    .map_err(|_| {
        ApiError(
            StatusCode::REQUEST_TIMEOUT,
            "The recording upload took too long.",
        )
    })?
    .map_err(|_| ApiError(StatusCode::PAYLOAD_TOO_LARGE, "The recording is too large."))?;
    if audio.is_empty() {
        return Err(no_speech());
    }
    Ok(Json(worker.transcribe(audio, media).await?).into_response())
}

fn unavailable() -> ApiError {
    ApiError(
        StatusCode::SERVICE_UNAVAILABLE,
        "Voice transcription is unavailable. Type the command or try again.",
    )
}

fn no_speech() -> ApiError {
    ApiError(
        StatusCode::UNPROCESSABLE_ENTITY,
        "No short command was recognized. Try again or type it.",
    )
}

fn busy() -> ApiError {
    ApiError(
        StatusCode::TOO_MANY_REQUESTS,
        "Voice transcription is busy. Try again shortly.",
    )
}

#[cfg(test)]
mod tests {
    use super::*;
    use axum::http::Method;

    #[tokio::test]
    async fn unauthenticated_voice_upload_fails_with_401_even_when_transcription_slot_is_held() {
        let _held = VOICE_SLOT.try_acquire().expect("acquire transcription slot");
        let app = voice_routes(None, None).with_state(None);
        let server = crate::test_http::Fixture::serve(app).await;
        let (status, body) = server
            .call(Method::POST, "/v1/voice/transcribe", None, serde_json::Value::Null)
            .await;
        assert_eq!(status, StatusCode::UNAUTHORIZED);
        assert_eq!(body["error"], "A valid client credential is required.");
    }
}
