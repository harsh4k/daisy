# Memory

PostgreSQL stores the canonical task and device records on the always-on host. The Windows worker keeps only the local attempt journal and device-specific evidence it needs to reconcile work. Keep content and access scopes explicit on every memory record.

| Memory | Contents and lifecycle |
| --- | --- |
| Working context | Current goal, steps and bounded excerpts needed for the task. Keep sensitive excerpts only for processing unless retention is enabled. |
| World state | Most recent known devices, capabilities, applications and account connection states. Every observation has a source, timestamp and freshness rule. Stale observations are unknown for decisions that require current state. |
| Episodic / experience | Task outcomes, failure categories, feedback and verification summaries. Store metadata and approved artifacts separately. |
| User preferences | Explicit owner choices such as preferred playback device or notification subjects. Show source and allow editing and removal. |
| Project / semantic | Authorized facts and documents. Start with metadata and direct lookup. Add pgvector only if retrieval evaluations show that it improves results. |
| Procedural | Approved, versioned skills and successful strategies. Keep proposed skill changes separate from published versions. |

Provide inspect, correct, delete and export controls as memory becomes user facing. Define retention for task data, artifacts and backups before storing real account content. Keep a minimal audit event when content is removed. Delete derived index entries alongside source content. Exclude credentials, unrelated messages and screen captures from automatic memory. Do not treat memory as a source of authority for current approvals.
