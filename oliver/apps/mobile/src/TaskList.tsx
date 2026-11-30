import type { ReactNode } from "react";
import { Platform, StyleSheet, Switch, Text, View } from "react-native";
import type { Task, TaskState } from "./model";
import { taskDetail } from "./taskStatus";
import { color, measure, radius, space, type } from "./theme";
import { Action, Badge, Notice, common } from "./ui";
import type { useTaskReadout } from "./voice/useTaskReadout";

const stateLabel: Record<TaskState, string> = {
  waiting_for_device: "Waiting for laptop", leased: "Assigned to Windows",
  executing: "Checking Notepad", cancel_requested: "Cancellation requested",
  needs_input: "Needs attention", cancelled: "Cancelled", expired: "Expired",
  succeeded: "Verified", outcome_unknown: "Outcome unknown",
};

type Readout = Pick<ReturnType<typeof useTaskReadout>, "taskId" | "error" | "stop" | "stopping">;

export function TaskList({ tasks, loading, busy, onCancel, readout, readoutDisabled, stale, onRead,
  autoReadout, autoReadoutDisabled, onChangeAutoReadout }: {
  tasks: Task[]; loading: boolean; busy: boolean; onCancel: (task: Task) => void;
  readout: Readout; readoutDisabled: boolean; stale: boolean; onRead: (id: string, text: string) => void;
  autoReadout: boolean; autoReadoutDisabled: boolean; onChangeAutoReadout: (enabled: boolean) => void;
}) {
  return (
    <View style={[common.panel, styles.panel]}>
      <View style={styles.heading}>
        <Text accessibilityRole="header" style={type.section}>Recent tasks</Text>
        {!!tasks.length && <Text style={type.meta}>{tasks.length} {tasks.length === 1 ? "request" : "requests"}</Text>}
      </View>
      <View style={styles.readoutSetting}>
        <View style={styles.settingLabel}>
          <Text style={[type.body, styles.strong]}>Auto-read voice results</Text>
          <Text style={type.note}>For new voice requests, while Oliver is open.</Text>
        </View>
        <Switch {...(Platform.OS === "web" ? { activeThumbColor: color.accentInk } : {})}
          accessibilityLabel="Auto-read voice results" value={autoReadout} disabled={autoReadoutDisabled}
          onValueChange={onChangeAutoReadout} trackColor={{ false: color.border, true: color.accent }}
          thumbColor={autoReadout ? color.accentInk : color.ink} ios_backgroundColor={color.border} />
      </View>
      {readout.error ? <Notice danger>{readout.error}</Notice> : null}
      {readout.taskId && !tasks.some(task => task.task_id === readout.taskId) ? (
        <View style={styles.actions}>
          <Action label="Stop reading" secondary busy={readout.stopping} onPress={() => void readout.stop()} />
        </View>
      ) : null}
      {loading ? <Text accessibilityLiveRegion="polite" style={type.body}>Checking recent tasks…</Text> :
        !tasks.length ? <View style={styles.empty}>
          <View accessible={false} style={styles.emptyMark}><Text style={styles.mark}>≡</Text></View>
          <Text style={[type.body, styles.strong]}>No recent tasks</Text>
          <Text style={[type.body, common.bodyMuted]}>Send a command to see its status here.</Text>
        </View> :
        tasks.map(task => {
          const reading = readout.taskId === task.task_id;
          const detail = taskDetail(task);
          return <TaskRow key={task.task_id} task={task} detail={detail} busy={busy} onCancel={onCancel}
            readAction={<Action label={reading ? "Stop reading" : "Read aloud"} secondary
              busy={reading && readout.stopping}
              disabled={!reading && (readoutDisabled || readout.taskId !== null)}
              onPress={() => reading ? void readout.stop() : onRead(task.task_id, (stale ? "Last known status. " : "") + detail)} />} />;
        })}
    </View>
  );
}

function TaskRow({ task, detail, busy, onCancel, readAction }: {
  task: Task; detail: string; busy: boolean; onCancel: (task: Task) => void; readAction: ReactNode;
}) {
  const cancellable = task.state === "waiting_for_device" || task.state === "leased" ||
    task.state === "executing" || task.state === "needs_input";
  const verified = task.state === "succeeded" && (task.result === "opened" || task.result === "already_open");
  const label = task.state === "succeeded" && !verified ? "Finished" : stateLabel[task.state];
  const tone = verified ? "success" : task.state === "outcome_unknown" ||
    task.state === "needs_input" ? "error" : cancellable || task.state === "cancel_requested" ? "pending" : "neutral";
  return (
    <View testID={`task-${task.task_id}`} style={[common.rule, styles.task]}>
      <View style={styles.row}>
        <Text style={[type.body, styles.strong]}>Open Notepad</Text>
        <Badge label={label} tone={tone} />
      </View>
      <Text style={type.note}>{detail}</Text>
      <Text style={type.meta}>Accepted {formatTime(task.accepted_unix_ms)}</Text>
      {(task.state === "waiting_for_device" || task.state === "leased") &&
        <Text style={type.meta}>Expires {formatTime(task.expires_unix_ms)}</Text>}
      <View style={styles.actions}>
        {readAction}
        {cancellable && <Action label="Cancel task" secondary disabled={busy} onPress={() => onCancel(task)} />}
      </View>
    </View>
  );
}

function formatTime(value: number): string {
  return new Date(value).toLocaleString(undefined, {
    month: "short", day: "numeric", hour: "numeric", minute: "2-digit",
  });
}

const styles = StyleSheet.create({
  panel: { padding: space.lg, gap: space.md, flex: 1, minWidth: 0 },
  heading: { flexDirection: "row", justifyContent: "space-between", alignItems: "center", flexWrap: "wrap", gap: space.xs },
  readoutSetting: { minHeight: measure.control, flexDirection: "row", alignItems: "center",
    justifyContent: "space-between", gap: space.sm },
  settingLabel: { flex: 1, gap: space.xxs },
  empty: { paddingVertical: space.xl, gap: space.xs, alignItems: "flex-start" },
  emptyMark: {
    width: space.xl, height: space.xl, borderRadius: radius.field, borderWidth: 1,
    borderColor: color.border, alignItems: "center", justifyContent: "center", marginBottom: space.xs,
  },
  mark: { color: color.accent, fontSize: 22, lineHeight: 26 },
  strong: { fontWeight: "700", flexShrink: 1 },
  task: { paddingTop: space.md, gap: space.xs },
  row: { flexDirection: "row", justifyContent: "space-between", gap: space.xs, flexWrap: "wrap", alignItems: "center" },
  actions: { flexDirection: "row", flexWrap: "wrap", gap: space.xs, marginTop: space.xs },
});
