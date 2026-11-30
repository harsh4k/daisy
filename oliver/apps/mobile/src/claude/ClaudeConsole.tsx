import { randomUUID } from "expo-crypto";
import { useEffect, useRef, useState } from "react";
import { StyleSheet, Text, View } from "react-native";
import { ApiError } from "../api";
import type { Session } from "../model";
import { PhoneAlerts } from "../notifications/PhoneAlerts";
import type { RunAlert } from "../notifications/types";
import type { usePhoneAlerts } from "../notifications/usePhoneAlerts";
import { color, radius, space, type } from "../theme";
import { Action, Badge, Field, Notice, common } from "../ui";
import { useTaskReadout } from "../voice/useTaskReadout";
import { VoiceInput } from "../voice/VoiceInput";
import { useVoiceInput } from "../voice/useVoiceInput";
import { assessmentText, claudeReadout, claudeStateLabel, claudeStatus, replyToClaudeRun, submitClaudeRun,
  type ClaudeDraft, type ClaudeReply } from "./claudeRuns";
import { useClaudeRuns } from "./useClaudeRuns";

type ReplyTarget = { kind: "reply"; runId: string; turn: number };
type VoiceTarget = { kind: "prompt" } | ReplyTarget;
type Submission = { kind: "new"; draft: ClaudeDraft } | { kind: "reply"; runId: string; draft: ClaudeReply };

export function ClaudeConsole({ session, active, wide, alerts, runAlert }: {
  session: Session; active: boolean; wide: boolean; alerts: ReturnType<typeof usePhoneAlerts>; runAlert?: RunAlert;
}) {
  const [currentAlert, setCurrentAlert] = useState(runAlert);
  const [alertsOpen, setAlertsOpen] = useState(false);
  const { runs, enabled, status, alertStatus, refresh, show } = useClaudeRuns(session, active, currentAlert?.runId);
  const [title, setTitle] = useState("");
  const [prompt, setPrompt] = useState("");
  const [criterion, setCriterion] = useState("");
  const [selectedId, setSelected] = useState(runAlert?.runId);
  const [pending, setPending] = useState<Submission>();
  const [replyDraft, setReplyDraft] = useState<(ReplyTarget & { text: string })>();
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState("");
  const locked = useRef(false);
  const readout = useTaskReadout(!active || status === "revoked");
  const selected = runs.find(run => run.run_id === selectedId) ?? (currentAlert ? undefined : runs[0]);
  const assessment = selected && assessmentText(selected);
  const target: ReplyTarget | undefined = selected?.can_reply
    ? { kind: "reply", runId: selected.run_id, turn: selected.turn } : undefined;
  const answer = target && replyDraft?.runId === target.runId && replyDraft.turn === target.turn
    ? replyDraft.text : "";
  const recordingTarget = useRef<VoiceTarget>({ kind: "prompt" });
  const voice = useVoiceInput(session, text => {
    const destination = recordingTarget.current;
    if (destination.kind === "prompt") setPrompt(text);
    else setReplyDraft({ ...destination, text });
  }, () => active && !locked.current && !readout.hasPlayback(), 400);
  const voiceActive = voice.phase !== "idle";

  useEffect(() => {
    if (runAlert) {
      setCurrentAlert(runAlert);
      setSelected(runAlert.runId);
    }
  }, [runAlert]);

  useEffect(() => {
    const destination = recordingTarget.current;
    if (!active || (destination.kind === "reply" && (destination.runId !== target?.runId || destination.turn !== target.turn))) {
      recordingTarget.current = { kind: "prompt" };
      voice.discard();
    }
  }, [active, target?.runId, target?.turn, voice.discard]);

  async function send(mode: "new" | "reply") {
    if (locked.current || voice.hasCapture() || !active || status !== "online") return;
    let submission = pending;
    if (!submission) {
      if (!enabled) return;
      if (mode === "reply") {
        if (!target || !answer.trim()) return;
        submission = { kind: "reply", runId: target.runId,
          draft: { request_id: randomUUID(), turn: target.turn, answer: answer.trim() } };
      } else {
        if (!prompt.trim() || !title.trim()) return;
        submission = { kind: "new", draft: { request_id: randomUUID(), title: title.trim(), prompt: prompt.trim(),
          required_text: criterion.trim() || undefined } };
      }
    }
    locked.current = true;
    setBusy(true);
    setError("");
    try {
      const run = submission.kind === "reply" ? await replyToClaudeRun(session, submission.runId, submission.draft)
        : await submitClaudeRun(session, submission.draft);
      show(run);
      setSelected(run.run_id);
      setPending(undefined);
      if (submission.kind === "reply") {
        setReplyDraft(undefined);
        recordingTarget.current = { kind: "prompt" };
      } else {
        setTitle("");
        setPrompt("");
        setCriterion("");
      }
      voice.clearFeedback();
      void refresh();
    } catch (failure) {
      if (failure instanceof ApiError && [400, 401, 404, 409, 413, 422, 429].includes(failure.status)) {
        if (!pending || (submission.kind === "reply" && [404, 409].includes(failure.status))) setPending(undefined);
        setError(failure.status === 429 ? "A Claude run is already in progress. Try again when it finishes."
          : failure.status === 401 ? "Pair this device again to send Claude work."
            : submission.kind === "reply" && [404, 409].includes(failure.status) ? "This run is no longer waiting for that reply. Check the latest status."
            : "The host rejected this request. Check the title and prompt.");
        if (submission.kind === "reply") void refresh();
      } else {
        setPending(submission);
        setError("Submission unconfirmed. Retry this request or check the run history.");
      }
    } finally {
      locked.current = false;
      setBusy(false);
    }
  }

  function voiceControl(destination: VoiceTarget) {
    const current = recordingTarget.current;
    const matches = current.kind === "prompt" ? destination.kind === "prompt" :
      destination.kind === "reply" && current.runId === destination.runId && current.turn === destination.turn;
    if (voiceActive && !matches) return null;
    return <VoiceInput
      voice={matches ? voice : { ...voice, notice: "", error: "" }}
      recordLabel={destination.kind === "prompt" ? "Record prompt" : "Record reply"}
      onRecord={() => { if (!voice.hasCapture()) recordingTarget.current = destination; }}
      disabled={busy || !!pending || readout.taskId !== null}
      reachable={active && status === "online" && enabled}
    />;
  }

  const composer = (
    <View key="composer" style={[common.panel, styles.panel, wide && styles.composer]}>
      <Text accessibilityRole="header" style={type.section}>New run</Text>
      {status === "online" && !enabled && <Notice>Claude is unavailable on this host. You can review previous runs.</Notice>}
      {pending ? <Notice>Retry sends the same request. Check recent runs before discarding the retry.</Notice> : (
        <>
          <Field label="Run name" placeholder="Draft a project update" value={title} maxLength={80} onChangeText={setTitle} editable={!busy} />
          <Field label="Prompt" placeholder="What should Claude do?" value={prompt} maxLength={3000}
            onChangeText={setPrompt} multiline editable={!busy && !voiceActive} />
          {voiceControl({ kind: "prompt" })}
          <Field label="Required phrase (optional)" placeholder="A phrase the answer should include"
            value={criterion} maxLength={120} onChangeText={setCriterion} editable={!busy} />
          <Text style={type.note}>The prompt is sent to Claude. Oliver checks the required phrase in the answer.</Text>
        </>
      )}
      <Action label={pending?.kind === "reply" ? "Retry reply" : pending ? "Retry run submission" : "Send to Claude"}
        onPress={() => void send("new")} busy={busy}
        disabled={voiceActive || status !== "online" || (!pending && (!enabled || !title.trim() || !prompt.trim()))} />
      {pending && !busy && <Action label="Discard retry" secondary onPress={() => { setPending(undefined); setError(""); }} />}
      {error ? <Notice danger>{error}</Notice> : null}
    </View>
  );
  const history = (
    <View key="history" style={[common.panel, styles.panel, styles.history]}>
      <View style={styles.row}>
        <Text accessibilityRole="header" style={type.section}>Recent runs</Text>
        <Action label="Refresh runs" secondary onPress={() => void refresh()} />
      </View>
      {currentAlert && selectedId === currentAlert.runId && !selected && status === "online" && <Notice>
        {alertStatus === "missing" ? "The run from this alert is no longer available on this connection."
          : alertStatus === "unavailable" ? "Couldn’t open the run from this alert. Refresh to try again."
            : "Opening the run from your phone alert…"}
      </Notice>}
      {status === "loading" ? <Text style={type.note} accessibilityLiveRegion="polite">Checking Claude runs…</Text> :
        !runs.length ? <Text style={type.note}>No recent runs.</Text> : runs.map(run => {
          const open = selected?.run_id === run.run_id;
          const reading = readout.taskId === run.run_id;
          return (
            <View testID={`claude-run-${run.run_id}`} key={run.run_id} style={[common.rule, styles.run]}>
              <View style={styles.row}>
                <Text style={[type.body, styles.title]}>{run.title}</Text>
                <Badge label={claudeStateLabel[run.state]} tone={run.state === "completed" ? "success" :
                  run.state === "failed" || run.state === "outcome_unknown" ? "error" : "pending"} />
              </View>
              {open ? (
                <>
                  <Text style={type.note}>{claudeStatus(run)}</Text>
                  {assessment && <Text style={[type.body, styles.title]}>{assessment}</Text>}
                  {run.output ? <View style={styles.output}><Text selectable style={type.body}>{run.output}</Text></View> : null}
                  {target && status !== "revoked" && !pending && <>
                    <Field label="Reply to Claude" placeholder="Add the missing details" value={answer} maxLength={3000}
                      onChangeText={text => setReplyDraft({ ...target, text })} multiline editable={!busy && !voiceActive} />
                    {voiceControl(target)}
                    <Action label="Send reply" onPress={() => void send("reply")}
                      disabled={busy || voiceActive || !enabled || status !== "online" || !answer.trim()} />
                  </>}
                  <View style={styles.actions}>
                    <Action label={reading ? "Stop reading" : "Read summary"} secondary busy={reading && readout.stopping}
                      disabled={!reading && (status === "revoked" || readout.taskId !== null || voiceActive)}
                      onPress={() => {
                        if (reading) void readout.stop();
                        else if (!voice.hasCapture()) void readout.read(run.run_id, claudeReadout(run, status === "offline"));
                      }} />
                  </View>
                </>
              ) : <View style={styles.actions}>
                <Action label="View run" secondary disabled={voiceActive}
                  onPress={() => { void readout.stop(); setCurrentAlert(undefined); setSelected(run.run_id); }} />
              </View>}
            </View>
          );
        })}
      {readout.error ? <Notice danger>{readout.error}</Notice> : null}
    </View>
  );
  const prioritizeRun = !!currentAlert && !wide;
  const phoneAlerts = <View style={styles.layout}>
    <View style={styles.actions}>
      <Action label={alertsOpen ? "Hide phone alerts" : "Phone alerts"} secondary onPress={() => setAlertsOpen(value => !value)} />
    </View>
    {alertsOpen && <PhoneAlerts alerts={alerts} />}
  </View>;

  return (
    <View style={styles.layout}>
      <View style={styles.header}>
        <View style={styles.description}>
          <Text accessibilityRole="header" style={wide ? type.display : type.title}>Claude runs</Text>
          <Text style={[type.body, common.bodyMuted]}>Send a prompt, then check Claude’s answer from this device.</Text>
        </View>
        <Badge label={status === "online" ? "Host connected" : status === "loading" ? "Connecting" :
          status === "revoked" ? "Access revoked" : "Host unreachable"}
        tone={status === "online" ? "success" : status === "loading" ? "pending" : "error"} />
      </View>
      {status === "offline" && <Notice danger>Oliver can’t reach the host. Run status may be out of date.</Notice>}
      {status === "revoked" && <Notice danger>Pair this device again to regain access.</Notice>}
      {!prioritizeRun && phoneAlerts}
      <View style={[styles.columns, wide && styles.wide]}>
        {prioritizeRun ? [history, composer] : [composer, history]}
      </View>
      {prioritizeRun && phoneAlerts}
    </View>
  );
}

const styles = StyleSheet.create({
  layout: { gap: space.lg },
  header: { flexDirection: "row", flexWrap: "wrap", justifyContent: "space-between", alignItems: "flex-start", gap: space.md },
  description: { flexShrink: 1, gap: space.xs },
  columns: { gap: space.md },
  wide: { flexDirection: "row", alignItems: "flex-start" },
  panel: { padding: space.lg, gap: space.md, minWidth: 0 },
  composer: { width: 380, flexShrink: 0 },
  history: { flex: 1 },
  row: { flexDirection: "row", flexWrap: "wrap", alignItems: "center", justifyContent: "space-between", gap: space.xs },
  title: { fontWeight: "700", flexShrink: 1 },
  run: { paddingTop: space.md, gap: space.xs },
  actions: { alignSelf: "flex-start", marginTop: space.xs },
  output: { padding: space.sm, backgroundColor: color.inset, borderRadius: radius.field, borderWidth: 1, borderColor: color.border },
});
