# Task 015b-4: the refused-edit list on the intake approval item

> 2026-12-01. Part of task 015b (criterion: "The intake approval item shows the refused count and the by-hand list (index, code, topic only) before approve"; decisions.md last row, item 7). Branch `agent/015b-item`. No document text anywhere in this note.

## Where

The intake approval item is a Decide-lane Signal whose plan is read at `GET /api/v1/signals/{id}/decision-plan`. The plan is built in `DecisionCapability.PlanForAsync`, which is where task 025 added the claim `prerequisites`. The refused list is read from the SAME per-core-table handler (`IWorkItemClaimHandler`, intake's `IntakeWorkItemClaimHandler`) right after it describes the claim, so no new interface or DI registration was added (one optional default member on the existing interface).

Read path: `IntakeWorkItemClaimHandler.ReadRefusedEditsAsync` -> `IntakeApprovalService.ReadRefusedEditsAsync(requestId)` (app-only reads of the request and its current run through `IntakeRunStore`) -> `IntakeRefusedEditsView.From(IntakeRunState)`. `IntakeRefusedEditsView` is the ONE helper that knows where the run keeps the list (today `IntakePersistedOutputs.RefusedEdits` / `RefusedEditCount`, written by the NDA harness's Persist). The harness's writes are unchanged. When 015b's repair pass changes where or how the list is kept, only that helper changes.

## Payload shape

An optional plan member, absent (not serialized) when there is nothing to show, so every other plan serializes byte for byte as before:

```json
"refusedEdits": {
  "count": 30,
  "shown": 2,
  "edits": [
    { "index": 19, "code": "not_found", "topicId": "nda.oral-disclosure" },
    { "index": 4,  "code": "edit_invalid" }
  ]
}
```

- `count` is the run's exact count; `shown` is how many `edits` lists (the run stores at most 25, `IntakePersistedOutputs.MaxStoredRefusedEdits`). `shown < count` says the list is capped.
- Per entry only `index`, `code` and `topicId` (omitted when the edit named none). No source (precheck or engine), no clause, plan or engine text (ADR-015). The helper enforces the closed shape on read: a stored code that is not `[a-z_]{1,40}` is shown as `unknown`, a topic that is not a plain identifier is dropped.
- Absent members: no outputs yet, `count` 0, or the request is not in Awaiting approval (a request in Needs triage or back In review shows none even if an older run stored a list).
- The index is the edit's index in the plan it was refused from (the model's index for a pre-check refusal, the engine plan's for an engine refusal); the two spaces can repeat a number. The display shows topic and reason first and the index second; the source is not sent because the task asked for index, code and topic only.

Access: the plan route already authorizes the Signal and its request as the caller (`SignalCoreRecordAccess`). The list is read-only information on that record, so any reader of the plan sees it; it does NOT wait for a claim. A reader who cannot claim (a masked or other holder, or a non-owning-team reader) still sees the same section. A read that cannot be answered (a fault reading the request or the run) is the existing `plan.503.access-unavailable`, never a plan that hides the list: an attorney must not approve a copy that lacks changes without knowing it.

## Display (client change needed: yes)

The shared decision wizard does not render unknown plan members, so a minimal change in `src/client/shared/Spaarke.UI.Components/src/components/DecisionWizard`:

- `decisionWizardTypes.ts`: `DecisionPlan.refusedEdits`, `DecisionRefusedEdits`, `DecisionRefusedEdit` (exported from `index.ts`).
- `refusedEditLabels.ts` (new): the closed code -> short label map (the engine's 11 `EDIT_REFUSAL_CODES` from `src/accelerators/core/engines/ooxml_redline.py` plus the BFF's `edit_invalid`); a code outside the map shows "Could not be applied", never the raw code.
- `steps/FoundStep.tsx`: the first step ("What was found", before any action) shows "Changes to make by hand (N)", one line per listed edit (topic id, then the reason label, then "Edit {index}"), and "Showing X of N" when capped. Hidden for a closed item.

The Copilot decisions widget hosts the same wizard, so it shows the section from the same plan data (no widget change).

## Tests and evidence

| Test | What it pins |
|---|---|
| `tests/unit/domain/Intake/IntakeRefusedEditsViewTests.cs` (10 cases) | no section for no outputs / zero count; index+code+topic only (member names); cap with an exact count; count never below the list; an out-of-shape code -> `unknown`; a prose topic dropped |
| `tests/integration/auth/Intake/IntakeWorkItemRefusedEditsTests.cs` (6) | the REAL orchestrator stores the harness's refused edits and the read returns them; independent of the claim; none when nothing refused; cap of 25 with count 30; not Awaiting approval -> none; a faulting read -> unanswered |
| `tests/integration/contract/Api/Signals/SignalRoutesContractBaselineTests.cs` (5 new) | refused edits present (new baseline `plan.200.intake-approval.refused-edits`); same for a reader who cannot claim; absent (existing `plan.200.intake-approval.claim-other` baseline unchanged); a core table with no handler never asks; unanswered read -> `plan.503.access-unavailable` |
| `DecisionWizard.refusedEdits.test.tsx` (7) | heading + exact count, lines, capped note, absent/null/zero shows nothing, unknown code shows the generic label, the map holds exactly the engine codes + `edit_invalid` |

Baselines: the new file `plan.200.intake-approval.refused-edits.json` was recorded (`SPAARKE_GOLDEN_RECORD=1`) for the new case only; `plan.200.intake-approval.json`, `.claim-other.json` and `plan.503.access-unavailable.json` are unchanged and still pass, which is the "absent" proof for the existing plans.

Fails-before: with `DecisionCapability.cs` restored to HEAD the contract file ran 4 failed / 67 passed (the three present-list cases and the 503 case, plus the "absent" case that asserts the handler was asked); with `FoundStep.tsx` restored to HEAD the client file ran 3 failed / 4 passed (the three that assert the section). Both files restored after.

Counts (scoped): unit project `Signals|Intake|WorkItemClaim` 6,689 passed / 0 failed / 10 skipped; integration project `Signal` 249 passed / 0 failed / 2 skipped; ArchTests `Intake|Signal|Interface` 36 passed (full ArchTests not run, per the brief); client `DecisionWizard` + `Worklist` 41 suites / 695 passed; client eslint 0 errors (1 pre-existing unused-directive warning in `FoundStep.tsx`); `tsc --noEmit` no error in `DecisionWizard`; `dotnet format whitespace --verify-no-changes` clean on all changed C# files. Publish size not measured (no package, one small class).

## Root section 11

- **Existing:** the plan's claim prerequisites (task 025) and the per-core-table `IWorkItemClaimHandler`; the run's stored `RefusedEdits` (task 015a).
- **Extension:** one optional default member on the existing handler interface, one optional plan member, one pure helper; no new interface, endpoint, DI registration, Dataverse column or package.
- **Cost of doing nothing:** the attorney approves the external copy without seeing which changes are missing from it (the 015a known limit "approval Work Item does not show the refused list yet").

## Files that belong to other projects (tell ontology-r1)

Under `Services/Signals/**` and `Api/Signals/**` (ontology-r1's Signals model; task 025 already put its own claim code there):

- `src/server/api/Sprk.Bff.Api/Services/Signals/IWorkItemClaimHandler.cs` (three records and one default member)
- `src/server/api/Sprk.Bff.Api/Services/Signals/DecisionCapability.cs` (the plan read: one call, one 503 branch, one argument)
- `src/server/api/Sprk.Bff.Api/Api/Signals/DecisionPlanEndpoints.cs` (`DecisionPlanResponse.RefusedEdits`)
- shared client: `DecisionWizard` types and `FoundStep.tsx` (ontology-r1 reviews DecisionWizard changes)
- test doubles and baselines they review: `tests/integration/Shared/Signals/ScriptedWorkItemClaimHandler.cs`, `SignalRoutesContractBaselineTests.cs`, the new baseline file

Everything else is this project's: `Services/Intake/IntakeRefusedEditsView.cs` (new), `IntakeApprovalService.cs`, `IntakeWorkItemClaimHandler.cs`, `IntakeRunTestBed.cs` (the harness double gains `RefusedEdits`).

## Known limits

- A pre-check refusal and an engine refusal can share an index number (different index spaces); the item does not say which source an entry came from.
- The list is capped at 25 by the run; the item says "Showing X of N". The clause table filed with the outputs has every row.
- A request that leaves Awaiting approval shows no list; a rejected-then-rerun request shows the new run's list only.
- Edits refused for a reason the closed map does not know (a newer engine) show the generic label.
