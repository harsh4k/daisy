create table oliver.claude_push_devices (
    owner_id uuid not null,
    device_id uuid not null,
    token text not null check (length(token) between 22 and 128),
    primary key (owner_id, device_id),
    unique (owner_id, token),
    foreign key (owner_id, device_id) references oliver.devices (owner_id, device_id)
);

create table oliver.claude_push_outbox (
    owner_id uuid not null,
    alert_id uuid not null default gen_random_uuid(),
    device_id uuid not null,
    run_id uuid not null,
    turn integer not null check (turn between 1 and 4),
    kind text not null check (kind in ('completed', 'needs_input')),
    available_at timestamptz not null default statement_timestamp(),
    expires_at timestamptz not null default (statement_timestamp() + interval '15 minutes'),
    lease_id uuid,
    attempts integer not null default 0 check (attempts between 0 and 5),
    receipt text check (length(receipt) between 1 and 128),
    primary key (owner_id, alert_id),
    unique (owner_id, device_id, run_id, turn),
    foreign key (owner_id, device_id) references oliver.claude_push_devices (owner_id, device_id) on delete cascade,
    foreign key (owner_id, run_id) references oliver.claude_runs (owner_id, run_id) on delete cascade
);

create index claude_push_ready on oliver.claude_push_outbox (owner_id, available_at, alert_id);
create index claude_push_expiry on oliver.claude_push_outbox (owner_id, expires_at);
create index claude_push_run on oliver.claude_push_outbox (owner_id, run_id);

alter table oliver.claude_push_devices enable row level security;
alter table oliver.claude_push_devices force row level security;
create policy scope_claude_push_devices on oliver.claude_push_devices
    using (owner_id = nullif(current_setting('oliver.owner_id', true), '')::uuid);

alter table oliver.claude_push_outbox enable row level security;
alter table oliver.claude_push_outbox force row level security;
create policy scope_claude_push_outbox on oliver.claude_push_outbox
    using (owner_id = nullif(current_setting('oliver.owner_id', true), '')::uuid);
