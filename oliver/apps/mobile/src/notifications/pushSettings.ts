import { request } from "../api";
import { record, type Session } from "../model";

export type AlertSettings = { available: boolean; enabled: boolean };
type AlertChange = { token: string } | { enabled: "off" };

export async function getAlertSettings(session: Session, signal?: AbortSignal, body?: AlertChange) {
  const settings = record(await request(session.origin, "/v1/claude/alerts", {
    credential: session.credential, signal, body,
  }));
  if (typeof settings?.available !== "boolean" || typeof settings.enabled !== "boolean") {
    throw new Error("Invalid phone alert setting");
  }
  return { available: settings.available, enabled: settings.enabled };
}
