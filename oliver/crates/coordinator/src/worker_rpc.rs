use std::{sync::Arc, time::Duration};

use oliver_protocol::v1::{
    CoordinatorFrame, DesktopState, EffectPermit, EffectRecorded, StartEffectRequest, WorkerFrame,
    WorkerSession, coordinator_frame, worker_frame,
    worker_service_server::{WorkerService, WorkerServiceServer},
};
use sqlx::types::Uuid;
use tokio::{
    sync::{Semaphore, mpsc},
    time::timeout,
};
use tokio_stream::wrappers::{ReceiverStream, TcpListenerStream};
use tonic::{Request, Response, Status, Streaming};

use crate::storage::{DeviceToken, TaskStore, WorkerError, WorkerSessionKey};

const MESSAGE_LIMIT: usize = 4096;
const REQUEST_TIMEOUT: Duration = Duration::from_secs(3);
const HEARTBEAT_TIMEOUT: Duration = Duration::from_secs(16);

struct WorkerRpc {
    store: Arc<TaskStore>,
    coordinator_id: Uuid,
    streams: Arc<Semaphore>,
}

pub async fn serve(
    listener: tokio::net::TcpListener,
    store: Arc<TaskStore>,
) -> Result<(), tonic::transport::Error> {
    serve_with_identity(listener, store, None).await
}

pub async fn serve_with_identity(
    listener: tokio::net::TcpListener,
    store: Arc<TaskStore>,
    identity: Option<tonic::transport::Identity>,
) -> Result<(), tonic::transport::Error> {
    let service = WorkerServiceServer::new(WorkerRpc {
        store,
        coordinator_id: Uuid::new_v4(),
        streams: Arc::new(Semaphore::new(4)),
    })
    .max_decoding_message_size(MESSAGE_LIMIT)
    .max_encoding_message_size(MESSAGE_LIMIT);
    let builder = tonic::transport::Server::builder();
    let builder = if let Some(identity) = identity {
        builder.tls_config(tonic::transport::ServerTlsConfig::new().identity(identity))?
    } else {
        builder
    };
    builder
        .concurrency_limit_per_connection(8)
        .add_service(service)
        .serve_with_incoming(TcpListenerStream::new(listener))
        .await
}

#[tonic::async_trait]
impl WorkerService for WorkerRpc {
    type OpenSessionStream = ReceiverStream<Result<CoordinatorFrame, Status>>;

    async fn open_session(
        &self,
        request: Request<Streaming<WorkerFrame>>,
    ) -> Result<Response<Self::OpenSessionStream>, Status> {
        let token = credential(&request)?;
        let slot = self
            .streams
            .clone()
            .try_acquire_owned()
            .map_err(|_| Status::resource_exhausted("Worker stream limit reached"))?;
        let mut incoming = request.into_inner();
        let first = timeout(REQUEST_TIMEOUT, incoming.message())
            .await
            .map_err(|_| Status::deadline_exceeded("Worker hello was not received"))??;
        let Some(worker_frame::Frame::Hello(hello)) = first.and_then(|message| message.frame)
        else {
            return Err(Status::invalid_argument("Worker hello must be first"));
        };
        if hello.protocol_major != 1
            || hello.protocol_minor != 0
            || Uuid::parse_str(&hello.boot_id).is_err()
            || hello
                .interactive_session_id
                .parse::<u32>()
                .ok()
                .is_none_or(|id| id == 0)
        {
            return Err(Status::failed_precondition(
                "Unsupported worker version or session",
            ));
        }
        let key = storage(self.store.register_worker(&token, self.coordinator_id)).await?;
        let (outgoing, receiver) = mpsc::channel(8);
        let initial = coordinator_frame::Frame::Session(WorkerSession {
            generation: key.generation as u64,
            protocol_minor: 0,
        });
        outgoing
            .try_send(Ok(frame(initial)))
            .map_err(|_| Status::unavailable("Worker session closed"))?;
        let store = self.store.clone();
        tokio::spawn(async move {
            let _slot = slot;
            let result = session_loop(&store, &token, key, incoming, &outgoing).await;
            if let Err(error) = result {
                let _ = outgoing.try_send(Err(error));
            }
            if let Err(error) = storage(store.disconnect_worker(&token, key)).await {
                eprintln!("Worker disconnect cleanup deferred ({})", error.code());
            }
        });
        Ok(Response::new(ReceiverStream::new(receiver)))
    }

    async fn start_effect(
        &self,
        request: Request<StartEffectRequest>,
    ) -> Result<Response<EffectPermit>, Status> {
        let token = credential(&request)?;
        storage(
            self.store
                .issue_worker_permit(&token, self.coordinator_id, request.into_inner()),
        )
        .await
        .map(Response::new)
    }
}

async fn session_loop(
    store: &TaskStore,
    token: &DeviceToken,
    key: WorkerSessionKey,
    mut incoming: Streaming<WorkerFrame>,
    outgoing: &mpsc::Sender<Result<CoordinatorFrame, Status>>,
) -> Result<(), Status> {
    loop {
        let next = tokio::select! {
            () = outgoing.closed() => return Ok(()),
            result = timeout(HEARTBEAT_TIMEOUT, incoming.message()) => {
                result.map_err(|_| Status::deadline_exceeded("Worker stream became idle"))??
            }
        };
        let Some(next) = next else {
            return Ok(());
        };
        let outbound = match next.frame {
            Some(worker_frame::Frame::Heartbeat(heartbeat))
                if heartbeat.session_generation == key.generation as u64 =>
            {
                let ready = match DesktopState::try_from(heartbeat.desktop_state) {
                    Ok(DesktopState::Ready) => true,
                    Ok(DesktopState::Locked) => false,
                    _ => return Err(Status::invalid_argument("Invalid desktop state")),
                };
                storage(store.worker_heartbeat(token, key, ready))
                    .await?
                    .map(coordinator_frame::Frame::Lease)
            }
            Some(worker_frame::Frame::EffectResult(receipt)) => {
                let permit_id = receipt.permit_id.clone();
                storage(store.record_worker_result(token, receipt)).await?;
                Some(coordinator_frame::Frame::Recorded(EffectRecorded {
                    permit_id,
                }))
            }
            _ => return Err(Status::invalid_argument("Unexpected worker frame")),
        };
        if let Some(outbound) = outbound {
            outgoing
                .try_send(Ok(frame(outbound)))
                .map_err(|_| Status::resource_exhausted("Worker cannot keep up with the stream"))?;
        }
    }
}

#[allow(clippy::result_large_err)]
fn credential<T>(request: &Request<T>) -> Result<DeviceToken, Status> {
    request
        .metadata()
        .get("authorization")
        .and_then(|value| value.to_str().ok())
        .and_then(|value| value.strip_prefix("Bearer "))
        .and_then(DeviceToken::parse)
        .ok_or_else(|| Status::unauthenticated("An executor credential is required"))
}

fn frame(frame: coordinator_frame::Frame) -> CoordinatorFrame {
    CoordinatorFrame { frame: Some(frame) }
}

async fn storage<T>(result: impl Future<Output = Result<T, WorkerError>>) -> Result<T, Status> {
    match timeout(REQUEST_TIMEOUT, result).await {
        Err(_) => Err(Status::deadline_exceeded(
            "Worker operation deadline exceeded",
        )),
        Ok(result) => result.map_err(|error| match error {
            WorkerError::Unauthorized => {
                Status::unauthenticated("An active executor credential is required")
            }
            WorkerError::Ineligible => {
                Status::failed_precondition("Worker session or attempt is no longer eligible")
            }
            WorkerError::Invalid => Status::invalid_argument("Invalid worker message"),
            WorkerError::Storage(_) => Status::unavailable("Task storage is unavailable"),
        }),
    }
}
