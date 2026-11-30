create schema oliver;

create table oliver.owner_cursor (
    owner_id uuid primary key,
    last_event bigint not null default 0 check (last_event >= 0)
);

create table oliver.tasks (
    owner_id uuid not null references oliver.owner_cursor (owner_id),
    task_id uuid not null default gen_random_uuid(),
    request_id uuid not null,
    origin_device_id uuid not null,
    executor_id uuid not null,
    kind text not null check (kind = 'open_notepad'),
    accepted_unix_ms bigint not null,
    expires_unix_ms bigint not null check (expires_unix_ms > accepted_unix_ms),
    primary key (owner_id, task_id),
    unique (owner_id, request_id)
);

create table oliver.task_events (
    owner_id uuid not null,
    cursor bigint not null check (cursor > 0),
    task_id uuid not null,
    kind text not null check (kind = 'accepted'),
    primary key (owner_id, cursor),
    foreign key (owner_id, task_id) references oliver.tasks (owner_id, task_id)
);

alter table oliver.owner_cursor enable row level security;
alter table oliver.owner_cursor force row level security;
create policy scope_owner_cursor on oliver.owner_cursor
    using (owner_id = nullif(current_setting('oliver.owner_id', true), '')::uuid);

alter table oliver.tasks enable row level security;
alter table oliver.tasks force row level security;
create policy scope_tasks on oliver.tasks
    using (owner_id = nullif(current_setting('oliver.owner_id', true), '')::uuid);

alter table oliver.task_events enable row level security;
alter table oliver.task_events force row level security;
create policy scope_task_events on oliver.task_events
    using (owner_id = nullif(current_setting('oliver.owner_id', true), '')::uuid);
