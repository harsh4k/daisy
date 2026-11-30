import { useCallback, useEffect, useRef, useState } from "react";
import { AppState } from "react-native";
import { ApiError } from "../api";
import type { Session } from "../model";
import { phonePush } from "./pushPlatform";
import { getAlertSettings, type AlertSettings } from "./pushSettings";

export function usePhoneAlerts({ origin, credential }: Session) {
  const [settings, setSettings] = useState<AlertSettings>();
  const [blocked, setBlocked] = useState(false);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState("");
  const current = useRef<AbortController | null>(null);

  const change = useCallback(async (action: "refresh" | "enable" | "disable" | "disconnect") => {
    if (!phonePush) return;
    if (current.current) {
      if (action !== "disconnect") return;
      throw new Error("Phone alert setting is still updating");
    }
    const controller = new AbortController();
    const { signal } = controller;
    current.current = controller;
    const session = { stage: "paired", origin, credential } as const;
    setBusy(true);
    setError("");
    try {
      if (action === "disable" || action === "disconnect") {
        const next = await getAlertSettings(session, signal, { enabled: "off" });
        if (!signal.aborted) {
          setSettings(next);
          setBlocked(false);
        }
      } else if (action === "enable") {
        const token = await phonePush.requestToken();
        if (signal.aborted) return;
        setBlocked(!token);
        if (token) {
          const next = await getAlertSettings(session, signal, { token });
          if (!signal.aborted) setSettings(next);
        }
      } else {
        const [next, permitted] = await Promise.all([
          getAlertSettings(session, signal), phonePush.enabledInSystem(),
        ]);
        if (!signal.aborted) {
          setSettings(next);
          setBlocked(previous => !permitted && (next.enabled || previous));
        }
      }
    } catch (failure) {
      if (signal.aborted) return;
      const unauthorized = failure instanceof ApiError && failure.status === 401;
      const missing = failure instanceof ApiError && failure.status === 404;
      if (action === "disconnect") {
        if (!unauthorized && !missing) throw failure;
      } else if (action === "refresh" && missing) {
        setSettings({ available: false, enabled: false });
        setBlocked(false);
      } else {
        setError(unauthorized ? "Pair this device again to manage phone alerts."
          : action === "refresh" ? "Couldn’t check the phone alert setting."
            : "Couldn’t confirm the change. Check the alert setting and try again.");
      }
    } finally {
      if (current.current === controller) {
        current.current = null;
        setBusy(false);
      }
    }
  }, [credential, origin]);

  useEffect(() => {
    if (!phonePush) return;
    void change("refresh");
    const app = AppState.addEventListener("change", state => {
      if (state === "active") void change("refresh");
    });
    return () => { app.remove(); current.current?.abort(); current.current = null; };
  }, [change]);

  return { supported: !!phonePush, settings, blocked, busy, error, change };
}
