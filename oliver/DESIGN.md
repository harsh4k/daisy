# Oliver design

Oliver is a private Windows controller. Pairing should make it clear which host the phone trusts. The task console should show where a request goes, whether the host accepted it, and what Windows actually verified.

## Color

| Role | Token | Value |
| --- | --- | --- |
| Ground | canvas | `#101310` |
| Panel | surface | `#191D18` |
| Input and inset | inset | `#131713` |
| Rule | border | `#333B31` |
| Ink | ink | `#F0F3EA` |
| Secondary text | muted | `#ADB8AA` |
| Main action and focus | accent | `#D0F69B` |
| Text on accent | accentInk | `#17200F` |
| Error | danger | `#FFB6A7` |
| Pending | pending | `#F0CE90` |

The muted olive surfaces keep focus on one lime action. Use ink for main text. Use status colors only on actual reported states.

## Type and layout

- Use Segoe UI on desktop web and the platform system face on native. Use Consolas, Menlo, or the native monospace face for codes, timestamps, and compact labels.
- Use 13, 16, 22, 36, and 52 for text sizes. Body uses 16/24. Use at most one display headline per screen.
- Spacing scale is 4, 8, 12, 16, 24, 32, 48, 64, 96. Panel corners use 20, fields use 12, and status indicators use a pill. Main controls are at least 48 points high.
- Frame content within 1120 points. Wide pairing views use a left summary and right form. Narrow views stack them. Keep the pairing action visible without relying on a decoration.
- Panels have simple borders and no shadows. The route diagram identifies phone and laptop. It is a diagram, not an online indicator.

## Interaction and copy

Use a persistent label for every input, a visible focus state, and clear neutral text for unknown or waiting outcomes. Pairing is one primary action per stage. In the console, keep the command and its activity in view. On connection loss, retain the last known status and say it may be stale. Never claim an app opened before Windows verifies it.

Keep spoken task status opt-in with a readout control on the task row. The control becomes **Stop reading** during playback. Keep the written status visible during speech and after audio errors.

Keep **Auto-read voice results** off until the user enables it in Recent tasks. The setting applies to new voice requests on this device. Start playback from a fresh host update while the app is open, and wait for an active recording or readout to finish.

Use the paired app’s Windows and Claude tabs to keep the two destinations visible. In Claude, show the run status beside its name. Place the phrase-check result beside the answer so users can distinguish provider completion from Oliver’s check.

Use actual command and activity data. Raycast's shortcut model informed the explicit command button, and Linear's activity view informed the chronological, compact task rows. Oliver uses its own layout and visual identity.
