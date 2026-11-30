# Always-on host for Oliver

A small Linux virtual server gives the Android app somewhere to reach when the laptop is shut down. It runs Oliver’s coordinator, PostgreSQL, and the notification worker. Claude generates answers through its API. Windows actions wait for the laptop to reconnect. Phone transcription can run on the host after a separate CPU and memory check.

## Create an Oracle Always Free host

Use one **Oracle Cloud Infrastructure Always Free** instance in your account’s home region. OCI is Oracle’s cloud platform. If you are opening an account in India, check which of its Mumbai and Hyderabad regions the signup console offers. Always Free compute can be created only in the home region, and spare Arm capacity depends on the region. Oracle may ask for a card for identity verification during signup. [Oracle Free Tier signup](https://www.oracle.com/cloud/free/), [Oracle Free Tier terms](https://docs.oracle.com/en-us/iaas/Content/FreeTier/freetier.htm), [OCI regions](https://docs.oracle.com/en-us/iaas/Content/General/Concepts/regions.htm)

In the OCI console, open **Compute → Instances → Create instance** and use these settings.

| Setting | Pilot selection |
| --- | --- |
| Account and region | Free Tier account, in its home region |
| Shape | `VM.Standard.A1.Flex`, labeled **Always Free eligible** |
| CPU and memory | 2 OCPUs and 6 GB RAM. An OCPU is Oracle’s unit for a CPU core. |
| Image | Standard Canonical Ubuntu 24.04 LTS for **Arm64**, eligible for Always Free |
| Storage | One 50 GB boot volume, within the tenancy’s shared Always Free storage allowance |
| First SSH connection | Your SSH public key, an ephemeral public IPv4 in a public subnet with an Internet Gateway, and TCP 22 limited to the administrator’s IP |

Running this VM continuously for 31 days uses 1,488 OCPU-hours and 4,464 GB-hours of memory. Oracle lists 1,500 OCPU-hours, 9,000 GB-hours, and 200 GB of block storage in the shared Always Free allowance. Check the tenancy’s remaining allowance and the launch estimate before creating the VM. Keep the account on Free Tier and choose Always Free resources. If Oracle reports insufficient capacity, try **1 OCPU and 4 GB** for the coordinator and PostgreSQL pilot, or retry when capacity changes. Oracle can reclaim idle instances. Keep a database backup outside the instance before relying on it. [Oracle Always Free limits](https://docs.oracle.com/en-us/iaas/Content/FreeTier/freetier_topic-Always_Free_Resources.htm), [Ubuntu platform images](https://docs.oracle.com/en-us/iaas/Content/Compute/References/images.htm)

The free VM covers hosting. Claude API calls have their own usage costs. You can verify private HTTPS, pairing, and task storage before adding Claude credentials. Start phone speech after the base pilot passes and check its latency on the actual Arm VM. [Claude API pricing](https://platform.claude.com/docs/en/about-claude/pricing), [CTranslate2 Arm64 support](https://github.com/OpenNMT/CTranslate2/blob/master/docs/installation.md)

## Prepare the server

1. Review every OCI security list and network security group attached to the instance. Replace any broad SSH rule with the administrator’s IP during setup. Keep Oliver’s ports 443 and 8443 and PostgreSQL’s port 5432 closed on the public firewall. Install Tailscale on the server, Android, and Windows. Join the same private network and restrict access with tailnet grants and host firewall rules. Allow Android and Windows on the host’s tailnet HTTPS port 443, and allow Windows on its gRPC port 8443. Test administrative access over the tailnet before removing the public SSH rule. [OCI security rules](https://docs.oracle.com/en-us/iaas/Content/Security/Concepts/security_core_services.htm), [Tailscale grants](https://tailscale.com/docs/reference/syntax/grants)
2. Enable MagicDNS and HTTPS certificates in the Tailscale admin console. Use a neutral server name because the full name appears in the public Certificate Transparency log. Record the full `.ts.net` name and the server’s IPv4 address from `tailscale ip -4`. [Tailscale HTTPS](https://tailscale.com/docs/how-to/set-up-https-certificates)
3. Copy the Oliver Linux source archive to the server over SSH and extract it in your own directory. On the Ubuntu instance, `uname -m` should print `aarch64`. Install the compiler packages below and install Rust through Rustup for your SSH user. The repository’s `rust-toolchain.toml` selects the build version. Build from source on the VM so the executable matches its Arm64 architecture. [Rustup](https://rustup.rs/)

```bash
sudo apt update
sudo apt install build-essential ca-certificates curl openssl postgresql-common
sudo /usr/share/postgresql-common/pgdg/apt.postgresql.org.sh
sudo apt install postgresql-18 postgresql-client-18
cargo build --locked --release -j 1 -p oliver-coordinator
sudo install -m 0755 target/release/oliver-coordinator /usr/local/bin/oliver-coordinator
```

PostgreSQL 18 matches the local test fixture. Run the build with one Cargo job to limit peak memory on the pilot VM. Keep PostgreSQL on loopback. Create an ordinary database role so PostgreSQL continues to enforce Oliver’s owner-scoped row policies. [PostgreSQL Ubuntu packages](https://www.postgresql.org/download/linux/ubuntu/)

```bash
sudo -u postgres createuser --pwprompt --no-superuser --no-createdb --no-createrole oliver
sudo -u postgres createdb --owner=oliver oliver
sudo adduser --system --group --no-create-home oliver
sudo install -d -m 0750 -o root -g oliver /etc/oliver /etc/oliver/tls
sudo install -m 0600 infra/host/coordinator.env.example /etc/oliver/coordinator.env
sudoedit /etc/oliver/coordinator.env
```

Use a long random hex password in the database prompt and the database URL. Fill in the Tailscale IPv4 address. Set the Claude API key and model together. Choose one owner UUID for paired clients and reuse that UUID as `OLIVER_PUSH_OWNER_ID` when adding Expo push. Keep the secret environment file on the server.

## Install TLS and start Oliver

Replace the example hostname, then run this in Bash. The certificate chain and key go in one directory. The final symlink switch points Oliver to the validated pair. On later renewals, retain the previous directory until the new pair passes the HTTPS check. [Tailscale certificate renewal](https://tailscale.com/docs/how-to/set-up-https-certificates)

```bash
(
  set -euo pipefail
  oliver_dns='oliver.example.ts.net'
  tls_dir=$(sudo mktemp -d /etc/oliver/tls/generation.XXXXXX)
  sudo tailscale cert --cert-file "$tls_dir/cert.pem" --key-file "$tls_dir/key.pem" "$oliver_dns"
  sudo openssl verify -verify_hostname "$oliver_dns" \
    -CAfile /etc/ssl/certs/ca-certificates.crt -untrusted "$tls_dir/cert.pem" "$tls_dir/cert.pem"
  cert_key=$(sudo openssl x509 -in "$tls_dir/cert.pem" -pubkey -noout)
  private_key_public=$(sudo openssl pkey -in "$tls_dir/key.pem" -pubout)
  test "$cert_key" = "$private_key_public"
  sudo chown -R root:oliver "$tls_dir"
  sudo chmod 0750 "$tls_dir"
  sudo chmod 0640 "$tls_dir/cert.pem" "$tls_dir/key.pem"
  sudo ln -s "$(basename "$tls_dir")" "$tls_dir.link"
  sudo mv -Tf "$tls_dir.link" /etc/oliver/tls/current
)
```

```bash
oliver_admin() {
  sudo systemd-run --wait --pipe --collect --quiet \
    --property=User=oliver --property=Group=oliver \
    --property=EnvironmentFile=/etc/oliver/coordinator.env \
    /usr/local/bin/oliver-coordinator "$@"
}
oliver_admin migrate
sudo install -m 0644 infra/host/oliver-coordinator.service /etc/systemd/system/oliver-coordinator.service
sudo systemd-analyze verify /etc/systemd/system/oliver-coordinator.service
sudo systemctl daemon-reload
sudo systemctl enable --now oliver-coordinator
```

From a paired-network client, check `https://<your-tailnet-host>/healthz` and `/readyz`. Run `oliver_admin issue-pairing <owner-uuid> owner_client` and follow [private pairing](OLIVER_PRIVATE_PAIRING.md) to approve the Android phone. Add Expo and Firebase credentials using the [Android alert guide](OLIVER_CLAUDE_ALERTS.md). Restart the coordinator after changing its credential file.

## Qualify the pilot

- **Availability** · With Windows shut down and Android on mobile data, check that a Claude answer and clarification both open from their lock-screen alerts. Try a Windows launch separately and confirm the task waits for the laptop.
- **Network exposure** · From outside the tailnet, verify that the public IP cannot reach ports 443, 8443 or 5432. On the tailnet, verify Android can reach HTTPS and has no gRPC access. Pair the Windows worker only after these checks pass.
- **Restart and storage** · Reboot the server and verify the phone reconnects and retains run history. Check available disk and memory, and test restoring a PostgreSQL backup to a disposable database before relying on the service.
- **Speech capacity** · Start the [phone speech service](../VOICE.md#prepare-the-speech-service) when the base pilot passes. Measure transcription and alert delivery on the same VM before deciding whether to keep co-hosting speech.
- **Renewal** · The current deployment uses certificate files. Before relying on unattended alerts, schedule and test rotation and a service restart before expiry. Check the new HTTPS certificate from Android after rotation. If it fails, restore the previous symlink target and restart again. Back up PostgreSQL before coordinator upgrades and keep the prior binary available for a compatible rollback.
