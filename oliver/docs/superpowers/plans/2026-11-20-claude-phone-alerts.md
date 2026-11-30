# Claude Phone Alerts Implementation Plan

Enable opt-in alerts from the always-on coordinator when Claude returns an answer or needs input. A paired phone taps an alert to see the current run.

1. Add owner-scoped registrations and a PostgreSQL outbox. Commit alerts in the same transaction as run results. Test duplicate completion, opt-out, and revocation against PostgreSQL.
2. Use the Expo Push Service from a single configured owner’s coordinator. Check send tickets and receipts, bound retries, and stop using unregistered tokens. Simulate Expo locally and inspect the exact payload and delivery state.
3. Add phone settings for opting in and out. Fetch the tapped run through the paired HTTPS API. Test the supported and unsupported UI states and export Android and iOS bundles.
4. Document host and native build setup. Verify the project locally and leave physical phone delivery for a configured Expo project.

An alert carries only its generic status, destination token, and opaque run and delivery identifiers. Expo delivery can be delayed or duplicated. The run history remains available while the host is reachable.
