# Background Jobs Constraints

> **Domain**: Async Processing, Background Workers, Scheduled Jobs
> **Source ADRs**: ADR-052 (where work runs), ADR-004 (queue), ADR-036 (schedule), ADR-017 (status)
> **Last Updated**: 2026-09-12
> **Last Reviewed**: 2026-09-12
> **Reviewed By**: unified-access-control-r2 task 102 (ADR-052 + ADR-004/036 Amendment A1)
> **Status**: Current

---

## When to Load This File

Load when:
- Deciding where background, scheduled or event-driven work runs ([ADR-052](../adr/ADR-052-workload-placement.md))
- Creating new background job types or scheduled jobs
- Implementing job handlers
- Adding async enqueue endpoints
- Working with job status and persistence

---

## MUST Rules

### Placement (ADR-052)

- ✅ **MUST** decide the host — the BFF, Azure Functions or Container Apps Jobs — per workload under [ADR-052](../adr/ADR-052-workload-placement.md), and state it in the Placement Justification
- ✅ **MUST** make every background handler idempotent per unit of work, whatever its host

### Job Contract — queue-driven work (ADR-004)

- ✅ **MUST** use Job Contract schema for all **queue-driven** async work (schedule-driven → ADR-036)
- ✅ **MUST**, inside the BFF, implement handlers as the non-generic `IJobHandler` (`JobType` + `ProcessAsync(JobContract, ct)` → `JobOutcome`)
- ✅ **MUST**, for a queue consumer outside the BFF (a Function or Container Apps Job), meet the same guarantees in its own runtime without referencing `Sprk.Bff.Api` (ADR-004 A2): the Job Contract JSON envelope (anything else → DLQ), deterministic key + atomic marker + deterministic output locations, `correlationId` propagated, `Completed` / `Failed` / `Poisoned` reported (plus a completion message when the producer waits), `MaxDeliveryCount` → monitored DLQ
- ✅ **MUST** take an **atomic** per-message claim before the side effect and write a completion marker after it (ADR-004 A1 §4). `IIdempotencyService`'s processing lock is that claim since #984/#4300: one atomic take with an owner; a store fault throws `ProcessingLockUnavailableException`, which is a retry, and so is a refused lock
- ✅ **MUST**, in a handler that locks under its job id and can run for a minute or more, renew the lock while it works (`ProcessingLockHeartbeat.StartForJob`, disposed before the release), or lock under an owner unique to the delivery: the same owner may take over a lock last taken or renewed a minute ago (`IdempotencyService.OwnerTakeoverAge`), and a refused job is retried after a minute, so its second delivery would run beside the first (#4300). Not mechanised: how long a handler runs cannot be read from its source
- ✅ **MUST** use deterministic IdempotencyKey patterns
- ✅ **MUST** set Service Bus `MessageId` = `IdempotencyKey` — but it de-duplicates only where the queue has duplicate detection enabled, a create-time property that is **off** on the BFF queues (ADR-004 A1 §5). Receive-side idempotency is what protects you
- ✅ **MUST** SHA-256 hash IdempotencyKey values exceeding 128 characters (Service Bus MessageId limit)
- ✅ **MUST** get every BFF Service Bus sender from `ServiceBusSenderCache.Get(entityName)` and never dispose it: one shared sender (AMQP link) per queue or topic. A new sender per send costs ~300 ms (dev). Enforced by: `ServiceBusSenderGuardTests` (only the cache calls `.CreateSender(`)
- ✅ **MUST** propagate CorrelationId from original request
- ✅ **MUST** emit JobOutcome events (Completed, Failed, Poisoned)
- ✅ **MUST** follow ADR-052 §7 for multi-step orchestration (Durable Task in its own host, or a hand-rolled state machine with a written reason)

### Scheduled Jobs — schedule-driven work in the BFF (ADR-036 A1)

- ✅ **MUST** implement `IScheduledJob` (see [`scheduled-jobs.md`](../patterns/api/scheduled-jobs.md))
- ✅ **MUST** get one dispatch per schedule across instances for jobs that must not run concurrently — `ScheduledJobHost`'s lease does this for every `IScheduledJob`; a lease store that is down means the tick is not dispatched (ADR-036 A1.1), so a job that must not lose a tick catches up on its next one
- ✅ **MUST** take an atomic claim per unit of work before its side effect, and write a completion marker after it
- ✅ **MUST** throw from `ExecuteAsync` when a retry could complete work this tick would otherwise lose; otherwise count failures and complete
- ✅ **MUST** emit one structured heartbeat log per attempt, including an attempt with nothing to do
- ✅ **MUST** register via `AddScheduledJob<TJob>(cron, enabled)` — no per-job bootstrap — and stay host-neutral (no `ScheduledJobHost` / `IBackgroundJobStore` / `ScheduledJobRegistry` / `IScheduledJobLease` dependency)

### Job Status (ADR-017)

- ✅ **MUST** persist status transitions and final outcome
- ✅ **MUST** return `202 Accepted` with `jobId` and status URL
- ✅ **MUST** make status updates idempotent
- ✅ **MUST** enforce authorization on status endpoints (ADR-008)
- ✅ **MUST** use stable error codes in outcomes (ADR-019)

---

## MUST NOT Rules

### Job Contract (ADR-004)

- ❌ **MUST NOT** place document bytes or large blobs in payload (orchestration inputs included)
- ❌ **MUST NOT** assume exactly-once delivery

### Placement (ADR-052)

- ❌ **MUST NOT** add a new hand-rolled timer `BackgroundService` (a `PeriodicTimer` / `Task.Delay` loop) — scheduled work in the BFF is an `IScheduledJob`
- ❌ **MUST NOT** add new Azure WebJobs
- ❌ **MUST NOT** put Azure Functions or Durable Task packages inside `Sprk.Bff.Api` (ADR-001)

### Job Status (ADR-017)

- ❌ **MUST NOT** store large payloads in status records
- ❌ **MUST NOT** expose status without authorization
- ❌ **MUST NOT** leave jobs without status records (orphaned)

---

## Job Contract Schema

```json
{
  "jobId": "guid",
  "jobType": "ai-analyze",
  "subjectId": "guid",
  "correlationId": "guid",
  "idempotencyKey": "doc-{docId}-v{rowVersion}",
  "attempt": 1,
  "maxAttempts": 3,
  "payload": { "action": "index" },
  "createdAt": "2025-12-12T00:00:00Z"
}
```

## Status States

```
Queued → Running → (Completed | Failed | Poisoned | Cancelled)
```

---

## Quick Reference Patterns

### Enqueue Endpoint

```csharp
app.MapPost("/api/analysis/enqueue", async (
    AnalysisRequest request,
    JobSubmissionService jobs) =>
{
    var job = await jobs.SubmitAsync(new JobContract {
        JobType = "ai-analyze",
        SubjectId = request.DocumentId,
        IdempotencyKey = $"analysis-{request.DocumentId}-{request.Type}",
        Payload = JsonSerializer.Serialize(request)
    });

    return Results.Accepted(new {
        jobId = job.JobId,
        statusUrl = $"/api/jobs/{job.JobId}/status"
    });
});
```

### Idempotent Handler

```csharp
public class AnalysisJobHandler : IJobHandler
{
    public string JobType => "ai-analyze";

    public async Task<JobOutcome> ProcessAsync(JobContract job, CancellationToken ct)
    {
        var started = DateTimeOffset.UtcNow;
        var owner = job.JobId.ToString();

        // Completion marker: already done → nothing to do
        if (await _idempotency.IsEventProcessedAsync(job.IdempotencyKey, ct))
            return JobOutcome.Success(job.JobId, JobType, DateTimeOffset.UtcNow - started);

        // Claim BEFORE the side effect: one atomic take, with an owner (ADR-004 A1 §4). A refused lock is a retry, never "done"; a store
        // fault throws ProcessingLockUnavailableException, which must also end as a retry.
        if (!await _idempotency.TryAcquireProcessingLockAsync(job.IdempotencyKey, owner, TimeSpan.FromMinutes(10), ct))
            return JobOutcome.Failure(job.JobId, JobType, "claimed by another consumer", job.Attempt,
                DateTimeOffset.UtcNow - started);

        try
        {
            // Keeps the lock young while this delivery works; disposed before the release below.
            await using var heartbeat = ProcessingLockHeartbeat.StartForJob(
                _idempotency, job.IdempotencyKey, owner, TimeSpan.FromMinutes(10), _time, _logger, ct);

            // Process...
            await _idempotency.MarkEventAsProcessedAsync(job.IdempotencyKey, TimeSpan.FromDays(7), ct);
            return JobOutcome.Success(job.JobId, JobType, DateTimeOffset.UtcNow - started);
        }
        finally
        {
            await _idempotency.ReleaseProcessingLockAsync(job.IdempotencyKey, owner, CancellationToken.None);
        }
    }
}
```

### Idempotency Key Patterns

| Job Type | Key Pattern |
|----------|-------------|
| Document indexing | `doc-{docId}-v{rowVersion}` |
| AI analysis | `analysis-{docId}-{analysisType}` |
| Email processing | `Communication:{messageId}:Process` |

### Service Bus Deduplication

Service Bus duplicate detection de-duplicates on `MessageId` **only when the queue was created with duplicate
detection enabled** (Standard/Premium; it cannot be switched on later without recreating the queue). It is off on
the BFF queues (`service-bus.bicep`). The BFF still sets `MessageId = IdempotencyKey` on every enqueued message, so
the de-duplication applies wherever it is enabled; receive-side idempotency (above) is the guarantee.

**Retry copies depend on it staying off** (ebilling-r1 iss025): a retryable `Failure` is no longer abandoned. Both
processors (`ServiceBusJobProcessor`, `CommunicationJobProcessor`) schedule a copy with the same `MessageId` and a
`PriorDeliveryCount` property, back off 1, 2, 4, 8 min (capped at 15), then complete the original
(`Services/Jobs/JobMessageRetry.cs`). Handlers read the **logical** attempt from `JobContract.DeliveryCount` /
`IsFinalDelivery`, never the broker's count. Turning duplicate detection on would make the broker drop every retry copy.
Enforced by: `JobQueueDuplicateDetectionOffGuardTests` (`tests/Spaarke.ArchTests`; every queue resource in
`infrastructure/**/*.bicep` must set `requiresDuplicateDetection: false`; the only exemption is `sprk-provisioning-jobs`,
which no BFF processor reads). Live stamps are not covered by the scan; their read-only check belongs to provisioning.

**SHA-256 hashing rule**: Service Bus limits `MessageId` to 128 characters. If the IdempotencyKey exceeds this, hash it:

```csharp
var messageId = idempotencyKey.Length > 128
    ? Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(idempotencyKey)))
    : idempotencyKey;
```

This keeps the key deterministic even for long keys (e.g., email message IDs with long domains).

---

## Pattern Files (Complete Examples)

- [Background Workers Pattern](../patterns/api/background-workers.md) — queue-driven
- [Scheduled Jobs Pattern](../patterns/api/scheduled-jobs.md) — schedule-driven
- [Jobs Architecture](../../docs/architecture/jobs-architecture.md) — Service Bus processors, job handlers, idempotency, dead-letter
- [Background Workers Architecture](../../docs/architecture/background-workers-architecture.md) — IHostedService inventory

---

## Source ADRs (Full Context)

| ADR | Focus | When to Load |
|-----|-------|--------------|
| [ADR-052](../adr/ADR-052-workload-placement.md) | Where background work runs | Any new background, scheduled or event-driven work |
| [ADR-004](../adr/ADR-004-job-contract.md) | Job contract schema (queue-driven) | New job types |
| [ADR-036](../adr/ADR-036-background-job-infrastructure.md) | Scheduled jobs in the BFF | New scheduled work |
| [ADR-017](../adr/ADR-017-job-status.md) | Status persistence | Status implementation |

---

**Purpose**: Single-file reference for all background job constraints
