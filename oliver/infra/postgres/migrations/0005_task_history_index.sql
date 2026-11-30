create index tasks_recent_by_owner
    on oliver.tasks (owner_id, accepted_unix_ms desc, task_id desc);
