use std::time::{Duration, Instant};

use oliver_protocol::{
    PermitError, PermitWindow, StartContext,
    v1::{EffectPermit, StartEffectRequest, WorkerFrame, WorkerHello, worker_frame},
};
use prost::Message;

fn request() -> StartEffectRequest {
    StartEffectRequest {
        attempt_id: "attempt-1".into(),
        session_generation: 4,
        intent_revision: 1,
    }
}

fn reply(request: &StartEffectRequest, start_budget_ms: u32) -> EffectPermit {
    EffectPermit {
        permit_id: "permit-1".into(),
        binding: Some(request.clone()),
        start_budget_ms,
    }
}

fn readiness() -> StartContext {
    StartContext {
        session_generation: 4,
        readiness_epoch: 2,
        desktop_ready: true,
        locally_stopped: false,
    }
}

#[test]
fn worker_hello_survives_protobuf_round_trip() {
    let frame = WorkerFrame {
        frame: Some(worker_frame::Frame::Hello(WorkerHello {
            protocol_major: 1,
            protocol_minor: 0,
            boot_id: "boot-1".into(),
            interactive_session_id: "session-2".into(),
        })),
    };
    let bytes = frame.encode_to_vec();
    assert_eq!(WorkerFrame::decode(bytes.as_slice()).unwrap(), frame);
}

#[test]
fn permit_budget_starts_before_transmission_and_expires_at_boundary() {
    let requested = request();
    let sent = Instant::now();
    let window = PermitWindow::from_reply(&requested, reply(&requested, 250), sent, 2).unwrap();
    assert_eq!(
        window.check_start(sent + Duration::from_millis(249), &readiness()),
        Ok("permit-1")
    );
    assert_eq!(
        window.check_start(sent + Duration::from_millis(250), &readiness()),
        Err(PermitError::Expired)
    );
}

#[test]
fn permit_fails_closed_on_rebind_stop_or_readiness_change() {
    let requested = request();
    let sent = Instant::now();
    let window = PermitWindow::from_reply(&requested, reply(&requested, 250), sent, 2).unwrap();
    for context in [
        StartContext {
            session_generation: 5,
            ..readiness()
        },
        StartContext {
            readiness_epoch: 3,
            ..readiness()
        },
        StartContext {
            desktop_ready: false,
            ..readiness()
        },
    ] {
        assert_eq!(
            window.check_start(sent, &context),
            Err(PermitError::ReadinessChanged)
        );
    }
    assert_eq!(
        window.check_start(
            sent,
            &StartContext {
                locally_stopped: true,
                ..readiness()
            }
        ),
        Err(PermitError::Stopped)
    );
}

#[test]
fn rejects_malformed_or_mismatched_permit_replies() {
    let requested = request();
    let sent = Instant::now();
    let cases = [
        (reply(&requested, 0), PermitError::InvalidBudget),
        (reply(&requested, 2_001), PermitError::InvalidBudget),
        (
            reply(
                &StartEffectRequest {
                    intent_revision: 2,
                    ..requested.clone()
                },
                250,
            ),
            PermitError::BindingMismatch,
        ),
        (
            EffectPermit {
                permit_id: "%unsafe".into(),
                ..reply(&requested, 250)
            },
            PermitError::InvalidId,
        ),
    ];
    for (returned, expected) in cases {
        assert_eq!(
            PermitWindow::from_reply(&requested, returned, sent, 2).unwrap_err(),
            expected
        );
    }
}
