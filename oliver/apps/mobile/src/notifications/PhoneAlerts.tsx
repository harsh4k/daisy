import { Linking, Platform, StyleSheet, Text, View } from "react-native";
import { space, type } from "../theme";
import { Action, Notice, common } from "../ui";
import type { usePhoneAlerts } from "./usePhoneAlerts";

export function PhoneAlerts({ alerts }: { alerts: ReturnType<typeof usePhoneAlerts> }) {
  const { supported, settings, blocked, busy, error, change } = alerts;
  return <View style={[common.panel, styles.panel]}>
    <Text accessibilityRole="header" style={type.section}>Phone alerts</Text>
    <Text style={type.note}>
      {supported ? "Get an alert when Claude finishes a run or needs your input."
        : Platform.OS === "web" ? "Available in the installed Oliver phone app."
          : "Phone alerts need a build configured for push notifications."}
    </Text>
    {supported && <>
      {settings && <Text accessibilityLiveRegion="polite" style={type.body}>
        {settings.enabled ? "On for this phone" : settings.available ? "Off for this phone" : "Alerts are unavailable on this host"}
      </Text>}
      {blocked && <Notice>Allow Oliver notifications in your phone settings.</Notice>}
      {error ? <Notice danger>{error}</Notice> : null}
      {error || !settings ? <Action label={busy ? "Checking alert setting…" : "Check alert setting"}
        secondary busy={busy} onPress={() => void change("refresh")} />
        : (settings.available || settings.enabled) && <Action label={settings.enabled ? "Turn off alerts" : "Turn on alerts"}
          secondary busy={busy} onPress={() => void change(settings.enabled ? "disable" : "enable")} />}
      {blocked && <Action label="Open phone settings" secondary disabled={busy}
        onPress={() => void Linking.openSettings().catch(() => void change("refresh"))} />}
    </>}
  </View>;
}

const styles = StyleSheet.create({
  panel: { padding: space.lg, gap: space.sm, alignItems: "flex-start" },
});
