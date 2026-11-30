use std::{
    env,
    io::{self, Write},
    sync::Arc,
    time::Duration,
};

use axum::{Router, extract::State, http::StatusCode, routing::get};
use oliver_coordinator::{
    api::{SpeechWorker, claude_routes, pairing_routes, push_routes, task_routes, voice_routes},
    push::PushWorker,
    storage::TaskStore,
    worker_rpc,
};
use tokio::net::TcpListener;

mod admin;
mod network;

#[tokio::main]
async fn main() -> Result<(), Box<dyn std::error::Error>> {
    let store = match env::var("OLIVER_DATABASE_URL") {
        Ok(url) => Some(Arc::new(TaskStore::connect_lazy(&url).map_err(|_| {
            io::Error::new(io::ErrorKind::InvalidInput, "Invalid OLIVER_DATABASE_URL")
        })?)),
        Err(env::VarError::NotPresent) => None,
        Err(error) => return Err(error.into()),
    };
    let args: Vec<_> = env::args().skip(1).collect();
    if !args.is_empty() {
        admin::run(&args, store.as_deref()).await?;
        return Ok(());
    }
    let network = network::Network::from_env()?;
    let listener = TcpListener::bind(network.http).await?;
    let worker = match network.worker {
        Some(address) => {
            let store = store.clone().ok_or_else(|| {
                io::Error::other("Set OLIVER_DATABASE_URL before enabling the worker")
            })?;
            Some((TcpListener::bind(address).await?, store))
        }
        None => None,
    };
    let speech = match SpeechWorker::from_env() {
        Ok(speech) => speech,
        Err(error) => {
            eprintln!("Voice transcription is disabled: {error}");
            None
        }
    };
    let mut routes = Router::new()
        .route("/healthz", get(|| async { "ok\n" }))
        .route("/readyz", get(readiness))
        .merge(task_routes())
        .merge(voice_routes(store.clone(), speech))
        .merge(claude_routes(store.clone()));
    if network.tls.is_some() {
        let push = match PushWorker::from_env() {
            Ok(push) => push,
            Err(error) => {
                eprintln!("Phone alerts are disabled: {error}");
                None
            }
        };
        let push_owner = match (push, store.clone()) {
            (Some(push), Some(store)) => {
                let owner = push.owner();
                tokio::spawn(push.run(store));
                Some(owner)
            }
            (Some(_), None) => {
                eprintln!("Phone alerts require OLIVER_DATABASE_URL");
                None
            }
            (None, _) => None,
        };
        routes = routes
            .merge(pairing_routes())
            .merge(push_routes(store.clone(), push_owner));
    }
    let routes = routes.with_state(store);
    {
        let mut stdout = io::stdout().lock();
        writeln!(stdout, "Oliver listening on {}", listener.local_addr()?)?;
        if let Some((worker_listener, _)) = &worker {
            writeln!(
                stdout,
                "Oliver worker listening on {}",
                worker_listener.local_addr()?
            )?;
        }
        stdout.flush()?;
    }
    let identity = network
        .tls
        .as_ref()
        .map(network::TlsMaterial::worker_identity);
    let api = async {
        if let Some(tls) = network.tls {
            axum::serve(tls.listener(listener), routes)
                .with_graceful_shutdown(shutdown())
                .await
        } else {
            axum::serve(listener, routes)
                .with_graceful_shutdown(shutdown())
                .await
        }
    };
    if let Some((worker_listener, worker_store)) = worker {
        tokio::select! {
            result = api => result?,
            result = worker_rpc::serve_with_identity(worker_listener, worker_store, identity) => result?,
        }
    } else {
        api.await?;
    }
    Ok(())
}

async fn readiness(State(store): State<Option<Arc<TaskStore>>>) -> (StatusCode, &'static str) {
    if let Some(store) = store
        && matches!(
            tokio::time::timeout(Duration::from_secs(2), store.check_ready()).await,
            Ok(Ok(()))
        )
    {
        return (StatusCode::OK, "ready\n");
    }
    (
        StatusCode::SERVICE_UNAVAILABLE,
        "task storage unavailable\n",
    )
}

async fn shutdown() {
    if let Err(error) = tokio::signal::ctrl_c().await {
        eprintln!("Could not listen for Ctrl+C: {error}");
    }
}
