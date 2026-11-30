export type Invitation = {
  owner_id: string;
  invitation_id: string;
  role: "owner_client";
  invitation_secret: string;
};

export type Claim = Invitation & { claim_secret: string };
export type Submission = {
  request_id: string;
  executor_id: string;
  kind: "open_notepad";
};
export type PendingSubmission = Submission & { announce?: true };
export const autoReadoutLimit = 20;

export type Approval = {
  stage: "approval";
  origin: string;
  claim: Claim;
  code?: string;
};

export type Session = {
  stage: "paired";
  origin: string;
  credential: string;
  pending?: PendingSubmission;
  autoReadout?: { pendingTaskIds: string[] };
};

export type SavedState = Approval | Session | null;

export const taskStates = [
  "waiting_for_device", "leased", "executing", "cancel_requested",
  "needs_input", "cancelled", "expired", "succeeded", "outcome_unknown",
] as const;
export type TaskState = (typeof taskStates)[number];
export type Task = {
  task_id: string;
  state: TaskState;
  accepted_unix_ms: number;
  expires_unix_ms: number;
  result?: string;
};

export function isId(value: unknown): value is string {
  return typeof value === "string" &&
    /^[a-f0-9]{8}-[a-f0-9]{4}-[a-f0-9]{4}-[a-f0-9]{4}-[a-f0-9]{12}$/i.test(value);
}

export function isSecret(value: unknown): value is string {
  return typeof value === "string" && /^[a-f0-9]{64}$/i.test(value);
}

export function isConfirmation(value: unknown): value is string {
  return typeof value === "string" && /^[a-f0-9]{12}$/i.test(value);
}

export function record(value: unknown): Record<string, unknown> | null {
  return typeof value === "object" && value !== null && !Array.isArray(value)
    ? value as Record<string, unknown>
    : null;
}

export function hostOrigin(address: string): string {
  // Use the same strict DNS or IPv4 origin syntax on native and web.
  const match = /^https:\/\/([a-z0-9.-]+)(?::(\d{1,5}))?\/?$/i.exec(address.trim());
  if (match) {
    const host = match[1].toLowerCase();
    const port = Number(match[2] ?? 443);
    const validHost = host.length <= 253 && host.split(".").every(label =>
      /^[a-z0-9](?:[a-z0-9-]{0,61}[a-z0-9])?$/.test(label));
    if (validHost && port > 0 && port <= 65535) {
      return `https://${host}${port === 443 ? "" : `:${port}`}`;
    }
  }
  throw new Error("Enter your Oliver host address, starting with https://.");
}

export function parseInvitation(input: string): Invitation {
  let invitation: unknown;
  try {
    invitation = JSON.parse(input);
  } catch {
    throw new Error("Paste the full invitation from your Oliver host.");
  }
  const value = record(invitation);
  if (!value || value.role !== "owner_client" || !isId(value.owner_id) ||
      !isId(value.invitation_id) || !isSecret(value.invitation_secret)) {
    throw new Error("Use an invitation issued for a phone or desktop client.");
  }
  return {
    owner_id: value.owner_id, invitation_id: value.invitation_id,
    role: value.role, invitation_secret: value.invitation_secret,
  };
}

export function isCredential(value: unknown, owner?: string): value is string {
  if (typeof value !== "string") return false;
  const pieces = value.split(".");
  const [ownerId, deviceId, secret] = pieces;
  return pieces.length === 3 && isId(ownerId) &&
    (!owner || owner.toLowerCase() === ownerId.toLowerCase()) && isId(deviceId) && isSecret(secret);
}
