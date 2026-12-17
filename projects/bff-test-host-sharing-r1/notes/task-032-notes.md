# Task 032 notes — Api.Documents identity, profile, create ownership, related-record card

Branch `claude/ths-p3-032`, from master `057873fd8d` (Phases 1 and 2 merged). Only files under `tests/` and this project's `notes/`
changed; `git diff --name-only 057873fd8d HEAD -- src` is empty.

## Fixture design per class

| Class | Fixture | Hosts |
|---|---|---|
| `DocumentIdentityContractTests` | `DocumentIdentitySharedHost` (new, in `DocumentIdentityContractTests.cs`) | 1 |
| `DocumentIdentityByIdContractTests` | `DocumentIdentitySharedHost` | 1 |
| `RelatedRecordCardContractTests` | `DocumentIdentitySharedHost` | 1 |
| `DocumentProfileContractTests` | `DocumentProfileTestWebAppFactory` (the class's own factory, now a shared-host fixture) | 1 |
| `DocumentCreateOwnershipContractTests` | `DocumentCreateTestWebAppFactory` (nested `OfficeTestWebAppFactory`, now a shared-host fixture) | 1 |
| `OfficeAttachmentSaveNamingTests` | `OfficeVersionSaveSharedHost` (task 012, unchanged) + `IdentityRouteHost` (new, nested) | 2 |

Every class derives `SharedHostTest<TFixture>`; `using var factory = new X(...)` became `var factory = Fixture.Use(...)` (or `Fixture`).
No assertion, test name, `[Theory]` row or attribute changed, and no test was added.

### DocumentIdentityTestWebAppFactory / DocumentIdentitySharedHost

- The factory is now `public`, not `internal sealed` (a public class fixture type is required by xUnit). Its per-test public constructor is
  unchanged (031 and 035 still call it): `(Mock<SpeFileStore>, Mock<IGenericEntityService>, Mock<IAccessDataSource>, Mock<CallerRecordAccessProbe>? = null)`.
- A second, `protected` constructor takes `HostMode.Shared`; `public sealed class DocumentIdentitySharedHost` is the xUnit fixture over it.
  Same shape as task 020's quick-create factory.
- Shared mode registers forwarders over four `Slot<T>`s: `Spe`, `Entities` (strict, throw when unset), `AccessSource` (strict) and `Probe`
  (an OPTIONAL override: scoped registration `sp => Probe.IsSet ? Probe.Current : defaultProbe(sp)`, default read first with
  `RegisteredDefault.Of<CallerRecordAccessProbe>(services)`; no new copy of the helper). `Use(spe, entities, access, probe = null)` sets the slots
  and returns the host; it throws in per-test mode. `CreateHost` throws if a shared host is built twice (no `WithWebHostBuilder`).
- No state to reset on the shared host: the identity route reads no cache (`IAccessDataSource` is replaced, so `CachedAccessDataSource` is bypassed)
  and each test's doubles live in the slots. `SharedHostFixture.CreateSlot` registers `slot.Reset` as a reset action, which `SharedHostFixture.BeginTest`
runs before the next test; `EndTest` only clears the in-use mark.

### DocumentProfileTestWebAppFactory

Only consumer is its own class, so it has no per-test mode. Two strict slots (`IDocumentDataverseService`, `IAccessDataSource`), `Use(dataverse, access)`,
`CreateHost` guard. The constant `DocumentId` is shared across tests that arrange different access answers: safe, the doubles are slots and nothing is cached.

### DocumentCreateOwnershipContractTests

The nested factory implements `ISharedHostFixture` (`SharedHost = new SharedHostFixture(GetType()); EnableSharedHost(SharedHost);
SharedHost.Register(ResetDoubles)`). `ResetDoubles()` is `Dataverse.Reset(); ApplyDefaults();`; `ApplyDefaults()` clears the recorded requests,
privileges asked and tokens passed, sets `HoldsCreate = true` and re-applies the connection, create and acting-user business-unit setups. `HoldsCreate` is
`{ get; set; }` now (was `init`), set per test.

### OfficeAttachmentSaveNamingTests

Two shared fixtures (the save host and the identity route's host), the two-fixture pattern of task 021: the second fixture's test is begun in the
constructor (if that throws the first is ended and the exception rethrown) and ended in `OnTestEnd()`. `IdentityRouteHost` is a
`DocumentIdentityTestWebAppFactory` in shared mode whose `ConfigureWebHost` also replaces `IDataverseService` with a mock, as the old `WithWebHostBuilder` did.

## Deviations from the POML / brief

1. **`OfficeAttachmentSaveNamingTests` stays at 2 hosts, not 1.** The POML (and the task 014 budget reason) expect the identity route to join the save host.
   It cannot without changing a shared fixture file under `data-mutation/OfficeVersionSave/` (the identity route needs `CustomWebAppFactory` /
   `FakeAuthHandler` and strict generic-entity/access doubles; the save host is an `OfficeTestWebAppFactory` world). That is an escalation, so I did not.
   The deferral is resolved in the sense that matters: the per-test `WithWebHostBuilder` host is gone, the ratchet entry is removed, and both hosts are
   shared fixtures. Budget row stays 2 with a new reason (see `host-budget/032.md`).
   **Owner decision, 2026-12-12: "Accept 2 hosts".** `OfficeAttachmentSaveNamingTests` keeps 2 hosts. Reasons: only one test ever built the identity host,
   and merging the harnesses conflicts (the `IDataverseService` composite answers `IGenericEntityService` on the save host, and the two hosts use different
   auth handlers). Same two-fixture shape as the task 021 precedent.
2. **Two-factory test in `DocumentCreateOwnershipContractTests`** (`PostDocument_AContainerThatIsNotTheCallersBusinessUnitContainer_IsTheSame403_AndWritesNothing`).
   The old test built two hosts and compared the 403s. On one host the two requests are made in sequence with `noPrivilege.HoldsCreate = false` set between them,
   so the assertions on `otherContainer.CreatedRequests` / `Ownership.Requests` now observe the one shared double after both requests. They are the same
   assertions and still prove "writes nothing" (a write by either request would show). Assertion text unchanged.
3. **Probe override, two tests prove nothing about the swap (named owner exception granted 2026-12-12, see `decisions.md`, entry "Optional-slot exception: task 032 DocumentIdentityContractTests withheld rows").** The `Probe` slot is an optional override because the old per-test
   host left the probe at its default for most tests. The two tests that set `Probe(matterId, AccessRights.None)`
   (`ResolveIdentity_ForAnArchiveWithNoSlot_WhenTheCallerMayNotReadTheRecord_Returns200WithoutTheCard_AndSaysItIsWithheld` and
   `GetDocumentIdentity_ForAnArchiveWithNoSlot_WhenTheCallerMayNotReadTheRecord_Returns200WithoutTheCard_AndSaysItIsWithheld`) assert "card withheld", which the
   host's default fail-closed probe gives too, so they cannot show the swap took effect. Seed S1 shows the guard itself
   is still tested (both fail when the production check is reverted), but not that the override reaches the route. The two "MayReadIt" tests do prove the swap (card shown).
   A strict `Probe` slot was rejected: all three identity handlers take `CallerRecordAccessProbe` from `[FromServices]` (`FileAccessEndpoints.cs:281, 307, 340`),
   so 23 tests that pass no probe would need a hard-coded double, which conversion-procedure section 2 forbids.
4. `DocumentIdentityTestWebAppFactory` went from `internal sealed` to `public` (class-fixture requirement); its per-test constructor is unchanged.
5. Ledger BEFORE shows 9 hosts for `DocumentCreateOwnershipContractTests` against a budget of 8 (the two-factory test builds 2); AFTER is 1.

## Before / after (one run of the six classes, ledger `SPRK_TEST_HOST_LEDGER`, `--no-build`, 2026-12-12)

BEFORE on the unconverted tree (master `057873fd8d`), AFTER on the converted tree. 49 passed, 0 failed in both; class + method name lists identical
(49 each, `diff` empty).

| Class | Tests before / after | Hosts before | Hosts after | Test-seconds before | Test-seconds after |
|---|---|---|---|---|---|
| `DocumentCreateOwnershipContractTests` | 8 / 8 | 9 | 1 | 50.9 | 9.1 |
| `DocumentIdentityByIdContractTests` | 11 / 11 | 11 | 1 | 73.0 | 10.3 |
| `DocumentIdentityContractTests` | 11 / 11 | 11 | 1 | 72.4 | 9.7 |
| `DocumentProfileContractTests` | 10 / 10 | 10 | 1 | 67.1 | 9.7 |
| `RelatedRecordCardContractTests` | 4 / 4 | 4 | 1 | 24.9 | 9.6 |
| `OfficeAttachmentSaveNamingTests` | 5 / 5 | 2 | 2 | 13.0 | 15.9 |
| Total | 49 / 49 | 47 | 7 | 301.3 | 54.3 |

Wall (TRX first start to last finish): 86.7 s before, 42.4 s after (`dotnet test` duration 1 m 12 s before, 15 s after). Test-seconds are the sum of per-test
durations: the first test of each class now pays the host build, so five classes sit near 9 to 10 s.

## Leak check (`scripts/quality/Invoke-TestLeakCheck.ps1 -Class <FQN> -NoBuild`, converted tree)

All six: `VERDICT: IDENTICAL` (normal, reversed and each-test-alone, 0 failed in all three runs):
DocumentIdentityContractTests 11/11, DocumentIdentityByIdContractTests 11/11, DocumentProfileContractTests 10/10, DocumentCreateOwnershipContractTests 8/8,
RelatedRecordCardContractTests 4/4, OfficeAttachmentSaveNamingTests 5/5. The unconverted classes build one host per test, so they cannot differ either; the
verdict is identical by construction and now also by measurement on the shared host.

## Seeded production regressions (throwaway worktree off `057873fd8d`, never committed, worktree removed)

Each run with the six classes, once with the unconverted test files and once with the converted ones. Failing lists identical.

| Seed (src file, one line) | Failing before | Failing after | Identical | Tests |
|---|---|---|---|---|
| S1 `Api/FileAccessEndpoints.cs` `CallerMayReadDerivedRecordAsync`: `return (rights & AccessRights.Read) == AccessRights.Read;` becomes `return true;` | 2 | 2 | yes | the two `..._WhenTheCallerMayNotReadTheRecord_Returns200WithoutTheCard_AndSaysItIsWithheld` tests of `DocumentIdentityContractTests` |
| S2 `Api/DataverseDocumentsEndpoints.cs` `AuthorizeDocumentCreateAsync`: `if (!RecordContainerResolver.IsSameContainerId(decision.ContainerId, request.ContainerId))` becomes `if (!RecordContainerResolver.IsSameContainerId(decision.ContainerId, request.ContainerId) && decision.ContainerId is null)` (the business-unit container check passes wrongly; compiles). Run with `DocumentCreateOwnershipContractTests` only, throwaway detached worktrees at `057873fd8d` and at this branch's HEAD `2411816783`, removed after | 1 | 1 | yes | `DocumentCreateOwnershipContractTests.PostDocument_AContainerThatIsNotTheCallersBusinessUnitContainer_IsTheSame403_AndWritesNothing` (7 of 8 pass in both) |
| S3 `Api/FileAccessEndpoints.cs` `GetDocumentIdentity`: `document_not_found` answered 410 instead of 404 | 1 | 1 | yes | `DocumentIdentityByIdContractTests.GetIdentity_WhenTheRowIsGoneAfterAuthorization_Returns404ProblemDetails` |
| S4 `Api/DataverseDocumentsEndpoints.cs`: line `.AddDocumentAuthorizationFilter("read")` removed from the GET `/{id}` route | 1 | 1 | yes | `DocumentProfileContractTests.GetDocument_WhenCallerLacksReadOnTheDocument_Returns403AndLeaksNoProfileData` |
| S5 `Api/DataverseDocumentsEndpoints.cs` create route: `request.OwningTeamId = owningTeamId;` commented out | 1 | 1 | yes | `DocumentCreateOwnershipContractTests.PostDocument_WhenTheBodyNamesAnOwnerTeamAndAnId_OwnsItByTheCallersTeam_AndNeverTakesTheId` |

S2 was first tried as skipping the create-privilege check at `if (!holdsCreate)`, which failed to build (`if (false)` is CS0162, an error here); it was
rerun on 2026-12-12 as the container-check seed in the table (the review's K3 finding: that test changed its act sequence and no seed covered it). Not completed: S6 (swap name/number in the related-record card)
was started and interrupted by the restart: no result, nothing to report. The seed patches are described here in words only.

## Keeps own host

None. No start-up-assertion tests in these classes.

## Ratchet and other registries

- `tests/Spaarke.ArchTests/WithWebHostBuilderRatchetTests.cs`: removed the `OfficeAttachmentSaveNamingTests.cs` entry (the only entry owned by 032). The five
  Documents classes had no entries.
- `tests/.reliability-registry.json`: no entries for any of these classes, so nothing deleted, nothing added.
- `tests/unit/Sprk.Bff.Api.Tests/host-budget.json`: not edited; proposed rows in `host-budget/032.md`.

## Runs

- Baseline build (unconverted) and AFTER build (converted): 0 warnings, 0 errors.
- Consumers of `DocumentIdentityTestWebAppFactory` outside this task (031, 035: `DocumentEmailIdentity*`, `DocumentEmailOwnSlotReadCheckContractTests`,
  `Issue975_ProblemJsonContentTypeTests`) are unchanged and use the per-test constructor; folder run below covers them.
- Folder run (resumed session, 2026-12-12): `dotnet test tests/unit/Sprk.Bff.Api.Tests --filter "FullyQualifiedName~Sprk.Bff.Api.Tests.Api.Documents.|FullyQualifiedName~Sprk.Bff.Api.Tests.Integration.DataMutation.OfficeVersionSave.|FullyQualifiedName~Issue975_ProblemJsonContentTypeTests"`:
  550 passed, 0 failed, 0 skipped (7 m 32 s on the shared machine). Covers the six converted classes and every consumer of the three factories (the five `DocumentEmail*` classes, `Issue975_...`, the `OfficeVersionSave` fixtures' other classes).
- `dotnet test tests/Spaarke.ArchTests/` (full): 3396 passed, 0 failed (12 m 6 s).
- `dotnet format whitespace . --folder --verify-no-changes --include <the seven changed .cs files>`: clean.
- Resume check: no zero-filled or truncated file among the seven changed files or the two notes; `git diff --stat 057873fd8d HEAD -- src` is empty; no Stopwatch / DateTime.UtcNow / Task.Delay / mutex / temp path added. Measurements above were taken on the committed code (unchanged since).
