# Test diet report — spaarkeai-mcp-bff-api-r1

**Run date**: 2026-11-30
**Branch**: work/spaarkeai-mcp-bff-api-r1 (master merged in today)
**Scope**: the 107 test files changed by the project's merged PRs (#2587 #3025 #3036 #3037 #3146 #3152 #3161 #3193 #3199 #3260 and commits tagged mcp / signals / decision). 91 C# files, 16 of them helpers with no test methods, plus 16 TypeScript files (jest). Classification only: nothing was deleted, moved or edited.

**Method.** Step 3 heuristics 0 to 14 were applied. A scripted pass counted `[Fact]`/`[Theory]`/`it()`/`test()` methods and flagged mock count, assertion count, reflection, `GetRequiredService`, `NotThrow`, name shape and size. Every flagged method, and a sample of the rest, was then read. Everything the scan did not flag was classified MAINTAIN from the scan signals (descriptive scenario names, behavioural assertions) and not read line by line. The build was not run, so the ORPHAN check rests on the absence of removed-symbol evidence, not on a compile.

**Touch-radius.** 851 of the 1,645 methods (632 C#, 219 TS) are in files that existed before the project started (2026-11-05); they are swept legacy methods. 794 are in files first added in the project window. Most "swept" files belong to the ontology / signals project (`Signals/**`, `DecisionCommit*`), the Worklist work, ebilling and ISS-010. Method-level authorship was not separated (commit subjects do not map to methods), so the swept column is per file. The findings below are given per method, and each is marked with its file's origin.

## Summary

| Class | Count | Action |
|---|---|---|
| MAINTAIN (KEEP path or co-located client test) | 1505 | confirmed (grouped by file below) |
| FITNESS FUNCTION (`tests/Spaarke.ArchTests/**`) | 100 | KEEP, heuristics 1 to 12 not applied |
| SCAFFOLDING (DELETE candidate) | 2 | commands below |
| PATH-VIOLATION-PROTECTED (scaffolding-like, under a KEEP path, no A3 evidence) | 1 | no removal command |
| AMBIGUOUS (reviewer judgment) | 7 | listed below |
| ORPHAN | 0 | none found |
| DETACHED | 0 | none found |
| PATH-VIOLATION (wrong path) | 30 | one `git mv` below |
| **Total test methods in scope** | **1645** | 1077 C# + 568 TS |

Helpers with no tests (not counted): 16 files, among them `RouteAuthorizationGuardTests.Ledger.cs`, `.Scanner.cs`, the Mcp.Conformance.Host files, `DecisionToolsTestHost.cs`, `McpTestHost.cs`, `StampWorld.cs`, `OwnershipDirectory.cs`, `laneFixtures.ts`, `wizardFixtures.ts`, `wizardHarness.tsx`.

## Delete candidates (DO NOT auto-execute)

Both are TypeScript. The KEEP-path rule is a .NET-tree rule; for client tests the convention judged is co-location next to the component, and both files already follow it.

```bash
# Method-level removals (Edit, not git rm; the rest of each file stays)
# src/client/shared/Spaarke.UI.Components/src/components/DecisionWizard/__tests__/DecisionWizard.confirmGuard.test.tsx
#   - DELETE method L59: 'the default guard is half a second'
#     B6 mirror (asserts CONFIRM_GUARD_MS === 500, the constant restated). The behaviour is covered by the
#     neighbouring double-click tests that pass an explicit confirmGuardMs. Owner: this project / Decision Wizard (file added 2026-11-14).
# src/client/shared/Spaarke.UI.Components/src/components/Worklist/__tests__/laneCountFilters.parity.test.ts
#   - DELETE method L69: 'has cases to run'
#     B10 coverage-filler (expect(cases.length > 0)). The it.each on the next test already fails in Jest when the table is empty
#     (".each called with an empty Array of table data"). Owner: this project (parity corpus, file added 2026-11-13).
```

**Protected, not a delete command**: `tests/unit/domain/Mcp/DecideLaneCategoriesParityTests.cs:Corpus_HasCases` is the same B10 shape (`Cases.Cases.Should().NotBeEmpty()`), but it sits under a KEEP path (`tests/unit/domain/**`) with no A3 evidence and no same-PR replacement. Reported as PATH-VIOLATION-PROTECTED. Owner: mcp-r2. Removal needs the A3 checklist and mcp-r2's agreement.

## Path-move commands

```bash
# 30 tests, file ADDED 2026-11-26 (after the 2026-10-12 grandfather date; absent from e91218e1f) under a non-KEEP folder.
# The tests are behavioural (post-send job, inline fallback, real cache); only the location is wrong.
# Owner: communication / ISS-010 part E (#3184), not the MCP project and not mcp-r2.
git mv tests/unit/Sprk.Bff.Api.Tests/Services/Communication/CommunicationPostSendTests.cs tests/integration/data-mutation/Communication/CommunicationPostSendTests.cs
# Caveat: tests/unit/Sprk.Bff.Api.Tests and tests/integration/data-mutation are different test projects. The move needs
# the namespace, project references and any TestInfrastructure helpers it uses to be carried over; check before applying.
```

`tests/unit/Sprk.Bff.Api.Tests/TestInfrastructure/OwnershipDirectory.cs` is a helper on master on 2026-10-12, so it is grandfathered and not a violation.

## Ambiguous — reviewer judgment

| File:Method | Ban / signals | Owner | Suggestion |
|---|---|---|---|
| tests/integration/data-mutation/Communication/BudgetInquiryEmailFilingTests.cs:TheOptIn_CannotBeSetFromARequestBody (L236) | B8 (`BindingFlags.NonPublic` reflection reads an internal property) vs a real security invariant (a JSON body can never set the opt-in) | communication / ebilling | Keep the invariant; rewrite to prove it through the send path instead of reflecting into `AlsoRegarding` |
| same file:TheThreadOptIn_CannotBeSetFromARequestBody_Item7 (L961) | B8, same reasoning for `CreateThreadPrivate` | communication / ebilling | Same rewrite |
| tests/integration/auth/Mcp/McpAuthTests.cs:ValidateTool_AuthorizedReadOnlyTitledTool_IsAccepted (L374) | B10 (`NotThrow` only) vs the allow-path control that pairs with the refusal Theory next to it; KEEP path | mcp-r2 | Keep: removing it leaves the validator able to refuse everything unnoticed. Optionally assert the validated result instead of `NotThrow` |
| tests/integration/auth/Mcp/McpCallerPathTests.cs:Test5_TheMcpTransport_IsStateless_AndTheExecutionContextFlagStaysOff (L265) | B3 (`GetRequiredService<IOptions<>>`) and a configuration pin vs the documented FR-10 / ADR-001 guard against stateful transport; KEEP path | mcp-r2 | Keep; the real-host sibling at L284 repeats the same two pins, so one copy could go with A3 evidence |
| tests/unit/domain/Signals/WorklistItemSummaryTests.cs:ACursorWithAByteFlipped_IsInvalidOrADifferentPositionNeverAnException (L219) | B10 (`NotThrow` in a loop) vs a real never-throw invariant on an untrusted cursor; KEEP path | ontology | Keep |
| src/client/shared/Spaarke.UI.Components/src/components/Worklist/__tests__/Worklist.test.tsx:'does not throw when no handler is given' (L271) | B10 (no `expect`) vs a missing-handler regression that Jest surfaces as a thrown error | Worklist (pre-window file, swept) | Add an explicit assertion that the click leaves the card unchanged, or accept as is |
| src/client/shared/Spaarke.UI.Components/src/components/Worklist/__tests__/laneCountFilters.test.tsx:'renders in dark mode' (L373) | Smoke test: asserts only that one group renders | Worklist (pre-window file, swept) | Weak; assert a theme-dependent value or drop |

**Not flagged, though a heuristic fired.** Heuristic 4 (`GetRequiredService`) matched `SignalReadRouteTests.ARequestedCancellationDuringTheAppOnlyPairRead_Propagates`, `McpHostContractTests.RealBffHost_ToolsList_...`, the `PlanAndLookupToolTests` cap test and `McpCallerPathTests` L284 and L309. In each, `GetRequiredService` only builds the system under test, and the assertion is behavioural (cancellation propagates, tools/list is exactly the five tools, published arguments). `DecisionCapabilityCallerTests` (two Theories, asserts 0, four strict mocks) asserts through `AssertUserContextRequired` and `VerifyNoOtherCalls`; the 59 `SignalRoutesContractBaselineTests` and 12 worklist baseline tests assert through a golden-contract helper, so the assertion counter showed zero. All MAINTAIN. Ticket-id name prefixes (`Task222_`, `T145_`, `D176_DEF043_`, `Test2_`, `A142_`, `K2_`) are a naming nit, not B13: each name still carries a scenario and an expected result.

## Source-scan guards in jest (judged MAINTAIN, noted for the record)

`widgetSurface.test.ts` (13), the source-scan tests in `Worklist.test.tsx` L392, L406 and L441, `laneCountFilters.test.tsx` L486, `WorklistWidget.test.tsx` L855 and `worklistNarrative.test.tsx` L377/L389 read component sources to enforce ADR-021 (no colour literals), no-token and no-network rules, and the barrel export set. They behave as fitness functions living in the client tree. They are kept; if the enforcement ladder is applied they could move to a lint rule, which is a separate decision. `widgetSurface.test.ts` is mcp-r2's.

## Reliability registry (`tests/.reliability-registry.json`)

Two entries exist: `Admin.JobsEndpointsTests.Trigger_RunsJobOutOfBand_RecordsRun` and `Chat.ContextResolverIntegrationTests.ContextResolver_InitializesWithinThreeSeconds`. Neither is in the scope files, so **no stale entry** is required by this diff.

The opposite gap: `SignalReadRouteTests.SingleRow.cs:Task222_LatencyHarness_TheRepresentativeLane_IsFasterConcurrentThanOneRequestAtATime` (L162) asserts a wall-clock comparison (`many.Ms < one.Ms` over a 40 ms-per-call harness) and is **not registered**. The margin is large, but under the registry rule it is a timing-dependent test without a free retry. Owner: ontology (signals). Decide whether to add it or make it count-based; the sibling `(oneCaller + oneApp) < (laneCaller + laneApp)` assertion is already deterministic.

## Maintain — confirmed (grouped by file; counts exclude the flagged methods above)

All C# files below sit under a KEEP path (`integration/auth|contract|data-mutation|regression`, `unit/domain`); TS files are co-located `__tests__` folders next to their component. "Origin" is in-window (first added on or after 2026-11-05) or pre-window (swept).

| File | MAINTAIN | Origin | Owner |
|---|---|---|---|
| Spaarke.AI.Widgets/src/widgets/workspace/__tests__/WorklistWorkspaceWidget.test.tsx | 8 | pre-window (swept) | unassigned (Worklist/Decision Wizard UI) |
| Spaarke.Communication.Components/src/components/EmailWorkspace/__tests__/EmailWorkspace.test.tsx | 19 | pre-window (swept) | communication/ISS-010 |
| Spaarke.Communication.Components/src/logic/actions/__tests__/archiveStatus.test.ts | 10 | pre-window (swept) | communication/ISS-010 |
| Spaarke.DailyBriefing.Components/test/worklistSectionRegistration.test.tsx | 14 | pre-window (swept) | unassigned (Worklist/Decision Wizard UI) |
| UI.Components/DecisionWizard/__tests__/DecisionWizard.closeOnEscape.test.tsx | 5 | in-window | unassigned (Worklist/Decision Wizard UI) |
| UI.Components/DecisionWizard/__tests__/DecisionWizard.confirmGuard.test.tsx | 6 | in-window | unassigned (Worklist/Decision Wizard UI) |
| UI.Components/DecisionWizard/__tests__/DecisionWizard.evidenceSeams.test.tsx | 10 | in-window | unassigned (Worklist/Decision Wizard UI) |
| UI.Components/DecisionWizard/__tests__/DecisionWizard.foundFinding.test.tsx | 8 | in-window | unassigned (Worklist/Decision Wizard UI) |
| UI.Components/DecisionWizard/__tests__/DecisionWizard.hostSeams.test.tsx | 9 | in-window | unassigned (Worklist/Decision Wizard UI) |
| UI.Components/DecisionWizard/__tests__/DecisionWizard.lookupSeams.test.tsx | 3 | in-window | unassigned (Worklist/Decision Wizard UI) |
| UI.Components/DecisionWizard/__tests__/DecisionWizardHost.strictMode.test.tsx | 2 | in-window | unassigned (Worklist/Decision Wizard UI) |
| UI.Components/DecisionWizard/__tests__/decisionDisplay.failureMessage.test.ts | 4 | in-window | unassigned (Worklist/Decision Wizard UI) |
| UI.Components/LookupField/__tests__/LookupField.staleAndFailure.test.tsx | 13 | in-window | unassigned (Worklist/Decision Wizard UI) |
| UI.Components/Worklist/__tests__/IssueLine.finding.test.tsx | 4 | in-window | unassigned (Worklist/Decision Wizard UI) |
| UI.Components/Worklist/__tests__/Worklist.test.tsx | 41 | pre-window (swept) | unassigned (Worklist/Decision Wizard UI) |
| UI.Components/Worklist/__tests__/WorklistInvoiceReview.test.tsx | 15 | in-window | unassigned (Worklist/Decision Wizard UI) |
| UI.Components/Worklist/__tests__/WorklistLaneCollapse.test.tsx | 11 | pre-window (swept) | unassigned (Worklist/Decision Wizard UI) |
| UI.Components/Worklist/__tests__/WorklistRenderItem.test.tsx | 4 | in-window | unassigned (Worklist/Decision Wizard UI) |
| UI.Components/Worklist/__tests__/WorklistWidget.test.tsx | 49 | pre-window (swept) | unassigned (Worklist/Decision Wizard UI) |
| UI.Components/Worklist/__tests__/composeIssueLine.finding.test.ts | 7 | in-window | unassigned (Worklist/Decision Wizard UI) |
| UI.Components/Worklist/__tests__/laneCountFilters.parity.test.ts | 0 | in-window | unassigned (Worklist/Decision Wizard UI) |
| UI.Components/Worklist/__tests__/laneCountFilters.test.tsx | 38 | pre-window (swept) | unassigned (Worklist/Decision Wizard UI) |
| UI.Components/Worklist/__tests__/worklistNarrative.test.tsx | 27 | pre-window (swept) | unassigned (Worklist/Decision Wizard UI) |
| widgets/spaarke-decisions/App.test.tsx | 7 | in-window | mcp-r2 |
| widgets/spaarke-decisions/DecideLane.reload.test.tsx | 15 | in-window | mcp-r2 |
| widgets/spaarke-decisions/DecideLane.test.tsx | 38 | in-window | mcp-r2 |
| widgets/spaarke-decisions/WizardDialog.chain.test.tsx | 24 | in-window | mcp-r2 |
| widgets/spaarke-decisions/billingLinkOut.test.ts | 11 | in-window | mcp-r2 |
| widgets/spaarke-decisions/checkBundleSize.test.ts | 9 | in-window | mcp-r2 |
| widgets/spaarke-decisions/decideLaneFetch.test.ts | 13 | in-window | mcp-r2 |
| widgets/spaarke-decisions/hostTheme.test.ts | 1 | in-window | mcp-r2 |
| widgets/spaarke-decisions/lookupTypeAhead.field.test.tsx | 3 | in-window | mcp-r2 |
| widgets/spaarke-decisions/lookupTypeAhead.test.ts | 18 | in-window | mcp-r2 |
| widgets/spaarke-decisions/mcpFetch.test.ts | 32 | in-window | mcp-r2 |
| widgets/spaarke-decisions/mcpHost.test.tsx | 14 | in-window | mcp-r2 |
| widgets/spaarke-decisions/widgetSurface.test.ts | 13 | in-window | mcp-r2 |
| widgets/spaarke-decisions/wizardBridge.test.ts | 20 | in-window | mcp-r2 |
| widgets/spaarke-decisions/wizardClose.test.tsx | 10 | in-window | mcp-r2 |
| widgets/spaarke-decisions/wizardEvidence.test.tsx | 5 | in-window | mcp-r2 |
| widgets/spaarke-decisions/wizardFlow.test.tsx | 21 | in-window | mcp-r2 |
| widgets/spaarke-decisions/wizardGuards.test.tsx | 3 | in-window | mcp-r2 |
| tests/integration/Sprk.Bff.Api.IntegrationTests/Signals/SignalReadRouteTests.Concurrency.cs | 7 | in-window | ontology |
| tests/integration/Sprk.Bff.Api.IntegrationTests/Signals/SignalReadRouteTests.InvoiceReview.cs | 4 | in-window | ontology |
| tests/integration/Sprk.Bff.Api.IntegrationTests/Signals/SignalReadRouteTests.SingleRow.cs | 8 | in-window | ontology |
| tests/integration/Sprk.Bff.Api.IntegrationTests/Signals/SignalReadRouteTests.cs | 106 | pre-window (swept) | ontology |
| tests/integration/auth/Mcp/DecisionsPrivilegeReductionTests.cs | 6 | in-window | mcp-r2 |
| tests/integration/auth/Mcp/McpAuthTests.cs | 16 | in-window | mcp-r2 |
| tests/integration/auth/Mcp/McpCallerPathTests.cs | 8 | in-window | mcp-r2 |
| tests/integration/auth/Signals/DecisionCapabilityCallerTests.cs | 5 | in-window | ontology |
| tests/integration/auth/Signals/DecisionLookupRouteAuthTests.cs | 5 | in-window | ontology |
| tests/integration/contract/Api/Mcp/DecisionsWidgetResourceTests.cs | 7 | in-window | mcp-r2 |
| tests/integration/contract/Api/Mcp/McpHostContractTests.cs | 15 | in-window | mcp-r2 |
| tests/integration/contract/Api/Mcp/PlanAndLookupToolTests.cs | 17 | in-window | mcp-r2 |
| tests/integration/contract/Api/Mcp/ShowDecisionsToolTests.cs | 23 | in-window | mcp-r2 |
| tests/integration/contract/Api/Signals/DecisionLookupRouteContractTests.cs | 5 | in-window | ontology |
| tests/integration/contract/Api/Signals/SignalRoutesContractBaselineTests.cs | 59 | in-window | ontology |
| tests/integration/contract/Api/Signals/SignalWorklistRouteContractBaselineTests.cs | 12 | in-window | ontology |
| tests/integration/data-mutation/Communication/BudgetInquiryEmailFilingTests.cs | 27 | in-window | communication/ISS-010 |
| tests/integration/data-mutation/Mcp/CompleteDecisionToolTests.SendChoice.cs | 3 | in-window | mcp-r2 |
| tests/integration/data-mutation/Mcp/CompleteDecisionToolTests.cs | 12 | in-window | mcp-r2 |
| tests/integration/data-mutation/Mcp/CompleteDecisionToolWireTests.cs | 8 | in-window | mcp-r2 |
| tests/integration/data-mutation/Mcp/McpCommitCallerPathTests.cs | 3 | in-window | mcp-r2 |
| tests/integration/data-mutation/RecordOwnership/SecureChildOwnershipAiToolTests.DecisionCommitEquivalence.cs | 7 | in-window | ontology |
| tests/integration/data-mutation/RecordOwnership/SecureChildOwnershipAiToolTests.DecisionCommitLatency.cs | 3 | in-window | ontology |
| tests/integration/data-mutation/Signals/AssignTaskNotifierTests.cs | 57 | pre-window (swept) | ontology |
| tests/integration/data-mutation/Signals/CallerMetadataReadMemoRequestScopeTests.cs | 10 | in-window | ontology |
| tests/integration/data-mutation/Signals/DecisionCommitServiceTests.Capability.cs | 5 | in-window | ontology |
| tests/integration/data-mutation/Signals/DecisionCommitServiceTests.InvoiceReview.cs | 12 | in-window | ontology |
| tests/integration/data-mutation/Signals/DecisionCommitServiceTests.cs | 170 | pre-window (swept) | ontology |
| tests/integration/regression/Mcp/McpResultSizeTests.cs | 7 | in-window | mcp-r2 |
| tests/integration/regression/Signals/DecideLanePagingTests.cs | 16 | in-window | ontology |
| tests/unit/domain/Mcp/DecideLaneCategoriesParityTests.cs | 3 | in-window | mcp-r2 |
| tests/unit/domain/Mcp/McpToolResultsTests.cs | 3 | in-window | mcp-r2 |
| tests/unit/domain/Mcp/PlanEvidenceBoundTests.cs | 6 | in-window | mcp-r2 |
| tests/unit/domain/Signals/DecisionActionCatalogTests.cs | 95 | pre-window (swept) | ontology |
| tests/unit/domain/Signals/DecisionCapabilityListPlanTests.cs | 6 | in-window | ontology |
| tests/unit/domain/Signals/DecisionLookupSearchTests.cs | 16 | in-window | ontology |
| tests/unit/domain/Signals/DecisionResultMapperTests.cs | 23 | in-window | ontology |
| tests/unit/domain/Signals/DecisionToolErrorPartialTests.cs | 5 | in-window | ontology |
| tests/unit/domain/Signals/DoLanePrivacyTests.cs | 24 | pre-window (swept) | ontology |
| tests/unit/domain/Signals/SignalSuppressionTests.cs | 90 | pre-window (swept) | ontology |
| tests/unit/domain/Signals/WorkItemPrivilegeTests.cs | 13 | in-window | ontology |
| tests/unit/domain/Signals/WorklistItemSummaryTests.cs | 14 | in-window | ontology |

ArchTests (FITNESS FUNCTION, KEEP, 100 methods): `ADR010_DITests.cs` 5, `RequestMetadataScopeCallerGuardTests.cs` 3, `RouteAuthorizationGuardTests.Mcp.cs` 7 (owner mcp-r2), `RouteAuthorizationGuardTests.cs` 85 (shared route-auth guard). The two helper partials `.Ledger.cs` and `.Scanner.cs` hold no tests.

## Count delta

- Test methods in scope: 1645 (1077 C#, 568 TS); 794 in files added during the project window, 851 in swept pre-window files.
- MAINTAIN 1505, FITNESS FUNCTION 100, SCAFFOLDING 2, PATH-VIOLATION-PROTECTED 1, AMBIGUOUS 7, PATH-VIOLATION 30 (a move, not a removal).
- Net post-diet expected count: 1645 - 2 = 1643 after the two TS removals (1642 if the protected C# test is later removed with A3 evidence); the 7 ambiguous stay unless the reviewer rules otherwise.

## Ownership notes

Since 2026-11-25 mcp-r2 owns tests for `Api/Mcp/**`, the MCP ledger (`RouteAuthorizationGuardTests.Mcp.cs`), the conformance host and the spaarke-decisions widget transport, and the ontology project owns Signals tests. These candidates need the owner's agreement before any change: `DecideLaneCategoriesParityTests.Corpus_HasCases` (mcp-r2), the `McpAuthTests` and `McpCallerPathTests` ambiguous items (mcp-r2), the `WorklistItemSummaryTests` ambiguous item (ontology), the unregistered latency test (ontology). The two TS removals and the two Worklist ambiguous items sit outside both owners' lists. The move and the two `BudgetInquiry` items belong to the communication / ISS-010 work.

## Industry citation

Build-vs-maintain criteria per ADR-038 §7 (Beck "delete the scaffolding"; Feathers characterization-vs-behavior; Google test-sizes; DHH less-tests), 17-ban classifier B1-B17, with Amendment A3 for ORPHAN and DETACHED.

## Reviewer decisions (mcp-r1, task 090, 2026-11-30)

- **Applied (ours):**
  - deleted `DecisionWizard.confirmGuard.test.tsx` "the default guard is half a second" (B6) and its now-unused `CONFIRM_GUARD_MS` import;
  - deleted `laneCountFilters.parity.test.ts` "has cases to run" (B10: Jest's `it.each([])` already fails on an empty table);
  - `git mv` `CommunicationPostSendTests.cs` (ISS-010 Part E, our PR #3260) to `tests/integration/data-mutation/Communication/`. Correction to the classifier: `data-mutation/**` compiles into the same `Sprk.Bff.Api.Tests` project (csproj `Compile Include="..\..\integration\data-mutation\**"`), so no namespace or reference change is needed; two files there already keep the `Services.Communication` namespace.
  - Verified: both jest files pass (14 tests); the moved file's tests pass in the filtered `dotnet test` run (final review, 388 passed).
- **Kept, PATH-VIOLATION-PROTECTED:** `DecideLaneCategoriesParityTests.Corpus_HasCases` (mcp-r2, KEEP path). It is a B10 duplicate of xUnit's empty-theory failure; offered to mcp-r2, not deleted here.
- **AMBIGUOUS, all kept:** each guards a real invariant (a security property set only server-side, the allow-path control for the refusal tests, the stateless-transport FR-10 pin, never-throw on a tampered cursor). The two Worklist render-only tests (no `expect` / one render check) are weak but pre-existing, and outside this project's diff.
- **Reliability registry:** `SignalReadRouteTests.SingleRow.cs` `Task222_LatencyHarness_…` compares wall-clock times and is not registered; passed to ontology (their file).
