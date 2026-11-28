# Task 023 - run admin endpoints and DLQ re-drive

FR-15 and design section 10.1 item 3. Group `/api/admin/intake` (policy `SystemAdmin`), in `Api/Admin/IntakeRunsAdminEndpoints.cs`.

## Placement Justification (bff-extensions, root section 11)

1. Existing: `Api/Admin/JobsEndpoints.cs` (a different id space: scheduled-job definitions) and `DeadLetterQueueService` (no production caller before this task).
2. Extension: a sibling group with the same policy, since the job endpoints do not address `sprk_processingjob` intake runs. `DeadLetterQueueService` is wired and extended with an allow-listed trailing `queueName`, not replaced. No new service, interface, DI registration or package.
3. Cost of doing nothing: a held or dead-lettered intake run cannot be seen or recovered by an operator, and a re-drive cannot be made safe against a finished run.

## Deviations from the POML

- The error extension is `errorCode` (ADR-019), as the POML constraint says; the criterion text said `reasonCode`. Used `errorCode`.
- Extra stable codes beyond the four named: `INTAKE_DLQ_NOT_REDRIVABLE`, `INTAKE_RUN_CHANGED`, `INTAKE_DLQ_REDRIVE_FAILED`, `INTAKE_INVALID_REQUEST`.
- Re-drive status: per-item outcomes in a 200. When nothing was re-driven and at least one item was refused as terminal, the response is 409 `INTAKE_RUN_TERMINAL` carrying the per-item list. This reconciles the constraint ("refuse 409") with the per-item criterion.
- The re-drive body has a `queue` field (`jobs` default, `engine-requests`, `engine-completions`); sequence numbers are per queue.
- `DeadLetterQueueService`: trailing optional `queueName` on the four public methods (allow-list: jobs queue, `IntakePipeline:Engine:RequestQueueName`, `ServiceBus:IntakeEngineCompletionQueueName`; anything else throws before a receiver opens). Optional ctor parameter `IOptionsMonitor<IntakePipelineOptions>`. The `WrongQueue` guard is in the service, so it holds for every queue and every caller. No existing caller changes (the only reference was the DI registration).
- `IntakeRunStore`: admin column lists are separate from the orchestrator's `RunColumns`, so run processing does not depend on the 011 re-drive columns existing on a stamp.
- `IntakeRunTestBed.InMemoryDataverse` gained `RetrieveMultipleAsync(QueryExpression)` (Equal conditions, orders, paging) and stamps `createdon`; existing Intake tests (640 in the filtered run) still pass.

## Open items

- Receive-by-sequence-number on a dead-letter sub-queue (the existing service tries `ReceiveDeferredMessageAsync` first, then scans) is unchanged and could not be verified against a live broker here.
- Infra, not done: the BFF identity needs receive rights on the two engine queues for their DLQs; the 011 re-drive columns must exist on the stamp before the admin reads work there.
- No admin UI (out of scope).

## Verification

- Seeding proof: with the terminal check removed from `IntakeRunStore.RecordRedriveAsync`, 8 of the 50 new tests failed (the terminal theory in the contract tests, the finished-run marker theory, the terminal-during-retry test, the mixed per-item test); restored, 50 pass.
- Publish size: see below.

## Publish size (CLAUDE.md section 10)

`dotnet publish src/server/api/Sprk.Bff.Api -c Release`, measured on a fresh `origin/master` worktree, on the branch commit before this task, and on the branch with this task. "Zip" is `Compress-Archive -CompressionLevel Optimal` over the publish output (the task 011 method).

| Build | Loose bytes | Zip bytes |
|---|---|---|
| origin/master | 145,210,295 | 43,848,027 (41.82 MB) |
| branch before task 023 | 145,348,439 | 43,892,022 (41.86 MB) |
| branch with task 023 | 145,451,723 | 43,921,990 (41.89 MB) |

Task 023 adds 29,968 zipped bytes (0.03 MB); the branch as a whole is +0.07 MB over master (it carries the earlier intake tasks). Well under the +5 MB, 55 MB and 60 MB thresholds. No package added.
