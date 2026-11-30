import { useState, type ReactNode } from "react";
import {
  ActivityIndicator, Pressable, StyleSheet, Text, TextInput, View,
  type TextInputProps,
} from "react-native";
import { color, font, measure, radius, space, type } from "./theme";

export function Action({
  label, onPress, disabled = false, busy = false, secondary = false,
}: {
  label: string; onPress: () => void; disabled?: boolean; busy?: boolean; secondary?: boolean;
}) {
  const [focused, setFocused] = useState(false);
  const [hovered, setHovered] = useState(false);
  return (
    <Pressable
      accessibilityRole="button"
      accessibilityLabel={label}
      accessibilityState={{ disabled: disabled || busy, busy }}
      disabled={disabled || busy}
      onPress={onPress}
      onFocus={() => setFocused(true)}
      onBlur={() => setFocused(false)}
      onHoverIn={() => setHovered(true)}
      onHoverOut={() => setHovered(false)}
      style={({ pressed }) => [
        styles.action, secondary && styles.secondary,
        secondary && (focused || hovered) && styles.focus,
        !secondary && focused && styles.primaryFocus,
        (pressed || disabled || busy || hovered && !secondary) && styles.dim,
      ]}
    >
      {busy && <ActivityIndicator color={secondary ? color.ink : color.accentInk} size="small" />}
      <Text style={[type.body, styles.actionLabel, secondary && styles.secondaryLabel]}>{label}</Text>
      {!secondary && !busy && <Text accessible={false} style={styles.arrow}>→</Text>}
    </Pressable>
  );
}

export function Field({ label, ...props }: TextInputProps & { label: string }) {
  const [focused, setFocused] = useState(false);
  return (
    <View style={styles.field}>
      <Text style={[type.body, styles.label]}>{label}</Text>
      <TextInput
        {...props}
        accessibilityLabel={label}
        placeholderTextColor={color.muted}
        selectionColor={color.accent}
        onFocus={() => setFocused(true)}
        onBlur={() => setFocused(false)}
        style={[styles.input, props.multiline && styles.multiline, focused && styles.focus]}
      />
    </View>
  );
}

export function Notice({ children, danger = false }: { children: ReactNode; danger?: boolean }) {
  return (
    <View style={[styles.notice, danger && styles.noticeDanger]}>
      <Text accessibilityRole={danger ? "alert" : undefined} accessibilityLiveRegion="polite"
        style={[type.body, danger && styles.danger]}>{children}</Text>
    </View>
  );
}

export function Badge({ label, tone = "neutral" }: {
  label: string; tone?: "neutral" | "success" | "pending" | "error";
}) {
  return (
    <View style={styles.badge}>
      <View style={[styles.dot, tone === "success" && styles.goodDot, tone === "pending" && styles.pendingDot,
        tone === "error" && styles.errorDot]} />
      <Text style={type.meta}>{label}</Text>
    </View>
  );
}

export const common = StyleSheet.create({
  panel: { backgroundColor: color.surface, borderColor: color.border, borderWidth: 1, borderRadius: radius.panel },
  bodyMuted: { color: color.muted },
  rule: { borderTopWidth: 1, borderColor: color.border },
});

const styles = StyleSheet.create({
  action: {
    minHeight: measure.control, paddingHorizontal: space.md, borderRadius: radius.field,
    borderWidth: 1, borderColor: color.accent, backgroundColor: color.accent,
    flexDirection: "row", alignItems: "center", justifyContent: "center", gap: space.sm,
  },
  secondary: { borderColor: color.border, backgroundColor: color.inset },
  dim: { opacity: 0.76 },
  focus: { borderColor: color.accent },
  primaryFocus: { borderColor: color.ink, borderWidth: 2, paddingHorizontal: space.md - 1 },
  label: { fontWeight: "600" },
  actionLabel: { color: color.accentInk, fontWeight: "700" },
  secondaryLabel: { color: color.ink },
  arrow: { color: color.accentInk, fontSize: 22, lineHeight: 24, fontFamily: font.body },
  field: { gap: space.xs },
  input: {
    minHeight: measure.control, color: color.ink, borderColor: color.border, borderWidth: 1,
    borderRadius: radius.field, paddingHorizontal: space.md, paddingVertical: space.sm,
    fontFamily: font.body, fontSize: 16, backgroundColor: color.inset,
  },
  multiline: { minHeight: 96, textAlignVertical: "top", fontFamily: font.mono },
  notice: { borderColor: color.border, borderWidth: 1, borderRadius: radius.field, padding: space.sm, backgroundColor: color.inset },
  noticeDanger: { borderColor: color.danger },
  danger: { color: color.danger },
  badge: {
    flexDirection: "row", alignSelf: "flex-start", alignItems: "center", gap: space.xs,
    borderColor: color.border, borderWidth: 1, borderRadius: radius.pill,
    paddingHorizontal: space.sm, paddingVertical: space.xxs,
  },
  dot: { width: 6, height: 6, borderRadius: radius.pill, backgroundColor: color.muted },
  goodDot: { backgroundColor: color.accent },
  pendingDot: { backgroundColor: color.pending },
  errorDot: { backgroundColor: color.danger },
});
