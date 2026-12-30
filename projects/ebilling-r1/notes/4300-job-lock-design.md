# Job processing lock: #4300 and #984 in one PR

Agreed with uac-r2 on 2026-12-30 (they review: one Opus pass, complete run, full SHA). Code: `Services/Jobs/IdempotencyService.cs`; model: `Infrastructure/Scheduling/RedisScheduledJobLease.cs`.

## The lock
- One atomic Redis take. Takeover, renewal and owner release compare the exact old value in Redis. The one-minute takeover rule stays.
- New key name (today's key is a Redis hash; a string read on it is a type error). Take, renew, release and `IsProcessingLockHeldAsync` move together; update `SystemCacheKeys` and the tests that spell the key.
- Old and new builds don't see each other's locks, also on a way back: say so in the PR for the release coordinator.
- In-process lock only for hosts with Redis switched off, registered as the scheduler's lease does it, never as a fallback for a fault. Tests that play two instances (Issue1086, the relocator) share one store object.
- Give an owner to the six callers without one, and remove that overload: CoreAncestorStampReconciliationJob, ExternalAccessReconciliationJob, GrantExpiryReminderJob, TodoAssigneeOwnerReconciliationJob, RagIndexing, InsightsIngest.
- The already-processed marker stays fail-open; the second marker check under the lock stays. Correct the comments that say "fails open (#984)".

## The exception ("lock unavailable")
- A take that timed out may have landed. So: after a fault, one short try to remove exactly the value this call wrote, AND AppOnlyDocumentAnalysis, RagIndexing, InsightsIngest and RecordPrefill answer a refused lock with a retry (as GateDecisionRecordJob and CommunicationPostSendJobHandler do). Keeping "done" needs a proof in the PR that no job can be lost.
- Every handler's outer catch must turn it into a retry, never done or poisoned; check the final delivery too (CommunicationPostSendJobHandler takes the lock before its try).
- Renewal keeps answering false on a fault, `IsProcessingLockHeldAsync` null. The caller's own cancellation stays a cancellation.

- AppOnlyDocumentAnalysisJobHandler (word-add-in-r1 agrees, 2026-12-30): retry on a refused lock; the retry then meets the marker, ends as done and writes the request row. On the final delivery (`job.IsFinalDelivery`) a refused lock and the new exception write the request row as Failed, like its two existing failure paths. `IsRetryableException` must say yes to the new exception, or the first fault poisons the job. Since #4944 a second job with the same key is a normal case (the Office save queues again on a retry): cover it in a test.

## Callers during an outage
| Caller | Behaviour |
|---|---|
| CommunicationService.ClaimInlinePostSendAsync, AcquireArchiveLockAsync | their catches already go on without the lock (messaging-r4 confirmed). The new exception must NOT derive from OperationCanceledException |
| InboundRun.AcquireAsync | catch only the typed exception, then fall through to the existing `await RenewAsync(ct)`, do not return: if Redis is back and another run holds the lock, it still stops with NotAcquired (messaging-r4) |
| CommunicationPostSendJobHandler | on the exception: retryable Failure while `!job.IsFinalDelivery`; on the final delivery log a warning and run WITHOUT the lock (messaging-r4: its work has its own guards; worst case a repeated notification). Handle it at the acquire, which sits before the try. A lock really held (false) stays as it is: the final delivery then ends as a failure and never runs beside the holder (uac-r2). Test both cases, and that the run without the lock takes back its own value if the take landed after a time-out |
| Stamp, external access, to-do owner jobs | row or chunk counts as failed, not "claim held"; stop after the first such fault; run ends failed |
| GrantExpiryReminderJob | no mail; failed, and on the last day also in LastDayFailed |
| RecordRepairPassJob, RecordRepairCorePairReport | table not swept, listed as a problem |
| DocumentContainerRelocator | already refuses on an exception; keep |
| Finance callers, AppOnlyDocumentAnalysis (word-add-in-r1 told), InsightsIngest | not read by uac-r2: we check each one |

## Tests
- Take lands, the answer is lost, redelivery within the minute: the job still runs.
- CommunicationPostSend: a fault on an earlier delivery is a Failure with no step run; on the final delivery the work runs once; the same for a Message payload.
- Real Redis or a faithful double: take, takeover, renewal and owner release, each with two callers at the same moment.
- Out of scope: the control plane's `DispatchIdempotencyService`.

## Agreements with messaging-r4 (`local_200a8a1d-f1a7-42d0-8e6b-76cf53c42dca`), 2026-12-30
- Correct the doc comments: "the lock fails open (#984)" at ClaimInlinePostSendAsync and AcquireArchiveLockAsync; "the acquire reads, then writes, so two runs can both be granted it" at InboundRun.AcquireAsync.
- We go first in InboundRun.cs and CommunicationPostSendJobHandler.cs. Send them the diff of those two files at the final head, and the landed SHA.
- CommunicationService.cs is being changed by #4948 (IP module session) and later #4953 (messaging-r4): keep our change there to the comments.
