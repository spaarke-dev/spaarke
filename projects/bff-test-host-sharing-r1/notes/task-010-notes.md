# Task 010 notes — pilot: OfficeVersionSave factory shared mode + four classes

Branch `claude/test-host-sharing-p1-pilot` (base `a71011d7ea`, Phase 0 merged). Rigor FULL (tests/**).

## 1. Design (copy this for 011–014)

**Base factory (`OfficeTestWebAppFactory`)** — additive, off unless a derived factory opts in:
- `protected void EnableSharedHost(SharedHostFixture)` registers the resets of the state the base owns:
  - `Ownership`: a fresh `RecordOwnershipResolverDouble` per test. It is registered through a never-unset `Slot<IRecordOwnershipResolver>` forwarder, and `UseOwnership(double)` swaps in a test's own (shared mode only; it throws on a per-test host).
  - `IDistributedCache`: emptied. In shared mode the factory registers `MetricsDistributedCache(ResettableDistributedCache)`, which is the same decorator `CacheModule` adds, over a `MemoryDistributedCache` that `Reset()` replaces (it has no clear). This holds the `IdempotencyFilter` replays (tests reuse keys such as `same-key`) and, under `ITenantCache`, the finalization "processed" marks.
  - `IMemoryCache`: `MemoryCache.Clear()` on the built host's services, which `CreateHost` captures.
- Per-test mode (`_sharedHost is null`) registers exactly what it did before.

**`TestAuthHandler`**: no change. Per-test identity already comes from each request (`X-Test-Oid`, `X-Test-Unauthenticated`), so nothing needs resetting.

**`OfficeVersionSaveWorld`**: no change.

**`OfficeVersionSaveTestWebAppFactory`** is now unsealed and implements `ISharedHostFixture`.
- `new OfficeVersionSaveTestWebAppFactory(world)` is unchanged: one host, one world, per test. It also creates an unused `SharedHost`, so the interface holds.
- A new **protected** parameterless ctor is the shared mode: a `Slot<OfficeVersionSaveWorld>` (unset before every test) and `EnableSharedHost`.
- `World` resolves to the ctor's world in per-test mode and to the current slot otherwise. `UseNewWorld()` / `UseWorld(w)` set it; they are shared mode only.
- Every double reads `World` when it is called, not when the host is built: `world.` became `World.`, and `FinalizationBus` takes `Func<OfficeVersionSaveWorld>`.

**`OfficeVersionSaveSharedHost`** (sealed, empty) is the class fixture for a class that needs nothing more. xUnit needs a fixture type with a single public constructor, which is why the shared ctor is protected and this type exists (see §2).

**Class-specific fixtures** derive from `OfficeVersionSaveTestWebAppFactory`, call base `ConfigureWebHost` first, register their extras once, each forwarding to a slot, and add their own resets:
- `OfficeVersionSaveNarrowingHost` (new file) is used by `OfficeContentDuplicateJobStatusTests` and `OfficeAttachmentContentDuplicateTests`. It registers `AddStatedNarrowingCaller(() => Narrowing.Current.Mode, () => Narrowing.Current.AppOnly)` once. Its `Slot<NarrowingState>` is set by each test's nested `Host`, which now takes the fixture: fresh world, fresh state, own client, and its `Dispose` disposes only the client.
- `OfficeEmailDocumentCommunicationLinkTests.CaptureHost` (nested) replaces the per-test `WithWebHostBuilder`.
  - `Slot<ICommunicationDataverseService>` → `.Proxy` singleton.
  - `Slot<CaptureArrangement>` carries the capture service, communications, resolver, probe, enricher Graph and log recorder, which each test's `Host(..)` builds exactly as before:
    - `EmailUploadCaptureService` is registered **scoped** from the slot. It was a singleton; its only consumer, `OfficeService`, is scoped.
    - `ReconciledEmailFiling` is scoped from the slot.
    - `OfficeEmailEnricher` is scoped: built over the test's Graph when one was given, otherwise `ActivatorUtilities` builds the default registration, as before.
    - A forwarding `ILoggerProvider` writes to the current test's `RecordingLoggerProvider`, or to nothing.
  - `Host(..)` is now an instance method that sets the slots (plus `UseOwnership` for `documentOwnership`) and returns the fixture. Its 33 call sites changed `using var factory = Host(` → `var factory = Host(`; the fixture is not disposed by a test.
- `OfficeVersionSaveRevertTests` uses `OfficeVersionSaveSharedHost`: `Fixture.UseNewWorld()` + `Fixture.CreateClient()`.

**Background work**: none outlives a request. There is no `Task.Run` or queue in the Office save path (`OfficeProfileQueue` replaced the old `Task.Run`), hosted services are removed by the base factory, and the Service Bus sender mock runs inside the save request (awaited). The `Func<World>` in `FinalizationBus` therefore always reads the requesting test's world.

## 2. Deviations from the POML

1. **New file** `tests/integration/data-mutation/OfficeVersionSave/OfficeVersionSaveNarrowingHost.cs`. Two classes share the same extra registration (the stated narrowing caller), so it is one fixture type rather than two copies nested in each class.
2. **New fixture type `OfficeVersionSaveSharedHost`** in the base factory file. The first after-run failed all 9 `OfficeVersionSaveRevertTests` with "Class fixture type … may only define a single public constructor". `OfficeVersionSaveTestWebAppFactory` must keep its public `(world)` ctor for unconverted consumers, so the shared ctor became protected and an empty sealed subclass is the fixture.
3. **`TestAuthHandler` unchanged.** It is in the POML file list, but it already reads per-test identity per request.
4. **Seed S2 rewritten.** The first version (`&&` → `||` in `WithholdContentDuplicateJobIdentityIfUnauthorizedAsync`) did not compile (CS8604, nullable `userId`). The seed used returns the job unredacted instead, which is the same regression: the job names a document the caller may not see.
5. **Process slip.** The first before-seed run was started with a trailing `&` instead of `run_in_background`. It finished S1, then stopped on the S2 build failure. Its `finally` restored `src/**`, which was verified clean, and no testhost was orphaned. S2–S4 were re-run in the background.

## 3. Evidence

### Numbers (TRX + ledger, same machine, shared desktop)

| Class | Tests before / after | Names identical | Hosts before / after | Test-seconds before / after |
|---|---|---|---|---|
| OfficeAttachmentContentDuplicateTests | 14 / 14 | yes | 14 / 1 | 78.8 / 5.9 |
| OfficeContentDuplicateJobStatusTests | 24 / 24 | yes | 24 / 1 | 151.9 / 12.9 |
| OfficeEmailDocumentCommunicationLinkTests | 42 / 42 | yes | 33 / 1 | 187.1 / 6.6 |
| OfficeVersionSaveRevertTests | 9 / 9 | yes | 9 / 1 | 45.7 / 7.1 |
| **Total** | 89 / 89 | yes (`diff` of sorted FQN lists empty) | 80 / 4 | 463.5 / 32.5 |

Wall for the four classes in one `dotnet test`: 197.7 s → 23.3 s. Every run had all 89 passing, and none of the four classes needs the LFS corpus.

### Leak check (`scripts/quality/Invoke-TestLeakCheck.ps1 -Class <FQN> -NoBuild`)

| Class | Runs compared | Passed in all three | Failed in all three | DIFFERENT | Verdict |
|---|---|---|---|---|---|
| OfficeVersionSaveRevertTests | 9 methods | 9 | 0 | 0 | IDENTICAL |
| OfficeAttachmentContentDuplicateTests | 10 methods (14 results) | 14 | 0 | 0 | IDENTICAL |
| OfficeContentDuplicateJobStatusTests | 24 results | 24 | 0 | 0 | IDENTICAL |
| OfficeEmailDocumentCommunicationLinkTests | 34 methods (42 results) | 42 | 0 | 0 | IDENTICAL |

No LFS-corpus exclusions: no test of these classes fails in any run.

### Must-fire seeds (described in `notes/task-010/README.md`; patches not committed, conversion-procedure §4)

| Seed | Patch | Failing before | Failing after | Lists equal |
|---|---|---|---|---|
| S1 | `OfficeDocumentPersistence.cs` ~l.160: `create.RelatedCommunicationId = communicationId` -> `null` (skipped write) | 15 | 15 | yes |
| S2 | `OfficeEndpoints.WithholdContentDuplicateJobIdentityIfUnauthorizedAsync`: returns the job unredacted (reverted guard) | 16 | 16 | yes |
| S3 | `OfficeService.IsStillTheSameOperationAsync`: `holdsContent == true` -> `!= false` (fail-closed reversed) | 1 | 1 | yes |
| S4 | `OfficeEndpoints.WithholdContentDuplicateIdentityIfUnauthorizedAsync`: `!string.IsNullOrEmpty(userId) ||` before the access check (reverted guard) | 9 | 9 | yes |

**S1** failing tests (before = after):
- `OfficeEmailDocumentCommunicationLinkTests.AttachmentSave_ByItemIdParent_WhenTheCaptureFails_IsLinkedByTheParentsRfcMessageId_NotRestricted`
- `OfficeEmailDocumentCommunicationLinkTests.AttachmentSave_ByRfcParentId_IsLinkedToTheCanonicalCommunication_WithoutReadingGraphOrCapturing`
- `OfficeEmailDocumentCommunicationLinkTests.AttachmentSave_ByRfcParent_CarryingItsEmail_CapturesTheParentFromTheRequest_AndIsLinkedToIt`
- `OfficeEmailDocumentCommunicationLinkTests.AttachmentSave_CarryingItsUnfiledCapturedEmail_FilesThatEmailToTheRecord_AskingWithTheCallersToken`
- `OfficeEmailDocumentCommunicationLinkTests.AttachmentSave_FromAMailboxGraphCannotRead_CarryingItsEmail_CapturesTheParentFromTheRequest`
- `OfficeEmailDocumentCommunicationLinkTests.AttachmentSave_OfAnAlreadyFiledEmail_NeverMovesIt`
- `OfficeEmailDocumentCommunicationLinkTests.AttachmentSave_OfAnEmailNotYetCaptured_IsLinkedToTheCommunicationItsParentCaptureCreates`
- `OfficeEmailDocumentCommunicationLinkTests.AttachmentSave_OfAnUnfiledCapturedEmail_FilesThatEmailToTheRecord_AskingWithTheCallersToken`
- `OfficeEmailDocumentCommunicationLinkTests.AttachmentSave_ToNoRecord_CarryingItsEmail_CapturesItUnfiled_AndFilesNothing`
- `OfficeEmailDocumentCommunicationLinkTests.AttachmentSave_WhenTheCaptureFails_ReadsTheSecureCommunicationByMessageId_AndIsOwnedByTheSecureTeam`
- `OfficeEmailDocumentCommunicationLinkTests.EmailSave_IsCreatedLinkedToTheCapturesCommunication_EvenWhenTheMessageIdLookupWouldMiss`
- `OfficeEmailDocumentCommunicationLinkTests.EmailSave_ReconciledToAnUnfiledCommunicationTheCallerMayNotWrite_Reports_NotPermitted_AndStillSaves`
- `OfficeEmailDocumentCommunicationLinkTests.EmailSave_ToAnOrdinaryMatter_OfASecureCommunication_IsOwnedByTheSecureTeam_AndHandsItToTheWorker`
- `OfficeEmailDocumentCommunicationLinkTests.EmailSave_WhenTheCaptureProducesNothing_TheHostsPersistenceFindsTheCommunicationByMessageId_AndLinksIt`
- `OfficeEmailDocumentCommunicationLinkTests.EmailThenItsAttachment_ReuseOneCommunication_TheSecondCaptureInsertsNothing`

**S2** failing tests (before = after):
- `Task 143 A1: a document the external narrowing hides is withheld from the job status exactly like an unreadable one(case: "internal-only-communication", path: Poll)`
- `Task 143 A1: a document the external narrowing hides is withheld from the job status exactly like an unreadable one(case: "internal-only-communication", path: Stream)`
- `Task 143 A1: a document the external narrowing hides is withheld from the job status exactly like an unreadable one(case: "lookup-fault", path: Poll)`
- `Task 143 A1: a document the external narrowing hides is withheld from the job status exactly like an unreadable one(case: "lookup-fault", path: Stream)`
- `Task 143 A1: a document the external narrowing hides is withheld from the job status exactly like an unreadable one(case: "narrowing-fault", path: Poll)`
- `Task 143 A1: a document the external narrowing hides is withheld from the job status exactly like an unreadable one(case: "narrowing-fault", path: Stream)`
- `Task 143 A1: a document the external narrowing hides is withheld from the job status exactly like an unreadable one(case: "own-restricted", path: Poll)`
- `Task 143 A1: a document the external narrowing hides is withheld from the job status exactly like an unreadable one(case: "own-restricted", path: Stream)`
- `Task 143 A1: a document the external narrowing hides is withheld from the job status exactly like an unreadable one(case: "restricted-parent", path: Poll)`
- `Task 143 A1: a document the external narrowing hides is withheld from the job status exactly like an unreadable one(case: "restricted-parent", path: Stream)`
- `Task 143 A1: an access check that throws withholds the job's artifact (fail closed)(path: Poll)`
- `Task 143 A1: an access check that throws withholds the job's artifact (fail closed)(path: Stream)`
- `Task 143 A1: without Read on the existing document, the job's artifact is withheld; the job still reads Completed(path: Poll, kind: Attachment)`
- `Task 143 A1: without Read on the existing document, the job's artifact is withheld; the job still reads Completed(path: Poll, kind: Email)`
- `Task 143 A1: without Read on the existing document, the job's artifact is withheld; the job still reads Completed(path: Stream, kind: Attachment)`
- `Task 143 A1: without Read on the existing document, the job's artifact is withheld; the job still reads Completed(path: Stream, kind: Email)`

**S3** failing tests (before = after):
- `OfficeVersionSaveRevertTests.ASecondIdenticalVersionSave_WhenTheDocumentsCurrentContentCannotBeRead_IsWritten_NotAnsweredFromTheOldJob`

**S4** failing tests (before = after):
- `Task 143 A1: a content-duplicate attachment save names the existing document to a caller who may read it`
- `Task 143 A1: a document the external narrowing hides is withheld exactly like an unreadable one(case: "internal-only-communication")`
- `Task 143 A1: a document the external narrowing hides is withheld exactly like an unreadable one(case: "lookup-fault")`
- `Task 143 A1: a document the external narrowing hides is withheld exactly like an unreadable one(case: "narrowing-fault")`
- `Task 143 A1: a document the external narrowing hides is withheld exactly like an unreadable one(case: "own-restricted")`
- `Task 143 A1: a document the external narrowing hides is withheld exactly like an unreadable one(case: "restricted-parent")`
- `Task 143 A1: an access check that throws withholds the identity (fail closed)`
- `Task 143 A1: an external caller with Read on a document the narrowing shows is told its name`
- `Task 143 A1: without Read on the existing document, its identity is withheld; "already in Spaarke" stays`

Each seed fails only its target class, before and after. `git status --short src` was empty after every run.

## 4. Keeps its own host

None. No converted test asserts on start-up.

## 5. Ratchet entries removed (`tests/Spaarke.ArchTests/WithWebHostBuilderRatchetTests.cs`)

These three files each had their reason, citation and row removed, with the blank separator lines kept (the first edit also removed one blank line after each entry; restored after review, F4-2):
- `OfficeAttachmentContentDuplicateTests.cs` (1, "010")
- `OfficeContentDuplicateJobStatusTests.cs` (1, "010")
- `OfficeEmailDocumentCommunicationLinkTests.cs` (1, "010")

`OfficeVersionSaveRevertTests.cs` had no entry.

## 6. Reliability registry

`tests/.reliability-registry.json` has no entry for any of the four classes, so nothing was removed.

## 7. Host budget

Proposal for task 019: `notes/host-budget/010.md` (4 rows → 1 host each, i.e. delete the rows).

## 8. Consumers run (per-test mode unchanged)

One `dotnet test tests/unit/Sprk.Bff.Api.Tests/ --no-build` over every class that uses the Office factories:
- `Api.Office.*`
- the rest of `DataMutation.OfficeVersionSave.*` (the four converted classes included)
- `DocumentCreateOwnershipContractTests`
- `DataMutation.DocumentModifiedByPerson.*`
- `DataMutation.RecordOwnership.*`
- regression `Issue1038_`, `Issue1084_`, `Issue1086_`, `Issue975_` and `OfficeInvoiceLegsRouteRetirementTests`
- `UploadFinalizationOwnerTeamTests`
- `TestInfrastructure.*` (including `OfficeVersionSaveFactoryTests`)

**Passed: 3992, failed 0, skipped 7** (the 7 skips are pre-existing `[Skip]`s in `OfficeEndpointsContractTests`). Duration 21 min 20 s on the shared desktop.

`dotnet test tests/Spaarke.ArchTests/`: **Passed 3262, failed 0** (includes the `WithWebHostBuilder` ratchet with the three entries removed, the derivation guard and the process-local guard).

## 9. Formatting

`dotnet format whitespace . --folder --verify-no-changes --include <the 8 changed .cs files>` passed (exit 0), and the files are CRLF as checked out.

## 9. Review (opus adversarial) and fixes
- F4-1 seed patches were committed → deleted; README describes each seed instead.
- F4-2 ratchet edit dropped the blank line after each removed entry → restored.
- K2 `WithWebHostBuilder` on a shared host would rerun CreateHost/ConfigureWebHost and repoint the caches the reset clears → CreateHost
  now throws when a shared host is built a second time.
- K4 (accepted, stated in the PR): no two tests in the converted classes share an idempotency key, so the leak check does not prove the
  distributed-cache reset; the reset is correct by reading.
- K (deliberate deviation, stated in the PR): `ResettableDistributedCache` instead of CAPABILITY-INDEX row 68's `InMemoryTenantCache.Clear()`,
  because it keeps the real TenantCache over the same MetricsDistributedCache(MemoryDistributedCache) stack CacheModule builds.
