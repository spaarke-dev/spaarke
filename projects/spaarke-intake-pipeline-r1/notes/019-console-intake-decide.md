# Task 019 - the Console decides intake Work Items (FR-11)

Rigor FULL. Branch `work/spaarke-intake-pipeline-r1`. Revised POML: `tasks/019-console-approval-card.poml` (33ea4789ac). No separate card:
the intake approval and triage items are decided in the EXISTING shared Decision wizard, so the Console, the Copilot widget and the
MCP lane keep ONE decision surface.

## What changed

### Shared library (`src/client/shared/Spaarke.UI.Components/src/components`), every change additive and optional

| Seam | Where | Behaviour with the seam absent |
|---|---|---|
| (A) empty `dismissalReasons` = no dismissal path | `DecisionWizard/decisionDraft.ts` (`hasDismissalPath`), `steps/ConfirmStep.tsx`, `DecisionItemWizard.tsx` | An ordinary Decide plan has reasons, so Confirm dismisses exactly as before |
| (B) per-action left-open words | `DecisionWizard/decisionRecording.ts` (`LEFT_OPEN_COPY`, `leftOpenCopy`), `ConfirmStep.tsx` | Only `complete-triage` has its own words ("Triage completed; the item closes shortly"); the budget inquiry keeps "Inquiry sent, still open" |
| (C) wizard pre-decision step | `DecisionWizard/decisionWizardTypes.ts` (`DecisionPreDecision`, `DecisionPreDecisionProvider`), `DecisionWizard.tsx` (`preDecision` prop), `DecisionWizardHost.tsx` (host prop and per-launch `request.preDecision`), `steps/FoundStep.tsx`, `decisionItemContext.ts` | No prop: no UI, Next unchanged |
| (C) worklist row action | `Worklist/types.ts` (`WorklistRowAction`, `WorklistRowActionProvider`), `WorklistWidget.tsx` (`rowAction` prop), `WorklistLanePanel.tsx` + `MatterCard.tsx` (`renderItemAction`), new `WorklistRowActionButton.tsx` | No prop: no row action |
| (D) intake work type | `Worklist/types.ts` (`WorkType` + `'reviewIntake'`), `worklistService.ts` (`WORK_TYPES`), `laneCountFilters.ts` (`INTAKE_WORK_TYPE`, conditional Decide-only card after Invoice decisions) | No intake item: no card, lanes unchanged |

The wizard seam blocks the FOUND step's Next until the pre-decision step succeeds (so a Claim must precede a decision). The result sentence is
the host's, shown as it comes; a thrown `run` is shown as "This step could not be completed. Try again." (the error text is never shown).
One call per click: single-flight by ref and disabled while running. ADR-012: no fetch, route or Xrm in the library.

### SpaarkeAi (`src/solutions/SpaarkeAi/src`)
- `services/intakeClaimService.ts` (new): the ONE function `claimIntakeRequest(requestId, { bffBaseUrl, authenticatedFetch })` ->
  `POST /api/v1/intake/requests/{id}/claim`, never throws, returns `{ ok, message }`. Outcomes are handled in the `catch` with the
  `@spaarke/auth` guards (`authenticatedFetch` throws `ApiError` / `AuthError`; there is no `res.ok` branch). Messages: 403 "Only the
  request's owning team can claim it."; 404 "This request no longer needs a decision."; 409 ALREADY_CLAIMED "Someone else has claimed this
  request."; 409 WRONG_STATE "This request is no longer waiting for approval or triage."; 503 DISABLED "Intake approval is switched off right now.";
  other 503 / network / unknown "The request could not be claimed right now. Try again."; 401 / exhausted sign-in "Your sign-in has expired. Sign in again and retry."
  Logs carry id, status and reason code only (ADR-015). Also holds `isIntakeItem` (Decide lane, `workType === 'reviewIntake'`, core
  `sprk_servicerequest`), `intakePreDecisionProvider` (wizard) and `intakeRowActionProvider` (row).
- `components/shell/ThreePaneShell.tsx`: passes `preDecision={intakePreDecision}` to the one `DecisionWizardHost`. This is the mount point for
  the wizard Claim.

### Work type option and policies (D)
- `Entities/sprk_Policy/Entity.xml`: option `100000006` "Review intake requests" on `sprk_policy_sprk_worktype`. NOT imported, NOT applied on dev.
- `config/intake-approval.policies.json`: both intake policies carry `"workType": "Review intake requests"` (Apply-DoLanePolicies maps it by
  label against the live options, so the apply must run AFTER the option exists on dev). `scripts/Apply-DoLanePolicies.ps1`: comment only.
  `IntakeApprovalPolicyDefinitionTests` asserts the label.
- BFF label/dictionary-only changes (not named in the POML, needed so the option does not break existing guards): `SignalReadService.WorkTypeKeys[100000006] = "reviewIntake"`,
  `OntologyAdminRulesService.WorkTypeLabels[100000006]` (pinned to Entity.xml by `OntologyAdminRulesSchemaAgreementTests`),
  `DecideLaneCategories` (`IntakeRequests` key, label, conditional card, `CategoryOf`), `ShowDecisionsTool` description (enum list), `DecisionActionCatalog` (stale comment only), Copilot plugin `spaarke-decisions/SKILL.md` (category table row).
- Parity corpus `tests/fixtures/decide-lane-category-parity/cases.json`: two new cases (intake card position and exclusion from Other; Do lane and differently cased key stay out). Read by both `DecideLaneCategoriesParityTests.cs` and `laneCountFilters.parity.test.ts`.

## Judgement calls
1. The intake card is CONDITIONAL (like Invoice decisions and Other): it exists only while it holds an item, so every lane without intake items counts, orders and parities exactly as before in every host.
2. Gating by blocking Next on the FOUND step (not a separate step in the stepper), so the stepper labels and the commit body are unchanged for every other plan.
3. `WorklistRowActionButton.tsx` is a new file (a button under a row, not a card). The static guard in `laneCountFilters.test.tsx` that lists the folder's component files was updated for it with a comment.
4. Closed-today counts carry every key (zero when none) - the existing contract - so `reviewIntake = 0` now appears there; two `ShowDecisionsToolTests` expectations were updated accordingly.

## ESCALATION (POML trigger 2) - the Worklist ROW Claim is not mounted in the Console
The Console's live Worklist mount is `src/solutions/LegalWorkspace/src/sections/worklist.registration.ts` (which already passes
`openInvoiceReview` and the other host callbacks). Passing `rowAction` there is an edit in `src/solutions/LegalWorkspace/**`, which the POML
forbids without a decision, and LegalWorkspace cannot import SpaarkeAi's `intakeClaimService` (the dependency would be circular).
The shared `rowAction` prop, its button and `intakeRowActionProvider` are built and tested; no host passes them yet. Options:
1. Edit the LegalWorkspace shim to pass `rowAction` through and give it an injection path from SpaarkeAi (owner/ontology-r1 sign-off for the LegalWorkspace edit).
2. A module-level registry in the shared lib like `registerDecisionWizardHost`, populated by SpaarkeAi's `ThreePaneShell` (no LegalWorkspace edit, but a new pattern needing a design call).
Until then the Claim is available from the wizard (open the item, Claim, decide); acceptance for "Claim on the Worklist row in the Console" is NOT met.

## Review request for ontology-r1 (their components changed; they own them)
Components: the shared Decision wizard (`DecisionWizard`, `DecisionWizardHost`, `FoundStep`, `ConfirmStep`, `decisionRecording`, `decisionDraft`, types)
and the Worklist (`WorklistWidget`, `WorklistLanePanel`, `MatterCard`, `laneCountFilters`, `types`, `worklistService`), plus `DecideLaneCategories`,
`SignalReadService`, `OntologyAdminRulesService`, `ShowDecisionsTool`, the plugin skill. Please check: (1) the seams are all optional and the
LegalWorkspace and Copilot widget paths are unchanged (their suites pass untouched); (2) the conditional intake card and the parity corpus; (3) the
work-type option 100000006 and its three label/key tables; (4) the wizard pre-decision gate semantics (blocks FOUND Next; idempotent claim).
Tests: see below. Files: the list under "What changed".

## Tests
- Shared lib: new `DecisionWizard/__tests__/DecisionWizard.intakeDecide.test.tsx` (10), `Worklist/__tests__/WorklistRowAction.test.tsx` (5); added cases in `decisionRecording.test.ts` (2) and `laneCountFilters.test.tsx` (2). Before the change the new and changed suites: 5 suites / 14 tests failing; after: 90/90.
- `DecisionWizard` + `Worklist` folders, whole: 39 suites, 671 tests pass.
- SpaarkeAi `src/services/__tests__/intakeClaimService.test.ts`: 23 pass; `npm run typecheck`: surface-owned errors 0.
- BFF: `dotnet build src/server/api/Sprk.Bff.Api/` 0 warnings / 0 errors; `DecideLaneCategoriesParityTests`, `IntakeApprovalPolicyDefinitionTests`, `ShowDecisionsToolTests`, `OntologyAdminRulesSchemaAgreementTests`, `OntologyAdminAuthoringEndpointTests`, `SignalRead*` and the other Ontology tests: 927 pass, 0 fail, 1 skipped (a live-data seam test).
- Copilot widget `src/client/widgets/spaarke-decisions` suite, untouched: 19 suites, 370 pass, 2 skipped. SpaarkeAi shell+services: 10 of 12 suites run (86 tests pass); the 2 that cannot load need a LegalWorkspace install (`@spaarke/smart-todo-components`), unrelated.
- client-lint `--package ui-components` and `--package spaarkeai`: ok (no new violation).
- BFF publish size (root section 10): no new package, endpoint, DI registration or file surface; the BFF change is two dictionary entries, one category key and label, a description string and a comment, so the size delta is nil and no full publish comparison was run.
- UI tests (ui-test skill against dev): NOT run, pending owner OK (they need the option on dev and the policies applied).

## Not done / pending owner OK
- Add the work type option on dev, import the solution, run `scripts/intake/Apply-IntakeApprovalPolicy.ps1` (so the policies carry the work type on dev), deploy: all pending owner OK.
- The Worklist row Claim mount (escalation above).

## Deferred issues
None filed. (The `EventStatusDeprecationTests` red on master and the LegalWorkspace-dependent SpaarkeAi suites `dailyDigestAutoPopup.parity` and `workspaceGrid.launchSites`, which cannot resolve `@spaarke/smart-todo-components` without a LegalWorkspace install, are not caused by this task.)

rework: none task 019
