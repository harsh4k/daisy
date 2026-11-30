alter table oliver.claude_runs
    add column turn integer not null default 1 check (turn between 1 and 4),
    add column reply_context text check (
        reply_context is null or (state = 'needs_input' and turn < 4 and octet_length(reply_context) <= 200000)
    );

create table oliver.claude_followups (
    owner_id uuid not null,
    run_id uuid not null,
    request_id uuid not null,
    request_fingerprint bytea not null check (octet_length(request_fingerprint) = 32),
    primary key (owner_id, request_id),
    foreign key (owner_id, run_id) references oliver.claude_runs (owner_id, run_id)
);

alter table oliver.claude_followups enable row level security;
alter table oliver.claude_followups force row level security;
create policy scope_claude_followups on oliver.claude_followups
    using (owner_id = nullif(current_setting('oliver.owner_id', true), '')::uuid);
