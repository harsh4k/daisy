use std::time::{Duration, Instant};

use crate::v1::{EffectPermit, StartEffectRequest};

const MAX_START_BUDGET_MS: u32 = 2_000;

#[derive(Debug, PartialEq, Eq)]
pub enum PermitError {
    InvalidId,
    InvalidRevision,
    BindingMismatch,
    InvalidBudget,
    Expired,
    ReadinessChanged,
    Stopped,
}

pub struct StartContext {
    pub session_generation: u64,
    pub readiness_epoch: u64,
    pub desktop_ready: bool,
    pub locally_stopped: bool,
}

/// Timing and session checks only. The executor must also consume the permit in its journal.
#[derive(Debug)]
pub struct PermitWindow {
    permit_id: String,
    session_generation: u64,
    readiness_epoch: u64,
    first_sent_at: Instant,
    budget: Duration,
}

impl PermitWindow {
    pub fn from_reply(
        request: &StartEffectRequest,
        permit: EffectPermit,
        first_sent_at: Instant,
        readiness_epoch: u64,
    ) -> Result<Self, PermitError> {
        if !valid_id(&request.attempt_id) || !valid_id(&permit.permit_id) {
            return Err(PermitError::InvalidId);
        }
        if request.session_generation == 0 || request.intent_revision == 0 {
            return Err(PermitError::InvalidRevision);
        }
        if permit.binding.as_ref() != Some(request) {
            return Err(PermitError::BindingMismatch);
        }
        if !(1..=MAX_START_BUDGET_MS).contains(&permit.start_budget_ms) {
            return Err(PermitError::InvalidBudget);
        }
        Ok(Self {
            permit_id: permit.permit_id,
            session_generation: request.session_generation,
            readiness_epoch,
            first_sent_at,
            budget: Duration::from_millis(u64::from(permit.start_budget_ms)),
        })
    }

    pub fn check_start(&self, now: Instant, context: &StartContext) -> Result<&str, PermitError> {
        if context.locally_stopped {
            return Err(PermitError::Stopped);
        }
        if !context.desktop_ready
            || context.session_generation != self.session_generation
            || context.readiness_epoch != self.readiness_epoch
        {
            return Err(PermitError::ReadinessChanged);
        }
        if !now
            .checked_duration_since(self.first_sent_at)
            .is_some_and(|elapsed| elapsed < self.budget)
        {
            return Err(PermitError::Expired);
        }
        Ok(&self.permit_id)
    }
}

fn valid_id(id: &str) -> bool {
    (1..=64).contains(&id.len())
        && id
            .bytes()
            .all(|byte| byte.is_ascii_alphanumeric() || matches!(byte, b'-' | b'_'))
}
