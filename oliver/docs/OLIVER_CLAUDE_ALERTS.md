# Claude phone alerts

In the installed Oliver app, pair with the always-on host. Open **Claude**, select **Phone alerts**, and tap **Turn on alerts**. Grant notification permission on that phone. Each paired phone controls its own alerts. Tap **Turn off alerts** in Oliver to remove that phone’s registration from the host.

The lock screen says that Claude finished or needs input. Prompts, run names, answers, and questions stay behind Oliver’s paired connection. Tapping the alert opens the run’s current state. Apple, Google, and Expo handle transport, so alerts can be delayed or duplicated. Use Recent runs if no alert appears.

## Configure an installed build and private host

### Android test APK

1. Use an Expo project for Oliver and set its project UUID as `OLIVER_EAS_PROJECT_ID` in your shell. It can also be set as `expo.extra.eas.projectId` in `apps/mobile/app.json` if the project is linked. [Expo push setup](https://docs.expo.dev/push-notifications/push-notifications-setup/)
2. In Firebase, register the Android app `dev.oliver.mobile`. In the Expo project's **preview** environment, upload its `google-services.json` as a secret file variable named `GOOGLE_SERVICES_JSON`. For local prebuild, use the ignored `apps/mobile/google-services.json` or point `GOOGLE_SERVICES_JSON` to the file on your machine. [Expo file variables](https://docs.expo.dev/eas/environment-variables/manage/#secrets-and-file-variables)
3. Add the Firebase FCM v1 service account key to the same Android app in the Expo project’s **Credentials** settings. The service account key belongs in Expo Credentials. [FCM v1 credentials](https://docs.expo.dev/push-notifications/fcm-credentials/)
4. In your authenticated Expo session, run the command below from the repository root. The profile produces an installable APK for internal testing. Disable unauthenticated access to internal builds in Expo project settings to restrict the download link. [Expo internal builds](https://docs.expo.dev/build/internal-distribution/)

If the repository has no initial commit, set `$env:EAS_NO_VCS = '1'` and `$env:EAS_PROJECT_ROOT = (Get-Location).Path` from the repository root before running the command. Expo needs that root to include the workspace lockfile. [Expo build archives](https://docs.expo.dev/build-reference/project-upload/)

```powershell
Set-Location apps/mobile
pnpm dlx eas-cli build --platform android --profile android-alert-test
```

Install the resulting APK on the phone. The installed app can use the private host independently of the laptop’s development server.

### Always-on host

1. Enable enhanced push security for the Expo project. Put the Expo access token in the host’s secret store as `OLIVER_EXPO_PUSH_ACCESS_TOKEN`. Set `OLIVER_PUSH_OWNER_ID` to the UUID used when enrolling the phone. Oliver enables alerts for that owner only. [Expo push security](https://docs.expo.dev/push-notifications/sending-notifications/#additional-security)
2. Apply migrations through `oliver-coordinator migrate` and restart the private TLS coordinator. It needs outbound HTTPS to Expo and the existing Claude API access. [Private host and pairing setup](OLIVER_PRIVATE_PAIRING.md)
3. Pair the phone and turn on alerts in the Claude tab. With Windows shut down and the phone on mobile data, run the checks below.

## Verify on the phone

| Case | Phone action | Pass condition |
| --- | --- | --- |
| Completion | Submit “Reply only with Oliver test complete” and background Oliver. | The phone receives a completion alert with the app in the background. Tapping it opens the submitted run and shows the answer. |
| Clarification | Submit “Draft an invitation for my event. Ask me for the date before drafting” and background Oliver. | The phone receives an input alert. Tapping it opens the question. Reply with the date, background the app again, and confirm the completion alert opens the same run. |
| Opt-out | Turn off alerts in Oliver. Submit a fresh completion prompt and background the app. | The answer appears in Recent runs without a new phone alert. |

Lock the phone during the waits and check the visible notification previews. They should omit the run name, prompt, clarification question, and answer.

## Delivery and recovery

Oliver saves the Claude run state and its queued alerts in a single database transaction. Pending alerts can survive a coordinator restart and expire after 15 minutes. The worker retries temporary failures, checks Expo receipts, and removes a registration when Expo reports that the token is unregistered. If the run has moved past a clarification before the worker sends the alert, Oliver skips that alert.

Device revocation removes its registration and queued work. Disconnecting the app tries to remove the phone alert registration. If the host is unreachable, the app can still remove saved access. Use the phone’s notification settings to silence alerts while disconnected, or revoke the device on the host. Alerts already in flight may still arrive.

## Verify without a Windows worker

With a disposable PostgreSQL database in `OLIVER_TEST_DATABASE_URL`, run this local acceptance test. It submits through the paired API, waits for both alerts without polling, and opens the same run after each alert. It checks the complete push payload and denies a different owner access to the run. Claude and Expo run as local fixtures. [Disposable database setup](../tests/faults/README.md)

```powershell
cargo test --locked -p oliver-coordinator --lib claude_phone_alerts_from_submission_without_windows_worker -- --ignored
```
