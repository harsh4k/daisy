import { useEffect, useState } from "react";
import { Pressable, StyleSheet, Text, View } from "react-native";
import { ClaudeConsole } from "./claude/ClaudeConsole";
import type { SavedState, Session } from "./model";
import { watchRunAlerts } from "./notifications/pushPlatform";
import type { RunAlert } from "./notifications/types";
import { usePhoneAlerts } from "./notifications/usePhoneAlerts";
import { TaskConsole } from "./TaskConsole";
import { color, measure, radius, space, type } from "./theme";

const panels = ["Windows", "Claude"] as const;

export function PairedConsole({ session, persist, wide, onAlertOpened }: {
  session: Session; persist: (next: SavedState) => Promise<void>; wide: boolean; onAlertOpened: () => void;
}) {
  const [screen, setScreen] = useState<(typeof panels)[number]>("Windows");
  const [openedClaude, setOpenedClaude] = useState(false);
  const [focused, setFocused] = useState<string | null>(null);
  const [runAlert, setRunAlert] = useState<RunAlert>();
  const alerts = usePhoneAlerts(session);
  useEffect(() => watchRunAlerts(alert => {
    setRunAlert(alert);
    setOpenedClaude(true);
    setScreen("Claude");
    onAlertOpened();
  }), [onAlertOpened]);

  return (
    <View style={styles.layout}>
      <View accessibilityRole="tablist" style={styles.tabs}>
        {panels.map(panel => (
          <Pressable key={panel} accessibilityRole="tab" accessibilityState={{ selected: screen === panel }}
            onFocus={() => setFocused(panel)} onBlur={() => setFocused(null)}
            onPress={() => { if (panel === "Claude") setOpenedClaude(true); setScreen(panel); }}
            style={[styles.tab, screen === panel && styles.selected, focused === panel && styles.focus]}>
            <Text style={[type.body, screen === panel && styles.selectedText]}>{panel}</Text>
          </Pressable>
        ))}
      </View>
      {screen === "Windows" && <TaskConsole session={session} persist={persist} wide={wide}
        beforeDisconnect={alerts.supported ? () => alerts.change("disconnect") : undefined} />}
      {openedClaude && <View style={screen === "Windows" && styles.hidden}>
        <ClaudeConsole session={session} wide={wide} active={screen === "Claude"} alerts={alerts} runAlert={runAlert} />
      </View>}
    </View>
  );
}

const styles = StyleSheet.create({
  layout: { gap: space.lg },
  tabs: { flexDirection: "row", flexWrap: "wrap", gap: space.xs },
  tab: { minHeight: measure.control, borderWidth: 1, borderRadius: radius.field, borderColor: color.border,
    paddingHorizontal: space.md, alignItems: "center", justifyContent: "center", backgroundColor: color.inset },
  selected: { backgroundColor: color.accent, borderColor: color.accent },
  selectedText: { color: color.accentInk, fontWeight: "700" },
  focus: { borderColor: color.ink },
  hidden: { display: "none" },
});
