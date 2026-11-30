use std::time::Duration;

use axum::{
    Router,
    body::{Body, to_bytes},
    extract::Request,
    http::{Method, StatusCode, header},
};
use hyper_util::rt::TokioIo;
use serde_json::Value;
use tokio::{
    net::{TcpListener, TcpStream},
    task::JoinHandle,
};

pub(crate) struct Fixture {
    pub(crate) address: std::net::SocketAddr,
    task: JoinHandle<()>,
}

impl Fixture {
    pub(crate) async fn serve(router: Router) -> Self {
        let listener = TcpListener::bind("127.0.0.1:0").await.unwrap();
        Self {
            address: listener.local_addr().unwrap(),
            task: tokio::spawn(async move {
                axum::serve(listener, router).await.unwrap();
            }),
        }
    }

    pub(crate) async fn call(
        &self,
        method: Method,
        path: &str,
        token: Option<&str>,
        payload: Value,
    ) -> (StatusCode, Value) {
        let (mut sender, driver) = hyper::client::conn::http1::handshake(TokioIo::new(
            TcpStream::connect(self.address).await.unwrap(),
        ))
        .await
        .unwrap();
        let exchange = async {
            let mut req = Request::builder()
                .method(method)
                .uri(path)
                .header(header::HOST, "localhost")
                .header(header::CONNECTION, "close")
                .header(header::CONTENT_TYPE, "application/json");
            if let Some(token) = token {
                req = req.header(header::AUTHORIZATION, format!("Bearer {token}"));
            }
            let response = sender
                .send_request(req.body(Body::from(payload.to_string())).unwrap())
                .await
                .unwrap();
            let status = response.status();
            assert_eq!(response.headers()[header::CACHE_CONTROL], "no-store");
            let bytes = to_bytes(Body::new(response.into_body()), 200_000)
                .await
                .unwrap();
            (status, serde_json::from_slice(&bytes).unwrap())
        };
        tokio::join!(exchange, driver).0
    }

    pub(crate) async fn result(&self, owner: &str, id: &Value) -> Value {
        let path = format!("/v1/claude/runs/{}", id.as_str().unwrap());
        tokio::time::timeout(Duration::from_secs(5), async {
            loop {
                let (status, run) = self
                    .call(Method::GET, &path, Some(owner), Value::Null)
                    .await;
                assert_eq!(status, StatusCode::OK);
                if run["state"] != "running" {
                    return run;
                }
                tokio::time::sleep(Duration::from_millis(30)).await;
            }
        })
        .await
        .unwrap()
    }
}

impl Drop for Fixture {
    fn drop(&mut self) {
        self.task.abort();
    }
}
