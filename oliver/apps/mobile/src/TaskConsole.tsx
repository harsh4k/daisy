import { randomUUID } from "expo-crypto";
import { useCallback, useEffect, useRef, useState } from "react";
import { AppState, StyleSheet, Text, View } from "react-native";
import { ApiError, cancelTask, submitTask } from "./api";
import { autoReadoutLimit, type PendingSubmission, type SavedState, type Session, type Task } from "./model";
import { color, space, type } from "./theme";
import { TaskList } from "./TaskList";
import { isFinishedTask, taskDetail } from "./taskStatus";
import { Action, Badge, Field, Notice, common } from "./ui";
import { useOverview } from "./useOverview";
import { VoiceInput } from "./voice/VoiceInput";
import { useTaskReadout } from "./voice/useTaskReadout";
import { useVoiceInput } from "./voice/useVoiceInput";

export function TaskConsole({ session, persist: save, wide, beforeDisconnect }: {
  session: Session; persist: (state: SavedState) => Promise<void>; wide: boolean;
  beforeDisconnect?: () => Promise<void>;
}) {
  const { tasks, executors, status, fresh, refresh, show } = useOverview(session);
  const [executor, choose] = useState("");
  const [command, setCommand] = useState("");
  const [voiceDraft, setVoiceDraft] = useState(false);
  const [busy, setBusy] = useState(false);
  const [confirmDisconnect, setDisconnect] = useState(false);
  const [alertDisconnectError, setAlertDisconnectError] = useState(false);
  const [error, setError] = useState("");
  const locked = useRef(false);
  const mounted = useRef(true);
  useEffect(() => {
    mounted.current = true;
    return () => { mounted.current = false; };
  }, []);
  const persist = useCallback(async (state: SavedState) => {
    if (!mounted.current) throw new Error("Task console closed.");
    await save(state);
  }, [save]);
  const autoReadoutPaused = useRef(false);
  const readout = useTaskReadout(status === "revoked");
  const { read, taskId: readingTaskId, hasPlayback } = readout;
  const voice = useVoiceInput(session, text => {
    setCommand(text);
    setVoiceDraft(true);
  }, () => !locked.current && !hasPlayback());
  const { hasCapture } = voice;
  const voiceActive = voice.phase !== "idle";
  const selected = executors.includes(executor) ? executor : executors.length === 1 ? executors[0] : "";
  const reachable = status === "online";

  const run = useCallback(async (work: () => Promise<void>, failure: (error: unknown) => string) => {
    if (locked.current) return;
    locked.current = true;
    setBusy(true);
    setError("");
    try { await work(); }
    catch (error) { setError(failure(error)); }
    finally { locked.current = false; setBusy(false); }
  }, []);

  useEffect(() => {
    const pendingTaskIds = session.autoReadout?.pendingTaskIds;
    if (!fresh || busy || voiceActive || readingTaskId || autoReadoutPaused.current ||
        !pendingTaskIds?.length || hasCapture() || hasPlayback() ||
        (AppState.currentState && AppState.currentState !== "active")) return;
    const result = tasks.find(task => pendingTaskIds.includes(task.task_id) && isFinishedTask(task.state));
    if (!result) return;

    void run(async () => {
      // Consume the readout before playback so polling or restarting cannot replay it.
      await persist({ ...session, autoReadout: { pendingTaskIds: pendingTaskIds.filter(id => id !== result.task_id) } });
      void read(result.task_id, taskDetail(result), true);
    }, () => {
      autoReadoutPaused.current = true;
      return "Couldn’t save automatic readout progress. Use Read aloud on the task.";
    });
  }, [busy, fresh, hasCapture, hasPlayback, persist, read, readingTaskId, run, session, tasks, voiceActive]);

  function changeAutoReadout(enabled: boolean) {
    if (locked.current) return;
    if (!enabled) {
      autoReadoutPaused.current = true;
      readout.stopAutomatic();
    }
    void run(async () => {
      const pending = !enabled && session.pending ? { ...session.pending, announce: undefined } : session.pending;
      await persist({ ...session, pending, autoReadout: enabled ? { pendingTaskIds: [] } : undefined });
      autoReadoutPaused.current = false;
    }, () => "Couldn’t save the automatic readout setting.");
  }

  function editCommand(text: string) {
    setCommand(text);
    if (!text.trim()) setVoiceDraft(false);
  }

  function send() {
    if (voice.hasCapture()) return;
    const pending = session.pending;
    if (!pending && !selected) return;
    if (!pending && !/^(?:please )?open notepad(?: on my laptop)?[.!]?$/i.test(command.trim().replace(/\s+/g, " "))) {
      setError('The available command is “Open Notepad.”');
      return;
    }
    void run(async () => {
      const submission: PendingSubmission = pending ?? {
        request_id: randomUUID(), executor_id: selected, kind: "open_notepad",
        announce: session.autoReadout && voiceDraft ? true : undefined,
      };
      if (!pending) await persist({ ...session, pending: submission });
      let task: Task;
      try {
        task = await submitTask(session, submission);
      } catch (error) {
        if (error instanceof ApiError && [400, 401, 404, 409, 413, 422, 429].includes(error.status)) {
          // A retry can be rejected after the original response went missing.
          if (!pending) await persist({ ...session, pending: undefined });
        }
        throw error;
      }
      show(task);
      const auto = session.autoReadout;
      const autoReadout = auto && submission.announce ? {
        pendingTaskIds: [...new Set([...auto.pendingTaskIds, task.task_id])].slice(-autoReadoutLimit),
      } : auto;
      await persist({ ...session, pending: undefined, autoReadout });
      setCommand("");
      setVoiceDraft(false);
      voice.clearFeedback();
      void refresh();
    }, error => error instanceof ApiError && error.status === 401
      ? "This device is no longer authorized. Reconnect to your Oliver host."
      : error instanceof ApiError && error.status < 500 && !pending
        ? "Oliver rejected the request. Refresh and check your Windows executor."
        : "Couldn’t confirm submission. Retry the same request to check whether Oliver accepted it.");
  }

  function cancel(task: Task) {
    void run(async () => {
      try { show(await cancelTask(session, task)); }
      finally { void refresh(); }
    }, () => "Couldn’t confirm cancellation. Refresh to see the latest task state.");
  }

  return (
    <View style={styles.layout}>
      <View style={styles.top}>
        <View style={styles.intro}>
          <Text style={[type.meta, styles.eyebrow]}>WINDOWS CONTROL</Text>
          <Text accessibilityRole="header" style={wide ? type.display : type.title}>Task console</Text>
          <Text style={[type.body, common.bodyMuted]}>Send a command and follow its result.</Text>
        </View>
        <Badge label={status === "online" ? "Host connected" : status === "loading" ? "Connecting" :
          status === "revoked" ? "Access revoked" : "Host unreachable"}
          tone={status === "online" ? "success" : status === "loading" ? "pending" : "error"} />
      </View>
      {status === "offline" && <Notice danger>Oliver can’t reach the host. Task status may be out of date.</Notice>}
      {status === "revoked" && <Notice danger>Pair this device again to regain access.</Notice>}
      <View style={[styles.columns, wide && styles.wide]}>
        <View style={[common.panel, styles.panel, wide && styles.commandColumn]}>
          <Text accessibilityRole="header" style={type.section}>New command</Text>
          {status === "loading" && <Text style={type.note}>Checking paired Windows devices…</Text>}
          {reachable && executors.length === 0 &&
            <Notice>Pair a Windows worker on your Oliver host before sending a task.</Notice>}
          {executors.length === 1 && <Text style={type.note}>Target · Windows laptop</Text>}
          {executors.length > 1 && <View style={styles.targets}>
            <Text style={type.note}>Choose a Windows executor</Text>
            {executors.map(id => <Action key={id} secondary disabled={busy || !!session.pending}
              label={`Windows · ${id.slice(0, 8)}${selected === id ? " · selected" : ""}`} onPress={() => choose(id)} />)}
          </View>}
          {session.pending ? <Notice>Submission unconfirmed. Retry to check whether the host accepted it.</Notice> : (
            <>
              <Field label="Command" placeholder="Open Notepad" value={command} onChangeText={editCommand}
                editable={!busy && !voiceActive} maxLength={100} onSubmitEditing={reachable ? send : undefined} />
              <VoiceInput voice={voice} disabled={busy || readout.taskId !== null} reachable={reachable} />
              <View style={styles.preset}>
                <Action label="Use Open Notepad" onPress={() => {
                  setCommand("Open Notepad");
                  setVoiceDraft(false);
                }} secondary disabled={busy || voiceActive} />
              </View>
            </>
          )}
          <Action label={session.pending ? "Retry submission" : "Send task"} onPress={send} busy={busy}
            disabled={!reachable || voiceActive || (!session.pending && !selected)} />
          {error ? <Notice danger>{error}</Notice> : null}
        </View>
        <TaskList tasks={tasks} loading={status === "loading"} busy={busy || !reachable} onCancel={cancel}
          readout={readout} readoutDisabled={busy || voiceActive || status === "revoked"} stale={status === "offline"}
          autoReadout={!!session.autoReadout} autoReadoutDisabled={busy || status === "revoked"}
          onChangeAutoReadout={changeAutoReadout}
          onRead={(id, text) => { if (!locked.current && !hasCapture()) void read(id, text); }} />
      </View>
      <View style={styles.footer}>
        <Action label="Refresh tasks" secondary disabled={busy} onPress={() => void refresh()} />
        <Action label="Disconnect app" secondary disabled={busy} onPress={() => setDisconnect(value => !value)} />
      </View>
      {confirmDisconnect && <View style={[common.panel, styles.panel]}>
        <Text style={type.body}>Disconnecting removes this app’s saved access. Tasks already accepted by the host stay there.</Text>
        {alertDisconnectError && <Notice danger>Oliver couldn’t confirm that phone alerts are off. You can turn them off in your phone settings or revoke this device from the host.</Notice>}
        <Action label="Confirm disconnect" secondary busy={busy}
          onPress={() => void run(async () => {
            try { await beforeDisconnect?.(); }
            catch { setAlertDisconnectError(true); return; }
            await persist(null);
          }, () => "Couldn’t remove the saved connection.")} />
        {alertDisconnectError && <Action label="Remove saved access only" secondary disabled={busy}
          onPress={() => void run(() => persist(null), () => "Couldn’t remove the saved connection.")} />}
      </View>}
    </View>
  );
}

const styles = StyleSheet.create({
  layout: { gap: space.lg },
  top: { flexDirection: "row", justifyContent: "space-between", flexWrap: "wrap", alignItems: "flex-start", gap: space.md },
  intro: { gap: space.xs, flexShrink: 1 },
  eyebrow: { color: color.accent, letterSpacing: 2 },
  columns: { gap: space.md },
  wide: { flexDirection: "row", alignItems: "flex-start" },
  panel: { padding: space.lg, gap: space.md, minWidth: 0 },
  commandColumn: { width: 360, flexShrink: 0 },
  targets: { gap: space.xs },
  preset: { alignSelf: "flex-start" },
  footer: { flexDirection: "row", flexWrap: "wrap", gap: space.xs },
});
