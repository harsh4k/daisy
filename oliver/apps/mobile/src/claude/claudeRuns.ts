import { request } from "../api";
import { isId, record, type Session } from "../model";

const states = ["running", "completed", "needs_input", "incomplete", "failed", "outcome_unknown"] as const;
export type ClaudeState = (typeof states)[number];
export type ClaudeRun = {
  run_id: string;
  title: string;
  state: ClaudeState;
  output?: string;
  reason?: string;
  assessment?: boolean;
  turn: number;
  can_reply: boolean;
};
export type ClaudeDraft = { request_id: string; title: string; prompt: string; required_text?: string };
export type ClaudeReply = { request_id: string; turn: number; answer: string };
const path = "/v1/claude/runs";

export async function listClaudeRuns(session: Session, signal?: AbortSignal) {
  const reply = record(await request(session.origin, path, { credential: session.credential, signal }));
  if (typeof reply?.enabled !== "boolean" || !Array.isArray(reply.runs) || reply.runs.length > 20) {
    throw new Error("Invalid Claude run history");
  }
  return { enabled: reply.enabled, runs: reply.runs.map(parseRun) };
}

export async function submitClaudeRun(session: Session, draft: ClaudeDraft) {
  return parseRun(await request(session.origin, path, { credential: session.credential, body: draft }));
}

export async function getClaudeRun(session: Session, runId: string, signal: AbortSignal) {
  const run = parseRun(await request(session.origin, `${path}/${runId}`, { credential: session.credential, signal }));
  if (run.run_id !== runId) throw new Error("Invalid Claude run");
  return run;
}

export async function replyToClaudeRun(session: Session, runId: string, draft: ClaudeReply) {
  return parseRun(await request(session.origin, `${path}/${runId}/reply`, { credential: session.credential, body: draft }));
}

function parseRun(value: unknown): ClaudeRun {
  const run = record(value);
  const state = states.find(state => state === run?.state);
  if (!run || !state || !isId(run.run_id) || typeof run.title !== "string" || !run.title ||
      (run.output != null && (typeof run.output !== "string" || Array.from(run.output).length > 6000))) {
    throw new Error("Invalid Claude run");
  }
  return {
    run_id: run.run_id, title: run.title, state,
    output: typeof run.output === "string" ? run.output : undefined,
    reason: typeof run.reason === "string" ? run.reason : undefined,
    assessment: typeof run.assessment === "boolean" ? run.assessment : undefined,
    turn: typeof run.turn === "number" && Number.isInteger(run.turn) && run.turn >= 1 && run.turn <= 4 ? run.turn : 1,
    can_reply: run.can_reply === true && state === "needs_input" && !!run.output,
  };
}

export const claudeStateLabel: Record<ClaudeState, string> = {
  running: "Running", completed: "Answer received", needs_input: "Needs input",
  incomplete: "Incomplete", failed: "Failed", outcome_unknown: "Outcome unknown",
};

export function claudeStatus(run: ClaudeRun): string {
  switch (run.state) {
    case "running": return "Oliver is waiting for Claude’s reply.";
    case "completed": return "Claude returned an answer.";
    case "needs_input": return run.output
      ? run.can_reply ? "Claude asked for clarification. Reply to continue this run."
        : "Claude asked for clarification. Start a new run with the missing details."
      : "Claude paused before finishing. Review the prompt before starting a new run.";
    case "incomplete": return run.reason === "generation_limit"
      ? "Claude reached a generation limit before finishing."
      : "Claude’s reply could not be read as a complete answer.";
    case "failed": return run.reason === "provider_rate_limited" ? "Claude is rate limited. Try again later."
      : run.reason === "provider_refused" ? "Claude declined this request."
        : "Claude rejected the request. Check the host’s provider configuration.";
    case "outcome_unknown": return "Oliver couldn’t confirm what Claude did. Check this run before sending again.";
  }
}

export function assessmentText(run: ClaudeRun): string | undefined {
  if (run.assessment === undefined) return undefined;
  return run.assessment ? "Required phrase found." : "Required phrase missing.";
}

export function claudeReadout(run: ClaudeRun, stale: boolean) {
  const prefix = stale ? "Last known status. " : "";
  const excerpt = run.output?.trim().replace(/\s+/g, " ") ?? "";
  const short = excerpt.length <= 100 ? excerpt : excerpt.slice(0, 100).replace(/\s+[^\s]*$/, "") + "…";
  return [prefix + claudeStateLabel[run.state] + ".", assessmentText(run), short].filter(Boolean).join(" ");
}
