# Test diet report — spaarke-SPA-external-access-platform-r4

**Run date**: 2026-12-02
**Branch**: work/spaarke-SPA-external-access-platform-r4-wrapup (= origin/master)
**Scope**: the 41 .NET test files touched by R4's merged PRs (2681 2818 2837 2840 2886 2894 2900 2929 2941 2971 2976 3000 3033 3048 3055 3113 3160 3180 3203 3267 3311 3322 3333 3397 3437 3484 3565), plus a client sweep. Skill: `.claude/skills/test-diet/SKILL.md` Steps 2-4; ADR-038 section 7 with A1, A2 and A3; `.claude/constraints/testing.md`; `tests/CLAUDE.md`.

## Method and limits (read first)

- 1,015 `[Fact]`/`[Theory]` methods in 40 files. The 41st, `InMemoryContactIdentityStore.cs`, is a test double and is not classified. `DocumentDestroyAuthorizationTestFixture.cs` is a fixture and `RouteAuthorizationGuardTests.Ledger.cs` is census data; neither has test methods.
- R4-written vs swept was derived from the 27 PR diffs (`gh pr diff`). **R4-added** means the method signature appears as a `+` line, or the whole file was created by an R4 PR. **R4-modified** means the method body contains a line an R4 PR added. This is approximate: common lines such as `var result = ...` can over-attribute. **Swept** is everything else (touch-radius rule).
- `git log -- <path>` takes minutes in this repo, so file age came from `git ls-tree e91218e1f`. That is how grandfathering was decided.
- Every method got a mechanical screen: B1 `HttpMessageHandler` mocks, B3 DI, B4 ctor-null, B7 mock count vs assertions, B8 non-public reflection, B10 NotThrow-only, B13 name shape, B15 ratio, and `Thread.Sleep`/`Task.Delay`/`Stopwatch`/Skip. About 40 methods were read in full, covering every flagged candidate below and most files' headers. MAINTAIN therefore means "no ban signature found", not "each body read line by line".
- Two-segment descriptive names such as `ASecondRun_ChangesNothing` state scenario and outcome, so they are not B13. No `Test1` or `Foo_Works` names were found.
- B1: no `Mock<HttpMessageHandler>` anywhere. The files use hand-written `HttpMessageHandler` fakes (`ScriptedHttp`, `FakeDataverse`, `StatusHandler`, ...), which the tests' own headers and B1 permit.
- B5/B7: only `CallerPrincipalResolverTests` is mock-heavy (grandfathered, swept).
- B8 (non-public reflection): `ContactIdentityBinderOwnerTeamTests`, `DataverseContactIdentityStoreTests`. Reflection over public static fields (`EventReadPathTests`, `AuthenticationSchemeCensusTests`) is not B8.
- Timing: `EventReadPathTests.cs:250` passes `DateTime.UtcNow` into an event-log construction (swept). That is a convention breach (use `FakeTimeProvider`), not a B-ban. No `Task.Delay`, `Thread.Sleep` or `Stopwatch` was found.

## Summary

| Class | Count (methods) | R4-added | R4-modified | Swept | Action |
|---|---|---|---|---|---|
| FITNESS FUNCTION (ArchTests, A1) | 65 | 0 | 0 | 65 | KEEP, not classified further (heuristic 0) |
| SCAFFOLDING (DELETE candidate) | 3 | 0 | 0 | 3 | review below |
| AMBIGUOUS | 19 | 2 | 3 | 14 | listed below |
| PATH-VIOLATION (new file outside KEEP) | 12 | 0 | 2 | 10 | `git mv` below |
| ORPHAN | 0 | | | | none found; no production symbol checked was missing |
| DETACHED | 0 | | | | none found (`TheCopyCheck_Fires...` tests a test helper; see AMBIGUOUS) |
| MAINTAIN | 916 | | | | confirmed at KEEP path or grandfathered |
| **Total methods** | **1,015** | **135** | **285** | **595** | |

R4-written (added + modified) is 420 methods; 595 are swept.
R4-added methods per file are concentrated in the new files: BinderFaultStatus 13, LicensedFirstSignInHint 6, WorkforceContactRecordTabs 5, ExternalRecordDocumentsGridConfiguration 8, ExternalEventIsTaskRead 5, ExternalEventTypeCreate 16, ExternalMeRecordLevels 9, ExternalRootEventCreate 15, the four regression files 18 (Issue2271 4, Issue2449 4, Issue2499 8, Issue2892 2), and some added methods in shared files.

## Section A — R4-written methods

### Delete candidates
None. Every R4-added method is behavioural at a KEEP path, with no B1/B3/B4/B8 signature.

### Ambiguous (R4-written)

| File:Method | Origin | Reason | Suggestion |
|---|---|---|---|
| `ExternalRecordDocumentsGridConfigurationTests.cs:Definition_NamesTheAdmittedIdTheDocumentEntityAndTheOwnersColumns` | R4-added | 11 assertions pin config-JSON constants (B6 mirror / B16 flavour). The surrounding tests in the file are behavioural. | Keep if the JSON is the contract the SPA reads; otherwise fold into the read test. |
| `ExternalEventIsTaskReadContractTests.cs:BuildEventsQuery_SelectsTheTypeLookup` | R4-added | One assertion that a query string contains a column (B6). A2 allows it only if the builder is a deliberate `internal` contract member. | Confirm that, else delete (the route test `Events_TheTypeLookup_NeverReachesTheWire_OnlyTheBoolean` covers behaviour). |
| `ExternalModuleColumnAllowListTests.cs:*` NotThrow case (line 638) | R4-modified (#2941/#3033) | NotThrow is the only assertion (B10). Acceptance by a void guard may be the whole behaviour. | Assert on the registered module instead. |
| `ExternalRecordDocumentRoutesTests.cs:1137` `NotThrowAsync` | R4-modified | Same B10 shape. | Same. |
| `ExternalTodoScopeTests.cs:999` `NotThrow` | R4-modified | Same B10 shape. | Same. |

Method-level R4 findings are otherwise nil. The regression files (`Issue2271`, `Issue2449`, `Issue2499`, `Issue2892`) are named `Issue{N}_*Tests.cs` at `tests/integration/regression/` as required. The R4 contract files sit at `tests/integration/contract/Api/ExternalAccess/` and mirror `src/`.

## Section B — Swept methods (existing code noticed in passing)

### Delete candidates (method-level, no commands auto-run)

```bash
# tests/integration/auth/UnifiedAccessControl/IdentityBinding/ContactIdentityBinderOwnerTeamTests.cs
#   - DELETE method ABinder_CannotBeBuiltWithoutAnOwnerPolicy                 (B4 ctor null check; swept)
#   - DELETE method TheCustomerBusinessUnitPolicy_NeedsItsInputs              (B4 ArgumentNullException x2; swept)
# tests/unit/Sprk.Bff.Api.Tests/Infrastructure/ExternalAccess/DataverseContactIdentityStoreTests.cs  (grandfathered file, method swept)
#   - DELETE method TheBindIntentRead_HasNoGrantLeg                           (B8: GetMethods(NonPublic) asserts private names are absent; the second half is a B6 path-literal mirror)
```
Both files are under KEEP or grandfathered paths. `ContactIdentityBinderOwnerTeamTests` is under `tests/integration/auth/**`, so the deletion needs a same-PR replacement or the A3 evidence. For B4 the replacement is "none needed": per B4 the guard is `ThrowIfNull`, not a test.

### Ambiguous (swept or mod-or-swept)

| File:Method | Ban | Reason | Suggestion |
|---|---|---|---|
| `ContactIdentityBinderOwnerTeamTests.cs:WithOwner_CopiesEveryPropertyOfNewContactDetails_AndSetsTheOwner`, `WithOwner_ReturnsTheDetailsUnchanged_WhenNoOwnerResolved` (3 cases), `TheCopyCheck_FiresOnACopyThatDropsAProperty_AndNotOnACompleteOne` | B8 (and B17 flavour) | Uses `GetMethod("WithOwner", NonPublic)` reflection, but guards a real defect class (a property dropped by a positional copy). Reflection is banned; `InternalsVisibleTo` is allowed (A2). | Make `WithOwner` `internal` and call it directly; the controls test then stays as-is. |
| `ContactIdentityBinderOwnerTeamTests.cs:TheNoOwnerPolicy_NeedsAReason` | B4-adjacent | Argument validation of a reason string, not a ctor null check. | Keep unless the factory validation is dropped. |
| `ModuleEntitlementResolverTests.cs:PartnerSwitch_IsBoundFromTheExternalAccessSection_AndDrivesTheRegisteredDescriptor`, `PartnerSwitch_BlankOrNonBooleanValue_FailsStartup` | B3-adjacent | Build a `ServiceProvider` and `GetRequiredService`, but assert config binding and fail-closed startup behaviour. | Keep; they pass the "what breaks" test. |
| `ModuleEntitlementResolverTests.cs:PartnerInventionIntakeEnabled_DefaultsOff` | B16 | A default-value check. | Delete unless the default is a stated fail-closed rule. |
| `IdentityLinkReconciliationTests.cs:TheJobShipsEnabled_EveryFiveMinutes_WithWritesGatedByTheSwitch` | B3 | Reads a DI-built job's registration. | Probably B3 scaffolding; not read in full. Reviewer decides. |
| `ExternalNotificationFeedTests.cs:Seen_StoresTheMarker_KeyedByThePrincipalId_WithAThirtyDayTtl` | B7/B9 | Verify-only against a cache mock (no state assertion). | Replace with a round trip through an in-memory cache. |
| `EventDateOnlyTests.cs:ReadUrls_SelectAllSixDateColumns` | B6 | A query-string mirror. | Delete or fold into a read test. |
| `WorkforceCeilingRouteFamilyTests.cs:TheFixtureDefault_IsEveryRoutesPrivilege` | B3 plus path | Resolves `EndpointDataSource` from the host to check the double against every route. A useful drift guard, but it is a structural check living outside ArchTests. | Keep. Move with the file (path section). |
| `CallerPrincipalResolverTests.cs:WorkforceStrategy_ResolverDenies_ShortCircuitsWithForbidden`, `WorkforceStrategy_EvaluatorAnswerWithNoneRightsEntries_BuildsAPrincipalWithoutThem` | B7 shape | 3 mocks, 1-2 assertions, but the assertions are behavioural. Grandfathered file. | Keep. |

### Whole-file notes
- `tests/Spaarke.ArchTests/*` (65 methods): heuristic 0, FITNESS FUNCTION, KEEP. The `InlineData`-only entries in `ExternalSpaGridViewSelectorGuardTests` and `ExternalLookupAbsentReadGuardTests` are theory rows, not tests.
- `tests/integration/Sprk.Bff.Api.IntegrationTests/Events/EventRoutesLiveTests.cs`: no `[Fact]`; it uses a live-leg attribute with `Skip = "Live leg: set {UrlVar} ..."` (a concrete reason, allowed). It is a separate assembly, outside the compiled KEEP folders. Not classified per method; reviewer to confirm it is a pre-existing live suite rather than R4-created.
- `InMemoryContactIdentityStore.cs`: test double, not classified.

## Path violations

New files added after 2026-10-12 under `tests/unit/Sprk.Bff.Api.Tests/**` outside a KEEP folder (not in `e91218e1f`):

```bash
# 8 methods; drives the real host + ExternalAccessContractFixture (route family, status, ProblemDetails)
git mv tests/unit/Sprk.Bff.Api.Tests/Api/ExternalAccess/WorkforceCeilingRouteFamilyTests.cs \
       tests/integration/contract/Api/ExternalAccess/WorkforceCeilingRouteFamilyTests.cs
# 4 methods; authorization default-deny of an endpoint filter
git mv tests/unit/Sprk.Bff.Api.Tests/Api/ExternalAccess/WorkforceCeilingEndpointFilterTests.cs \
       tests/integration/auth/ExternalAccess/WorkforceCeilingEndpointFilterTests.cs
```
The namespaces can stay: the KEEP folders are compiled into `Sprk.Bff.Api.Tests` by existing globs, so no csproj change is needed (`tests/CLAUDE.md`). `WorkforceCeilingEndpointFilterTests` was R4-modified (2 methods, task 002/F4-1); `WorkforceCeilingRouteFamilyTests` was swept.

Grandfathered, not violations (existed on 2026-10-12, only modified): `EventDateOnlyTests`, `EventReadPathTests`, `CallerPrincipalResolverTests`, `DataverseContactIdentityStoreTests`, `ExternalDataServiceTests`, `ModuleEntitlementResolverTests`. `ModuleEntitlementResolverTests` has 4 R4-added methods; they are not a violation because the file is grandfathered, though the new methods would ideally be written under a KEEP path.

## Pester file (`tests/scripts/Deploy-Release.OntologyConfig.Tests.ps1`)
`tests/scripts/` follows its own README and the KEEP paths do not apply; classified by intent only, and the xUnit B-bans are advisory here. The `Get-OntologyGate` truth table, the F2 FailedStep test and the defaults test are behavioural (MAINTAIN). In `Describe 'declares the phase'`: `defines Invoke-OntologyConfigPhase, Invoke-GridConfigApplyVerify and Get-OntologyGate` is B3-like wiring (existence check); `the -SkipPhase help lists OntologyConfig` is a B12-like string match on help text; `OntologyConfig is in the -SkipPhase ValidateSet` is AMBIGUOUS (a real param-contract, but a B6-style literal). The 'per-loop uses the gate' AST checks are fitness-style structural tests and are kept. The Pester count is not included in the xUnit totals above.

## Reliability registry
`tests/.reliability-registry.json` was checked against every file in scope: none of its 7 TimingSensitive entries (`JobsEndpointsTests`, `JobStatusSseIntegrationTests`, `ContextResolverIntegrationTests`, `ScorecardCalculatorPerformanceTests` x3, `ScopeResolverServiceTests`) or its 0 ConcurrencySensitive entries match a class or method in scope. No stale entries, no required registry action. No in-scope test has wall-clock or concurrency dependence (no `Task.Delay`/`Thread.Sleep`/`Stopwatch`).

## Client sweep (not classified per method)
R4's merged PRs touched 89 client test files: about 50 in `src/client/external-spa/tests/` (some since deleted, for example the `ProjectPage.*` and `RecordDetailModal` tests) and the shared-library `__tests__` under `DataGrid`, `commandBar`, `InvoiceSubmission` and `RecordCommandBar`. Most are behavioural React Testing Library suites or source-scan guards (`*.sources.test.ts`, `NoTodoSurface`, `no-mock-identity`). The only file that looks like scaffolding under the same bans (B10/B12, presence-only assertions) is `DataGrid.emptyHeaderCard.test.tsx`: all 9 of 9 `expect()` calls are `toBeInTheDocument`/`toBeDefined`-style presence checks. Presence-heavy but behavioural, for the reviewer to glance at: `DataGrid.fetchXmlLoadError`/`fetchXmlPagingError` (13/20 and 14/21), `HeaderNoDeadButtons` (2/3), `DocumentLibrary.hasFile` (6/11), `DocumentDetail.hasFile` (3/6).

## Count delta
- Methods in scope: 1,015 (R4-written 420, swept 595).
- Recommended deletes after reviewer confirmation: 3 methods (all swept), plus 2 Pester `It` blocks.
- AMBIGUOUS to resolve: 19.
- Net post-diet expected count if all 3 deletes are confirmed: 1,012.

## Industry citation
Build-vs-maintain criteria per ADR-038 section 7 (17-ban classifier B1-B17), with Amendments A1 (ArchTests KEEP), A2 (`InternalsVisibleTo`) and A3 (orphan/detached).

## Reviewer decisions (task 090, 2026-12-02)

Every action this report proposes was reviewed. **No test is deleted or moved by R4.**

**R4-written ambiguous methods (5): all KEEP.**
- The three NotThrow-only methods (`ExternalModuleColumnAllowListTests.Register_WhenTheDeclaredPrimaryNameIsOnTheListInAnotherCase_Accepts`, `ExternalTodoScopeTests.AssertSingleRegardingLookup_TreatsTheResolverTypeBindAsNotAParent`, and the secure-container `NotThrowAsync` step in `ExternalRecordDocumentRoutesTests`) are the must-not-fire halves of must-fire throw tests in the same file. The project rule (NFR-07, `CLAUDE.md` §2 Tests) requires them, and B10 does not apply to a negative control.
- `Definition_NamesTheAdmittedId...` pins the grid-configuration id the BFF admits for external reads. That is an access boundary, not a mirror.
- `BuildEventsQuery_SelectsTheTypeLookup` pins a lookup name that cannot be derived (the D-21 class of defect, #2892).

**Swept delete candidates (3): not R4's, so not deleted here.** These are `ContactIdentityBinderOwnerTeamTests` (two B4 methods, KEEP path `tests/integration/auth/**`, so a deletion needs a replacement or A3 evidence) and `DataverseContactIdentityStoreTests.TheBindIntentRead_HasNoGrantLeg` (B8/B6, grandfathered). Their owner is unified-access-control-r2 (identity binding), and they were reported to it.

**Path violations (2): not R4's files.** `WorkforceCeilingRouteFamilyTests.cs` and `WorkforceCeilingEndpointFilterTests.cs` were created by another project and only modified by R4 (2 methods). The proposed `git mv` was reported to unified-access-control-r2, which owns the workforce ceiling, so it can move them without a conflicting edit.

uac-r2 filed the swept candidates and the path violations as #3573 (2026-12-02), linked to this report.

**Client sweep:** `DataGrid.emptyHeaderCard.test.tsx` (R4, D-32 #3009) is KEEP. Its presence and absence checks are the behaviour under test (no empty band above the grid header), and it fails on the old code (PR #3437).

**Reliability registry:** no action.
