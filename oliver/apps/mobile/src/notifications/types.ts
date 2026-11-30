import { isId, record } from "../model";

export type RunAlert = { runId: string };

export type PhonePush = {
  enabledInSystem: () => Promise<boolean>;
  requestToken: () => Promise<string | null>;
};

export function parseRunAlert(value: unknown): RunAlert | null {
  const data = record(value);
  return data?.kind === "claude_run" && isId(data.run_id) ? { runId: data.run_id } : null;
}
