# Task 305 — engine write invariants on `sprk_event`

> spaarke-rules-engine-r1, task 305 (FR-14; ontology D-27 / D-63 Path A; ADR-002). Written 2026-12-09. Rigor FULL, opus @ high.

## 1. What was built

| Invariant | Single owner | Enforced where |
|---|---|---|
| The 20 engine stamp columns are written only by the engine route | `EngineEventWriter` (new, `Services/Rules/Execution/`) | `RecordTableRule.WriterOnlyColumns` of `sprk_event` = `EngineEventColumns.WriterOnly`, refused by the one refusal every generic writer already asks (`InheritedAccessPermission.RefuseAppOnlyWrite` / `RecordTableRules.RefuseWriterOnlyColumns`); also mapping-protected |
| Engine-created Tasks keep their stamps when people edit other fields | (same) | A generic edit of any other column is written and names no stamp (tests); identity stamps (rule key, intent key, block id, member key) are not rewritten even by the engine |
| `sprk_source` = Engine (5) only from the engine route | `EngineEventWriter.CreateStampColumns` (create) | `sprk_source` is `FixedAfterCreateColumns` of `sprk_event` (every BFF update path refuses changing the origin) and mapping-protected. Engine identity for every reader is `EngineEventColumns.IsEngineStamped` (origin 5 AND the four writer-only stamps), so an origin of 5 alone grants nothing. Gap: see §4 Q-305-1 |
| Path A: the engine writes `sprk_finalduedate`, the user route keeps refusing it | `EngineEventWriter.UpdateAsync` | Only on an engine-stamped Task, with a known route, a complete stamp and the Task's own rule key; `EventDueAssigneeWrite` unchanged (doc remark only); existing `NoExecutor_EverNamesFinalDueDate` and the BuildPatchJson tests green |
| Manual values win (FR-17) | `IEngineManualValueGuard` (hook for 404) | Default `FailClosedManualValueGuard`: writes only an empty or unchanged value, holds anything else (`engine_write.provenance_unknown`); conditional write on the row version read (`UpdateIfRowVersionMatchesAsync`), a concurrent edit is a `Conflict`, never an overwrite |
| Fail closed on an unknown caller route | `EngineEventWriter` | `EngineRunRoute` with kind `Unknown`, an undefined kind or an empty run id is refused before any read (`engine_write.route_unknown`) |

Decisions:
- **D-305-1** `sprk_completionoutcome`, `sprk_intakechannel`, `sprk_confidenceband` are writer-only too (task 300 left them open): the outcome is written by the engine's close (403) and closure routes (409), the intake columns by the intake gate (500), all through `EngineEventWriter`. No person route writes them today.
- **D-305-2** The action seam's confirmed proposal written AS its person (`IActionSeam.UpdateRecordAsync`) now asks the writer-only COLUMN check alone (`UpdateRecordActionCore`), as the chat update tool, the child-record update and the re-file already do (uac-r2 U1 option A). Before, it skipped every refusal, so the POML's "IActionSeam.UpdateRecordAsync refuses a stamp" could not hold. Side effect (tighter, intended): a confirmed proposal can no longer set an invoice's AP export claim or a procedure version's publish stamp either. **Send this diff to uac-r2 and ebilling-r1** (their guard note "Not covered: the confirmed-proposal apply" is now covered).
- **D-305-3** No `RulesModule` registration: task 305 owns no area, and nothing consumes the writer yet. Hand-off to 402/403 (§3).
- **D-305-4** Tests at `tests/integration/data-mutation/Rules/EngineInvariantTests.cs` (ADR-038 KEEP path, data-mutation; `tests/CLAUDE.md`: new files go under a KEEP path), not the POML's `tests/unit/Sprk.Bff.Api.Tests/Services/Events/` (grandfathered legacy folder). Namespace `Sprk.Bff.Api.Tests.DataMutation.Rules`, so the BFF-COMMON filter `~Rules` selects it.
- **D-305-5** No IL "who names the column" pin (the 165d U4 pattern): `sprk_releaseid`, `sprk_contenthash` and `sprk_sourcedocument` are also `sprk_ruleset` / invoice columns, so the pin would list every release and billing reader and churn with tasks 210/213/401. The existing `BillingExportClaimWriterOnlyGuardTests` U3 already proves every generic write path asks the column refusal, which covers `sprk_event` with no new guard. Enforced by: that ArchTest + `EngineInvariantTests` (K-class note, §5).
- **D-305-6** #3933 (D1 status triple, D2 `sprk_duedate`) is NOT touched: 305's invariants (stamps, origin, final due date) have one owner each. The owner held #3933 on 2026-12-08; it still gates 404/413 enabling due date and status.

## 2. Placement justification (bff-extensions.md)

- Placement: BFF write path (the engine runs in the BFF; ADR-002 Path B context; not the bulk entry). New files under `Services/Rules/Execution/` (the engine's own folder); edits to the shared registry and one generic core only.
- §11: `EngineEventWriter` — Existing: `EventDueAssigneeWrite`, `UpdateRecordActionCore`, the complete core. Extension: the user route must keep refusing the final due date and the generic writers must keep refusing stamps, so neither can widen. Cost of doing nothing: the engine cannot set the statutory bar or re-stamp a Task (FR-14), or does it through a path a playbook can also use. `IEngineManualValueGuard` — the trust order (U-05) and provenance (404) do not exist yet; without the seam the writer either overwrites a person's value or carries 404's rule twice. `EngineEventColumns` — the one place the column names live; the registry reads it.
- Packages: **no package change**. CVE scan: no package change, so no new CVE. Publish size measured 2026-12-09 (framework-dependent linux-x64, zipped): master 7ec565ee5d **42.22 MB**, branch 123350818a (tasks 210, 301, 305, 401, 402 together) **42.90 MB**, delta **+0.68 MB** for the whole branch; under the +5 MB per-task line and the 55 MB review line.
- No endpoint, no DI registration, no background work added.

## 3. Hand-offs

- **402 / 403**: register `EngineEventWriter` (and `FailClosedManualValueGuard` until 404; it writes over an EMPTY value, so a bar a person deliberately cleared is set again: acceptable for first writes, NOT for 413 recalculation, which waits for 404's guard) in your own `RulesModule.{Area}.cs`. Engine creates must take their stamp columns from `EngineEventWriter.CreateStampColumns(route, stamp)` (throws on an unknown route or incomplete stamp) — never name a stamp column elsewhere. The create path you choose (`IActionSeam.CreateTaskAsync` / `TaskActionCore`, or `RecordCreationService`) must accept those columns: `RecordCreationService` REFUSES writer-only columns on create for both principals, so an engine create through it needs a reviewed exemption (uac-r2); `TaskActionCore` takes typed input with no stamp member, so 403 extends `TaskActionInput` with the `CreateStampColumns` dictionary. uac-r2 constraint: list the engine create as Routed in the owner census, or create through `RecordCreationService`.
- **403**: U-21 — `AssignTaskNotifier` runs only from `DecisionCommitFollowUps` (the Assign Task decision). An engine create through `IActionSeam` sends no assign email; do not route bulk engine creates through the Assign Task decision until the owner decides U-21.
- **404**: implement `IEngineManualValueGuard` (provenance from `sprk_fieldprovenance`, trust order U-05) and add your `UpdateField` allow-list INSIDE `EngineEventWriter` (new members on `EngineEventUpdate`), not in a second writer. Write `sprk_fieldprovenance` there too. A `Hold` result means you write the held change.
- **409 / 500**: completion outcome and the intake columns go through `EngineEventWriter` (D-305-1); extend `EngineEventUpdate`.
- **411 / 412 / Q9b**: "is this an engine Task" = `EngineEventColumns.IsEngineStamped`, never `sprk_source` alone. Engine reminders that read `sprk_finalduedate` run on the engine path only, never through the ontology notification playbooks or the due-soon step (D-73).
- **413**: recalculation re-stamps through `EngineEventWriter.UpdateAsync` (rule version, release, hash, run, engine/calendar versions); a `Conflict` means re-read and retry, a `Held` means a held change.
- **417 / onboarding (uac-r2 constraint, contract row 1)**: the bulk path (`IBulkRecordWriter`, `IRecordInvariantRegistry`, not on master yet) must refuse `RecordTableRule.WriterOnlyColumns` of `sprk_event` for non-engine principals, and accept them only for the `EngineRun` principal.
- **700**: consider field security on the stamp columns (model-driven forms write straight to Dataverse and bypass every BFF guard; precedent: 165d known limit U5, an owner question). Not built here.

## 4. Owner questions

- **Q-305-1 (create-side origin)** - RESOLVED by task 402 (b2fa9118c1, `RecordCreationService.EngineRoute.cs` refuses origin Engine in every numeric form on every non-engine create): a generic CREATE through `RecordCreationService` (the chat create tool) can still name `sprk_source` = 5. Closing it needs a one-line value check after step 2 of `RecordCreationService.DecideAsync`; that file is in open PR #3999 (bff-performance-r1), which is this task's "overlap with an open PR" escalation trigger, so it was not edited. Effect today: a label only — no BFF code reads `sprk_event.sprk_source` yet (grep 2026-12-09), and the readers to come (411/412/Q9b) must use `IsEngineStamped`, which needs the writer-only stamps. Review classed this F4 (the POML says origin Engine is engine-only): track it as a fix-now item with a GitHub issue (main session to file), not a known limit. Recommendation: add the check after #3999 merges (or in 403 if it routes engine creates through `RecordCreationService`).
- **Q-305-2 (Path A scope; review finding 2, F4 needing a decision)**: the generic PERSON writers (chat update tool, child-record update, a confirmed proposal; an Update Record node or output mapping an admin configures) can still write `sprk_finalduedate` on an engine Task. `notes/policy-store-fit.md` §7 says a user "cannot move the bar through any user route"; FR-17 says manual values win. Options: (a) refuse `sprk_finalduedate` in the generic update cores when the stored row `IsEngineStamped` (a row read in each core; touches uac-r2's cores); (b) amend §7 to "the user due-date route never names it; a person's generic edit is a manual value the engine then holds" (current behaviour: the fail-closed guard holds every later engine write over it). Recommendation: (b) for r1; (a) only if the bar must be engine-exclusive. The `EngineEventWriter` / `EngineEventColumns` comments now state the current behaviour.
- **Q-305-3 (field security; review finding 5)**: model-driven forms, Xrm.WebApi and Power Automate write straight to Dataverse; any user with Write on `sprk_event` can PATCH `sprk_rulekey`. Same open question as ebilling 165d U5 (invoice export claim). Route to task 700: a field-security profile on the stamp columns (read: all; write: the BFF app user only). An owner question, not a K1 known limit.

## 5. Known limits (K-class)

- K4: no IL naming pin (D-305-5).
- K4: `FailClosedManualValueGuard` writes over an empty value (§3, 402/403); nothing calls the writer yet.
- The confirmed-proposal path still skips the OTHER app-only refusals by design (the person confirmed the payload); only the writer-only columns are now asked.

## 6. Conflict check (2026-12-09)

`/conflict-check` over open PRs (41) for the touched files: only PR #3999 (`work/bff-performance-r1`) touches `RecordCreationService.cs`, which this task therefore does not edit. No open PR touches `RecordTableRules.cs`, `UpdateRecordActionCore.cs`, `EventDueAssigneeWrite.cs` or `Services/Rules/Execution/`. Expected textual merge with #3907 in `UpdateRecordActionCore` (uac-r2 constraint).

## 7. Verification

- Build of the BFF test project (compiles the BFF): 0 errors. The BFF project alone earlier failed only on task 401's in-progress `Services/Rules/Evaluation/RunRecorder.cs` (`RulesEvaluationEvents` missing), not 305's code.
- `EngineInvariantTests`: 88/88 pass.
- Related BFF suites (filter WriterOnly, RecordTableRule, UpdateRecord, Event, FieldMapping, RecordCreation, DataverseUpdate, ActionSeam, DecisionActionExecutors, CreateTaskApply, FixedAfterCreate, Rules): 5,343 run. 3 failures were 305's registry-shape assertions (`RecordTableRulesTests`, `BillingExportClaimWriterOnlyTests`, `ProcedureVersionPublishedOnWriterOnlyTests`), fixed by adding `sprk_event`. 2 are pre-existing and unrelated: `DataverseEntitySchemaTests` (`UpdateDocumentRequest.ModifiedByPersonId` has no expected mapping).
- ArchTests: `BillingExportClaimWriterOnlyGuardTests.DirectColumnAskers` gains `UpdateRecordActionCore.UpdateAsync` (review finding 1). Full-suite numbers: in the task report.
- `dotnet format whitespace --folder` on every changed .cs: clean. Packages: no package change.
- Adversarial review (opus, one pass): 7 findings. Fixed: F4 ArchTest asker list (1); F2 comments overstating exclusivity (2); F4 notes incomplete (4); K4 guard hand-off note (6); F2 test display name (7). Escalated: Q-305-1 (3), Q-305-2 (2), Q-305-3 (5).

## 8. Seeding proofs

Each guard removed in turn (byte-exact restore after each); `EngineInvariantTests` run:

| Mutation | Result |
|---|---|
| M1 `WriterOnlyColumns` of `sprk_event` removed | 53 / 88 fail (every stamp, every identity, rule-key forms, node, confirmed proposal, output mapping, push, create) |
| M2 confirmed-proposal column check in `UpdateRecordActionCore` disabled | 20 fail (`TheConfirmedProposal_IsRefusedAStamp`, each stamp) |
| M3 `FixedAfterCreateColumns` (`sprk_source`) removed | 2 fail (registry shape; origin fixed after create) |
| M4 route check reduced to `route is null` | 3 fail (kind Unknown, undefined kind, no run id) |
| M5 stamp-completeness check reduced to null | 7 fail (each incomplete or malformed stamp) |
| M6 engine-Task check (`IsEngineStamped`) bypassed | 5 fail (each non-engine row) |
| M7 manual-value Hold ignored | 1 fails (`AStoredValue_IsHeld_ByTheFailClosedGuard`) |
| M8 rule-key equality bypassed | 1 fails (`OtherRefusals`) |

All restored; the mutated files' `git diff` shows only the task-305 edits.

## Fresh review 2026-12-09 (owner asked to confirm 305 is correct)

Independent opus pass on 233ec7719e: no runtime defect on any existing path; invariants hold on every BFF write path traced. Tests at 233ec7719e: EngineInvariantTests 88/88, targeted suites 425/425, targeted ArchTests 62/62 (the 2 DataverseEntitySchemaTests failures were fixed on master by #3962 and came in with the master merge). Fixed now: Q-305-2/Q-305-3 extended with the Event detail side pane route (writes sprk_finalduedate via Xrm, past the BFF); publish size measured (above). Known limits handed to 403/413: a Conflict returns nothing written (caller re-reads and retries); a row deleted between read and write throws InvalidOperationException instead of NotFound; a held due date also skips the re-stamp (413 records the held change); the versionnumber fallback has no direct test.
