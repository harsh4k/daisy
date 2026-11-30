import { isRunningInExpoGo } from "expo";
import Constants from "expo-constants";
import * as Notifications from "expo-notifications";
import { Platform } from "react-native";
import { parseRunAlert, type RunAlert, type PhonePush } from "./types";

const projectId = Constants.expoConfig?.extra?.eas?.projectId ?? Constants.easConfig?.projectId;
const channel = "claude-runs";

async function enabledInSystem() {
  const permissions = await Notifications.getPermissionsAsync();
  if (!permissions.granted && permissions.ios?.status !== Notifications.IosAuthorizationStatus.PROVISIONAL) return false;
  if (Platform.OS !== "android") return true;
  const existing = await Notifications.getNotificationChannelAsync(channel);
  return existing?.importance !== Notifications.AndroidImportance.NONE;
}

function createPhonePush(projectId: string): PhonePush {
  return {
    enabledInSystem,
    async requestToken() {
      if (Platform.OS === "android") {
        await Notifications.setNotificationChannelAsync(channel, {
          name: "Claude runs",
          importance: Notifications.AndroidImportance.DEFAULT,
          lockscreenVisibility: Notifications.AndroidNotificationVisibility.PRIVATE,
        });
      }
      if (!await enabledInSystem()) {
        const permissions = await Notifications.getPermissionsAsync();
        if (permissions.canAskAgain) await Notifications.requestPermissionsAsync();
      }
      if (!await enabledInSystem()) return null;
      return (await Notifications.getExpoPushTokenAsync({ projectId })).data;
    },
  };
}

export const phonePush = !isRunningInExpoGo() && typeof projectId === "string" && projectId.length > 0
  ? createPhonePush(projectId) : undefined;

if (phonePush) Notifications.setNotificationHandler({
  async handleNotification(notification) {
    const visible = !!parseRunAlert(notification.request.content.data);
    return { shouldShowBanner: visible, shouldShowList: visible, shouldPlaySound: visible, shouldSetBadge: false };
  },
});

export function watchRunAlerts(onOpen: (alert: RunAlert) => void): () => void {
  if (!phonePush) return () => {};
  function open(response: Notifications.NotificationResponse) {
    if (response.actionIdentifier !== Notifications.DEFAULT_ACTION_IDENTIFIER) return;
    const target = parseRunAlert(response.notification.request.content.data);
    if (target) {
      Notifications.clearLastNotificationResponse();
      onOpen(target);
    }
  }
  const listener = Notifications.addNotificationResponseReceivedListener(open);
  const latest = Notifications.getLastNotificationResponse();
  if (latest) open(latest);
  return () => listener.remove();
}
