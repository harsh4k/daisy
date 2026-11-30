import { useCallback, useEffect, useRef, useState, type ComponentRef } from "react";
import { ActivityIndicator, ScrollView, StatusBar, StyleSheet, Text, View, useWindowDimensions } from "react-native";
import { SafeAreaProvider, SafeAreaView } from "react-native-safe-area-context";
import { Pairing } from "./Pairing";
import { PairedConsole } from "./PairedConsole";
import type { SavedState } from "./model";
import { restoreSession, saveSession } from "./session";
import { color, measure, radius, space, type } from "./theme";
import { Action, Badge, Notice } from "./ui";

export default function App() {
  return <SafeAreaProvider><Oliver /></SafeAreaProvider>;
}

function Oliver() {
  const width = useWindowDimensions().width;
  const wide = width >= measure.breakpoint;
  const tablet = !wide && width >= 600;
  const [saved, setSaved] = useState<SavedState | undefined>();
  const [storageError, setStorageError] = useState(false);
  const pendingWrite = useRef(Promise.resolve());
  const scroll = useRef<ComponentRef<typeof ScrollView>>(null);
  const scrollToTop = useCallback(() => scroll.current?.scrollTo({ y: 0, animated: false }), []);
  useEffect(() => {
    let active = true;
    restoreSession().then(value => { if (active) setSaved(value); })
      .catch(() => { if (active) setStorageError(true); });
    return () => { active = false; };
  }, []);

  const persist = useCallback((next: SavedState) => {
    const write = async () => {
      await saveSession(next);
      setSaved(next);
      setStorageError(false);
    };
    const result = pendingWrite.current.then(write, write);
    pendingWrite.current = result;
    return result;
  }, []);

  return (
    <SafeAreaView edges={["top", "bottom", "left", "right"]} style={styles.safe}>
      <StatusBar barStyle="light-content" />
      <ScrollView ref={scroll} testID="oliver-scroll" showsVerticalScrollIndicator={false}
        keyboardShouldPersistTaps="handled" contentContainerStyle={styles.scroll}>
        <View style={[styles.frame, tablet && styles.tabletFrame, wide && styles.wideFrame]}>
          <View style={styles.header}>
            <View style={styles.brand}>
              <View style={styles.logo} accessible={false}><View style={styles.logoInner} /></View>
              <Text style={[type.meta, styles.brandName]}>OLIVER</Text>
            </View>
            <View><Badge label={saved?.stage === "paired" ? "Device paired" : saved?.stage === "approval" ?
              "Pairing in progress" : "Device not paired"} tone={saved?.stage === "paired" ? "success" : "neutral"} /></View>
          </View>
          <View style={[styles.content, wide && styles.wideContent, wide && saved?.stage !== "paired" && styles.centerContent]}>
            {storageError ? <View style={styles.recovery}>
              <Notice danger>Oliver couldn’t read the saved connection on this device.</Notice>
              <Action label="Clear saved connection" onPress={() => void persist(null).catch(() => setStorageError(true))} />
            </View> : saved === undefined ? (
              <View style={styles.recovery}><ActivityIndicator color={color.accent} />
                <Text accessibilityLiveRegion="polite" style={type.body}>Checking this device…</Text></View>
            ) : saved?.stage === "paired" ? (
              <PairedConsole session={saved} persist={persist} wide={wide} onAlertOpened={scrollToTop} />
            ) : <Pairing approval={saved} persist={persist} wide={wide} />}
          </View>
        </View>
      </ScrollView>
    </SafeAreaView>
  );
}

const styles = StyleSheet.create({
  safe: { flex: 1, backgroundColor: color.canvas },
  scroll: { flexGrow: 1, alignItems: "center" },
  frame: { width: "100%", maxWidth: measure.page, paddingHorizontal: space.md, flexGrow: 1 },
  tabletFrame: { maxWidth: 680, paddingHorizontal: space.lg },
  wideFrame: { paddingHorizontal: space.xl },
  header: { minHeight: 72, borderBottomWidth: 1, borderColor: color.border, paddingVertical: space.sm,
    flexDirection: "row", flexWrap: "wrap", alignItems: "center", justifyContent: "space-between", gap: space.xs },
  brand: { flexDirection: "row", alignItems: "center", gap: space.sm },
  brandName: { letterSpacing: 3, fontWeight: "700", color: color.ink },
  logo: { width: space.xl, height: space.xl, borderRadius: radius.field, backgroundColor: color.accent,
    alignItems: "center", justifyContent: "center" },
  logoInner: { width: space.md, height: space.md, borderRadius: radius.pill, borderWidth: 3, borderColor: color.accentInk },
  content: { paddingTop: space.xl, paddingBottom: space.xxl, flex: 1 },
  wideContent: { paddingTop: space.xxl, paddingBottom: space.huge },
  centerContent: { justifyContent: "center" },
  recovery: { maxWidth: 460, gap: space.md, alignItems: "flex-start" },
});
