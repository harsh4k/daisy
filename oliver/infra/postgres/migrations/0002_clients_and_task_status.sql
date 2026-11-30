create table oliver.devices (
    owner_id uuid not null references oliver.owner_cursor (owner_id),
    device_id uuid not null default gen_random_uuid(),
    role text not null check (role in ('owner_client', 'windows_executor')),
    token_digest bytea not null check (octet_length(token_digest) = 32),
    revoked_at timestamptz,
    primary key (owner_id, device_id)
);

alter table oliver.devices enable row level security;
alter table oliver.devices force row level security;
create policy scope_devices on oliver.devices
    using (owner_id = nullif(current_setting('oliver.owner_id', true), '')::uuid);

alter table oliver.tasks add column state text not null default 'waiting_for_device'
    check (state in ('waiting_for_device', 'cancelled', 'needs_input'));

create index waiting_tasks_expiry on oliver.tasks (owner_id, expires_unix_ms)
    where state in ('waiting_for_device', 'needs_input');

alter table oliver.task_events drop constraint task_events_kind_check;
alter table oliver.task_events add constraint task_events_kind_check
    check (kind in ('accepted', 'cancelled', 'blocked_device'));
