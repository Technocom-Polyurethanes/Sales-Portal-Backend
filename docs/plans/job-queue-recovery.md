# Durable background jobs and crash recovery

## Scope and evidence (Phase 0)

Five read-only investigations produced these findings:

| Area | Finding |
| --- | --- |
| Import commit | `ImportController.cs:56-63` -> `ImportService.cs:147-263`. Up to 5 MB / 5,000 rows, all rows plus target master data loaded into memory, applied in one implicit `SaveChanges` (`ImportService.cs:227`). The "already committed" guard at `:154-157` is a plain read with no lock. Crash before `:227` rolls everything back; crash after `:227` loses only the response and a retry returns stored counts. Concurrent double-commit can insert duplicate bank accounts (no unique constraint). |
| ERPNext sync | Does not exist. Only configuration/data fields (`WorkspaceSettings.cs:19-21`, `Customer.cs:12`, `Material.cs:12`) and `.env.example:21`. Nothing to queue. |
| Audit export | `AuditLogsController.cs:205-230` -> `AuditCsvResult.cs:13-46`: streamed `IAsyncEnumerable`, capped at 10,000 rows, flat memory, read-only. Keep synchronous. |
| Audit write / retention | `AuditWriteWorker.cs`, `AuditRetentionService.cs`: already `BackgroundService`, bounded batches, fresh scope per batch, same `AuditEntry.Id` on retry (PK-safe). Hard kill loses only the in-memory channel. Not request work. |
| Notification publish | `NotificationPublishWorker.cs`, `NotificationPublisher.cs`: already a bounded background worker; hard kill loses queued events; a committed inbox row survives. Job terminal notices must go through this storage/SSE system. |
| Offer writes | `OfferService.CreateAsync:330-422`, `ReviseAsync:511-574`. Sequence is `MAX(SerialNumber)` read before the transaction, `Reference` has no unique index; retries after a dropped connection create duplicates. Offer create/revise must stay synchronous, but need an `Idempotency-Key`. |
| Snapshot / PDF | Offer snapshot is written inside the offer transaction; PDF is frontend-only. Keep synchronous. |
| Frontend | No `/data-import` route (it is `/import`), no ERPNext sync UI, and **no TanStack Query** (`useAsyncData` + `queryCache` + SSE `live` instead). A read-only System Status `JobsCard` exists; there is no global jobs indicator. |

### Decisions

1. **Queue only import commit.** It is the only genuinely heavy, request-triggered write. Audit export is already streamed/capped; retention and notification publishing are already background workers; offer create/revise stay synchronous; ERPNext sync does not exist. These are deliberate deviations from the generic task wording, based on the code evidence above.
2. **Import commit is non-resumable and safe to restart from zero** because it is one transaction: either all rows and the batch status commit, or none do. The handler re-reads the batch rows on every attempt.
3. **Frontend polling uses the repo's existing `useAsyncData`/`queryCache` pattern, not TanStack Query**, because the package is not installed and adding a query library is a new dependency with no justification. Polling lives in a small `useJobPoll` hook with backoff and terminal-state cancellation. Live SSE updates refresh the jobs list through the existing `jobs` topic (new topic, no new transport).
4. **Offer idempotency lives on the offer row** (`idempotency_key`, unique, prefixed with the requesting user id) rather than in a separate request table. The key is therefore committed in the same transaction as the offer; there is no window where an offer is committed but its replay key is not. Keys are cleared by the retention worker after 30 days.
5. **A terminal notification row is inserted in the same transaction as the terminal job status**, then announced over the existing SSE path. If the process dies after commit but before announce, the row is still visible on next login. The `job.*` notification types explicitly include the job owner as recipient; the normal "never notify the actor" rule stays unchanged for every other type.
6. **Rollout flag:** `POST /api/import/{id}/commit` stays synchronous by default (`Jobs:QueueImportCommit=false`); the new frontend sends `?async=true` to request 202. After the frontend is deployed the flag can be flipped. This is why the backend must deploy first.

No new NuGet packages. No connection string or secret appears in code, tests, logs, or this plan.

## Schema (additive migration)

`background_jobs`:

- `id uuid pk`, `created_at timestamptz`, `updated_at timestamptz` (from `BaseEntity`)
- `type varchar(80)`, `status varchar(20)`, `payload jsonb`, `result jsonb`, `progress_percent int`, `progress_message varchar(250)`, `checkpoint jsonb`
- `attempt int`, `max_attempts int`, `idempotency_key varchar(200)`, `created_by_user_id uuid` (FK users, restrict)
- `queued_at timestamptz`, `started_at`, `finished_at`, `locked_by varchar(100)`, `lease_expires_at`, `last_heartbeat_at`, `next_attempt_at`
- `error_code varchar(60)`, `error_message varchar(500)`, `resumable bool`, `cancel_requested bool`
- indexes: `(status, next_attempt_at)`, `(created_by_user_id, created_at desc)`, partial unique `(created_by_user_id, type, idempotency_key)` where key is not null, partial index on `(status, lease_expires_at)` where status = `Running`.
- check constraints on status, attempt >= 0, progress between 0 and 100.

`offers.idempotency_key varchar(200)` + partial unique index. `idempotency_keys` table is **not** needed: jobs use their own unique key; offers carry theirs in the same transaction.

Representative DDL (EF migration emits the equivalent):

```sql
CREATE TABLE background_jobs (
    id uuid PRIMARY KEY,
    type varchar(80) NOT NULL,
    status varchar(20) NOT NULL,
    payload jsonb NOT NULL DEFAULT '{}'::jsonb,
    result jsonb NULL,
    progress_percent integer NOT NULL DEFAULT 0,
    progress_message varchar(250) NULL,
    checkpoint jsonb NULL,
    attempt integer NOT NULL DEFAULT 0,
    max_attempts integer NOT NULL DEFAULT 3,
    idempotency_key varchar(200) NULL,
    created_by_user_id uuid NOT NULL REFERENCES users(id) ON DELETE RESTRICT,
    created_at timestamptz NOT NULL DEFAULT now(),
    updated_at timestamptz NOT NULL DEFAULT now(),
    queued_at timestamptz NOT NULL DEFAULT now(),
    started_at timestamptz NULL,
    finished_at timestamptz NULL,
    locked_by varchar(100) NULL,
    lease_expires_at timestamptz NULL,
    last_heartbeat_at timestamptz NULL,
    next_attempt_at timestamptz NOT NULL DEFAULT now(),
    error_code varchar(60) NULL,
    error_message varchar(500) NULL,
    resumable boolean NOT NULL DEFAULT false,
    cancel_requested boolean NOT NULL DEFAULT false,
    CONSTRAINT ck_background_jobs_status CHECK (status IN
        ('Queued','Running','Succeeded','Failed','Cancelled','Retrying','Interrupted')),
    CONSTRAINT ck_background_jobs_attempt CHECK (attempt >= 0),
    CONSTRAINT ck_background_jobs_progress CHECK (progress_percent BETWEEN 0 AND 100)
);
CREATE INDEX ix_background_jobs_claim ON background_jobs (status, next_attempt_at);
CREATE INDEX ix_background_jobs_owner ON background_jobs (created_by_user_id, created_at DESC);
CREATE INDEX ix_background_jobs_leases ON background_jobs (status, lease_expires_at)
    WHERE status = 'Running';
CREATE UNIQUE INDEX ux_background_jobs_idempotency
    ON background_jobs (created_by_user_id, type, idempotency_key)
    WHERE idempotency_key IS NOT NULL;
ALTER TABLE offers ADD COLUMN idempotency_key varchar(200) NULL;
CREATE UNIQUE INDEX ux_offers_idempotency ON offers (idempotency_key)
    WHERE idempotency_key IS NOT NULL;
```

## State machine

| From | To | Trigger |
| --- | --- | --- |
| Queued | Running | atomic claim |
| Retrying | Running | atomic claim after `next_attempt_at` |
| Running | Succeeded | handler completed |
| Running | Failed | permanent error or attempts exhausted |
| Running | Cancelled | handler observed `cancel_requested` |
| Running | Interrupted | recovery found expired lease/heartbeat |
| Interrupted | Retrying | resumable (checkpoint kept) or safe restart-from-zero (checkpoint cleared), attempts left |
| Interrupted | Failed | not resumable/unsafe or attempts exhausted; `error_code=interrupted` |
| Queued / Retrying | Cancelled | user cancel before start |
| Failed | Queued | explicit retry of a retryable failure, attempt reset, errors cleared |

All other transitions are rejected by `JobState.EnsureTransition` and logged. `Interrupted` is transient: recovery resolves it within the same transaction. Exactly one terminal notification is written by the transition to `Succeeded`/`Failed`/`Cancelled`; retries write none.

## Failure matrix

| Operation | Crash point | Outcome |
| --- | --- | --- |
| Import commit (queued) | before claim | job stays Queued, picked up on next start |
| Import commit | during handler transaction | DB rolls back; lease expires; recovery schedules Retrying from zero; no partial rows |
| Import commit | after data commit, before terminal status | single transaction includes data + status + notification; all or nothing |
| Import commit | after terminal commit, before live announce | inbox row persisted; user sees it next login; live toast may be missed |
| Import commit | graceful shutdown | cancel token rolls back work; checkpoint (null) persisted; lease released; Retrying with `next_attempt_at=now` |
| Offer create/revise | before commit | no offer, no serial burned |
| Offer create/revise | after commit, before response | retry with same `Idempotency-Key` returns the committed offer/revision, no duplicate, no extra serial |
| Audit export | any point | read-only; no data change; audit row best-effort |
| Notification publish | before row insert | event lost (unchanged existing behaviour); job terminal notice is written in the job transaction, so it is not lost |
| Retention cleanup | mid-run | partial deletes; next daily run continues; idempotent |
| Worker loop | transient DB error | retried with backoff; hosted service stays alive |

There is no chunked handler yet, so the "chunk work + checkpoint in one transaction" rule is enforced structurally: the only handler is all-or-nothing. New chunked handlers must call `IJobProgress.SaveCheckpointAsync` with the same `DbContext` transaction that writes their rows.

## API

- `POST /api/import/{id}/commit?async=true`: `202 { jobId, status: "Queued", statusUrl: "/api/jobs/{id}" }`. Without `async=true` the existing `200 ImportCommitResultDto` behaviour remains until `Jobs:QueueImportCommit=true`.
- `GET /api/jobs?page=1&pageSize=50`: paged `JobDto[]`; owner only, Admin sees all.
- `GET /api/jobs/{id}`: `JobDto` with `canCancel`/`canRetry` and safe `errorCode`/`errorMessage`.
- `POST /api/jobs/{id}/cancel`: `202`; queued jobs become Cancelled immediately, running jobs set `cancel_requested`.
- `POST /api/jobs/{id}/retry`: `202`; Failed + retryable only; resets the same job.
- `POST /api/offers` and `POST /api/offers/{id}/revise` accept `Idempotency-Key`.

`JobDto` never includes payload, checkpoint, stack traces, or connection details.

## Options (appsettings, safe defaults)

`Jobs:MaxConcurrent=1` (max 2), `Jobs:LeaseSeconds=60`, `Jobs:HeartbeatSeconds=15`, `Jobs:RecoveryIntervalSeconds=30`, `Jobs:IdlePollSeconds=2` (grows to 30 with jitter), `Jobs:MaxAttempts=3`, `Jobs:MaxRowsPerChunk=200`, `Jobs:MaxUploadBytes=5242880`, `Jobs:MaxQueueDepthPerUser=20`, `Jobs:RetentionDays=30`, `Jobs:QueueImportCommit=false`.

Queue depth over the per-user cap returns `429` with `error_code=queue_full`.

## Rollout and rollback

1. Deploy backend (migration runs at startup when `Database:AutoMigrate=true`). Verify worker heartbeat and queue depth on System status.
2. Deploy frontend (it requests `?async=true`).
3. Optionally set `Jobs:QueueImportCommit=true` so all commit requests are queued.
4. Rollback: set the flag back to `false` and redeploy the previous frontend; the new table/column are additive and unused by old code. Keep the migration applied (no destructive rollback).

## Tests and verification

Backend (local Postgres only, via `SALES_PORTAL_TEST_DB_CONNECTION_STRING`): atomic claim, lease expiry resume, crash between chunk and checkpoint, whole-transaction import rollback then rerun, graceful shutdown, max attempts + one notification, transient error retry, concurrency/queue-depth/upload limits, offer idempotency, ownership checks.

Frontend: every status renders, polling stops on terminal, unreachable API does not mark failed, failed state shows retry, draft survives failed save, Arabic strings present.

Commands: `dotnet build`, `dotnet test`, `pnpm typecheck`, `pnpm test`, `pnpm build`.
