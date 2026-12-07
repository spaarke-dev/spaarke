# Task 025 - Claim as a server-described capability of Decide-lane Work Items (FR-11)

> 2026-11-30. Rigor FULL (auth tag), opus @ high. Design and binding pins: `claim-capability-design.md`. Replaces task 019's client-side Claim.

## What changed

### BFF
| Piece | Where | What |
|---|---|---|
| Route | `Api/Signals/SignalClaimEndpoints.cs` | `POST /api/v1/signals/{signalId}/claim`, group `RequireAuthorization` + `dataverse-query` rate limit; thin adapter over `IDecisionCapability.ClaimAsync`, mapped by `DecisionResultMapper.Claim.cs`. 200 `{signalId, claim:{state:"mine"}}`. |
| Capability | `Services/Signals/DecisionCapability.Claim.cs`, `IDecisionCapability.cs` | Signed-in check, then `SignalCoreRecordAccess.AuthorizeAsync` (the Signal and its core record as the caller; uniform 404), then `WorkItemClaims.HandlerFor(lane, core table)`; no handler, a non-Decide lane or no core id is the same uniform 404. The core id is the Signal's own link; the client names only the Signal. |
| Handler seam | `Services/Signals/IWorkItemClaimHandler.cs` | `IWorkItemClaimHandler` (CoreTable, `DescribeAsync`, `ClaimAsync`), resolved by core table from DI; no registry. `WorklistClaim`, `DecisionPlanPrerequisite` (`kind`, `satisfied`, `claimedByName?`, `claimedByOther?`). |
| Intake handler | `Services/Intake/IntakeWorkItemClaimHandler.cs` | `ClaimAsync` = the existing `IntakeApprovalService.ClaimAsync` chain (Read+Write probe as the caller, team, single contact, harness switch, state, conditional If-Match write app-only), outcomes mapped to the existing `INTAKE_*` codes. `DescribeAsync` = the caller's own read of `sprk_servicerequests` (stage + claimer, chunked) with the formatted-value annotation; "mine" against the caller's own single linked contact. |
| The one fact | `SignalReadService` step 13 (`ApplyClaimsAsync`), `DecisionCapability.PlanForAsync` | Both call `HandlerFor` + `DescribeAsync` as the caller. Worklist: Lanes set, open Decide rows only, under the read gate; a fault leaves rows without `claim` (the list never fails). Plan: a fault is the existing `plan.503.access-unavailable`. |
| Caller client | `IDataverseUserClient.GetWithFormattedValuesAsync` (default member = plain GET); `DataverseUserClient` sends `Prefer: odata.include-annotations="OData.Community.Display.V1.FormattedValue"`; `CallerMetadataReadMemo` and `DecisionAccessWindowCallerClient` pass it straight through (their guard requires every member declared). |
| Retired | `Api/Intake/IntakeApprovalEndpoints.cs`, `IntakeApprovalAuthorizationFilter.cs` | Deleted; `IntakeClaimRouteRetirementTests`; route census 159 -> 159 (ledger entry moved to the new route). |
| DI | `SignalsModule` | `AddScoped<IWorkItemClaimHandler, IntakeWorkItemClaimHandler>()`, unconditional (the route maps unconditionally). |

### Client
- Shared lib: `utils/claimSignal.ts` (the one POST over the host's authenticatedFetch; fixed sentences; logs id/status/reason code), `claim(signalId)` on `WorklistService` and `DecisionWizardService`; `Worklist/WorklistClaim.tsx` (row: Claim / Claimed by you / Claimed by {name} / Claimed); the FOUND step renders the `claim` prerequisite (no step-list or summary change) and holds Next until the reloaded plan says satisfied; unknown kinds ignored.
- Removed: 019's `preDecision`, `rowAction`, `WorklistRowActionButton` (+ test), SpaarkeAi `intakeClaimService` (+ test) and its `ThreePaneShell` wiring. Kept: 019's no-dismissal path, triage note, work type.

## Root §11

- **Existing:** IntakeApprovalService (claim chain), the intake claim route (retired here), SignalCoreRecordAccess, the commit route's claim refusal, the billing `invoiceReview` row annotation, 019's client claim pieces (removed).
- **Extension:** the route moves onto IDecisionCapability; the chain becomes the first implementation of one narrow per-core-table interface; read and plan each gain one optional member; the caller client gains one default member. No registry.
- **Cost of doing nothing:** Claim stays host-wired: the Console row cannot show it, the Record Decisions dialog and Copilot each need their own wiring, and no surface can show who holds an item.

## Placement (root §10)

In the BFF: the claim is a Dataverse write gated on caller-identity record checks over the Signals model that already lives there (Signals idiom: the capability authorizes itself, as the commit and plan routes do; no ADR-008 filter, see deviation 1). No new package, no background work, no AI dependency.

Publish size (Release publish, `Compress-Archive`, short-path worktrees): fresh master `ad8da9160e` 41.94 MB (43,972,599 bytes, 194 files); branch `fbd4fb795f` 41.92 MB (43,954,075 bytes, 194 files); delta -0.02 MB (the branch is behind master; this task adds no package). Vulnerable packages (`dotnet list package --vulnerable --include-transitive` on the branch): none.

## Deviations

1. **No endpoint filter.** The route authorizes inside `IDecisionCapability` (SignalCoreRecordAccess), the Signals routes' idiom (Path C, comply: the commit and plan routes do the same), not an ADR-008 `AddEndpointFilter`. The route ledger records it as a HandlerDecision with line citations.
2. **Decorator pass-throughs.** `CallerMetadataReadMemo` and `DecisionAccessWindowCallerClient` gained a pass-through for the new member: without it the interface default (plain GET) would drop the annotation and every "other" claim would lose its name. Pinned by `CallerFormattedValueReadTests` (the real client on a recording wire).
3. **Worklist fixture.** The worklist route tests (`SignalReadRouteTests`) use `ScriptedWorkItemClaimHandler`; the real intake handler is covered by `IntakeWorkItemClaimHandlerTests` and the route contract tests.
4. **`claimedByOther` (review fix).** Added to the plan prerequisite so a holder whose name the caller's read masks is "Claimed by someone else", never an offer to claim (uac-r2 pin 2). Additive, not serialized when false.

## Tests (counts at commit)

- Unit project, filter Signals|Intake|OntologyAdminAuthoring|Mcp|RouteRetirement|WorkItemClaim|CallerMetadataReadMemo|CallerFormattedValue: 7,039 pass / 0 fail / 11 skipped.
- ArchTests 2,915 / 0. Integration project `SignalReadRouteTests` 248 / 0.
- New: `SignalClaimContractTests` (every uac-r2 must-fire/must-not-fire pin; 11 baselines `claim.*`), `IntakeWorkItemClaimHandlerTests`, `CallerFormattedValueReadTests`, `IntakeClaimRouteRetirementTests`, `WorkItemClaimsTests`; plan claim tests (`plan.200.intake-approval.claim-other`); worklist claim tests (`worklist.200.lanes.claims`); `IntakeApprovalAuthorizationTests.ACommitWithoutTheWizard_OnAnUnclaimedItem_IsRefusedAtPreflightAndAtExecute_AndNothingIsWritten` (approve, reject, complete-triage; `InvalidState`). No existing baseline changed.
- Fail-before: with the step-13 annotation, the plan prerequisite and the Prefer header stubbed out, the worklist baseline, the three plan claim tests and the three wire tests fail; the route and retirement tests fail on old code by construction. Client review fixes: 2 fail on the committed code, pass after.
- Shared lib DecisionWizard + Worklist + claimSignal: 40 suites, 708 pass. client eslint: 0 errors (2 pre-existing unused-directive warnings). `tsc`: no error in changed files (pre-existing unresolved `@spaarke/auth` / `@tiptap` in this worktree). SpaarkeAi shell + workspace jest: 282 pass; 2 suites cannot load without a LegalWorkspace install (pre-existing, as 019).

## Reviews

Two opus adversarial passes, then a scoped re-check of the fix diff (no F-class). F-class fixed in `fbd4fb795f`: (1) the plan could not tell a masked holder from "unclaimed" (added `claimedByOther`); (2) the client's 403/404 sentences named causes the status cannot establish (now neutral). Also added: no job enqueued and no caller-side write after a claim. Known limits below.

## Known limits (K-class)

- ~~A reader without Write, or outside the owning team, sees "unclaimed" and a Claim button.~~ Closed by `f4692b4ea2` (#3518): the describer also answers `canClaim`, from the claim write's own checks (owning team, one contact, Read and Write as the caller, one batched rights lookup per describe), so Claim is offered only to someone who can use it; the claim write stays the authority. The neutral 404/403 sentence remains for a claim that is refused anyway.
- A caller who cannot read the intake stage gets no claim state and no prerequisite; the commit route still refuses (`InvalidState`). The claimer column is unsecured (pinned by `IntakeClaimerColumnUnsecuredGuardTests`), so a set claimer always shows as claimed ("mine" or "other"); when the caller's read carries no display name it is "other" with no name ("Claimed by someone else", `claimedByOther`), never unclaimed.
- "Needs a claim" is keyed on the core table + the stages a claim is possible in (`IntakeRequestStages.IsClaimable`: Awaiting approval, Needs triage; issue #3449), not the Signal's policy: a future, unrelated Decide policy on `sprk_servicerequest` would also show Claim while the request is at one of those stages. Only the intake policy targets the table today. A request at any other stage (in review, returned, closed) has no claim state at all, claimed or not.
- The claim route authorizes with SignalCoreRecordAccess's default Do-lane "mine" rule (its documented contract: only the commit route opts out); a fault in that read on a Do-lane Signal answers 503 rather than the 404. Reveals nothing beyond the plan route.
- The formatted value of a lookup may be returned even when the caller cannot read the target contact (Dataverse behaviour; the mechanism uac-r2 pinned). Listed in the access diff.
- `claimSignal` maps the intake reason codes (`INTAKE_ALREADY_CLAIMED`, `INTAKE_DISABLED`) by name; a second handler with its own codes falls to the generic sentences.
- ~~After a refused claim the wizard keeps the Claim button until reopened.~~ Closed by `f4692b4ea2`: any claim answer, refused or not, re-reads the plan in place and raises `onClaimChanged`; the Worklist reads its lanes again when the wizard closes.
- The plan open (REST and `spaarke_get_decision_plan` alike) asks the claim handler once (`DescribeAsync`) and `SignalCoreRecordAccess` reads the core record once (`$select=createdon`): two reads of the same row for different columns, by different owners. Not merged (issue #3449 item 5): merging them would couple the access check to the handler's columns for one batched read.
- No test fails if the intake handler's DI registration is removed (it would fail closed: always 404, no claim state); a resolution test would be an ADR-038 B3 DI-registration test.

## Review request for ontology-r1 (contract, baselines, shared components)

Task 025 (server-described Claim) is ready for your build-time review, per your 2026-11-30 conditions (a)-(d). Branch `work/spaarke-intake-pipeline-r1`, commits `36b00c0a09` (BFF + tests), `093de41ccc` (client), `fbd4fb795f` (review fixes).

Contract (all optional, additive, `WhenWritingNull` / `WhenWritingDefault`):
- Worklist item: `claim: { state: "unclaimed" | "mine" | "other", claimedByName? }`, only on open Decide rows of the Lanes set whose core table has a claim handler.
- Decision plan: `prerequisites: [{ kind: "claim", satisfied, claimedByName?, claimedByOther? }]`. `kind` is a closed set (`claim` only); `claimedByOther` (added in review) is true when someone else holds it, named or not, so a masked holder is never shown as unclaimed. `claimedByName` is a display name only.
- One fact: `IWorkItemClaimHandler.DescribeAsync` (as the caller), picked by `WorkItemClaims.HandlerFor(lane, core table)`, feeds both. Worklist fault: rows without `claim`; plan fault: the existing `plan.503.access-unavailable`.
- Route: `POST /api/v1/signals/{signalId}/claim` on `IDecisionCapability.ClaimAsync` (new default member), `SignalClaimEndpoints` + `DecisionResultMapper.Claim`. Handler is a narrow interface resolved by core table from DI; no registry.
- Commit route unchanged: it already refuses an unclaimed intake action at preflight and execute (`InvalidState`); new test `IntakeApprovalAuthorizationTests.ACommitWithoutTheWizard_OnAnUnclaimedItem_IsRefusedAtPreflightAndAtExecute_AndNothingIsWritten`.

Baselines (#3016): no existing baseline changed. New: `plan.200.intake-approval.claim-other`, `worklist.200.lanes.claims`, and `claim.*` (200, 401, 403 x2, 404 uniform, 409 x2, 503 x2). `Plan_200_ASignalOnACoreTableWithNoHandler_IsByteIdentical` proves the existing intake plan baseline is unchanged with a handler registered. Signals filter 7,039/0, ArchTests 2,915/0.

Shared components (DecisionWizard, Worklist):
- DecisionWizard: `DecisionPrerequisite` type; `DecisionClaimState` in the item context; FOUND step renders the claim block (Claimed by you / Claimed by {name}. / Claimed by someone else. / prompt + Claim) and `canAdvance` holds Next only on an unsatisfied claim prerequisite. Step list and summary unchanged (DI-186 unaffected). `DecisionWizardService.claim(signalId)` optional.
- Worklist: `WorklistItemClaim` type, `WorklistClaim.tsx` per row, `WorklistService.claim(signalId)` optional; rows without `claim` render no extra DOM.
- `utils/claimSignal.ts`: the one POST over the host's fetch; fixed sentences.
- Removed 019's seams: `preDecision`, `rowAction`, `WorklistRowActionButton`, SpaarkeAi `intakeClaimService` and its ThreePaneShell wiring. 019's ConfirmStep, decisionRecording and decisionDraft (no-dismissal path, triage note) and the work type are untouched.
- Tests: DecisionWizard + Worklist + claimSignal 40 suites / 708 pass; absent data, unknown kind, one call per click, reload, masked holder covered.

Known limits for you: "needs a claim" is keyed on core table + intake stage (a future unrelated Decide policy on `sprk_servicerequest` would show Claim); the claim route uses `SignalCoreRecordAccess.AuthorizeAsync` with its default Do-lane rule (only the commit route opts out, per its doc). Please confirm or object before merge.

## Review request for uac-r2 (access diff)

Task 025 access diff, against your 2026-11-30 pins. Branch `work/spaarke-intake-pipeline-r1`, commits `36b00c0a09`, `093de41ccc`, `fbd4fb795f`.

Removed: `POST /api/v1/intake/requests/{requestId}/claim` and `IntakeApprovalAuthorizationFilter` (retirement test `IntakeClaimRouteRetirementTests`; route census stays 159, the ledger entry moved to the new route).

Added: `POST /api/v1/signals/{signalId}/claim`, group `RequireAuthorization`, rate limit `dataverse-query`. Order:
1. signed-in caller (else 401; caller unresolved 403, not id-dependent);
2. `SignalCoreRecordAccess.AuthorizeAsync`: the Signal, then its core record (`$select=createdon`), both as the caller (OBO); any failure is the uniform 404;
3. handler by core table (Decide lane only); no handler, no core id, non-Decide lane: the same uniform 404;
4. the existing `IntakeApprovalService.ClaimAsync` chain with the Signal's own core id (never a client value): Read+Write probe as the caller (else the same uniform 404; a non-intake request is 404 too), then team 403, single contact 403, harness switch 503, state 409, then the conditional If-Match write of `sprk_assignedtointernal` only, app-only.
No grant, access-ledger row, share or job: tested (only the claimer column written; no create; no caller-side POST/PATCH/DELETE; nothing enqueued).

Claim state and name: `DescribeAsync` reads `sprk_servicerequests` (stage + claimer) as the caller via the new `IDataverseUserClient.GetWithFormattedValuesAsync` (Prefer formatted-value annotation, OBO; the real client and both caller-client decorators pass it to the wire, tested). The name is the formatted value on the caller's own read, only for state "other"; no annotation means no name ("Claimed" / "Claimed by someone else."). "Mine" compares with the caller's own single linked contact (the claim write's rule). Nothing cached across users (WhoAmI memo is per request). Rows come only from the caller's own worklist read; a non-reader gets no row and the fact is not read for it (tested).

Tests for your must-fire / must-not-fire list: `SignalClaimContractTests` (uniform-404 theory over 9 causes comparing status, content type, normalized body and header names; 403 team and contact none/several/represents-others; 503 only after the record checks; two at once exactly one 409; 200 member with Write), `IntakeWorkItemClaimHandlerTests` (Alice sees mine, Bob sees other with name; masked; faults), worklist claim tests, `CallerFormattedValueReadTests`.

Points for you:
- A reader without Write sees "unclaimed" and a Claim button (the read cannot reveal Write); the click gets the neutral 404 sentence "This item isn't available for you to claim."
- Dataverse may return a lookup's formatted value even when the caller cannot read the target contact; this is the mechanism you pinned, so the name can be visible to a reader of the request who cannot read the contact.
- A caller who cannot read the intake stage gets no claim state; the commit route still refuses. A set claimer never reads as unclaimed (a hidden name gives "Claimed by someone else").
- A fault in the Do-lane "mine" read on a Do-lane Signal answers 503 rather than 404 on this route (same as the plan route).
Please confirm or object before merge.

## Peer review fixes (2026-11-30)

- **uac-r2 F4** (`2f2190c5fb`): the claim route asks readability only (`enforceDoLaneMine: false`) and maps any remaining read fault to the uniform 404, so nothing but the 404 can answer before both record checks. Two new uniform-404 cases (a Do-lane Signal whose "mine" read is throttled, or cannot resolve the caller) failed before the fix. uac-r2 re-check: PASS.
- **uac-r2 K1** (`2f2190c5fb`): `IntakeClaimerColumnUnsecuredGuardTests` keeps the claimer column unsecured in the solution and in scripts (a secured null would read as unclaimed and `ClaimOf` cannot detect it).
- **ontology-r1 F1**: the Copilot decisions widget has no claim route, so it hosts the wizard with `DecisionWizardHost claimElsewhere`. A claim prerequisite there says "Claim this item in Spaarke before you decide it.", with no Claim button, and Next stays held. Widget test `wizardClaim.test.tsx` (fails without the setting).
- **ontology-r1 K6**: access-control mechanics removed from these notes (public repository).
- **Review outcome (2026-11-30):** uac-r2 PASS (access, after F4); ontology-r1 PASS (contract, baselines, shared components, after F1; also 019's kept parts A/B/D). Known limits filed: #3449 (claim display precision, incl. the F4 transient-fault 404), #3450 (intake-stage read coverage check), #3451 (reviewIntake work type in authoring). Merge interaction: mcp-r1's PR #3448 changes the widget's lane and item list and `WizardDialog.tsx`; whichever merges second rebases, re-points `wizardClaim.test.tsx`'s `openItem`, and keeps `claimElsewhere: true`.
