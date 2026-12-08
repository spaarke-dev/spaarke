# Task 023 - run admin endpoints and DLQ re-drive

FR-15 and design section 10.1 item 3. Group `/api/admin/intake` (policy `SystemAdmin`), in `Api/Admin/IntakeRunsAdminEndpoints.cs`.

## Placement Justification (bff-extensions, root section 11)

1. Existing: `Api/Admin/JobsEndpoints.cs` (a different id space: scheduled-job definitions) and `DeadLetterQueueService` (no production caller before this task).
2. Extension: a sibling group with the same policy, since the job endpoints do not address `sprk_processingjob` intake runs. `DeadLetterQueueService` is wired and extended with an allow-listed trailing `queueName`, not replaced. No new service, interface, DI registration or package.
3. Cost of doing nothing: a held or dead-lettered intake run cannot be seen or recovered by an operator, and a re-drive cannot be made safe against a finished run.

## Deviations from the POML

- The error extension is `errorCode` (ADR-019), as the POML constraint says; the criterion text said `reasonCode`. Used `errorCode`.
- Extra stable codes beyond the four named: `INTAKE_DLQ_NOT_REDRIVABLE`, `INTAKE_RUN_CHANGED`, `INTAKE_DLQ_REDRIVE_FAILED`, `INTAKE_INVALID_REQUEST`.
- Re-drive status: per-item outcomes in a 200. When every item was refused as terminal, the response is 409 `INTAKE_RUN_TERMINAL` carrying the per-item list (see Review fixes, finding 4). This reconciles the constraint ("refuse 409") with the per-item criterion.
- The re-drive body has a `queue` field (`jobs` default, `engine-requests`, `engine-completions`); sequence numbers are per queue.
- `DeadLetterQueueService`: trailing optional `queueName` on the four public methods (allow-list: jobs queue, `IntakePipeline:Engine:RequestQueueName`, `ServiceBus:IntakeEngineCompletionQueueName`; anything else throws before a receiver opens). Optional ctor parameter `IOptionsMonitor<IntakePipelineOptions>`. The `WrongQueue` guard is in the service, so it holds for every queue and every caller. No existing caller changes (the only reference was the DI registration).
- `IntakeRunStore`: admin column lists are separate from the orchestrator's `RunColumns`, so run processing does not depend on the 011 re-drive columns existing on a stamp.
- `IntakeRunTestBed.InMemoryDataverse` gained `RetrieveMultipleAsync(QueryExpression)` (Equal conditions, orders, paging) and stamps `createdon`; existing Intake tests (640 in the filtered run) still pass.

## Open items

- Receive-by-sequence-number on a dead-letter sub-queue was fixed in the review (see Review fixes, finding 1); it could not be verified against a live broker here.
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

## Review fixes

Five fix-now findings from the task 023 review, each with a test that failed before and passes after (the tests were written first and run against the unfixed code: 17 failed of 97; after the fixes 97 pass).

1. **Re-drive by sequence number on a real broker.** `ReceiveDeferredMessageAsync` throws `ServiceBusException` (`MessageNotFound`) for a message that was never deferred, and a dead-lettered message never is; the per-item catch swallowed it, so the peek-and-scan fallback never ran. It is now caught and falls through. The scan (`ReceiveBySequenceNumberAsync`) loops over batches of 50, up to 20 batches (1,000 messages; `DeadLetterQueueService.MaxScanMessages`), stopping at the target or an empty batch. Scanned messages stay locked until the scan ends (an abandoned message returns to the head of the DLQ, so abandoning per batch would receive the same ones again), then all but the target are abandoned. A target deeper than the bound is reported failed and stays in the DLQ. `FakeDlqServiceBus` now behaves as the broker does: `ReceiveDeferredMessageAsync` throws `MessageNotFound`, a batch receive locks what it returns, abandon and receiver disposal release. Tests: `Redrive_OfAHeldRun_*` and every re-drive test failed before (the fake throws, the old code reported "failed"), `Redrive_OfAMessageDeeperThanTheFirstScanBatch_IsFoundAndReDriven_AndTheOthersStayInTheDlq`, `Redrive_OfAMessageBeyondTheScanBound_FailsThatItem_AndSendsAndCompletesNothing`.
2. **Attempt reset.** A re-drive set `Attempt = 0`; the engine's `envelope.py` rejects `attempt < 1` (`bad_attempt`) and dead-letters it `InvalidFormat`. It is now 1, the `JobContract` default and what the dispatcher sends. No other caller: the service's only callers are the admin endpoint and the DI registration. Test: `Redrive_FromAnEngineQueue_GoesBackToThatQueue_NeverToTheJobsQueue` asserts `attempt >= 1` and, for the request queue, a C# port of the envelope checks (closed key set, required keys, job type, payload ids, subject and idempotency key); with `Attempt = 0` restored alone it fails on the attempt assertion.
3. **False "unavailable" for the engine queues.** `EngineRequestQueueName` read a name that has a default, so it was always set. It is now set only when `IntakePipeline:Engine:StagingBlobEndpoint` is (`IntakeEngineOptions.IsConfigured`, the dispatcher's gate); the completion queue was already gated by its own name. A stamp without the engine lists only the jobs queue, opens no engine receiver, logs nothing, and answers 503 `INTAKE_DLQ_UNAVAILABLE` "not configured" when an engine queue is named. Tests: `IntakeRunsAdminNoEngineContractTests` (new host fixture `IntakeAdminNoEngineHostFixture`) and `DeadLetterQueueServiceEngineQueueConfigurationTests`; the deployed case is the existing `ListDlq_ShowsOnlyIntakeMessages_*` (the default fixture now sets the staging endpoint).
4. **409 rule.** Now 409 `INTAKE_RUN_TERMINAL` only when every item was refused as terminal; any other mix is 200 with per-item outcomes. Code, route description and `BACKGROUND-JOBS-ADMIN-GUIDE.md` agree. Tests: `Redrive_OfSeveralTerminalRuns_Is409Terminal_WithEveryItemRefused`, `Redrive_OfATerminalRunAndAMessageThatFailedToSend_Is200WithPerMessageOutcomes_Not409`, `Redrive_OfATerminalRunAndAMissingMessage_Is200WithPerMessageOutcomes_Not409` (and the single-terminal theory stays 409).
5. **Comma lists.** `status` and `stage` containing `,` are 400 `INTAKE_INVALID_REQUEST` (`Enum.TryParse` read them as flag combinations: `status=completed,failed` was Failed). Tests: new rows of `ListRuns_WithAValueThatIsNotValid_Is400WithAStableErrorCode`.

Still open: the scan could not be verified against a live broker here (the fake now models the documented behaviour). Receive rights for the engine queues' DLQs and the 011 columns are still infra prerequisites (above).

## Re-check of the review fixes (2026-11-28): no F-class finding
Known limits (K):
- One scan per requested sequence number. A 50-item request against a DLQ of hundreds of messages runs many sequential abandons in one HTTP call and could pass the front-end timeout. The marker is already written, so a retry re-marks the run. Minimal fix if it is ever seen: one shared scan that collects every target.
- The bound is 20 receive calls, not a guaranteed 1,000 messages. The SDK may return short batches. It is safe: the item is reported failed and nothing is lost.
- Not exercised by tests: a fault mid-scan, an abandon that throws, and lock expiry. They are correct on reading, and the queue lock is 5 minutes.
- Complete failing after a successful send leaves a duplicate on retry. This is pre-existing; the job's idempotency key holds.
