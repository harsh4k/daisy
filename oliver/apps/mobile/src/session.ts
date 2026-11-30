import * as SecureStore from "expo-secure-store";
import { Platform } from "react-native";
import {
  type PendingSubmission, type SavedState, type Session, autoReadoutLimit, hostOrigin, isConfirmation, isCredential,
  isId, isSecret, parseInvitation, record,
} from "./model";

const key = "oliver.session.v1";
let webSession: SavedState = null;

export async function restoreSession(): Promise<SavedState> {
  if (Platform.OS === "web") return webSession;
  const saved = await SecureStore.getItemAsync(key);
  if (saved === null) return null;
  return decodeSession(saved);
}

export async function saveSession(session: SavedState) {
  if (Platform.OS === "web") {
    webSession = session;
  } else if (session === null) {
    await SecureStore.deleteItemAsync(key);
  } else {
    await SecureStore.setItemAsync(key, JSON.stringify(session), {
      keychainAccessible: SecureStore.WHEN_UNLOCKED_THIS_DEVICE_ONLY,
    });
  }
}

function decodeSession(saved: string): SavedState {
  const data = record(JSON.parse(saved));
  if (!data || typeof data.origin !== "string") throw new Error("Invalid saved session");
  const origin = hostOrigin(data.origin);
  if (data.stage === "paired" && isCredential(data.credential)) {
    const pending = data.pending === undefined ? undefined : readPending(data.pending);
    return { stage: "paired", origin, credential: data.credential, pending, autoReadout: readAutoReadout(data.autoReadout) };
  }
  if (data.stage === "approval") {
    const claim = record(data.claim);
    if (claim && isSecret(claim.claim_secret) &&
        (data.code === undefined || isConfirmation(data.code))) {
      return {
        stage: "approval", origin, code: data.code,
        claim: { ...parseInvitation(JSON.stringify(claim)), claim_secret: claim.claim_secret },
      };
    }
  }
  throw new Error("Invalid saved session");
}

function readPending(data: unknown): PendingSubmission {
  const pending = record(data);
  if (!pending || pending.kind !== "open_notepad" || !isId(pending.request_id) ||
      !isId(pending.executor_id)) throw new Error("Invalid saved request");
  return {
    kind: pending.kind, request_id: pending.request_id, executor_id: pending.executor_id,
    announce: pending.announce === true ? true : undefined,
  };
}

function readAutoReadout(value: unknown): Session["autoReadout"] {
  const ids = record(value)?.pendingTaskIds;
  if (!Array.isArray(ids) || ids.length > autoReadoutLimit || !ids.every(isId)) return undefined;
  return { pendingTaskIds: [...new Set(ids)] };
}
