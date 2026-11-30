import type { RunAlert, PhonePush } from "./types";

export const phonePush: PhonePush | undefined = undefined;

export function watchRunAlerts(_onOpen: (alert: RunAlert) => void): () => void {
  return () => {};
}
