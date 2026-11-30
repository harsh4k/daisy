use std::io;

use oliver_coordinator::storage::{DeviceRole, TaskStore};
use sqlx::types::Uuid;

pub async fn run(args: &[String], store: Option<&TaskStore>) -> io::Result<()> {
    let store = store.ok_or_else(|| io::Error::other("Set OLIVER_DATABASE_URL first"))?;
    match args {
        [command] if command == "migrate" => {
            store
                .migrate()
                .await
                .map_err(|_| io::Error::other("Could not apply database migrations"))?;
        }
        [command, owner, role] if command == "enroll-device" => {
            let owner = parse_id(owner)?;
            let role = parse_role(role)?;
            let token = store
                .enroll_device(owner, role)
                .await
                .map_err(|_| io::Error::other("Could not enroll device"))?;
            println!("{}", token.encode());
        }
        [command, owner, role] if command == "issue-pairing" => {
            let invitation = store
                .issue_invitation(parse_id(owner)?, parse_role(role)?)
                .await
                .map_err(|_| io::Error::other("Could not issue pairing invitation"))?;
            println!(
                "{}",
                serde_json::to_string(&invitation).map_err(io::Error::other)?
            );
        }
        [command, owner, invitation, code] if command == "approve-pairing" => {
            let approved = store
                .approve_invitation(parse_id(owner)?, parse_id(invitation)?, code)
                .await
                .map_err(|_| io::Error::other("Could not approve pairing invitation"))?;
            if !approved {
                return Err(io::Error::other(
                    "No unexpired claim matched the confirmation code",
                ));
            }
        }
        [command, owner, device] if command == "revoke-device" => {
            let revoked = store
                .revoke_device(parse_id(owner)?, parse_id(device)?)
                .await
                .map_err(|_| io::Error::other("Could not revoke device"))?;
            if !revoked {
                return Err(io::Error::other(
                    "No active device matched the supplied IDs",
                ));
            }
        }
        _ => {
            return Err(io::Error::other(
                "Use migrate, enroll-device, issue-pairing, approve-pairing, or revoke-device",
            ));
        }
    }
    Ok(())
}

fn parse_id(value: &str) -> io::Result<Uuid> {
    Uuid::parse_str(value).map_err(|_| io::Error::other("Expected a UUID"))
}

fn parse_role(value: &str) -> io::Result<DeviceRole> {
    DeviceRole::parse(value).ok_or_else(|| io::Error::other("Unknown device role"))
}
