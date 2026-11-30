use std::{
    env, io,
    path::PathBuf,
    time::{Duration, Instant},
};

use oliver_protocol::{
    PermitWindow, StartContext,
    v1::{
        AppTarget, CoordinatorFrame, DesktopState, EffectOutcome, EffectResult, Heartbeat,
        StartEffectRequest, TaskLease, WorkerFrame, WorkerHello, coordinator_frame, worker_frame,
        worker_service_client::WorkerServiceClient,
    },
};
use oliver_windows_worker::journal::Journal;
use tokio::{
    sync::mpsc,
    time::{interval, sleep, timeout},
};
use tokio_stream::wrappers::ReceiverStream;
use tonic::{
    Request, Streaming,
    metadata::{Ascii, MetadataValue},
    transport::Channel,
};
use uuid::Uuid;

use crate::{desktop, transport::worker_endpoint};

type Error = Box<dyn std::error::Error>;
type Client = WorkerServiceClient<Channel>;

const RPC_DEADLINE: Duration = Duration::from_secs(3);

pub async fn run() -> Result<(), Error> {
    let _lock = desktop::WorkerLock::acquire()?;
    let session_id = desktop::session_id()?;
    let root = match env::var_os("OLIVER_WORKER_DATA_DIR") {
        Some(path) => PathBuf::from(path),
        None => PathBuf::from(
            env::var_os("LOCALAPPDATA")
                .ok_or_else(|| io::Error::other("LOCALAPPDATA is unavailable"))?,
        )
        .join("Oliver"),
    };
    let token = env::var("OLIVER_WORKER_TOKEN")
        .map_err(|_| io::Error::other("Set OLIVER_WORKER_TOKEN first"))?;
    let device = token
        .split('.')
        .nth(1)
        .and_then(|id| Uuid::parse_str(id).ok())
        .ok_or_else(|| io::Error::other("Invalid OLIVER_WORKER_TOKEN"))?;
    std::fs::create_dir_all(&root)?;
    let journal = Journal::open(&root.join(format!("worker-{device}.sqlite3"))).await?;
    let mut authorization: MetadataValue<Ascii> = format!("Bearer {token}")
        .parse()
        .map_err(|_| io::Error::other("Invalid OLIVER_WORKER_TOKEN"))?;
    authorization.set_sensitive(true);
    let endpoint = worker_endpoint(RPC_DEADLINE)?;
    let worker = Worker {
        authorization,
        session_id,
        process_instance: Uuid::new_v4().to_string(),
        stop_path: root.join("worker.stop"),
        journal,
    };
    let mut retry_seconds = 1;
    loop {
        let attempt = Instant::now();
        let connected = async {
            let channel = endpoint.connect().await?;
            worker.connect(channel).await
        };
        tokio::select! {
            result = tokio::signal::ctrl_c() => {
                result?;
                return Ok(());
            }
            _ = connected => {
                eprintln!("Worker connection ended. Waiting to reconnect.");
                if attempt.elapsed() >= Duration::from_secs(30) {
                    retry_seconds = 1;
                }
            }
        }
        let delay = jitter(retry_seconds);
        tokio::select! {
            result = tokio::signal::ctrl_c() => {
                result?;
                return Ok(());
            }
            () = sleep(delay) => {}
        }
        retry_seconds = (retry_seconds * 2).min(15);
    }
}

struct Worker {
    authorization: MetadataValue<Ascii>,
    session_id: u32,
    process_instance: String,
    stop_path: PathBuf,
    journal: Journal,
}

impl Worker {
    async fn connect(&self, channel: Channel) -> Result<(), Error> {
        let mut client = WorkerServiceClient::new(channel)
            .max_decoding_message_size(4096)
            .max_encoding_message_size(4096);
        let (sender, receiver) = mpsc::channel(8);
        send(
            &sender,
            worker_frame::Frame::Hello(WorkerHello {
                protocol_major: 1,
                protocol_minor: 0,
                boot_id: self.process_instance.clone(),
                interactive_session_id: self.session_id.to_string(),
            }),
        )
        .await?;
        let mut incoming = timeout(
            RPC_DEADLINE,
            client.open_session(self.authorized(ReceiverStream::new(receiver))),
        )
        .await??
        .into_inner();
        let Some(coordinator_frame::Frame::Session(session)) = read_frame(&mut incoming).await?
        else {
            return Err(io::Error::other("Coordinator did not start a worker session").into());
        };
        if session.generation == 0 {
            return Err(io::Error::other("Coordinator sent an invalid worker generation").into());
        }
        self.replay_results(&sender, &mut incoming).await?;
        println!("Connected to Oliver as a Windows executor");
        let mut tick = interval(Duration::from_secs(5));
        tick.set_missed_tick_behavior(tokio::time::MissedTickBehavior::Delay);
        loop {
            tokio::select! {
                _ = tick.tick() => {
                    let ready = desktop::ready(self.session_id, &self.stop_path);
                    send(&sender, worker_frame::Frame::Heartbeat(Heartbeat {
                        session_generation: session.generation,
                        desktop_state: if ready { DesktopState::Ready } else { DesktopState::Locked } as i32,
                    })).await?;
                }
                frame = incoming.message() => {
                    match frame?.and_then(|message| message.frame) {
                        Some(coordinator_frame::Frame::Lease(lease)) => {
                            if let Some(receipt) = self.execute(&mut client, session.generation, lease).await? {
                                send(&sender, worker_frame::Frame::EffectResult(receipt)).await?;
                            } else if !desktop::ready(self.session_id, &self.stop_path) {
                                send(&sender, worker_frame::Frame::Heartbeat(Heartbeat {
                                    session_generation: session.generation,
                                    desktop_state: DesktopState::Locked as i32,
                                })).await?;
                            }
                        }
                        Some(coordinator_frame::Frame::Recorded(recorded)) => self.journal.acknowledge(&recorded.permit_id).await?,
                        Some(coordinator_frame::Frame::Stop(stop)) if stop.session_generation == session.generation => {
                            return Err(io::Error::other("The coordinator ended the worker session").into());
                        }
                        None => return Ok(()),
                        _ => return Err(io::Error::other("Unexpected coordinator frame").into()),
                    }
                }
            }
        }
    }

    async fn replay_results(
        &self,
        sender: &mpsc::Sender<WorkerFrame>,
        incoming: &mut Streaming<CoordinatorFrame>,
    ) -> Result<(), Error> {
        loop {
            let pending = self.journal.pending().await?;
            if pending.is_empty() {
                return Ok(());
            }
            for receipt in pending {
                let id = receipt.permit_id.clone();
                send(sender, worker_frame::Frame::EffectResult(receipt)).await?;
                match read_frame(incoming).await? {
                    Some(coordinator_frame::Frame::Recorded(recorded))
                        if recorded.permit_id == id =>
                    {
                        self.journal.acknowledge(&id).await?;
                    }
                    _ => {
                        return Err(
                            io::Error::other("Result acknowledgement was not received").into()
                        );
                    }
                }
            }
        }
    }

    async fn execute(
        &self,
        client: &mut Client,
        generation: u64,
        lease: TaskLease,
    ) -> Result<Option<EffectResult>, Error> {
        if lease.target != AppTarget::Notepad as i32
            || !desktop::ready(self.session_id, &self.stop_path)
        {
            return Ok(None);
        }
        let body = StartEffectRequest {
            attempt_id: lease.attempt_id,
            session_generation: generation,
            intent_revision: lease.intent_revision,
        };
        let sent_at = Instant::now();
        let tick = desktop::elapsed_clock_ms();
        let mut request = self.authorized(body.clone());
        request.set_timeout(RPC_DEADLINE);
        let permit = match timeout(RPC_DEADLINE, client.start_effect(request)).await? {
            Ok(permit) => permit.into_inner(),
            Err(status) if status.code() == tonic::Code::FailedPrecondition => return Ok(None),
            Err(status) => return Err(status.into()),
        };
        let budget = u64::from(permit.start_budget_ms);
        let permit_id = permit.permit_id.clone();
        let window = PermitWindow::from_reply(&body, permit, sent_at, 0)
            .map_err(|_| io::Error::other("Coordinator sent an invalid effect permit"))?;
        if !self.journal.begin(&permit_id).await? {
            return Ok(None);
        }
        let still_valid = || {
            desktop::elapsed_clock_ms().saturating_sub(tick) < budget
                && window
                    .check_start(
                        Instant::now(),
                        &StartContext {
                            session_generation: generation,
                            readiness_epoch: 0,
                            desktop_ready: desktop::ready(self.session_id, &self.stop_path),
                            locally_stopped: self.stop_path.try_exists().unwrap_or(true),
                        },
                    )
                    .is_ok()
        };
        let outcome = desktop::open_notepad(self.session_id, &self.stop_path, still_valid).await;
        let receipt = EffectResult {
            permit_id,
            outcome: outcome as i32,
            evidence_id: if matches!(outcome, EffectOutcome::Opened | EffectOutcome::AlreadyOpen) {
                Uuid::new_v4().to_string()
            } else {
                String::new()
            },
        };
        self.journal.finish(&receipt).await?;
        Ok(Some(receipt))
    }

    fn authorized<T>(&self, body: T) -> Request<T> {
        let mut request = Request::new(body);
        request
            .metadata_mut()
            .insert("authorization", self.authorization.clone());
        request
    }
}

async fn send(sender: &mpsc::Sender<WorkerFrame>, frame: worker_frame::Frame) -> Result<(), Error> {
    timeout(
        RPC_DEADLINE,
        sender.send(WorkerFrame { frame: Some(frame) }),
    )
    .await??;
    Ok(())
}

async fn read_frame(
    incoming: &mut Streaming<CoordinatorFrame>,
) -> Result<Option<coordinator_frame::Frame>, Error> {
    Ok(timeout(RPC_DEADLINE, incoming.message())
        .await??
        .and_then(|message| message.frame))
}

fn jitter(seconds: u64) -> Duration {
    let random = Uuid::new_v4();
    let value = u16::from_le_bytes([random.as_bytes()[0], random.as_bytes()[1]]);
    Duration::from_millis(250 + u64::from(value) % (seconds * 1000))
}
