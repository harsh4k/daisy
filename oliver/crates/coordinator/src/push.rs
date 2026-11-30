use std::{env, io, sync::Arc, time::Duration};

use axum::{
    body::{Body, to_bytes},
    http::{HeaderValue, Request, StatusCode, header},
};
use hyper_util::rt::TokioIo;
use rustls::{ClientConfig, RootCertStore, pki_types::ServerName};
use serde::Deserialize;
use serde_json::{Value, json};
use tokio::{
    io::{AsyncRead, AsyncWrite},
    net::TcpStream,
    time,
};
use tokio_rustls::TlsConnector;
use uuid::Uuid;

use crate::storage::{ClaudeState, PushAlert, PushResolution, TaskStore};

const EXPO_HOST: &str = "exp.host";
const SEND_PATH: &str = "/--/api/v2/push/send";
const RECEIPTS_PATH: &str = "/--/api/v2/push/getReceipts";

pub struct PushWorker {
    owner: Uuid,
    endpoint: Endpoint,
    authorization: HeaderValue,
}

enum Endpoint {
    Expo(TlsConnector),
    #[cfg(test)]
    Fixture(std::net::SocketAddr),
}

impl PushWorker {
    pub fn from_env() -> io::Result<Option<Self>> {
        let owner = env::var("OLIVER_PUSH_OWNER_ID")
            .ok()
            .filter(|s| !s.is_empty());
        let token = env::var("OLIVER_EXPO_PUSH_ACCESS_TOKEN")
            .ok()
            .filter(|s| !s.is_empty());
        let (owner, token) = match (owner, token) {
            (None, None) => return Ok(None),
            (Some(owner), Some(token)) => (owner, token),
            _ => {
                return Err(io::Error::other(
                    "Set OLIVER_PUSH_OWNER_ID and OLIVER_EXPO_PUSH_ACCESS_TOKEN together",
                ));
            }
        };
        let owner = Uuid::parse_str(&owner)
            .map_err(|_| io::Error::other("Invalid OLIVER_PUSH_OWNER_ID"))?;
        let mut authorization = HeaderValue::from_str(&format!("Bearer {token}"))
            .map_err(|_| io::Error::other("Invalid OLIVER_EXPO_PUSH_ACCESS_TOKEN"))?;
        authorization.set_sensitive(true);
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
            owner,
            endpoint: Endpoint::Expo(TlsConnector::from(Arc::new(tls))),
            authorization,
        }))
    }

    pub fn owner(&self) -> Uuid {
        self.owner
    }

    #[cfg(test)]
    pub(crate) fn fixture(owner: Uuid, address: std::net::SocketAddr) -> Self {
        assert!(address.ip().is_loopback());
        Self {
            owner,
            endpoint: Endpoint::Fixture(address),
            authorization: HeaderValue::from_static("Bearer fixture"),
        }
    }

    pub async fn run(self, store: Arc<TaskStore>) {
        let mut tick = time::interval(Duration::from_secs(5));
        tick.set_missed_tick_behavior(time::MissedTickBehavior::Delay);
        loop {
            tick.tick().await;
            for _ in 0..10 {
                match self.deliver_one(&store).await {
                    Ok(true) => {}
                    Ok(false) => break,
                    Err(_) => {
                        eprintln!("Claude phone alerts paused because storage is unavailable");
                        time::sleep(Duration::from_secs(25)).await;
                        break;
                    }
                }
            }
        }
    }

    async fn deliver_one(&self, store: &TaskStore) -> Result<bool, sqlx::Error> {
        let Some(alert) = store.claim_push(self.owner).await? else {
            return Ok(false);
        };
        let resolution = time::timeout(Duration::from_secs(8), self.deliver(&alert))
            .await
            .ok()
            .flatten()
            .unwrap_or(PushResolution::Retry);
        if matches!(resolution, PushResolution::Retry) && alert.attempts >= 5 {
            eprintln!("Claude phone alert stopped retrying after repeated Expo failures");
        }
        store.resolve_push(self.owner, &alert, resolution).await?;
        Ok(true)
    }

    async fn deliver(&self, alert: &PushAlert) -> Option<PushResolution> {
        let (path, payload) = if let Some(receipt) = &alert.receipt {
            (RECEIPTS_PATH, json!({ "ids": [receipt] }))
        } else {
            let body = match alert.kind {
                ClaudeState::Completed => "Claude finished a run. Open Oliver to review it.",
                ClaudeState::NeedsInput => {
                    "Claude needs your input. Open Oliver to review the run."
                }
                _ => return Some(PushResolution::Done),
            };
            (
                SEND_PATH,
                json!({
                    "to": alert.token, "title": "Oliver", "body": body,
                "ttl": alert.ttl_seconds, "channelId": "claude-runs", "sound": "default",
                    "collapseId": alert.alert_id, "tag": alert.alert_id,
                    "data": { "kind": "claude_run", "run_id": alert.run_id }
                }),
            )
        };
        let request = Request::post(path)
            .header(header::HOST, EXPO_HOST)
            .header(header::CONNECTION, "close")
            .header(header::CONTENT_TYPE, "application/json")
            .header(header::ACCEPT, "application/json")
            .header(header::AUTHORIZATION, self.authorization.clone())
            .body(Body::from(payload.to_string()))
            .ok()?;
        let (status, response) = match &self.endpoint {
            Endpoint::Expo(tls) => {
                let stream = TcpStream::connect((EXPO_HOST, 443)).await.ok()?;
                let stream = tls
                    .connect(
                        ServerName::try_from(EXPO_HOST).expect("fixed DNS name"),
                        stream,
                    )
                    .await
                    .ok()?;
                exchange(stream, request).await?
            }
            #[cfg(test)]
            Endpoint::Fixture(address) => {
                exchange(TcpStream::connect(address).await.ok()?, request).await?
            }
        };
        if status == StatusCode::TOO_MANY_REQUESTS || status.is_server_error() {
            return Some(PushResolution::Retry);
        }
        if !status.is_success() {
            eprintln!("Expo rejected Claude alert request ({status})");
            return Some(PushResolution::Done);
        }
        let result = match &alert.receipt {
            Some(receipt) => response.get("data")?.get(receipt)?,
            None => response.get("data")?,
        };
        let result = serde_json::from_value::<ExpoResult>(result.clone()).ok()?;
        Some(match result.status.as_str() {
            "ok" if alert.receipt.is_some() => PushResolution::Done,
            "ok" => PushResolution::Accepted(result.id.filter(|id| {
                !id.is_empty() && id.len() <= 128 && id.bytes().all(|byte| byte.is_ascii_graphic())
            })?),
            "error" => match result
                .details
                .as_ref()
                .map(|details| details.error.as_str())
            {
                Some("DeviceNotRegistered") => PushResolution::Unregistered,
                Some("MessageRateExceeded") if alert.receipt.is_none() => PushResolution::Retry,
                _ => {
                    eprintln!("Expo reported a permanent Claude alert delivery error");
                    PushResolution::Done
                }
            },
            _ => PushResolution::Retry,
        })
    }
}

#[derive(Deserialize)]
struct ExpoResult {
    status: String,
    id: Option<String>,
    details: Option<ExpoError>,
}

#[derive(Deserialize)]
struct ExpoError {
    error: String,
}

async fn exchange(
    stream: impl AsyncRead + AsyncWrite + Unpin,
    request: Request<Body>,
) -> Option<(StatusCode, Value)> {
    let (mut sender, driver) = hyper::client::conn::http1::handshake(TokioIo::new(stream))
        .await
        .ok()?;
    let request = async move {
        let response = sender.send_request(request).await.ok()?;
        let status = response.status();
        if !status.is_success() {
            return Some((status, Value::Null));
        }
        let bytes = to_bytes(Body::new(response.into_body()), 16 * 1024)
            .await
            .ok()?;
        let response = serde_json::from_slice(&bytes).ok()?;
        Some((status, response))
    };
    tokio::pin!(request);
    tokio::select! {
        result = &mut request => result,
        _ = driver => request.await,
    }
}

#[cfg(test)]
mod tests;
