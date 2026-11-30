import { useCallback, useEffect, useRef, useState } from "react";
import { AppState } from "react-native";
import { ApiError, transcribeVoice } from "../api";
import type { Session } from "../model";
import { recordingMilliseconds, type VoiceClip, type VoiceRecording } from "./clip";
import { useRecorder } from "./useRecorder";

type Phase = "starting" | "recording" | "stopping" | "ready" | "transcribing";
type Capture = {
  controller: AbortController;
  phase: Phase;
  recording?: VoiceRecording;
  timer?: ReturnType<typeof setTimeout>;
  clip?: VoiceClip;
};

export function useVoiceInput(session: Session, onDraft: (text: string) => void, canRecord: () => boolean, limit = 100) {
  const startRecording = useRecorder();
  const capture = useRef<Capture | null>(null);
  const mounted = useRef(true);
  const draftHandler = useRef(onDraft);
  const recordGuard = useRef(canRecord);
  draftHandler.current = onDraft;
  recordGuard.current = canRecord;
  const [phase, setPhase] = useState<Phase | "idle">("idle");
  const [notice, setNotice] = useState("");
  const [error, setError] = useState("");
  const hasCapture = useCallback(() => capture.current !== null, []);

  const update = useCallback((turn: Capture, next: Phase) => {
    turn.phase = next;
    if (mounted.current) setPhase(next);
  }, []);

  const clear = useCallback((turn: Capture) => {
    if (capture.current !== turn) return;
    capture.current = null;
    if (mounted.current) setPhase("idle");
  }, []);

  const stop = useCallback(async (turn: Capture, keep: boolean) => {
    clearTimeout(turn.timer);
    update(turn, "stopping");
    try {
      const clip = turn.recording ? await turn.recording.stop(keep) : null;
      if (clip && !turn.controller.signal.aborted) {
        turn.clip = clip;
        update(turn, "ready");
      } else clear(turn);
    } catch (failure) {
      if (!turn.controller.signal.aborted && mounted.current) {
        setError(failure instanceof Error ? failure.message : "Couldn’t finish recording. Try again or type the command.");
      }
      clear(turn);
    }
  }, [clear, update]);

  const discard = useCallback(() => {
    const turn = capture.current;
    if (!turn) return;
    turn.controller.abort();
    if (turn.phase === "recording") void stop(turn, false);
    if (turn.phase === "ready") clear(turn);
  }, [clear, stop]);

  useEffect(() => {
    mounted.current = true;
    const subscription = AppState.addEventListener("change", next => {
      if (next === "background" || (next === "inactive" && capture.current?.phase !== "starting")) discard();
    });
    return () => {
      mounted.current = false;
      subscription.remove();
      discard();
    };
  }, [discard]);

  const begin = useCallback(async () => {
    if (capture.current || !recordGuard.current()) return;
    setNotice("");
    setError("");
    const turn: Capture = { controller: new AbortController(), phase: "starting" };
    capture.current = turn;
    update(turn, "starting");
    try {
      turn.recording = await startRecording(turn.controller.signal);
      if (turn.controller.signal.aborted) {
        await stop(turn, false);
        return;
      }
      update(turn, "recording");
      turn.timer = setTimeout(() => void stop(turn, true), recordingMilliseconds);
    } catch (failure) {
      if (!turn.controller.signal.aborted && mounted.current) {
        setError(failure instanceof Error ? failure.message : "Couldn’t start recording. Try again or type the command.");
      }
      clear(turn);
    }
  }, [clear, startRecording, stop, update]);

  const finish = useCallback(() => {
    const turn = capture.current;
    if (turn?.phase === "recording") void stop(turn, true);
  }, [stop]);

  const transcribe = useCallback(async () => {
    const turn = capture.current;
    if (turn?.phase !== "ready" || !turn.clip) return;
    update(turn, "transcribing");
    setError("");
    try {
      const draft = await transcribeVoice(session, turn.clip, turn.controller.signal, limit);
      if (!turn.controller.signal.aborted && mounted.current) {
        draftHandler.current(draft);
        setNotice("Review the transcript before sending.");
      }
    } catch (failure) {
      if (!turn.controller.signal.aborted && mounted.current) setError(transcriptionError(failure));
    } finally {
      clear(turn);
    }
  }, [clear, limit, session, update]);

  const clearFeedback = useCallback(() => {
    setNotice("");
    setError("");
  }, []);

  return { phase, notice, error, begin, finish, discard, transcribe, clearFeedback, hasCapture };
}

function transcriptionError(error: unknown) {
  if (error instanceof ApiError) {
    if (error.status === 401) return "Pair this phone again to use voice input.";
    if (error.status === 422) return "Oliver couldn’t hear a short command. Try again or type it.";
    if (error.status === 429) return "Voice transcription is busy. Try again shortly or type the command.";
  }
  return "Voice transcription is unavailable. Try again or type the command.";
}
