import { Platform, StyleSheet } from "react-native";

export const color = {
  canvas: "#101310", surface: "#191D18", inset: "#131713", border: "#333B31",
  ink: "#F0F3EA", muted: "#ADB8AA", accent: "#D0F69B",
  accentInk: "#17200F", danger: "#FFB6A7", pending: "#F0CE90",
};

export const space = { xxs: 4, xs: 8, sm: 12, md: 16, lg: 24, xl: 32, xxl: 48, huge: 64 };
export const radius = { field: 12, panel: 20, pill: 999 };
export const measure = { page: 1120, control: 48, breakpoint: 900 };
export const font = {
  body: Platform.select({ web: '"Segoe UI", system-ui, sans-serif', ios: "System", default: "sans-serif" }),
  mono: Platform.select({ web: "Consolas, Menlo, monospace", ios: "Menlo", default: "monospace" }),
};

export const type = StyleSheet.create({
  display: { fontFamily: font.body, color: color.ink, fontSize: 52, fontWeight: "700", lineHeight: 55, letterSpacing: -2 },
  title: { fontFamily: font.body, color: color.ink, fontSize: 36, fontWeight: "700", lineHeight: 40, letterSpacing: -1.2 },
  section: { fontFamily: font.body, color: color.ink, fontSize: 22, fontWeight: "600", lineHeight: 28, letterSpacing: -0.4 },
  body: { fontFamily: font.body, color: color.ink, fontSize: 16, lineHeight: 24 },
  note: { fontFamily: font.body, color: color.muted, fontSize: 13, lineHeight: 19 },
  meta: { fontFamily: font.mono, color: color.muted, fontSize: 13, lineHeight: 20 },
});
