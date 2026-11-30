import { StyleSheet, Text, View } from "react-native";
import { space, type } from "../theme";
import { Action, Notice } from "../ui";
import type { useVoiceInput } from "./useVoiceInput";

export function VoiceInput({ voice, disabled, reachable, recordLabel = "Record voice command", onRecord }: {
  voice: ReturnType<typeof useVoiceInput>; disabled: boolean; reachable: boolean;
  recordLabel?: string; onRecord?: () => void;
}) {
  const { phase } = voice;
  return (
    <View style={styles.group}>
      {phase === "idle" && (
        <Action label={recordLabel} onPress={() => { onRecord?.(); void voice.begin(); }} secondary disabled={disabled || !reachable} />
      )}
      {phase === "starting" && <Text accessibilityLiveRegion="polite" style={type.note}>Opening the microphone…</Text>}
      {phase === "recording" && <>
        <Text accessibilityLiveRegion="polite" style={type.note}>Recording · up to 10 seconds</Text>
        <Action label="Stop recording" onPress={voice.finish} secondary />
      </>}
      {phase === "stopping" && <Text accessibilityLiveRegion="polite" style={type.note}>Finishing recording…</Text>}
      {phase === "ready" && <>
        <Text accessibilityLiveRegion="polite" style={type.note}>Transcribe sends this clip to your paired Oliver host.</Text>
        <Action label="Transcribe recording" onPress={() => void voice.transcribe()} secondary disabled={!reachable} />
      </>}
      {(phase === "ready" || phase === "recording") &&
        <Action label="Discard recording" onPress={voice.discard} secondary />}
      {phase === "transcribing" && <>
        <Text accessibilityLiveRegion="polite" style={type.note}>Transcribing…</Text>
        <Action label="Cancel transcription" onPress={voice.discard} secondary />
      </>}
      {voice.notice ? <Notice>{voice.notice}</Notice> : null}
      {voice.error ? <Notice danger>{voice.error}</Notice> : null}
    </View>
  );
}

const styles = StyleSheet.create({ group: { gap: space.xs } });
