import { checkRecordingSize, type VoiceRecording } from "./clip";

export function useRecorder() {
  return startBrowserRecording;
}

async function startBrowserRecording(signal: AbortSignal): Promise<VoiceRecording> {
  if (!navigator.mediaDevices?.getUserMedia || typeof MediaRecorder === "undefined") {
    throw new Error("Recording needs microphone access in a supported browser.");
  }
  const mimeType = ["audio/webm;codecs=opus", "audio/mp4"]
    .find(type => MediaRecorder.isTypeSupported(type));
  if (!mimeType) throw new Error("This browser can’t record audio for Oliver.");

  let stream: MediaStream;
  try {
    stream = await navigator.mediaDevices.getUserMedia({ audio: true });
  } catch {
    throw new Error("Allow microphone access in your browser or type your command.");
  }
  const release = () => stream.getTracks().forEach(track => track.stop());
  try {
    if (signal.aborted) throw new Error("Recording interrupted.");
    const recorder = new MediaRecorder(stream, { mimeType, audioBitsPerSecond: 48000 });
    const chunks: Blob[] = [];
    let recorderError = false;
    recorder.addEventListener("dataavailable", event => {
      if (event.data.size) chunks.push(event.data);
    });
    const ended = new Promise<void>(resolve => {
      recorder.addEventListener("stop", () => {
        release();
        resolve();
      }, { once: true });
      recorder.addEventListener("error", () => {
        recorderError = true;
        release();
        resolve();
      }, { once: true });
    });
    recorder.start();

    return { async stop(keep) {
      try {
        if (recorder.state !== "inactive") recorder.stop();
        await ended;
        if (!keep || signal.aborted) return null;
        if (recorderError) throw new Error("Recording was interrupted. Try again or type the command.");
        const blob = new Blob(chunks, { type: recorder.mimeType || mimeType });
        checkRecordingSize(blob.size);
        return { bytes: await blob.arrayBuffer(), mediaType: mimeType.split(";")[0] };
      } finally {
        release();
      }
    } };
  } catch (error) {
    release();
    throw error;
  }
}
