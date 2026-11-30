import { useCallback, useEffect, useRef, useState } from "react";
import { AppState } from "react-native";
import { ApiError, overview } from "./api";
import type { Session, Task } from "./model";

export function useOverview({ origin, credential }: Session) {
  const [tasks, setTasks] = useState<Task[]>([]);
  const [executors, setExecutors] = useState<string[]>([]);
  const [status, setStatus] = useState<"loading" | "online" | "offline" | "revoked">("loading");
  const [fresh, setFresh] = useState(false);
  const active = useRef<AbortController | null>(null);

  const refresh = useCallback(async () => {
    if (active.current) return;
    const controller = new AbortController();
    active.current = controller;
    try {
      const next = await overview({ stage: "paired", origin, credential }, controller.signal);
      if (!controller.signal.aborted) {
        setTasks(next.tasks);
        setExecutors(next.executors);
        setStatus("online");
        setFresh(isForeground());
      }
    } catch (error) {
      if (!controller.signal.aborted) {
        const revoked = error instanceof ApiError && error.status === 401;
        if (revoked) {
          setTasks([]);
          setExecutors([]);
        }
        setStatus(revoked ? "revoked" : "offline");
        setFresh(false);
      }
    } finally {
      if (active.current === controller) active.current = null;
    }
  }, [origin, credential]);

  useEffect(() => {
    let foreground = isForeground();
    void refresh();
    const pulse = setInterval(() => { if (foreground) void refresh(); }, 5_000);
    const listener = AppState.addEventListener("change", state => {
      foreground = state === "active";
      if (foreground) void refresh();
      else {
        setFresh(false);
        active.current?.abort();
        active.current = null;
      }
    });
    return () => {
      clearInterval(pulse);
      active.current?.abort();
      active.current = null;
      listener.remove();
    };
  }, [refresh]);

  function show(task: Task) {
    // A read started before this mutation can hold an older snapshot.
    active.current?.abort();
    active.current = null;
    setTasks(previous => {
      const history = previous.filter(row => row.task_id !== task.task_id);
      return [task, ...history].sort((a, b) => b.accepted_unix_ms - a.accepted_unix_ms).slice(0, 20);
    });
  }

  return { tasks, executors, status, fresh, refresh, show };
}

function isForeground() {
  return !AppState.currentState || AppState.currentState === "active";
}
