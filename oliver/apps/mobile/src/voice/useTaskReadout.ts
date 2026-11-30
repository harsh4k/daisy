import * as Speech from "expo-speech";
import { useCallback, useEffect, useRef, useState } from "react";
import { AppState, Platform } from "react-native";

type Playback = {
  timer?: ReturnType<typeof setTimeout>; automatic: boolean; sent: boolean; stopping: boolean; ended: boolean;
};
const playbackError = "Couldn’t play the readout. The task status is still available below.";

export function useTaskReadout(revoked: boolean) {
  const current = useRef<Playback | null>(null);
  const mounted = useRef(false);
  const [taskId, setTaskId] = useState<string | null>(null);
  const [stopping, setStopping] = useState(false);
  const [error, setError] = useState("");

  const finish = useCallback((playback: Playback, message: string) => {
    if (current.current !== playback) return;
    clearTimeout(playback.timer);
    current.current = null;
    if (mounted.current) {
      setTaskId(null);
      setStopping(false);
      setError(message);
    }
  }, []);

  const stop = useCallback(async (message = "") => {
    const playback = current.current;
    if (!playback || playback.stopping) return;
    if (!playback.sent) {
      finish(playback, message);
      return;
    }
    clearTimeout(playback.timer);
    playback.stopping = true;
    if (mounted.current) setStopping(true);
    try {
      await Speech.stop();
      finish(playback, message);
    } catch {
      if (playback.ended) finish(playback, message);
      else {
        playback.stopping = false;
        if (mounted.current) {
          setStopping(false);
          setError("Couldn’t stop the readout. Try Stop reading again.");
        }
      }
    }
  }, [finish]);

  useEffect(() => {
    mounted.current = true;
    const events = AppState.addEventListener("change", state => {
      if (state !== "active") void stop();
    });
    return () => {
      mounted.current = false;
      events.remove();
      void stop();
    };
  }, [stop]);

  useEffect(() => {
    if (revoked) void stop();
  }, [revoked, stop]);

  const read = useCallback(async (id: string, text: string, automatic = false) => {
    if (current.current || revoked || (AppState.currentState && AppState.currentState !== "active")) return;
    if (Platform.OS === "web" &&
        (typeof globalThis.speechSynthesis?.speak !== "function" || typeof SpeechSynthesisUtterance !== "function")) {
      setError(playbackError);
      return;
    }
    const playback: Playback = { automatic, sent: false, stopping: false, ended: false };
    current.current = playback;
    setError("");
    setTaskId(id);
    function ended(message = "") {
      playback.ended = true;
      if (!playback.stopping) finish(playback, message);
    }
    playback.timer = setTimeout(() => void stop(playbackError), 15000);
    try {
      // Android queues speech while the engine loads, outside the queue that Speech.stop clears.
      if (Platform.OS === "android" && !(await Speech.getAvailableVoicesAsync()).length) {
        ended(playbackError);
        return;
      }
      if (current.current !== playback) return;
      playback.sent = true;
      Speech.speak(text, {
        language: "en",
        useApplicationAudioSession: false,
        onDone: () => ended(),
        onStopped: () => ended(),
        onError: () => ended(playbackError),
      });
    } catch {
      ended(playbackError);
    }
  }, [finish, revoked, stop]);

  const stopAutomatic = useCallback(() => {
    if (current.current?.automatic) void stop();
  }, [stop]);
  const hasPlayback = useCallback(() => current.current !== null, []);

  return { taskId, stopping, error, read, stop, stopAutomatic, hasPlayback };
}
