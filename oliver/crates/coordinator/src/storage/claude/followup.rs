use sqlx::types::Uuid;

use super::{ClaudeConversation, ClaudeRun, MAX_CLAUDE_TURN, RUN_DEADLINE_MS, reap_expired_claude};
use crate::storage::ClientSession;

pub enum Followup {
    Started(Uuid, ClaudeRun, ClaudeConversation),
    Replayed(ClaudeRun),
    Conflict,
    Unavailable,
    Busy,
    Missing,
}

impl ClientSession<'_> {
    pub async fn claude_followup(
        &mut self,
        run_id: Uuid,
        request_id: Uuid,
        fingerprint: &[u8],
    ) -> Result<Option<Followup>, sqlx::Error> {
        let existing: Option<(Uuid, Vec<u8>)> = sqlx::query_as(
            "select run_id, request_fingerprint from oliver.claude_followups
             where owner_id = $1 and request_id = $2",
        )
        .bind(self.owner_id)
        .bind(request_id)
        .fetch_optional(&mut *self.tx)
        .await?;
        let Some((existing_run, existing_fingerprint)) = existing else {
            return Ok(None);
        };
        if existing_run != run_id || existing_fingerprint != fingerprint {
            return Ok(Some(Followup::Conflict));
        }
        let now = self.now_ms().await?;
        let run = sqlx::query_as::<_, ClaudeRun>(run_sql!(
            "select",
            "from oliver.claude_runs where owner_id = $1 and run_id = $2"
        ))
        .bind(self.owner_id)
        .bind(run_id)
        .fetch_one(&mut *self.tx)
        .await?;
        Ok(Some(Followup::Replayed(run.at(now))))
    }

    pub async fn start_claude_followup(
        mut self,
        run_id: Uuid,
        request_id: Uuid,
        expected_turn: i32,
        fingerprint: &[u8],
        answer: String,
    ) -> Result<Followup, sqlx::Error> {
        let existing: Option<(i32, String, Option<String>)> = sqlx::query_as(
            "select turn, state, reply_context from oliver.claude_runs where owner_id = $1 and run_id = $2"
        ).bind(self.owner_id).bind(run_id).fetch_optional(&mut *self.tx).await?;
        let Some((turn, state, context)) = existing else {
            return Ok(Followup::Missing);
        };
        if turn != expected_turn {
            return Ok(Followup::Conflict);
        }
        let Some(context) = context.filter(|_| state == "needs_input" && turn < MAX_CLAUDE_TURN)
        else {
            return Ok(Followup::Unavailable);
        };
        let mut conversation: ClaudeConversation =
            serde_json::from_str(&context).map_err(|error| sqlx::Error::Decode(Box::new(error)))?;
        conversation.reply(answer);
        let now = self.now_ms().await?;
        reap_expired_claude(&mut self.tx, self.owner_id, now).await?;
        if self.claude_active(now).await? {
            return Ok(Followup::Busy);
        }
        let run = sqlx::query_as::<_, ClaudeRun>(run_sql!(
            "update oliver.claude_runs set state = 'running', deadline_unix_ms = $3, turn = turn + 1,
                output = null, provider_message_id = null, reason = null, assessment = null, reply_context = null
             where owner_id = $1 and run_id = $2 returning", ""
        )).bind(self.owner_id).bind(run_id).bind(now + RUN_DEADLINE_MS).fetch_one(&mut *self.tx).await?;
        sqlx::query(
            "insert into oliver.claude_followups (owner_id, run_id, request_id, request_fingerprint)
             values ($1, $2, $3, $4)"
        ).bind(self.owner_id).bind(run_id).bind(request_id).bind(fingerprint).execute(&mut *self.tx).await?;
        self.tx.commit().await?;
        Ok(Followup::Started(self.owner_id, run, conversation))
    }
}
