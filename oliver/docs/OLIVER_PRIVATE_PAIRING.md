# Private transport and device pairing

The coordinator supports verified HTTPS for clients and TLS gRPC for the outbound Windows worker. Pairing endpoints are available only in TLS mode. Local loopback HTTP remains available in the separate development mode.

## Plan the private host

Use a host that stays on when the laptop is off. Configure a Tailscale address on that host and a trusted server certificate for its full DNS name. Supply the complete certificate chain. Restrict both listeners on the actual Tailscale interface with the host firewall and tailnet grants. The coordinator rejects wildcard, ordinary LAN, and public bind addresses. Its IP check does not identify which interface owns the address or replace the firewall.

Set these values on the coordinator before starting it. The example name is a placeholder. Its certificate must match the actual configured name used by clients.

| Environment variable | Value |
| --- | --- |
| `OLIVER_BIND_IP` | The host's Tailscale IP. Loopback is suitable for fixtures. |
| `OLIVER_TLS_CERT_FILE` and `OLIVER_TLS_KEY_FILE` | Read-only paths for the trusted PEM chain and private key. |
| `OLIVER_HTTPS_PORT` | Defaults to 443. Bind with narrowly scoped service privileges on Linux. |
| `OLIVER_WORKER_TLS_PORT` | Defaults to 8443. |
| `OLIVER_DATABASE_URL` | Private PostgreSQL connection. Run `oliver-coordinator migrate` before starting the server. |

Leave `OLIVER_LOCAL_PORT` and `OLIVER_LOCAL_WORKER_PORT` unset on the TLS host. Stage and validate renewed material, then restart the Rust service to load it. The worker reconnects using TLS, and any interrupted permitted action follows the usual reconciliation rules.

On Windows set `OLIVER_WORKER_URL` to the trusted HTTPS origin, for example `https://oliver.example.ts.net:8443`. The worker verifies the certificate using Windows trust roots and does not fall back to plaintext. A separate fixture CA is allowed only for loopback TLS.

## Pair a device

1. At the host console run `oliver-coordinator issue-pairing <owner-uuid> owner_client`. This returns an invitation JSON object. For a worker use `windows_executor`. The invitation expires in ten minutes and can be claimed by one client.
2. Transfer the invitation privately. Configure the device with the verified HTTPS base URL separately. The client generates 32 random bytes using its OS cryptographic random generator, hex-encodes them as `claim_secret`, and adds that field to the decoded invitation object.
3. The client sends that object to `POST /v1/pairing/claim`. It displays the returned confirmation code. Retrying with the same secret returns the same code. A different claim or role fails.
4. At the host console compare the displayed code and run `oliver-coordinator approve-pairing <owner-uuid> <invitation-uuid> <displayed-code>`. Before approving, verify the requesting device is yours.
5. The device sends the same object to `POST /v1/pairing/complete`. It gets `202` while waiting for approval and receives the credential after approval. Until the invitation expires, repeating the same completion restores the same active credential. Revocation blocks completion retries for that device.

Only the invitation and claim holders can complete the handshake. Keep both secrets and the result out of URLs, logs, and shared clipboard services. A phone app should keep the claim secret in platform secure storage until pairing finishes, then replace it with the device credential. The database stores secret digests. Revoke from the host console with `oliver-coordinator revoke-device <owner-uuid> <device-uuid>`.

The Expo app implements this sequence in its host address, invitation, and approval screens. Use the [phone app instructions](../README.md#phone-app) to load it on a device. The real phone and cellular route still require deployment validation. [Fault tests](../tests/faults/README.md) exercise the protocol with a simulated client and an optional real Windows worker.
