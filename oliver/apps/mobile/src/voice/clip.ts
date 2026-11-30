export const voiceLimitBytes = 512 * 1024;
export const recordingMilliseconds = 10000;

export type VoiceClip = { bytes: ArrayBuffer; mediaType: string };
export type VoiceRecording = { stop: (keep: boolean) => Promise<VoiceClip | null> };

export function checkRecordingSize(size: number) {
  if (size <= 0) throw new Error("Nothing was recorded. Try speaking after recording starts.");
  if (size > voiceLimitBytes) throw new Error("That recording is too large. Try a shorter command.");
}
