use serde::{Deserialize, Serialize};
use sqlx::types::Uuid;

use super::{ClientSession, TaskStore, lock_owner};

const RUN_DEADLINE_MS: i64 = 70_000;
pub const MAX_CLAUDE_TURN: i32 = 4;

macro_rules! run_sql {
    ($start:literal, $end:literal) => {
        concat!(
            $start,
            " run_id, title, state, started_unix_ms, deadline_unix_ms,
                 output, provider_message_id, reason, assessment, request_fingerprint,
                 turn, (reply_context is not null) as can_reply ",
            $end
        )
    };
}

mod followup;
pub use followup::Followup;

#[derive(Deserialize, Serialize)]
pub struct ClaudeConversation {
    pub messages: Vec<ClaudeMessage>,
    pub required_text: Option<String>,
}

#[derive(Deserialize, Serialize)]
pub struct ClaudeMessage {
    role: ClaudeRole,
    content: String,
}

#[derive(Deserialize, Serialize)]
#[serde(rename_all = "snake_case")]
enum ClaudeRole {
    User,
    Assistant,
}

impl ClaudeConversation {
    pub fn new(prompt: String, required_text: Option<String>) -> Self {
        let mut conversation = Self {
            messages: Vec::new(),
            required_text,
        };
        conversation.reply(prompt);
        conversation
    }

    pub fn reply(&mut self, text: String) {
        self.messages.push(ClaudeMessage {
            role: ClaudeRole::User,
            content: text,
        });
    }

    pub fn question(&mut self, text: &str) {
        self.messages.push(ClaudeMessage {
            role: ClaudeRole::Assistant,
            content: serde_json::json!({
                "kind": "needs_input", "text": text,
            })
            .to_string(),
        });
    }
}

#[derive(Clone, Copy, Debug, PartialEq, Eq, Serialize, sqlx::Type)]
#[serde(rename_all = "snake_case")]
#[sqlx(type_name = "text", rename_all = "snake_case")]
pub enum ClaudeState {
    Running,
    Completed,
    NeedsInput,
    Incomplete,
    Failed,
    OutcomeUnknown,
}

#[derive(Debug, Serialize, sqlx::FromRow)]
pub struct ClaudeRun {
    pub run_id: Uuid,
    pub title: String,
    pub state: ClaudeState,
    pub started_unix_ms: i64,
    pub deadline_unix_ms: i64,
    pub output: Option<String>,
    pub provider_message_id: Option<String>,
    pub reason: Option<String>,
    pub assessment: Option<bool>,
    pub turn: i32,
    pub can_reply: bool,
    #[serde(skip)]
    pub request_fingerprint: Vec<u8>,
}

impl ClaudeRun {
    fn at(mut self, now: i64) -> Self {
        if self.state == ClaudeState::Running && self.deadline_unix_ms <= now {
            self.state = ClaudeState::OutcomeUnknown;
            self.reason = Some("host_interrupted".into());
        }
        self
    }
}

pub struct ClaudeResult {
    pub state: ClaudeState,
    pub output: Option<String>,
    pub provider_message_id: Option<String>,
    pub reason: Option<&'static str>,
    pub assessment: Option<bool>,
}

impl ClientSession<'_> {
    async fn claude_active(&mut self, now: i64) -> Result<bool, sqlx::Error> {
        sqlx::query_scalar(
            "select exists(select 1 from oliver.claude_runs where owner_id = $1
             and state = 'running' and deadline_unix_ms > $2)",
        )
        .bind(self.owner_id)
        .bind(now)
        .fetch_one(&mut *self.tx)
        .await
    }

    pub async fn recent_claude_runs(mut self) -> Result<Vec<ClaudeRun>, sqlx::Error> {
        let now = self.now_ms().await?;
        let runs = sqlx::query_as::<_, ClaudeRun>(run_sql!(
            "select",
            "from oliver.claude_runs where owner_id = $1
             order by started_unix_ms desc, run_id desc limit 20"
        ))
        .bind(self.owner_id)
        .fetch_all(&mut *self.tx)
        .await?;
        self.tx.commit().await?;
        Ok(runs.into_iter().map(|run| run.at(now)).collect())
    }

    pub async fn claude_run(mut self, run_id: Uuid) -> Result<Option<ClaudeRun>, sqlx::Error> {
        let now = self.now_ms().await?;
        let run = sqlx::query_as::<_, ClaudeRun>(run_sql!(
            "select",
            "from oliver.claude_runs where owner_id = $1 and run_id = $2"
        ))
        .bind(self.owner_id)
        .bind(run_id)
        .fetch_optional(&mut *self.tx)
        .await?;
        self.tx.commit().await?;
        Ok(run.map(|run| run.at(now)))
    }

    pub async fn claude_request(
        &mut self,
        request_id: Uuid,
    ) -> Result<Option<ClaudeRun>, sqlx::Error> {
        let now = self.now_ms().await?;
        Ok(sqlx::query_as::<_, ClaudeRun>(run_sql!(
            "select",
            "from oliver.claude_runs where owner_id = $1 and request_id = $2"
        ))
        .bind(self.owner_id)
        .bind(request_id)
        .fetch_optional(&mut *self.tx)
        .await?
        .map(|run| run.at(now)))
    }

    pub async fn start_claude(
        mut self,
        request_id: Uuid,
        fingerprint: &[u8],
        title: &str,
    ) -> Result<Option<(Uuid, ClaudeRun)>, sqlx::Error> {
        let now = self.now_ms().await?;
        reap_expired_claude(&mut self.tx, self.owner_id, now).await?;
        if self.claude_active(now).await? {
            return Ok(None);
        }
        let run = sqlx::query_as::<_, ClaudeRun>(run_sql!(
            "insert into oliver.claude_runs
             (owner_id, request_id, request_fingerprint, title, state, started_unix_ms, deadline_unix_ms)
             values ($1, $2, $3, $4, 'running', $5, $6) returning", ""
        ))
        .bind(self.owner_id).bind(request_id).bind(fingerprint).bind(title)
        .bind(now).bind(now + RUN_DEADLINE_MS).fetch_one(&mut *self.tx).await?;
        self.tx.commit().await?;
        Ok(Some((self.owner_id, run)))
    }
}

pub(super) async fn reap_expired_claude(
    tx: &mut sqlx::Transaction<'_, sqlx::Postgres>,
    owner_id: Uuid,
    now: i64,
) -> Result<(), sqlx::Error> {
    sqlx::query(
        "update oliver.claude_runs
         set state = 'outcome_unknown', reason = coalesce(reason, 'host_interrupted')
         where owner_id = $1 and state = 'running' and deadline_unix_ms <= $2",
    )
    .bind(owner_id)
    .bind(now)
    .execute(&mut **tx)
    .await?;
    Ok(())
}

impl TaskStore {
    pub async fn finish_claude(
        &self,
        owner_id: Uuid,
        run_id: Uuid,
        turn: i32,
        result: &ClaudeResult,
        reply_context: Option<&str>,
    ) -> Result<(), sqlx::Error> {
        let mut tx = self.owner_transaction(owner_id, false).await?;
        lock_owner(&mut tx, owner_id).await?;
        let now: i64 = sqlx::query_scalar(
            "select floor(extract(epoch from clock_timestamp()) * 1000)::bigint",
        )
        .fetch_one(&mut *tx)
        .await?;
        reap_expired_claude(&mut tx, owner_id, now).await?;
        let updated = sqlx::query(
            "update oliver.claude_runs set state = $3, output = $4, provider_message_id = $5,
             reason = $6, assessment = $7, reply_context = $8
             where owner_id = $1 and run_id = $2 and state = 'running' and turn = $9
             and deadline_unix_ms > $10",
        )
        .bind(owner_id)
        .bind(run_id)
        .bind(result.state)
        .bind(&result.output)
        .bind(&result.provider_message_id)
        .bind(result.reason)
        .bind(result.assessment)
        .bind(reply_context)
        .bind(turn)
        .bind(now)
        .execute(&mut *tx)
        .await?;
        if updated.rows_affected() == 1
            && matches!(
                result.state,
                ClaudeState::Completed | ClaudeState::NeedsInput
            )
        {
            sqlx::query(
                "insert into oliver.claude_push_outbox (owner_id, device_id, run_id, turn, kind)
                 select owner_id, device_id, $2, $3, $4
                 from oliver.claude_push_devices where owner_id = $1",
            )
            .bind(owner_id)
            .bind(run_id)
            .bind(turn)
            .bind(result.state)
            .execute(&mut *tx)
            .await?;
        }
        tx.commit().await
    }
}
