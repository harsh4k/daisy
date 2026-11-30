create table oliver.pairing_invitations (
    owner_id uuid not null references oliver.owner_cursor (owner_id),
    invitation_id uuid not null,
    role text not null check (role in ('owner_client', 'windows_executor')),
    invitation_digest bytea not null check (octet_length(invitation_digest) = 32),
    claim_digest bytea check (octet_length(claim_digest) = 32),
    expires_at timestamptz not null,
    approved_at timestamptz,
    device_id uuid,
    primary key (owner_id, invitation_id),
    foreign key (owner_id, device_id) references oliver.devices (owner_id, device_id),
    check (approved_at is null or claim_digest is not null),
    check (device_id is null or approved_at is not null)
);

alter table oliver.pairing_invitations enable row level security;
alter table oliver.pairing_invitations force row level security;
create policy scope_pairing_invitations on oliver.pairing_invitations
    using (owner_id = nullif(current_setting('oliver.owner_id', true), '')::uuid);
