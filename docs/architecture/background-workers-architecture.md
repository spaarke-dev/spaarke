# Background Workers Architecture

> **Last Updated**: April 5, 2026
> **Last Reviewed**: 2026-04-05
> **Reviewed By**: ai-procedure-refactoring-r2
> **Status**: New
> **Purpose**: All BackgroundService and IHostedService implementations — lifecycle, scheduling patterns, and coordination

---

## Overview

The SDAP BFF API hosts 15 background workers that run as .NET `BackgroundService` or `IHostedService` implementations within the single API process. Where background work runs is decided per workload under [ADR-052](../../.claude/adr/ADR-052-workload-placement.md); every worker listed here currently runs in the BFF. Workers fall into four categories: Service Bus queue processors, periodic timer services, event-driven channel consumers, and startup-only services.

This architecture keeps operational complexity low (single deployment unit) while providing durable async processing, scheduled maintenance, and real-time event handling.

## Component Structure

### Service Bus Queue Processors (4)

These workers consume Azure Service Bus queues and process messages continuously.

| Component | Path | Queue | Scheduling |
|-----------|------|-------|-----------|
| ServiceBusJobProcessor | `src/server/api/Sprk.Bff.Api/Services/Jobs/ServiceBusJobProcessor.cs` | `sdap-jobs` | Continuous; configurable MaxConcurrentCalls |
| CommunicationJobProcessor | `src/server/api/Sprk.Bff.Api/Services/Communication/CommunicationJobProcessor.cs` | `sdap-communication` | Continuous; half of MaxConcurrentCalls |
| UploadFinalizationWorker | `src/server/api/Sprk.Bff.Api/Workers/Office/UploadFinalizationWorker.cs` | `office-upload-finalization` | Continuous; 5 concurrent calls |
| ProfileSummaryWorker | `src/server/api/Sprk.Bff.Api/Workers/Office/ProfileSummaryWorker.cs` | `office-profile` | Continuous; 5 concurrent calls |
| IndexingWorkerHostedService | `src/server/api/Sprk.Bff.Api/Workers/Office/IndexingWorkerHostedService.cs` | `office-indexing` | Continuous; 5 concurrent calls |

> **Sending a dead-lettered Office save again (#4868):** send the `office-upload-finalization` message with `Attempt` 2 or higher,
> so the worker treats it like a retry and follows the email document as it is now; or have the person save the email again.
> A message the broker delivers again by itself needs nothing: the worker reads the broker's delivery count.
>
> **Attachments not stored because the email's filing cannot be verified:** the job ends as failed and names them; the email itself is
> stored. If the fault is in the email's related record, saving again gives the same answer: correct that record first, then save again.

### Service Bus Topic Subscriptions (R3 Phase 2)

Topic-based pub/sub is used for fan-out events (multiple consumers on the same source event). Topic + subscription provisioned via Bicep (`infrastructure/bicep/modules/membership-topic.bicep`); BFF App Service Managed Identity granted Sender on the topic + Receiver on each subscription per ADR-028.

| Topic | Subscription | Consumer Handler | Purpose |
|-------|--------------|-------------------|---------|
| `sprk-membership-changes` | `recon-junction-updater` | `MembershipJunctionUpdater` (task 084 — `src/server/api/Sprk.Bff.Api/Services/Membership/MembershipJunctionUpdater.cs`) | Upserts/deletes `sprk_userentityassociation` rows on `MembershipChangedEvent` receipt; idempotent on `{personId, entityRecordId, sourceField}` per FR-2P2.4 |

Topic policies: 1 GB max, 14-day default TTL, non-partitioned, batched ops, no duplicate detection (idempotency at consumer side). Subscription policies: 10 max delivery, 5-min lock duration, dead-letter on expiration. Per FR-2P2.3 (D3 decision 2026-06-20): topic transport with subscription-per-consumer — explicitly NOT reusing the `sdap-jobs` queue — so future consumers (cache warmers, downstream indexers, Teams notify, VIP cache invalidator) can subscribe without infra migration.

### Periodic Timer Services (3)

These workers execute on a recurring schedule using `PeriodicTimer` or delay-until-time patterns. They are existing hand-rolled timer services: new scheduled work uses `IScheduledJob` on `ScheduledJobHost` ([ADR-036](../../.claude/adr/ADR-036-background-job-infrastructure.md)), and these migrate when next touched ([ADR-052](../../.claude/adr/ADR-052-workload-placement.md) §1).

| Component | Path | Interval | Pattern |
|-----------|------|----------|---------|
| ScheduledRagIndexingService | `src/server/api/Sprk.Bff.Api/Services/Jobs/ScheduledRagIndexingService.cs` | Configurable (default: 60 min) | PeriodicTimer; opt-in via `ScheduledRagIndexing:Enabled` |
| GraphSubscriptionManager | `src/server/api/Sprk.Bff.Api/Services/Communication/GraphSubscriptionManager.cs` | 30 minutes | PeriodicTimer; creates/renews Graph webhook subscriptions for all receive-enabled mailboxes |
| DailySendCountResetService | `src/server/api/Sprk.Bff.Api/Services/Communication/DailySendCountResetService.cs` | Once daily at midnight UTC | Delay-until-midnight loop; resets `sprk_sendstoday` for all communication accounts |

> **Migrated (#2749, PR #2757, 2026-11-13):** `InboundPollingBackupService` is no longer a timer service. It is an
> `IScheduledJob` (`inbound-polling-backup`, cron `*/5 * * * *`) on `ScheduledJobHost`, registered in
> `CommunicationModule`; one run per tick across instances (distributed lease), so a scaled-out BFF no longer polls each
> mailbox once per instance. A run polls every receive-enabled mailbox oldest-first with keyset paging (at most 500
> messages per mailbox per run) from a watermark persisted in `IDistributedCache`, re-read at the start of every run.
> There is no startup run: the first poll after a deploy is the next 5-minute boundary.

> **Migrated (#1363, 2026-10-16):** `DemoExpirationService` is no longer a timer service. It is `DemoExpirationJob`, an
> `IScheduledJob` (`demo-expiration`, cron `0 0 * * *` — midnight UTC) on `ScheduledJobHost`, registered inside the
> demo-provisioning gate of `RegistrationModule`; one run per schedule across instances (distributed lease). A request is
> marked Expired only once every cleanup step succeeded (Entra disable, team and group removal, the SPE grant); otherwise
> it stays Provisioned and the next run repeats each step idempotently. The expired notice and each day's warning are sent once.

> **Migrated (unified-access-control-r2 task 165, 2026-10-04):** `SpeDashboardSyncService` is no longer a timer service.
> It is an `IScheduledJob` (`spe-dashboard-sync`) on `ScheduledJobHost` (ADR-036), its cron compiled from
> `SpeAdmin:DashboardSyncIntervalMinutes` (default every 15 minutes), one run per schedule across instances (distributed
> lease). `POST /api/spe/dashboard/refresh` runs it through `ScheduledJobHost.TriggerNowAsync`; the first dashboard view
> with nothing cached starts a run. It attributes every container to the config of the business unit that owns it (the
> container's `spaarkeBusinessUnitId` stamp), so the cached metrics carry per-config counts and storage.

### Event-Driven Channel Consumers (1)

These workers read from in-memory `Channel<T>` instances, processing items as they arrive.

| Component | Path | Trigger |
|-----------|------|---------|
| BulkOperationService | `src/server/api/Sprk.Bff.Api/Services/SpeAdmin/BulkOperationService.cs` | Channel enqueue from bulk operation endpoints; processes delete/permission operations with per-item progress |

*(PlaybookIndexingBackgroundService — the second channel consumer — was deleted 2026-07 with the PlaybookEmbedding subsystem by ai-architecture-redesign-r1.)*

### One-Time Migration Services (1)

These workers run once at startup (if enabled) and then exit.

| Component | Path | Purpose |
|-----------|------|---------|
| EmbeddingMigrationService | `src/server/api/Sprk.Bff.Api/Services/Jobs/EmbeddingMigrationService.cs` | Migrates embeddings from 1536 to 3072 dimensions (text-embedding-3-large); opt-in via `EmbeddingMigration:Enabled`; supports resume via `ResumeFromDocumentId` |

### Startup Validation (1)

| Component | Path | Purpose |
|-----------|------|---------|
| StartupValidationService | `src/server/api/Sprk.Bff.Api/Infrastructure/Startup/StartupValidationService.cs` | IHostedService (not BackgroundService); validates Graph, Dataverse, ServiceBus, Redis configuration at startup; fails fast on missing config |

## Data Flow

### Lifecycle Management

1. **Startup**: All workers register via `AddHostedService<T>()` in their respective DI modules. The .NET host starts all IHostedService implementations in registration order.
2. **Startup delay**: Most workers include a 10-30 second initial delay (`Task.Delay`) to allow dependencies (Dataverse, Graph, Service Bus) to warm up before the first execution.
3. **Execution**: Each BackgroundService runs `ExecuteAsync()` until `stoppingToken` is cancelled. Workers catch `OperationCanceledException` for graceful shutdown.
4. **Error resilience**: All periodic services catch exceptions per-cycle and continue to the next interval. A single failure never crashes the background service loop.
5. **Shutdown**: The host calls `StopAsync()` on each worker. Service Bus processors explicitly stop and dispose their `ServiceBusProcessor` instances.

### Scheduling Patterns

**PeriodicTimer** (existing services only — new scheduled work uses `IScheduledJob`, ADR-036):
- Used by: ScheduledRagIndexingService, GraphSubscriptionManager
- Pattern: `using var timer = new PeriodicTimer(interval); while (await timer.WaitForNextTickAsync(ct)) { ... }`

**Delay-until-time** (for wall-clock scheduling):
- Used by: DailySendCountResetService
- Pattern: Calculate delay from now to next midnight UTC, `await Task.Delay(delay, ct)`, then execute

**Channel consumer** (for event-driven processing):
- Used by: BulkOperationService
- Pattern: `await foreach (var item in channel.Reader.ReadAllAsync(ct)) { ... }`

**Run-once** (for migrations):
- Used by: EmbeddingMigrationService
- Pattern: Check `Enabled` flag, execute migration, then exit `ExecuteAsync()`

## Integration Points

| Direction | Subsystem | Interface | Notes |
|-----------|-----------|-----------|-------|
| Depends on | Azure Service Bus | ServiceBusClient, ServiceBusProcessor | Queue processors depend on Service Bus connectivity |
| Depends on | Redis | IDistributedCache | Idempotency, batch status, dashboard metrics caching |
| Depends on | Dataverse | IOrganizationServiceAsync, IGenericEntityService | Record queries and updates for scheduled tasks |
| Depends on | Microsoft Graph | GraphServiceClient, IGraphClientFactory | Subscription management, mailbox polling, user management |
| Depends on | Azure OpenAI | IOpenAiClient | Embedding generation in migration services |
| Depends on | Azure AI Search | SearchIndexClient | Index operations in migration and indexing services |
| Consumed by | API endpoints | BulkOperationService.EnqueueAsync() | Endpoints submit bulk ops to channel for background processing |
| Consumed by | API endpoints | `ScheduledJobHost.TriggerNowAsync("spe-dashboard-sync")` | On-demand dashboard refresh (task 165; replaced the refresh channel) |

## Design Decisions

| Decision | Choice | Rationale | ADR |
|----------|--------|-----------|-----|
| Current workers run in the BFF process | BackgroundService in BFF API | Single deployment unit for these workers; each workload's host is decided under ADR-052 | ADR-001, ADR-052 |
| Opt-in migration services | Disabled by default via config flag | Prevents migration services from running in all environments | — |
| Queue isolation by domain | Separate queues for shared jobs, communication, and Office pipeline | DI failure isolation; independent scaling | ADR-004 |
| PeriodicTimer over Timer/CronJob (existing services) | .NET 6+ PeriodicTimer | No timer drift, cancellation-aware. New scheduled work uses `IScheduledJob` instead | ADR-001, ADR-036, ADR-052 §1 |
| Channel for in-process events | System.Threading.Channels | Back-pressure-free FIFO with minimal allocation; no external dependency | ADR-010 |

## Constraints

- **MUST**: Decide where background work runs under [ADR-052](../../.claude/adr/ADR-052-workload-placement.md); inside the BFF, queue work follows ADR-004 and scheduled work ADR-036 — no new hand-rolled timer `BackgroundService`
- **MUST**: Register all hosted services via `AddHostedService<T>()` in the appropriate DI module
- **MUST**: Include startup delay (10-30s) in services that depend on external systems (Dataverse, Graph)
- **MUST**: Catch exceptions per-cycle in periodic services — never let a single failure crash the loop
- **MUST**: Handle `OperationCanceledException` gracefully for clean shutdown
- **MUST NOT**: Block `ExecuteAsync` with synchronous operations — all work must be async
- **MUST NOT**: Enable migration services (EmbeddingMigration) in production without explicit configuration review

## Known Pitfalls

- **All workers share one process**: A memory leak or CPU spike in any worker affects all others. Monitor per-worker telemetry via structured logging tags.
- **Startup ordering**: Workers start in DI registration order, not dependency order. Workers that depend on other workers being ready must use startup delays or feature flags.
- **App Service auto-restart**: Azure App Service may recycle the process, stopping all workers. Long-running migrations (EmbeddingMigration) support `ResumeFromDocumentId` for this reason.
- **Channel backpressure**: BulkOperationService uses an unbounded channel. Extremely large bulk operations could consume significant memory. The UI should limit batch sizes.
- **Daily services at midnight**: DailySendCountResetService fires at midnight UTC (as does the `demo-expiration` scheduled job). If the app restarts just before midnight, the delay calculation ensures it still fires at the next midnight rather than immediately. The timer service runs on every instance; the scheduled job runs once across instances.
- **Graph subscription expiry**: Graph mail subscriptions expire after 3 days. If GraphSubscriptionManager is down for more than 3 days, subscriptions expire silently. InboundPollingBackupService provides fallback coverage.

## Related

- [jobs-architecture.md](jobs-architecture.md) — Job contract, handlers, idempotency, dead-letter management
- [communication-service-architecture.md](communication-service-architecture.md) — Email pipeline including GraphSubscriptionManager and InboundPollingBackupService
- [ADR-001](../../.claude/adr/ADR-001-minimal-api.md) — Minimal API for every BFF endpoint
- [ADR-052](../../.claude/adr/ADR-052-workload-placement.md) — Where background work runs (the BFF, Azure Functions, or Container Apps Jobs)
- [ADR-010](../../.claude/adr/ADR-010-di-minimalism.md) — DI minimalism
