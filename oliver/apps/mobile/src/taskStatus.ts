import type { Task, TaskState } from "./model";

export function isFinishedTask(state: TaskState) {
  return state === "succeeded" || state === "cancelled" || state === "expired" || state === "outcome_unknown";
}

export function taskDetail(task: Task): string {
  switch (task.state) {
    case "waiting_for_device": return "Oliver will wait for Windows to be ready.";
    case "leased": return "Windows has the request. The action has not started.";
    case "executing": return "Waiting for Windows to verify the window.";
    case "cancel_requested": return "Waiting for Windows to report what happened.";
    case "needs_input": return "Check the paired worker before sending this request again.";
    case "cancelled": return "This task was stopped.";
    case "expired": return "The deadline passed. Send a new request if you still need it.";
    case "outcome_unknown": return "Windows couldn’t verify the outcome. Check the laptop before trying again.";
    case "succeeded":
      if (task.result === "already_open") return "Notepad was already open.";
      if (task.result === "opened") return "Windows verified an open Notepad window.";
      return "The host marked this task finished. Result details are unavailable.";
  }
}
