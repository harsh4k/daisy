import {
  type Approval, type Session, type Submission, type Task,
  isConfirmation, isCredential, isId, record, taskStates,
} from "./model";
import type { VoiceClip } from "./voice/clip";

export class ApiError extends Error {
  constructor(readonly status: number) {
    super("Oliver did not complete the request.");
  }
}

export async function request(
  origin: string,
  path: string,
  options: { body?: object; clip?: VoiceClip; credential?: string; signal?: AbortSignal } = {},
): Promise<unknown> {
  const controller = new AbortController();
  const abort = () => controller.abort();
  options.signal?.addEventListener("abort", abort, { once: true });
  if (options.signal?.aborted) controller.abort();
  const timer = setTimeout(abort, options.clip ? 23000 : 8000);
  try {
    const response = await fetch(origin + path, {
      method: options.body || options.clip ? "POST" : "GET",
      headers: {
        Accept: "application/json",
        ...(options.clip ? { "Content-Type": options.clip.mediaType } :
          options.body ? { "Content-Type": "application/json" } : {}),
        ...(options.credential ? { Authorization: `Bearer ${options.credential}` } : {}),
      },
      body: options.clip?.bytes ?? (options.body ? JSON.stringify(options.body) : undefined),
      redirect: "error",
      signal: controller.signal,
    });
    if (!response.ok) throw new ApiError(response.status);
    return await response.json();
  } finally {
    clearTimeout(timer);
    options.signal?.removeEventListener("abort", abort);
  }
}

export async function transcribeVoice(session: Session, clip: VoiceClip, signal: AbortSignal, limit: number): Promise<string> {
  const reply = record(await request(session.origin, "/v1/voice/transcribe", {
    credential: session.credential, clip, signal,
  }));
  const text = typeof reply?.text === "string" ? reply.text.trim() : "";
  if (!text || text.length > limit) throw new ApiError(422);
  return text;
}

export async function claimInvite(approval: Approval): Promise<string> {
  const reply = record(await request(approval.origin, "/v1/pairing/claim", { body: approval.claim }));
  if (!isConfirmation(reply?.confirmation_code) ||
      reply?.invitation_id !== approval.claim.invitation_id) {
    throw new Error("Invalid pairing response");
  }
  return reply.confirmation_code.toUpperCase();
}

export async function checkApproval(approval: Approval): Promise<string | null> {
  const reply = record(await request(approval.origin, "/v1/pairing/complete", { body: approval.claim }));
  if (reply?.state === "awaiting_host_confirmation") return null;
  if (reply?.state === "paired" && isCredential(reply.credential, approval.claim.owner_id) &&
      reply.device_id === reply.credential.split(".")[1]) return reply.credential;
  throw new Error("Invalid pairing response");
}

export async function overview(session: Session, signal: AbortSignal) {
  const options = { credential: session.credential, signal };
  const [tasks, executors] = await Promise.all([
    request(session.origin, "/v1/tasks", options),
    request(session.origin, "/v1/executors", options),
  ]);
  if (!Array.isArray(tasks) || !Array.isArray(executors) || !executors.every(isId)) {
    throw new Error("Invalid task overview");
  }
  return { tasks: tasks.map(parseTask), executors: [...new Set(executors)] };
}

export async function submitTask(session: Session, { request_id, executor_id, kind }: Submission): Promise<Task> {
  return parseTask(await request(session.origin, "/v1/tasks", {
    credential: session.credential, body: { request_id, executor_id, kind },
  }));
}

export async function cancelTask(session: Session, task: Task): Promise<Task> {
  return parseTask(await request(session.origin, `/v1/tasks/${task.task_id}/cancel`, {
    credential: session.credential, body: {},
  }));
}

function parseTask(value: unknown): Task {
  const task = record(value);
  const state = taskStates.find(state => state === task?.state);
  if (!task || !isId(task.task_id) || !state || !isTimestamp(task.accepted_unix_ms) ||
      !isTimestamp(task.expires_unix_ms) || task.expires_unix_ms <= task.accepted_unix_ms) {
    throw new Error("Invalid task");
  }
  return {
    task_id: task.task_id, state,
    accepted_unix_ms: task.accepted_unix_ms, expires_unix_ms: task.expires_unix_ms,
    result: typeof task.result === "string" ? task.result : undefined,
  };
}

function isTimestamp(value: unknown): value is number {
  return typeof value === "number" && Number.isSafeInteger(value) && value > 0 &&
    value <= 8_640_000_000_000_000;
}
