use std::{env, io, sync::Arc, time::Duration};

use axum::{
    body::{Body, to_bytes},
    extract::Request,
    http::{HeaderValue, Method, StatusCode, Uri, header},
};
use hyper_util::rt::TokioIo;
use rustls::{ClientConfig, RootCertStore, pki_types::ServerName};
use serde::Deserialize;
use serde_json::json;
use tokio::{
    io::{AsyncRead, AsyncWrite},
    net::TcpStream,
    time::timeout,
};
use tokio_rustls::TlsConnector;

use crate::storage::{ClaudeConversation, ClaudeResult, ClaudeState};

const HOST: &str = "api.anthropic.com";
const OUTPUT_LIMIT: usize = 6000;

pub struct ClaudeProvider {
    endpoint: Endpoint,
    api_key: HeaderValue,
    model: String,
}

enum Endpoint {
    Anthropic(TlsConnector),
    #[cfg(test)]
    Fixture(std::net::SocketAddr),
}

impl ClaudeProvider {
    pub fn from_env() -> io::Result<Option<Self>> {
        let key = env::var("ANTHROPIC_API_KEY").ok().filter(|s| !s.is_empty());
        let model = env::var("OLIVER_CLAUDE_MODEL")
            .ok()
            .filter(|s| !s.is_empty());
        let (key, model) = match (key, model) {
            (None, None) => return Ok(None),
            (Some(key), Some(model))
                if model.len() <= 100
                    && model
                        .bytes()
                        .all(|b| b.is_ascii_alphanumeric() || b == b'-') =>
            {
                (key, model)
            }
            _ => {
                return Err(io::Error::other(
                    "Set ANTHROPIC_API_KEY and OLIVER_CLAUDE_MODEL together",
                ));
            }
        };
        let mut api_key = HeaderValue::from_str(&key)
            .map_err(|_| io::Error::other("Invalid ANTHROPIC_API_KEY"))?;
        api_key.set_sensitive(true);
        let mut roots = RootCertStore::empty();
        roots.add_parsable_certificates(rustls_native_certs::load_native_certs().certs);
        if roots.is_empty() {
            return Err(io::Error::other("No system TLS trust roots available"));
        }
        let tls =
            ClientConfig::builder_with_provider(Arc::new(rustls::crypto::ring::default_provider()))
                .with_safe_default_protocol_versions()
                .map_err(io::Error::other)?
                .with_root_certificates(roots)
                .with_no_client_auth();
        Ok(Some(Self {
            endpoint: Endpoint::Anthropic(TlsConnector::from(Arc::new(tls))),
            api_key,
            model,
        }))
    }

    #[cfg(test)]
    pub fn fixture(address: std::net::SocketAddr) -> Self {
        assert!(address.ip().is_loopback());
        Self {
            endpoint: Endpoint::Fixture(address),
            api_key: HeaderValue::from_static("fixture"),
            model: "claude-fixture".into(),
        }
    }

    pub async fn run(&self, conversation: &ClaudeConversation) -> ClaudeResult {
        match timeout(Duration::from_secs(45), self.exchange(conversation)).await {
            Ok(Ok(message)) => interpret(message, conversation.required_text.as_deref()),
            Ok(Err(reason)) => reason,
            Err(_) => failure(ClaudeState::OutcomeUnknown, "provider_timeout"),
        }
    }

    async fn exchange(
        &self,
        conversation: &ClaudeConversation,
    ) -> Result<ProviderMessage, ClaudeResult> {
        let payload = json!({
            "model": self.model, "max_tokens": 800,
            "system": "Answer the user's prompt. If essential information is missing, ask a short clarifying question and return kind needs_input. Otherwise return kind answer and the requested text.",
            "messages": conversation.messages,
            "output_config": { "format": { "type": "json_schema", "schema": {
                "type": "object", "additionalProperties": false,
                "required": ["kind", "text"],
                "properties": {
                    "kind": { "type": "string", "enum": ["answer", "needs_input"] },
                    "text": { "type": "string" }
                }
            } } }
        });
        let mut request = Request::new(Body::from(payload.to_string()));
        *request.method_mut() = Method::POST;
        *request.uri_mut() = Uri::from_static("/v1/messages");
        let headers = request.headers_mut();
        headers.insert(header::HOST, HeaderValue::from_static(HOST));
        headers.insert(
            header::CONTENT_TYPE,
            HeaderValue::from_static("application/json"),
        );
        headers.insert(header::CONNECTION, HeaderValue::from_static("close"));
        headers.insert("x-api-key", self.api_key.clone());
        headers.insert("anthropic-version", HeaderValue::from_static("2023-06-01"));
        match &self.endpoint {
            Endpoint::Anthropic(tls) => {
                let stream = TcpStream::connect((HOST, 443))
                    .await
                    .map_err(|_| unknown())?;
                let stream = tls
                    .connect(ServerName::try_from(HOST).expect("fixed DNS name"), stream)
                    .await
                    .map_err(|_| unknown())?;
                exchange_http(stream, request).await
            }
            #[cfg(test)]
            Endpoint::Fixture(address) => {
                let stream = TcpStream::connect(address).await.map_err(|_| unknown())?;
                exchange_http(stream, request).await
            }
        }
    }
}

async fn exchange_http(
    stream: impl AsyncRead + AsyncWrite + Unpin,
    request: Request,
) -> Result<ProviderMessage, ClaudeResult> {
    let (mut sender, driver) = hyper::client::conn::http1::handshake(TokioIo::new(stream))
        .await
        .map_err(|_| unknown())?;
    let request = async move {
        let response = sender.send_request(request).await.map_err(|_| unknown())?;
        if response.status() != StatusCode::OK {
            return Err(if response.status().is_client_error() {
                failure(
                    ClaudeState::Failed,
                    if response.status() == StatusCode::TOO_MANY_REQUESTS {
                        "provider_rate_limited"
                    } else {
                        "provider_rejected"
                    },
                )
            } else {
                unknown()
            });
        }
        let bytes = to_bytes(Body::new(response.into_body()), 64 * 1024)
            .await
            .map_err(|_| unknown())?;
        serde_json::from_slice(&bytes).map_err(|_| unknown())
    };
    tokio::pin!(request);
    tokio::select! {
        result = &mut request => result,
        _ = driver => request.await,
    }
}

#[derive(Deserialize)]
struct ProviderMessage {
    id: String,
    stop_reason: String,
    content: Vec<Content>,
}

#[derive(Deserialize)]
struct Content {
    #[serde(rename = "type")]
    kind: String,
    text: Option<String>,
}

#[derive(Deserialize)]
#[serde(deny_unknown_fields)]
struct Reply {
    kind: ReplyKind,
    text: String,
}

#[derive(Deserialize)]
#[serde(rename_all = "snake_case")]
enum ReplyKind {
    Answer,
    NeedsInput,
}

fn interpret(message: ProviderMessage, required_text: Option<&str>) -> ClaudeResult {
    let id = if !message.id.is_empty()
        && message.id.len() <= 128
        && message.id.bytes().all(|byte| byte.is_ascii_graphic())
    {
        Some(message.id)
    } else {
        return unknown();
    };
    let mut result = match message.stop_reason.as_str() {
        "end_turn" => {
            let mut text_blocks = message.content.iter().filter_map(|block| {
                (block.kind == "text")
                    .then_some(block.text.as_deref())
                    .flatten()
            });
            let reply = text_blocks
                .next()
                .and_then(|text| serde_json::from_str::<Reply>(text).ok());
            if let Some(reply) = reply.filter(|reply| {
                text_blocks.next().is_none()
                    && !reply.text.trim().is_empty()
                    && !reply.text.contains('\0')
                    && reply.text.chars().count() <= OUTPUT_LIMIT
            }) {
                let (state, assessment) = match reply.kind {
                    ReplyKind::Answer => (
                        ClaudeState::Completed,
                        required_text.map(|expected| {
                            reply.text.to_lowercase().contains(&expected.to_lowercase())
                        }),
                    ),
                    ReplyKind::NeedsInput => (ClaudeState::NeedsInput, None),
                };
                ClaudeResult {
                    state,
                    output: Some(reply.text),
                    assessment,
                    provider_message_id: None,
                    reason: None,
                }
            } else {
                failure(ClaudeState::Incomplete, "invalid_output")
            }
        }
        "max_tokens" | "model_context_window_exceeded" | "stop_sequence" => {
            failure(ClaudeState::Incomplete, "generation_limit")
        }
        "pause_turn" | "tool_use" => failure(ClaudeState::NeedsInput, "provider_paused"),
        "refusal" => failure(ClaudeState::Failed, "provider_refused"),
        _ => failure(ClaudeState::OutcomeUnknown, "unknown_stop_reason"),
    };
    result.provider_message_id = id;
    result
}

fn unknown() -> ClaudeResult {
    failure(ClaudeState::OutcomeUnknown, "provider_unreachable")
}

fn failure(state: ClaudeState, reason: &'static str) -> ClaudeResult {
    ClaudeResult {
        state,
        reason: Some(reason),
        output: None,
        provider_message_id: None,
        assessment: None,
    }
}
