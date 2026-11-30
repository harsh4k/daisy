mod support;

use std::{net::SocketAddr, sync::Arc, time::Duration};

use oliver_coordinator::{
    storage::{DeviceRole, TaskStore},
    worker_rpc,
};
use oliver_protocol::v1::{
    CoordinatorFrame, DesktopState, EffectOutcome, EffectResult, Heartbeat, StartEffectRequest,
    TaskLease, WorkerFrame, WorkerHello, coordinator_frame, worker_frame,
    worker_service_client::WorkerServiceClient,
};
use serde_json::{Value, json};
use support::Server;
use tokio::{
    net::TcpListener,
    sync::mpsc,
    time::{sleep, timeout},
};
use tokio_stream::wrappers::ReceiverStream;
use tonic::{Code, Request, Streaming, transport::Channel};
use uuid::Uuid;

#[tokio::test(flavor = "multi_thread")]
#[ignore = "requires a disposable PostgreSQL database in OLIVER_TEST_DATABASE_URL"]
async fn disconnect_before_permit_requeues_after_permit_reconciles() {
    let url = std::env::var("OLIVER_TEST_DATABASE_URL").unwrap();
    let store = Arc::new(TaskStore::connect(&url).await.unwrap());
    store.migrate().await.unwrap();
    let owner = Uuid::new_v4();
    let client = store
        .enroll_device(owner, DeviceRole::OwnerClient)
        .await
        .unwrap()
        .encode();
    let worker = store
        .enroll_device(owner, DeviceRole::WindowsExecutor)
        .await
        .unwrap();
    let device_id = worker.device_id;
    let worker = worker.encode();
    let server = Server::start(Some(&url));
    server.assert_get("/readyz", "200 OK", "ready\n");
    let listener = TcpListener::bind("127.0.0.1:0").await.unwrap();
    let rpc_address = listener.local_addr().unwrap();
    let rpc = tokio::spawn(worker_rpc::serve(listener, store));

    let wrong_role = Session::open(rpc_address, &client).await.err().unwrap();
    assert_eq!(wrong_role.code(), Code::Unauthenticated);

    let first_task = submit(&server, &client, device_id);
    let mut first = Session::open(rpc_address, &worker).await.unwrap();
    first.beat(DesktopState::Locked).await;
    assert!(
        timeout(Duration::from_millis(250), first.incoming.message())
            .await
            .is_err()
    );
    assert_eq!(state(&server, &client, &first_task), "waiting_for_device");
    let lease = first.lease().await;
    assert_eq!(lease.task_id, first_task);
    first.beat(DesktopState::Locked).await;
    wait_state(&server, &client, &first_task, "waiting_for_device").await;
    let lease = first.lease().await;
    assert_eq!(lease.task_id, first_task);
    drop(first);
    wait_state(&server, &client, &first_task, "waiting_for_device").await;

    let mut connected = Session::open(rpc_address, &worker).await.unwrap();
    let next_lease = connected.lease().await;
    assert_eq!(next_lease.task_id, first_task);
    assert_ne!(next_lease.attempt_id, lease.attempt_id);
    assert_eq!(
        connected.permit(&lease, &worker).await.unwrap_err().code(),
        Code::FailedPrecondition
    );
    let cancel = server.request(
        "POST",
        &format!("/v1/tasks/{first_task}/cancel"),
        Some(&client),
        "",
    );
    assert!(cancel.0.starts_with("HTTP/1.1 200 "));
    assert_eq!(
        connected
            .permit(&next_lease, &worker)
            .await
            .unwrap_err()
            .code(),
        Code::FailedPrecondition
    );

    let second_task = submit(&server, &client, device_id);
    let lease = connected.lease().await;
    let permit = connected.permit(&lease, &worker).await.unwrap();
    let cancel = server.request(
        "POST",
        &format!("/v1/tasks/{second_task}/cancel"),
        Some(&client),
        "",
    );
    assert!(cancel.0.starts_with("HTTP/1.1 202 "));
    drop(connected);
    wait_state(&server, &client, &second_task, "outcome_unknown").await;

    let mut reconnected = Session::open(rpc_address, &worker).await.unwrap();
    reconnected.beat(DesktopState::Ready).await;
    assert!(
        timeout(Duration::from_millis(250), reconnected.incoming.message())
            .await
            .is_err()
    );
    let result = EffectResult {
        permit_id: permit.permit_id,
        outcome: EffectOutcome::Opened as i32,
        evidence_id: Uuid::new_v4().to_string(),
    };
    reconnected.report(result.clone()).await;
    reconnected.report(result).await;
    assert_eq!(state(&server, &client, &second_task), "succeeded");
    let replay = server.request("GET", "/v1/events/replay?after=0", Some(&client), "");
    let events: Vec<Value> = serde_json::from_str(&replay.1).unwrap();
    assert_eq!(
        events
            .iter()
            .filter(|event| event["kind"] == "succeeded")
            .count(),
        1
    );
    rpc.abort();
}

fn submit(server: &Server, token: &str, executor: Uuid) -> String {
    let body =
        json!({"request_id": Uuid::new_v4(), "executor_id": executor, "kind": "open_notepad"});
    let (headers, body) = server.request("POST", "/v1/tasks", Some(token), &body.to_string());
    assert!(headers.starts_with("HTTP/1.1 201 "), "{headers} {body}");
    let task: Value = serde_json::from_str(&body).unwrap();
    task["task_id"].as_str().unwrap().to_owned()
}

fn state(server: &Server, token: &str, task: &str) -> String {
    let (headers, body) = server.request("GET", &format!("/v1/tasks/{task}"), Some(token), "");
    assert!(headers.starts_with("HTTP/1.1 200 "), "{headers} {body}");
    let task: Value = serde_json::from_str(&body).unwrap();
    task["state"].as_str().unwrap().to_owned()
}

async fn wait_state(server: &Server, token: &str, task: &str, expected: &str) {
    timeout(Duration::from_secs(5), async {
        while state(server, token, task) != expected {
            sleep(Duration::from_millis(20)).await;
        }
    })
    .await
    .expect("worker disconnect did not update task");
}

struct Session {
    stub: WorkerServiceClient<Channel>,
    sender: mpsc::Sender<WorkerFrame>,
    incoming: Streaming<CoordinatorFrame>,
    generation: u64,
}

impl Session {
    #[allow(clippy::result_large_err)]
    async fn open(addr: SocketAddr, token: &str) -> Result<Self, tonic::Status> {
        let mut stub = WorkerServiceClient::connect(format!("http://{addr}"))
            .await
            .unwrap();
        let (sender, receiver) = mpsc::channel(8);
        sender
            .send(frame(worker_frame::Frame::Hello(WorkerHello {
                protocol_major: 1,
                protocol_minor: 0,
                boot_id: Uuid::new_v4().to_string(),
                interactive_session_id: "1".into(),
            })))
            .await
            .unwrap();
        let mut incoming = stub
            .open_session(auth(ReceiverStream::new(receiver), token))
            .await?
            .into_inner();
        let Some(coordinator_frame::Frame::Session(hello)) = next(&mut incoming).await else {
            panic!("expected a session greeting");
        };
        Ok(Self {
            stub,
            sender,
            incoming,
            generation: hello.generation,
        })
    }

    async fn beat(&mut self, desktop_state: DesktopState) {
        self.sender
            .send(frame(worker_frame::Frame::Heartbeat(Heartbeat {
                session_generation: self.generation,
                desktop_state: desktop_state as i32,
            })))
            .await
            .unwrap();
    }

    async fn lease(&mut self) -> TaskLease {
        self.beat(DesktopState::Ready).await;
        let Some(coordinator_frame::Frame::Lease(lease)) = next(&mut self.incoming).await else {
            panic!("expected a task lease");
        };
        lease
    }

    #[allow(clippy::result_large_err)]
    async fn permit(
        &mut self,
        lease: &TaskLease,
        token: &str,
    ) -> Result<oliver_protocol::v1::EffectPermit, tonic::Status> {
        let request = StartEffectRequest {
            attempt_id: lease.attempt_id.clone(),
            intent_revision: lease.intent_revision,
            session_generation: self.generation,
        };
        self.stub
            .start_effect(auth(request, token))
            .await
            .map(tonic::Response::into_inner)
    }

    async fn report(&mut self, receipt: EffectResult) {
        let permit_id = receipt.permit_id.clone();
        self.sender
            .send(frame(worker_frame::Frame::EffectResult(receipt)))
            .await
            .unwrap();
        let Some(coordinator_frame::Frame::Recorded(recorded)) = next(&mut self.incoming).await
        else {
            panic!("expected a receipt acknowledgement");
        };
        assert_eq!(permit_id, recorded.permit_id);
    }
}

async fn next(incoming: &mut Streaming<CoordinatorFrame>) -> Option<coordinator_frame::Frame> {
    timeout(Duration::from_secs(5), incoming.message())
        .await
        .unwrap()
        .unwrap()
        .and_then(|message| message.frame)
}

fn auth<T>(body: T, token: &str) -> Request<T> {
    let mut request = Request::new(body);
    request
        .metadata_mut()
        .insert("authorization", format!("Bearer {token}").parse().unwrap());
    request
}

fn frame(frame: worker_frame::Frame) -> WorkerFrame {
    WorkerFrame { frame: Some(frame) }
}
