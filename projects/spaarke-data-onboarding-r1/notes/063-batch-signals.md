# Task 063: batch signals and contract test

Status: code and tests done 2026-12-13 (sonnet / high, FULL). **Open for the main session:** the Bicep (POML step 5, deliberately skipped), the publish-size delta, the adversarial review, the commit. Nothing is committed.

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

`Validate` returns the first failure's stable code (`ONBOARDING_SIGNAL_*`, never a value from the message): body over 4 KB, not JSON, not an object, duplicate field, unknown field (envelope or payload), missing field, wrong type, a string over 64 characters, a correlation id outside its pattern, and a bad shape for each payload field, plus job type, subject, key and job id that do not follow from the payload.

## Who sends what, and when

| Signal | Sender | Needs the batch in status | Wired by |
|---|---|---|---|
| Loaded | the job: `ServiceBusImportBatchSignalSender` | Verified | 061 (verify) |
| Released | the BFF: `ImportBatchSignalPublisher` (through `JobSubmissionService.SubmitToNamedQueueAsync`) | Released | 062 |
| RolledBack | the job: `ServiceBusImportBatchSignalSender` | Rolled back | 062 (rollback) |

Both: read the batch (`ImportBatchSignalFacts.ReadAsync`), refuse with **`ONBOARDING_SIGNAL_STATUS_NOT_WRITTEN`** and send nothing unless the stored status matches (also `ONBOARDING_SIGNAL_BATCH_NOT_FOUND`, `ONBOARDING_SIGNAL_BATCH_FACTS_MISSING`, `ONBOARDING_SIGNAL_INVALID_INPUT`), build the envelope through `ImportBatchSignalContract.TryPrepare` (it validates before it returns), send one message. A send fault propagates to the caller and never changes the status; a retry re-sends the same key and the same job id.

Call shape for 061 and 062: `SendAsync(Guid batchId, ImportBatchSignalType type, string? correlationId, string? releaseId, CancellationToken ct)` returning `ImportBatchSignalSendResult(Sent, Code)`. Both senders are `internal` to their assembly. The BFF publisher is a concrete in `OnboardingAdminModule` (`AddTransient`); the job's sender is built lazily by `AddOnboardingSignals(configuration)`, which `OnboardingJobModule` calls once. **Neither is called by anything yet** (061 and 062 wire the callers).

## The claim (receive side)

`Spaarke.Dataverse.Onboarding.ImportBatchSignalClaim.TryClaimAsync(consumer, batchId, signalType)` (signalType is the payload's `Loaded`, `Released` or `RolledBack`): one `CreateAsync` of a `sprk_processingjob` (job type 8, the batch lookup, `sprk_idempotencykey` = the signal key, stage `signal-{type}`, status In progress) whose primary id is `ClaimIdFor(consumer, batchId, signalType)` (SHA-256 of consumer plus key). A create of an existing primary id faults with DuplicateRecord `0x80040237` (matched by the typed code only, also through the `InvalidOperationException` that `DataverseServiceClientImpl.CreateAsync` wraps it in) and the answer is false. No read first. Any other fault (an alternate-key fault, a privilege fault, a throttle, a timeout) propagates, so the delivery is retried. The consumer name is `^[a-z][a-z0-9-]{0,29}$`, for example `rules-docket-build`. Not registered in DI: 415 registers it.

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
- `RecordOwnerAssignmentCensusTests`: a new `CensusEntry("ImportBatchSignalClaim.cs", "sprk_processingjob", 1, Waived, Permanent)`. The claim row is a transport marker (ids, the key, a status; read by nobody; owned by the creating application identity; no person), like the ACS thread-key row; the census says never to waive a row that carries a secure record's content or participants, and this one carries neither. **uac-r2 should confirm the waiver** (the alternative, Routed, would need the BFF's ownership resolver in `Spaarke.Dataverse`, which cannot reference it, or an owner parameter on the claim, which the stage-run rule forbids).
- `ServiceBusClientGuardTests`: `CanonicalConstructionSites` gains `Sprk.Onboarding.Job/Signals/SignalServiceCollectionExtensions.cs`, the job's composition root (a third deployable; the guard's text says that is the case an entry is for). The BFF's `ServiceBusSenderGuardTests` is BFF-only and unaffected.
- `IOptionsDriftTests`: `OnboardingSignalOptions` in the census with no demanded key (the queue name defaults to the contract's).
`OnboardingStageRunCreateBoundaryTests` and the layer test (the job never references `Sprk.Bff.Api`) stay green with no change.

## Config the Bicep must supply (deferred, see below)

- Job (Container Apps Job env): `OnboardingSignals__FullyQualifiedNamespace` = the stamp's Service Bus host name (`spaarke-{customerId}-{env}-sbus.servicebus.windows.net`), `OnboardingSignals__QueueName` (default `onboarding-batch-signals`). Read lazily: a stage that sends no signal, and `noop`, need neither.
- BFF app settings: `OnboardingSignals:QueueName` (default `onboarding-batch-signals`); the namespace is the BFF's existing `ServiceBus:FullyQualifiedNamespace`.

## NOT DONE: Bicep (POML step 5 and its acceptance criterion)

Skipped on the owner's rule: `infrastructure/bicep/modules/onboarding-job.bicep`, `customer.bicep` and `customer.json` are untouched. Three open PRs from other projects touch `customer.bicep` (#4181, #3514, #2638), which is the POML's own STOP trigger; the main session coordinates it. When it is done:
- the `onboarding-batch-signals` queue in `onboarding-job.bicep` (TTL and dead-letter settings copied from the intake request queue, `intake-engine-job.bicep` :183), duplicate detection off (a create-time property; `JobQueueDuplicateDetectionOffGuardTests` scans the queue resources);
- exactly two **queue-scope** Azure Service Bus Data Sender assignments, for the job identity and the BFF identity; no namespace-scope role, no shared key, no connection-string output;
- the two settings above on the job;
- with `deployOnboardingJob` false the template is unchanged; `az bicep build`; what-if with the flag on and off; `CustomerStampKeylessTemplateTests` green.

## Still needs the main session

1. Bicep (above).
2. Publish-size delta against a fresh master build (one new package in the JOB only, none in the BFF; the BFF adds ~6 small source files). Not measured here.
3. Adversarial review (FULL rigor; one pass).
4. The commit, and `ProcessingJobWriters` at the next master merge (project CLAUDE.md gotcha 2026-12-09): add `ImportBatchSignalClaim` (it creates a `sprk_processingjob` row through the typed path) beside `OnboardingStageRunCreator` and `ImportBatchStageRuns`.
5. Send rules-engine-r1 the commit so they can add their contract test reading `ImportBatchSignalContract.cs` (task constraint).
6. Owner OK on the atomic-create evidence above (or a DEV probe).

## Known limits and things noticed

- A claim row is a type 8 row of the batch with no person. The four-eyes check at approval reads the person of every type 8 row of the batch; claims exist only after Loaded, long after approval, and Rolled back is terminal, so no approval can follow one. If a path that re-approves after Loaded is ever added, give claim rows a stage filter there.
- A claim means "this consumer took the signal": a crash between the claim and the consumer's work makes the redelivery answer false. 415 must make its own build resumable (its note says it does its own chunking and resume).
- `ImportBatchStore.ReadAsync` always reads `sprk_triggerpolicy` (up to 100 KB of text) with the core columns, so each signal send reads it though it needs only the hash. Pre-existing, not changed.
- The correlation id of the job's own sends is the stage run's `--correlation-id`; the BFF's is the caller's trace id. Neither is a column on the batch.
- Test count: see the task report; no test touches live Service Bus or Dataverse.
