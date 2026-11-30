create table oliver.worker_sessions (
    owner_id uuid not null,
    device_id uuid not null,
    generation bigint not null check (generation > 0),
    coordinator_id uuid not null,
    ready_until_unix_ms bigint not null default 0,
    primary key (owner_id, device_id),
    foreign key (owner_id, device_id) references oliver.devices (owner_id, device_id)
);

create table oliver.attempts (
    owner_id uuid not null,
    task_id uuid not null,
    attempt_id uuid not null default gen_random_uuid(),
    generation bigint not null check (generation > 0),
    lease_until_unix_ms bigint not null,
    permit_id uuid unique,
    start_until_unix_ms bigint,
    outcome text,
    evidence_id uuid,
    primary key (owner_id, attempt_id),
    foreign key (owner_id, task_id) references oliver.tasks (owner_id, task_id),
    check ((permit_id is null) = (start_until_unix_ms is null))
);

alter table oliver.worker_sessions enable row level security;
alter table oliver.worker_sessions force row level security;
create policy scope_worker_sessions on oliver.worker_sessions
    using (owner_id = nullif(current_setting('oliver.owner_id', true), '')::uuid);

alter table oliver.attempts enable row level security;
alter table oliver.attempts force row level security;
create policy scope_attempts on oliver.attempts
    using (owner_id = nullif(current_setting('oliver.owner_id', true), '')::uuid);

alter table oliver.tasks add column active_attempt_id uuid;
alter table oliver.tasks add column result text;
alter table oliver.tasks add foreign key (owner_id, active_attempt_id)
    references oliver.attempts (owner_id, attempt_id);
alter table oliver.tasks drop constraint tasks_state_check;
alter table oliver.tasks add constraint tasks_state_check
    check (state in ('waiting_for_device', 'leased', 'executing', 'needs_input',
                     'cancel_requested', 'cancelled', 'succeeded', 'outcome_unknown'));

create index waiting_by_executor on oliver.tasks (owner_id, executor_id, accepted_unix_ms, task_id)
    where state = 'waiting_for_device';

alter table oliver.task_events drop constraint task_events_kind_check;
alter table oliver.task_events add constraint task_events_kind_check
    check (kind in ('accepted', 'cancelled', 'blocked_device', 'leased', 'started', 'requeued',
                    'cancel_requested', 'succeeded', 'outcome_unknown', 'needs_input'));
