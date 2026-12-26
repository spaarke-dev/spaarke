# Task 063: batch signals and contract test

Status: code and tests done 2026-12-13 (sonnet / high, FULL). **Open for the main session:** the publish-size delta (measured since, see the last section), the adversarial review, the commit. Nothing is committed.

Consumers of this note: 056 (extends the payload), 061 (sends Loaded), 062 (sends Released and RolledBack), 071 (proves the consumer), and rules-engine-r1 task 415 (the consumer).

## The envelope (v1, agreed with rules-engine-r1 on 2026-12-11)

One file, `src/server/shared/Contracts/ImportBatchSignalContract.cs`, `internal`, compiled by `Compile Include` into `Sprk.Bff.Api` and `Sprk.Onboarding.Job` (no csproj, no `Sprk.Bff.Api` reference in the job). Queue: **`onboarding-batch-signals`** (a queue, not a topic).

The body is the ADR-004 Job Contract JSON, camelCase, compact, field order fixed:

| Field | Value |
|---|---|
| `jobId` | deterministic GUID (SHA-256 name-based, v5 layout) of the key |
| `jobType` | `ImportBatchLoaded`, `ImportBatchReleased` or `ImportBatchRolledBack` |
| `subjectId` | the batch id (`D` format) |
| `correlationId` | the caller's, if it matches `^[A-Za-z0-9._:\|-]{1,128}$`; otherwise the batch id |
| `idempotencyKey` | `onb-sig:{batchId:N}:{loaded\|released\|rolledback}` (51 characters at most) |
| `attempt`, `maxAttempts` | 1 and 5 (`JobContract.MaxDeliveryCount`; a test pins them equal) |
| `payload` | the seven fields below |
| `createdAt` | ISO 8601 |

`JobSubmissionService` (the BFF's path) also writes `isAtMaxAttempts` (a computed `JobContract` property). `Validate` accepts it as the one optional envelope field, as the intake engine's envelope does; the job sender omits it.

**Payload: SEVEN fields, ids only** (the POML's "five" was stale; the constraint wins):

| Field | Kind | Rule |
|---|---|---|
| `contractVersion` | version | `1` |
| `batchId` | id | GUID, `D` format, lowercase |
| `customerId` | id | `^[a-z][a-z0-9]{2,7}$` (the customer id standard) |
| `cutoverDate` | date | `yyyy-MM-dd`, the batch's `sprk_cutoverdate` |
| `signalType` | code (closed set) | `Loaded`, `Released`, `RolledBack` |
| `triggerPolicyHash` | hash | 64 lowercase hex, the batch's `sprk_triggerpolicyhash` (fixed at Approved) |
| `releaseId` | id, optional | `^[A-Za-z0-9._:-]{1,64}$`; omitted when absent, never `null` |

Semantics for the consumer: Loaded builds and stages, Released finalises, RolledBack discards. It pages the batch's rights itself by `sprk_importbatchid`, so no record id travels.

**Signals can arrive out of order** (Released then RolledBack is legal: the state machine allows a rolled-back batch after a release, and the queue does not order across signal types), so a consumer must read the batch's current `sprk_batchstatus` before it acts on ANY signal, and act on the status it finds, not on the signal's type alone. A consumer that has claimed a Released signal for a batch that is already RolledBack must not finalise it.

`Validate` returns the first failure's stable code (`ONBOARDING_SIGNAL_*`, never a value from the message): body over 4 KB, not JSON, not an object, duplicate field, unknown field (envelope or payload), missing field, wrong type, a string over 64 characters, a correlation id outside its pattern, and a bad shape for each payload field, plus job type, subject, key and job id that do not follow from the payload.

## Who sends what, and when

| Signal | Sender | Needs the batch in status | Wired by |
|---|---|---|---|
| Loaded | the job: `ServiceBusImportBatchSignalSender` | Verified **or Baselining** | 061 (verify) |
| Released | the BFF: `ImportBatchSignalPublisher` (through `JobSubmissionService.SubmitToNamedQueueAsync`) | Released | 062 |
| RolledBack | the job: `ServiceBusImportBatchSignalSender` | Rolled back | 062 (rollback) |

**Loaded is also accepted while the batch is Baselining** (owner, 2026-12-13; `ImportBatchSignalContract.AcceptedBatchStatuses`): the baseline pass follows Verified, so a Loaded send that failed can still be retried after baselining has started. Released and RolledBack keep their exact match.

Both: read the batch (`ImportBatchSignalFacts.ReadAsync`), refuse with **`ONBOARDING_SIGNAL_STATUS_NOT_WRITTEN`** and send nothing unless the stored status is one the signal accepts (also `ONBOARDING_SIGNAL_BATCH_NOT_FOUND`, `ONBOARDING_SIGNAL_BATCH_FACTS_MISSING`, `ONBOARDING_SIGNAL_INVALID_INPUT`), build the envelope through `ImportBatchSignalContract.TryPrepare` (it validates before it returns), send one message. A send fault propagates to the caller and never changes the status; a retry re-sends the same key and the same job id.

Call shape for 061 and 062: `SendAsync(Guid batchId, ImportBatchSignalType type, string? correlationId, string? releaseId, CancellationToken ct)` returning `ImportBatchSignalSendResult(Sent, Code)`. Both senders are `internal` to their assembly. The BFF publisher is a concrete in `OnboardingAdminModule` (`AddTransient`); the job's sender is built lazily by `AddOnboardingSignals(configuration)`, which `OnboardingJobModule` calls once. **Neither is called by anything yet** (061 and 062 wire the callers).

## The claim (receive side)

**A lease, not a one-shot flag (owner-approved 2026-12-13, agreed with rules-engine-r1 for task 415).** The first version answered true once and false for ever after, so a create that committed but whose response was lost made every redelivery skip and the batch was never built. The claim is now a lease with a completion state.

`Spaarke.Dataverse.Onboarding.ImportBatchSignalClaim` (constructor `(IGenericEntityService, TimeProvider, ILogger, TimeSpan? lease = null)`; the lease defaults to **30 minutes**, `DefaultLease`, and each consumer passes its own; time comes from the injected `TimeProvider`):

| Call | Answers |
|---|---|
| `TryClaimAsync(consumer, batchId, signalType, ct)` | `ImportBatchSignalClaimResult { Outcome: Claimed \| Done \| Held, HeldSince?, Claim }`, where `Claim` is an `ImportBatchSignalClaimHandle(ClaimId, BatchId, RowVersion?, HolderNonce)` for Claimed |
| `CompleteAsync(claim, ct)` | `Completed \| LeaseLost` |
| `RenewAsync(claim, ct)` | `ImportBatchSignalRenewResult { Renewed \| LeaseLost, Claim }`, where the handle carries the row's new version |

**The first claim** is one `CreateAsync` and no read: a `sprk_processingjob` (job type 8, the batch lookup, `sprk_idempotencykey` = the signal key, stage `signal-{type}`, status In progress, `sprk_starteddate` = now, `sprk_correlationid` = this call's fresh GUID nonce) whose primary id is `ClaimIdFor(consumer, batchId, signalType)` (SHA-256 of consumer plus key). Create succeeds: **Claimed**. A create of an existing primary id faults with DuplicateRecord `0x80040237` (matched by the typed code only, also through the `InvalidOperationException` that `DataverseServiceClientImpl.CreateAsync` wraps it in).

**On the duplicate fault, first whose row it is (uac-r2 conditions, 2026-12-13 and 2026-12-14).** The claim reads the existing row by id (`createdby`, `modifiedby`, `sprk_correlationid`, `sprk_status`, `sprk_starteddate`, `versionnumber`) and compares BOTH `createdby` and `modifiedby` with the `systemuserid` of the identity the claim runs as (`IGenericEntityService.GetCurrentIdentityIdAsync`: WhoAmI, cached by `DataverseServiceClientImpl` for the connection's life; never a name). **uac-r2's `modifiedby` condition (2026-12-14, binding):** a row created by this identity but last modified by anyone else may carry a status, lease or holder this identity never wrote, so its state is never trusted. A row created or last modified by anyone else, with no `createdby` or no `modifiedby`, or that cannot be read (also a failed WhoAmI) throws `ImportBatchSignalClaimException` with the stable code **`ONBOARDING_SIGNAL_CLAIM_FOREIGN_ROW`**: fail closed, never Claimed, Done or Held, and never taken back. The same check runs on the re-read after a lost take-back (a row deleted and recreated by someone else throws too; it is read with the same columns) and on the read inside Complete and Renew (a foreign row throws FOREIGN_ROW; it is not LeaseLost). A read fault of the duplicate throws FOREIGN_ROW with the fault as `InnerException`; a read fault inside Complete, Renew or the re-read propagates as it is. The accepted set is the calling process's own application user; if the BFF and the job ever claim for the same consumer, each sees the other's row as foreign and BOTH application users' ids would have to be accepted (not built: no consumer does this).

**Then the lease**, on a row this identity created:
- `sprk_status` Completed (2): **Done**.
- The row's nonce is this call's (the SDK resent this very create after the first reached Dataverse): **Claimed**.
- In progress (1) and `sprk_starteddate` less than the lease ago: **Held**, with `HeldSince` = that start.
- Otherwise (the lease expired; or the row has no live lease: no start, or a status the claim never writes): **taken back** with ONE `UpdateIfRowVersionMatchesAsync` on the version just read, writing this call's nonce, a new `sprk_starteddate` and In progress: **Claimed**. If that update loses the race (`DBConcurrencyException`), the claim re-reads the row ONCE and answers from the new state (Done, Held, or Claimed for its own nonce) with no second update: never a loop. A row that still looks expired after the re-read answers Held, and a later redelivery tries again.

**Fencing.** The holder nonce (`sprk_correlationid`) is the fence. Complete and Renew read the row and answer **LeaseLost** unless it carries the handle's nonce and is In progress (Complete on a row this holder already completed answers Completed again and writes nothing), then write conditionally on the version they read. If the write finds the version moved, they read and check again, up to 3 attempts (the bound and shape of `IntakeRunStore.WriteRunAsync`, `MaxConcurrencyRetries` = 3), retrying only on `DBConcurrencyException`: a Renew racing a Complete by the same holder re-reads a row that is still this holder's and In progress, so Complete answers Completed; a Complete that wins first leaves Completed, so the Renew answers LeaseLost; a take-back re-reads another nonce, so LeaseLost. After a take-back the old holder's Complete and Renew answer LeaseLost and write nothing. Complete writes `sprk_status` Completed and `sprk_completeddate`. Renew writes `sprk_starteddate` = now and reads the row back once for the new version (the conditional update returns none). A lost lease never throws; a real fault (a throttle, a timeout, a privilege fault) propagates. The handle's `RowVersion` is informational (null after a create or a take-back, which read nothing); the write condition is always the version read in the same call.

**Lease columns:** `sprk_starteddate` (the lease start, existing date and time column) and `sprk_status` (existing choice: In progress 1, Completed 2), plus `sprk_completeddate` on completion and `sprk_correlationid` for the nonce. **No new column.**

**For 415.** `ImportBatchSignalClaimException` (code `ONBOARDING_SIGNAL_CLAIM_FOREIGN_ROW`, from TryClaim, Complete or Renew): **abandon the message and retry; never dead-letter it.** A non-null `InnerException` is a read fault (transient: the retry usually clears it). A null `InnerException` means the claim row exists but was created or last modified by another identity, or has no creator or modifier; the retry will fail the same way until an operator looks at the row. Act only on Claimed. On **Held**, abandon the message so Service Bus redelivers it later; **never dead-letter a Held**, it means another delivery is working or a lost create is waiting out its lease. On **Done**, complete the message and do nothing. Renew well inside the lease while the build runs (for example every 10 minutes with the 30-minute default); on LeaseLost from Renew, stop the build (another delivery owns it now). Call Complete when the build is done; on LeaseLost there, the taker's run finishes it. LeaseLost from Complete or Renew is answered only after up to 3 read-check-write attempts, so it means a taker or another writer (the row is no longer this holder's, or its version moved on every attempt), never a heartbeat racing a completion by the same holder. The build must stay resumable: a take-back re-runs it from where 415's own job left off.

Any other create fault (an alternate-key fault, a privilege fault, a throttle, a timeout) propagates, so the delivery is retried. Logs carry the claim id, the batch id, the signal, the consumer name, the outcome and the code, never the foreign creator's id. The consumer name is `^[a-z][a-z0-9-]{0,29}$`, for example `rules-docket-build`. Not registered in DI: 415 registers it with its lease.

The key format is duplicated in the claim (this library cannot reference the linked contract); `TheClaimHelper_BuildsTheSameKeyAsTheContract` pins them equal.

**Evidence that the duplicate-id create fails atomically (escalation trigger 2).** Microsoft Learn lists `0x80040237` as DuplicateRecord ("SQL integrity violation") but does not say which operation raises it or what a create of an existing client-supplied id does; the researcher found the atomic-failure claim "inferable only" from documentation (the elastic-table pages say only elastic tables skip the uniqueness check). The repository holds a live measurement instead: `TrackingNumberAllocator` (ebilling-r1 task 045) records "measured in dev 2026-10-16 through `DataverseServiceClientImpl.CreateAsync`" that a repeated primary id is refused with `0x80040237` and relies on it for two calls racing on one id; `DecisionRecordWriter` (084h-5) does the same. This task proceeded on that evidence. **The main session should confirm it is acceptable**; if not, one read-only DEV probe (create the same id twice from two parallel callers) settles it, with the owner's OK.

## Extension rule (056 and later)

A new payload field is exactly three edits in `ImportBatchSignalContract.cs`: one property on `ImportBatchSignalPayload`, one entry in `PayloadFields`, one entry in `PayloadRules`; plus the matching write in `WritePayload` and the format check in `Validate`. It must be an id, a hash, a version or a date. The contract test enumerates `PayloadFields`, the record's properties, `PayloadRules` and the built JSON, so a field added to one and not the others fails. Then bump `ExpectedPayload` in `ImportBatchSignalContractTests` and tell rules-engine-r1 (their contract test reads this file). A change a v1 consumer cannot ignore bumps `ContractVersion`.

## Files

New: `src/server/shared/Contracts/ImportBatchSignalContract.cs`; `src/server/shared/Spaarke.Dataverse/Onboarding/ImportBatchSignalFacts.cs`, `ImportBatchSignalClaim.cs`; `src/server/api/Sprk.Bff.Api/Services/Onboarding/Signals/ImportBatchSignalPublisher.cs`, `OnboardingSignalOptions.cs`; `src/server/services/Sprk.Onboarding.Job/Signals/ServiceBusImportBatchSignalSender.cs`, `SignalServiceCollectionExtensions.cs`; tests `tests/unit/domain/Onboarding/` (contract, publisher, claim, test data) and `tests/unit/Sprk.Onboarding.Job.Tests/Signals/ServiceBusImportBatchSignalSenderTests.cs`.
Modified: `Sprk.Bff.Api.csproj` (one link), `OnboardingAdminModule.cs`, `Sprk.Onboarding.Job.csproj` (link, `Azure.Messaging.ServiceBus` 7.20.2, the repo pin), `OnboardingJobModule.cs`, and the two ArchTest pins listed under "Guards touched" below.

Test locations: the POML named `tests/unit/domain/Onboarding/`; it did not exist and now does, compiled into `Sprk.Bff.Api.Tests` by the existing `..\domain\**` glob (namespace `Sprk.Bff.Api.Tests.Domain.Onboarding`). Theories carry the signal type as its `int` because xUnit needs public members and the contract is `internal`.

## Guards touched

Three existing ArchTests failed on the new code and were extended; each is a real design claim for the reviewers:
- `RecordOwnerAssignmentCensusTests`: a new `CensusEntry("ImportBatchSignalClaim.cs", "sprk_processingjob", 1, Waived, Permanent)`. The claim row is a transport marker (ids, the key, a nonce, a status; owned by the creating application identity; no person; a type 8 row of the batch, so readers that list the batch's type 8 rows must skip it, see the last section). **uac-r2 ACCEPTED the waiver on 2026-12-13**, on the condition that a duplicate id is accepted only when its `createdby` is the claim's own application user (done; the code is `ONBOARDING_SIGNAL_CLAIM_FOREIGN_ROW`). The lease (2026-12-13, later the same day) keeps that check first and adds only conditional updates of the nonce, `sprk_starteddate`, `sprk_status` and `sprk_completeddate` on rows that pass it, never the owner; the census still counts one create, and its reason text now describes the lease. No other ArchTest scans `Spaarke.Dataverse` for conditional writes (`RunnerCoreConsumerCensusTests` does not exist on this branch). Like the ACS thread-key row, the census says never to waive a row that carries a secure record's content or participants, and this one carries neither (the alternative, Routed, would need the BFF's ownership resolver in `Spaarke.Dataverse`, which cannot reference it, or an owner parameter on the claim, which the stage-run rule forbids).
- `ServiceBusClientGuardTests`: `CanonicalConstructionSites` gains `Sprk.Onboarding.Job/Signals/SignalServiceCollectionExtensions.cs`, the job's composition root (a third deployable; the guard's text says that is the case an entry is for). The BFF's `ServiceBusSenderGuardTests` is BFF-only and unaffected.
- `IOptionsDriftTests`: `OnboardingSignalOptions` in the census with no demanded key (the queue name defaults to the contract's).
`OnboardingStageRunCreateBoundaryTests` and the layer test (the job never references `Sprk.Bff.Api`) stay green with no change.

## Config the Bicep supplies (see "Bicep" below)

- Job (Container Apps Job env): `OnboardingSignals__FullyQualifiedNamespace` = the stamp's Service Bus host name (`spaarke-{customerId}-{env}-sbus.servicebus.windows.net`), `OnboardingSignals__QueueName` (default `onboarding-batch-signals`). Read lazily: a stage that sends no signal, and `noop`, need neither.
- BFF app settings: `OnboardingSignals:QueueName` (default `onboarding-batch-signals`); the namespace is the BFF's existing `ServiceBus:FullyQualifiedNamespace`.

## Bicep (POML step 5, done 2026-12-21)

Files: `infrastructure/bicep/modules/onboarding-job.bicep`, `infrastructure/bicep/customer.bicep` (wiring and two comments), `infrastructure/bicep/customer.json` (recompiled with `az bicep build`, Bicep CLI 0.49.2 (b34271ac51), the version the committed file's header already named; the only generator metadata that moves is the derived `templateHash`).

- **Queue** `onboarding-batch-signals` (param `signalQueueName`, default that name) on the stamp's existing namespace. The namespace is an `existing` resource (`serviceBusNamespaceName`, passed as `serviceBus.outputs.serviceBusName`, as for `intakeEngineJob`). Settings copied from the intake request queue: lock `PT5M`, TTL `P14D`, dead-letter on expiry, `maxDeliveryCount` 5 (`JobContract.MaxDeliveryCount`), 1024 MB, no partitioning, no sessions, `requiresDuplicateDetection: false`.
- **Exactly two role assignments**, both Azure Service Bus Data Sender (`69a216fc-b8fb-44d8-bc22-1f3c2cd27a39`), both **scope = the queue**, `principalType` ServicePrincipal, `guid(queue.id, principalId, roleId)` names:
  - the onboarding job identity (`identityPrincipalId`, customer.bicep `uamiOnboardingJob!.outputs.principalId`): sends Loaded and RolledBack;
  - the BFF identity (new param `bffPrincipalId`, customer.bicep `uami.outputs.principalId`, the stamp UAMI, as `intakeEngineJob` and `onboardingStagingStorage` receive it): sends Released.
  No namespace-scope role, no Receiver (the consumer is rules-engine-r1's), no `listKeys`, no connection-string output. The stamp UAMI already holds namespace-wide Sender and Receiver (`bff-runtime-rbac.bicep`), so the BFF grant is redundant today; it keeps the BFF's send path explicit if that role is narrowed.
- **Job env vars**: `OnboardingSignals__FullyQualifiedNamespace` = `${serviceBusNamespaceName}.servicebus.windows.net` (the expression `intake-engine-job.bicep` uses for `INTAKE_SERVICEBUS_FQDN`) and `OnboardingSignals__QueueName` = `signalQueueName`. They are plain, non-secret values in `baseEnv`; the Job's `dependsOn` also names the job's Sender grant so the first send cannot race it.
- **Not added: the BFF app setting `OnboardingSignals:QueueName`.** The BFF `appSettings` block in `customer.bicep` is unconditional; a setting emitted only when `deployOnboardingJob` is true would need a conditional merge into that block, which touches the code path of every stamp and is the file three open PRs (#4181, #3514, #2638) are editing. The code defaults the name to the contract's, which is the same value, so nothing is lost. The namespace is the BFF's existing `ServiceBus__FullyQualifiedNamespace`.
- **Everything is inside `deployOnboardingJob`**: the new parameters are passed only to the `onboardingJob` module, which is `if (deployOnboardingJob)`. The queue and the two grants are created whenever the module is (also when `onboardingJobImage` is empty; only the Job itself needs the image), so a stamp that opts in gets the queue before the first signal.
- **Flag false = unchanged, proved** by compiling `customer.bicep` before (HEAD) and after and diffing the ARM JSON (script `flagdiff.py` in the session scratchpad, not in the repo): top-level `resources` 30 vs 30 with the same names and types; exactly ONE differs, the `onboarding-job-{baseName}` deployment, whose `condition` is `[parameters('deployOnboardingJob')]` (its `dependsOn` gains the `serviceBus` and `uami` deployments, two new parameters, and the inner template changes). `variables`, `outputs`, `functions`, `languageVersion` and every other parameter are identical; the only other differences are the `deployOnboardingJob` parameter's `metadata.description` (it said "No queues") and the derived `templateHash`.
- **What-if: not run.** `az` is signed in (Spaarke Development Environment), but there is no customer.bicep stamp to compare against: the subscription's resource groups are `rg-spaarke-dev`, `rg-spaarke-platform-dev` and others, none of the form `rg-spaarke-{customerId}-{env}`, and no doc or parameter file names a dev stamp. A subscription-scope what-if for a stamp that does not exist only lists a create of everything, which says nothing about "unchanged". Run it against the first real stamp that opts in.
- **Tests**: `CustomerStampKeylessTemplateTests`, `JobQueueDuplicateDetectionOffGuardTests` (the new queue sets the literal `false`, so no list needed an entry), `IOptionsDriftTests` and the other Bicep-scanning ArchTests pass; the full ArchTests project: 3441 passed, 0 failed (191 of them in the Bicep-scanning classes run first).

## Still needs the main session

1. ~~Bicep~~ done, see "Bicep" above (what-if still to run against the first real stamp).
2. Publish-size delta against a fresh master build (one new package in the JOB only, none in the BFF; the BFF adds ~6 small source files). Not measured here.
3. Adversarial review (FULL rigor; one pass).
4. The commit, and `ProcessingJobWriters` at the next master merge (project CLAUDE.md gotcha 2026-12-09): add `ImportBatchSignalClaim` (it creates a `sprk_processingjob` row through the typed path) beside `OnboardingStageRunCreator` and `ImportBatchStageRuns`.
5. Send rules-engine-r1 the commit so they can add their contract test reading `ImportBatchSignalContract.cs` (task constraint).
6. Owner OK on the atomic-create evidence above (or a DEV probe).

## Known limits and things noticed

- A claim row is a type 8 row of the batch with no person. Review F2 (2026-12-13) showed the earlier reasoning ("no approval can follow a claim") does not hold, so `OnboardingApprovalService.StageRunPersonsAsync` now excludes claim rows with the shared predicate `ImportBatchStageRuns.IsSignalClaim` / `NotASignalClaimFilter` (key prefix `onb-sig:`; a stage run's key is `onboarding-stage-...`). Any other reader that lists a batch's type 8 rows as stage runs must use the same predicate.
- A claim is a lease: a crash between the claim and the consumer's work, or a lost create response, makes redeliveries answer Held until the lease expires, then the next one takes it back (Claimed). 415 must make its own build resumable (its note says it does its own chunking and resume), and a build longer than the lease must renew.
- `ImportBatchStore.ReadAsync` always reads `sprk_triggerpolicy` (up to 100 KB of text) with the core columns, so each signal send reads it though it needs only the hash. Pre-existing, not changed.
- The correlation id of the job's own sends is the stage run's `--correlation-id`; the BFF's is the caller's trace id. Neither is a column on the batch.
- Test count: see the task report; no test touches live Service Bus or Dataverse.

## Publish size (BFF, NFR-01)

Measured 2026-12-14 from fresh worktrees, Release publish, Compress-Archive Optimal: 9ec6ae2537 (before 063) 45,140,233 B; ce159bc7db (063 merged) 45,164,729 B. Delta +24,496 B; 185 files each side. Total 43.1 MB, under the 55 MB review line. `dotnet list package --vulnerable` (2026-12-14): no vulnerable packages in Sprk.Onboarding.Job (including transitive) or Sprk.Bff.Api. The only new package is Azure.Messaging.ServiceBus 7.20.2, in the job (not the BFF).


## Bicep review (Opus adversarial pass, 2026-12-21): no fix-now findings

The review checked these claims independently:
- flag false deploys nothing new;
- exactly two queue-scope Data Sender grants, with no key and no namespace grant;
- customer.json rebuilds identically;
- queue settings equal the intake queue's;
- env names match `OnboardingSignalOptions`;
- dependsOn ordering is correct.

Known limits:
- K4: no ArchTest pins the shape of the queue grants. The intake queues have none either. A later widening to namespace scope would pass every test.
- K4: the namespace host is built as `{name}.servicebus.windows.net`, as intake does. A sovereign-cloud stamp would need `serviceBusEndpoint`.
- K4: `signalQueueName` is overridable for the job only; the BFF uses the code default. customer.bicep never overrides it.
- K2: the queue and grants stay after a stamp opts out (incremental deployment); harmless.

What-if has not been run, because no dev stamp exists. Run it on the first stamp that sets `deployOnboardingJob=true`, and tell provisioning-r1 before that release reaches a stamp (their condition).
