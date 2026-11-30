import { useCallback, useEffect, useRef, useState } from "react";
import { AppState } from "react-native";
import { ApiError } from "../api";
import type { Session } from "../model";
import { getClaudeRun, listClaudeRuns, type ClaudeRun } from "./claudeRuns";

export function useClaudeRuns({ origin, credential }: Session, active: boolean, requestedId?: string) {
  const [runs, setRuns] = useState<ClaudeRun[]>([]);
  const [enabled, setEnabled] = useState(false);
  const [status, setStatus] = useState<"loading" | "online" | "offline" | "revoked">("loading");
  const [alertStatus, setAlertStatus] = useState<"missing" | "unavailable" | null>(null);
  const inflight = useRef<AbortController | null>(null);

  const refresh = useCallback(async () => {
    if (!active || inflight.current || (AppState.currentState && AppState.currentState !== "active")) return;
    const signal = new AbortController();
    inflight.current = signal;
    try {
      const session = { stage: "paired", origin, credential } as const;
      const snapshot = await listClaudeRuns(session, signal.signal);
      let alertStatus: "missing" | "unavailable" | null = null;
      let recent = snapshot.runs;
      if (requestedId) {
        try {
          const run = recent.find(run => run.run_id === requestedId) ?? await getClaudeRun(session, requestedId, signal.signal);
          recent = [run, ...recent.filter(item => item.run_id !== requestedId)];
        } catch (error) {
          if (error instanceof ApiError && error.status === 401) throw error;
          alertStatus = error instanceof ApiError && error.status === 404 ? "missing" : "unavailable";
        }
      }
      if (signal.signal.aborted) return;
      setRuns(recent);
      setAlertStatus(alertStatus);
      setEnabled(snapshot.enabled);
      setStatus("online");
    } catch (error) {
      if (signal.signal.aborted) return;
      if (error instanceof ApiError && error.status === 401) {
        setRuns([]);
        setEnabled(false);
        setStatus("revoked");
      } else setStatus("offline");
    } finally {
      if (inflight.current === signal) inflight.current = null;
    }
  }, [active, credential, origin, requestedId]);

  useEffect(() => {
    if (!active) return;
    function stop() {
      inflight.current?.abort();
      inflight.current = null;
    }
    void refresh();
    const timer = setInterval(() => void refresh(), 4000);
    const events = AppState.addEventListener("change", state => state === "active" ? void refresh() : stop());
    return () => { clearInterval(timer); events.remove(); stop(); };
  }, [active, refresh]);

  function show(run: ClaudeRun) {
    inflight.current?.abort();
    inflight.current = null;
    setRuns(previous => [run, ...previous.filter(item => item.run_id !== run.run_id)].slice(0, 20));
  }
  return { runs, enabled, status, alertStatus, refresh, show };
}
