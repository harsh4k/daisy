import { getRandomBytesAsync } from "expo-crypto";
import { useRef, useState } from "react";
import { StyleSheet, Text, View } from "react-native";
import { ApiError, checkApproval, claimInvite } from "./api";
import { type Approval, type SavedState, hostOrigin, parseInvitation } from "./model";
import { color, radius, space, type } from "./theme";
import { Action, Field, Notice, common } from "./ui";

type Props = {
  approval: Approval | null;
  persist: (next: SavedState) => Promise<void>;
  wide: boolean;
};

export function Pairing({ approval, persist, wide }: Props) {
  const [address, setAddress] = useState("");
  const [invitation, setInvitation] = useState("");
  const [busy, setBusy] = useState(false);
  const [message, setMessage] = useState<{ text: string; danger?: boolean } | null>(null);
  const working = useRef(false);

  async function run(work: () => Promise<void>) {
    if (working.current) return;
    working.current = true;
    setBusy(true);
    setMessage(null);
    try {
      await work();
    } catch (error) {
      const text = error instanceof ApiError && error.status === 404
        ? "This invitation is no longer available. Ask the host for a new one."
        : "Oliver could not complete pairing. Check the host connection and try again.";
      setMessage({ text, danger: true });
    } finally {
      working.current = false;
      setBusy(false);
    }
  }

  async function start() {
    let origin: string;
    let parsed: ReturnType<typeof parseInvitation>;
    try {
      origin = hostOrigin(address);
      parsed = parseInvitation(invitation);
    } catch (error) {
      setMessage({ text: (error as Error).message, danger: true });
      return;
    }
    await run(async () => {
      const secret = Array.from(await getRandomBytesAsync(32),
        byte => byte.toString(16).padStart(2, "0")).join("");
      const draft: Approval = { stage: "approval", origin, claim: { ...parsed, claim_secret: secret } };
      await persist(draft);
      setInvitation("");
      await persist({ ...draft, code: await claimInvite(draft) });
    });
  }

  function advance() {
    if (!approval) return;
    void run(async () => {
      if (!approval.code) {
        await persist({ ...approval, code: await claimInvite(approval) });
        return;
      }
      const credential = await checkApproval(approval);
      if (credential) await persist({ stage: "paired", origin: approval.origin, credential });
      else setMessage({ text: "Still waiting for the host to approve this code." });
    });
  }

  return (
    <View style={[styles.layout, wide && styles.wide]}>
      <View style={styles.intro}>
        <Text style={[type.meta, styles.eyebrow]}>DEVICE SETUP</Text>
        <Text accessibilityRole="header" style={wide ? type.display : type.title}>Your laptop,{"\n"}within reach.</Text>
        <Text style={[type.body, common.bodyMuted, styles.summary]}>
          Pair with your Oliver host to send Windows tasks and see what happened.
        </Text>
        {wide && <RouteDiagram />}
      </View>
      <View style={[common.panel, styles.panel, wide && styles.widePanel]}>
        {approval ? (
          <>
            <View style={styles.panelHeading}>
              <Text accessibilityRole="header" style={type.section}>{approval.code ? "Approve on the host" : "Confirm this invitation"}</Text>
              <Text style={[type.body, common.bodyMuted]}>
                {approval.code ? "Use this code to approve the device from the host console." :
                  "The invitation is saved on this device. Retry to get the confirmation code."}
              </Text>
            </View>
            {approval.code && <View style={styles.codeBox}>
              <Text style={type.note}>Confirmation code</Text>
              <Text selectable accessibilityLiveRegion="polite" style={[type.section, styles.code]}>{approval.code}</Text>
            </View>}
            {message && <Notice danger={message.danger}>{message.text}</Notice>}
            <Action label={busy ? "Checking…" : approval.code ? "Check approval" : "Retry invitation"} busy={busy} onPress={advance} />
            <Action label="Use another invitation" secondary disabled={busy}
              onPress={() => void run(() => persist(null))} />
          </>
        ) : (
          <>
            <View style={styles.panelHeading}>
              <Text accessibilityRole="header" style={type.section}>Pair this device</Text>
              <Text style={[type.body, common.bodyMuted]}>Use the HTTPS address and invitation from your Oliver host.</Text>
            </View>
            <Field label="Host address" placeholder="https://oliver.example.ts.net" value={address}
              onChangeText={setAddress} autoCapitalize="none" autoCorrect={false} keyboardType="url" maxLength={255} editable={!busy} />
            <Field label="Pairing invitation" placeholder="Paste the invitation from your host" value={invitation}
              onChangeText={setInvitation} multiline autoCapitalize="none" autoCorrect={false} maxLength={1024} editable={!busy} />
            {message && <Notice danger={message.danger}>{message.text}</Notice>}
            <Action label={busy ? "Sending invitation…" : "Request pairing"} busy={busy} onPress={() => void start()} />
            <Text style={type.note}>An invitation expires after 10 minutes.</Text>
          </>
        )}
      </View>
    </View>
  );
}

function RouteDiagram() {
  return (
    <View style={styles.diagram} accessibilityLabel="Connection route: this device, Oliver host, Windows">
      <Text style={type.meta}>THIS DEVICE</Text>
      <View style={styles.wire} />
      <View style={styles.hub}><Text style={styles.hubMark}>O</Text></View>
      <View style={styles.wire} />
      <Text style={type.meta}>WINDOWS</Text>
    </View>
  );
}

const styles = StyleSheet.create({
  layout: { gap: space.xl },
  wide: { flexDirection: "row", gap: space.huge, alignItems: "center" },
  intro: { gap: space.md, flexShrink: 1, flexGrow: 1 },
  eyebrow: { color: color.accent, letterSpacing: 2 },
  summary: { maxWidth: 340 },
  panel: { padding: space.lg, gap: space.lg, minWidth: 0 },
  widePanel: { flexBasis: 456, flexShrink: 0, padding: space.xl },
  panelHeading: { gap: space.xxs },
  diagram: {
    maxWidth: 340, flexDirection: "row", alignItems: "center", gap: space.sm,
    marginTop: space.xl, borderColor: color.border, borderTopWidth: 1, borderBottomWidth: 1,
    paddingVertical: space.md,
  },
  wire: { height: 1, flex: 1, backgroundColor: color.border },
  hub: {
    width: space.xxl, height: space.xxl, borderRadius: radius.pill, borderWidth: 1,
    borderColor: color.accent, justifyContent: "center", alignItems: "center",
  },
  hubMark: { ...type.section, color: color.accent },
  codeBox: { borderRadius: radius.field, backgroundColor: color.inset, borderWidth: 1, borderColor: color.border, padding: space.md },
  code: { fontFamily: type.meta.fontFamily, color: color.accent, letterSpacing: 2 },
});
