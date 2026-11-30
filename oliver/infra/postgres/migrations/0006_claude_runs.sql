create table oliver.claude_runs (
    owner_id uuid not null references oliver.owner_cursor (owner_id),
    run_id uuid not null default gen_random_uuid(),
    request_id uuid not null,
    request_fingerprint bytea not null check (octet_length(request_fingerprint) = 32),
    title text not null check (char_length(title) between 1 and 80),
    state text not null check (state in ('running', 'completed', 'needs_input', 'incomplete', 'failed', 'outcome_unknown')),
    started_unix_ms bigint not null,
    deadline_unix_ms bigint not null check (deadline_unix_ms > started_unix_ms),
    output text check (char_length(output) <= 6000),
    provider_message_id text check (char_length(provider_message_id) <= 128),
    reason text check (char_length(reason) <= 80),
    assessment boolean,
    primary key (owner_id, run_id),
    unique (owner_id, request_id)
);

create index claude_runs_recent_by_owner
    on oliver.claude_runs (owner_id, started_unix_ms desc, run_id desc);
create index claude_runs_active_by_owner
    on oliver.claude_runs (owner_id, deadline_unix_ms)
    where state = 'running';

alter table oliver.claude_runs enable row level security;
alter table oliver.claude_runs force row level security;
create policy scope_claude_runs on oliver.claude_runs
    using (owner_id = nullif(current_setting('oliver.owner_id', true), '')::uuid);
