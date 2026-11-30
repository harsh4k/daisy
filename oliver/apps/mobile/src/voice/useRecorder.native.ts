import { RecordingPresets, requestRecordingPermissionsAsync, setAudioModeAsync, useAudioRecorder } from "expo-audio";
import { File } from "expo-file-system";
import { useCallback } from "react";
import { checkRecordingSize, type VoiceRecording } from "./clip";

const settings = { ...RecordingPresets.HIGH_QUALITY, directory: "cache" as const,
  numberOfChannels: 1, bitRate: 64000 };

export function useRecorder() {
  const recorder = useAudioRecorder(settings);

  return useCallback(async (signal: AbortSignal): Promise<VoiceRecording> => {
    const permission = await requestRecordingPermissionsAsync();
    if (!permission.granted) throw new Error("Allow microphone access in your device settings or type your command.");
    if (signal.aborted) throw new Error("Recording interrupted.");
    await setAudioModeAsync({ allowsRecording: true, allowsBackgroundRecording: false });
    let uri: string | null = null;
    try {
      if (signal.aborted) throw new Error("Recording interrupted.");
      await recorder.prepareToRecordAsync();
      uri = recorder.uri;
      if (signal.aborted) throw new Error("Recording interrupted.");
      recorder.record();
    } catch (error) {
      try {
        if (uri) await recorder.stop();
      } finally {
        await cleanUp(uri);
      }
      throw error;
    }

    return { async stop(keep) {
      try {
        await recorder.stop();
        uri = recorder.uri || uri;
        if (!keep || signal.aborted) return null;
        if (!uri) throw new Error("Nothing was recorded. Try speaking after recording starts.");
        const file = new File(uri);
        checkRecordingSize(file.size);
        return { bytes: await file.arrayBuffer(), mediaType: "audio/mp4" };
      } finally {
        await cleanUp(uri);
      }
    } };
  }, [recorder]);
}

async function cleanUp(uri: string | null) {
  try {
    if (uri) {
      const file = new File(uri);
      if (file.exists) file.delete();
    }
  } finally {
    await setAudioModeAsync({ allowsRecording: false });
  }
}
