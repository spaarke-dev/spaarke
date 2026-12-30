# Task 108: Watch, FieldDerivation, Notice, milestones and completion Actions

> spaarke-rules-engine-r1, written 2026-12-08. Deviations, decisions and hand-offs for task 108. Code: `src/server/shared/Spaarke.Rules/Evaluation/RuleTypes/{Watch,FieldDerivation,Notice}Evaluator.cs`, `Evaluation/CompletionActions.cs`. Tests: `tests/unit/Spaarke.Rules.Tests/Evaluation/RuleTypes/`, `Evaluation/CompletionActions/`.

## 1. What was built

| File | Role |
|---|---|
| `RuleTypes/WatchEvaluator.cs` | `Trigger`: one watch item (a `CreateTaskIntent`, Task, member key `watch`, stamped with the block id of the creating Action and rule version, due on the lapses-on date), then the rule's CreateEvent / CloseEvent outcomes; planned whole or not at all. `Resolve`: on a later Action, a confirming Action closes the open item (`/watch/confirmed`, Completed); a TaskMissed about the item closes it (`/watch/lapsed`, NotApplicable) and records the `lapseAction` as a system Action (`CreateTaskIntent`, `EventKind = SystemAction`, Q-106-1). |
| `RuleTypes/FieldDerivationEvaluator.cs` | One `UpdateFieldIntent` per UpdateField outcome: literal (code, boolean, integer) or date (the formula's due date, steps in the trace). Whole or nothing. Also holds `RuleTypeOutcomes.Key` (member key with `#n` on repeats, the task 107 rule), shared by the three evaluators. |
| `RuleTypes/NoticeEvaluator.cs` | `NotifyIntent` / `EmailDraftIntent` per outcome, member key = template. An Email gated anything but Draft or Manual is a content defect (never sent, never re-gated). Whole or nothing. |
| `Evaluation/CompletionActions.cs` | `Decide(TaskCompletion, CatalogSet)`: FR-07 completion Action of a recorded Task outcome. `ActionId(...)`: deterministic id. `Reenter(EvaluationContext, CatalogSet)`: evaluates an Action with milestone dates and field derivations visible to the rules it triggers, and resolves open watch items. |

`DeadlineFamilyEvaluator.cs` is unchanged. `Evaluator.cs` changed in its XML documentation only: the remark and `<exception>` saying the 108 types throw `NotImplementedException` are removed, and a remark points hosts at `CompletionActions.Reenter` (code unchanged; the stubs' throws were in the stub files).

Section 11 for the new public surface (all inside `CompletionActions.cs`, the one new file the POML names): **existing**: no completion-Action or milestone mechanism exists (`Grep CompletionAction|recordsFact` finds only the catalog model); **extension**: `Reenter` composes `Evaluator.Evaluate` (it calls it twice) rather than changing it, because the POML fences `Evaluator.cs`; **cost of doing nothing**: FR-07 acceptance fails (a completed renewal would re-plan the renewal already open, 2027-02-14, instead of the next one; see `WithoutReentry_TheNextRenewalReadsTheOldExpiry`).

## 2. Decisions (D = deviation from the brief)

1. **D: `Reenter` is a second public entry point.** The POML forbids changing `Evaluator.cs`, but milestone anchors, field derivations visible to the same Action's rules, and open watch items all need something to run around the single evaluation pass. `Reenter` does it without touching the evaluator: (1) milestone overlay; (2) FieldDerivation rules first (no open blocks); (3) the other rules and the non-watch open blocks with the derived facts; watch blocks go to `WatchEvaluator.Resolve`. With nothing recorded it gives the evaluator's plan byte for byte (tested). **Hosts (401, 403, 411) should evaluate every Action through `Reenter`.** Owner question Q-108-1: fold this into `Evaluator.Evaluate` (a few lines in 107's files) so there is one entry point.
2. **Milestone anchors (FR-04).** A catalog Action type with `kind: milestone` and `recordsFact` makes that fact equal to the Action's base date for its own evaluation, even when the snapshot has it null or missing (late-arriving asset dates). Overlay replaces any older value: the Action records the new one. Live acceptance pending U-15 (fixtures only).
3. **Field derivations are visible to the rules of the same Action** (design 8.8: `TM.RENEWAL.FILED` advances `dates.expiry`; the next renewal anchors on that asset date). All UpdateField kinds are overlaid, whatever the write's gate. **A Confirm-gated write is read before a person confirms it**; if it is rejected, the dependent Task is corrected by the anchor-date recalculation (413). Owner question Q-108-2. Two derivations that write different values to one field make it **null** (dependent rules report the missing fact) and add a ContentDefect diagnostic; nothing is guessed.
4. **Completion Actions (FR-07).** Only `CompletionCause.Person` (quick, bulk quick, confirm, decision) records one. ClosureGroup, Recalculation and Action closes record nothing; so do NotApplicable, Missed (the sweep's own TaskMissed), an outcome the Task type does not declare, an outcome declared without an Action, and a Task type missing from the catalog release (the decision says why). **D: a close by an Action records nothing more** (the closing Action is already recorded and is what later rules trigger on; recording a second Action would double-fire them). The completion Action's base date is the completion date; its facts are the facts a confirm/decision close collected; for a block member it carries `Regarding` (block id, member key, outcome) so same-block `on: outcome` remedies fire (task 107 mechanism). Id: `sha256:` over canonical JSON `{actionTypeCode, outcome, scheme: spaarke.rules.completion-action/1, task}`. The IP claim key (right, completion Action type code, period, U-16) is the executor's (403/405), not this id.
5. **Watch semantics** (working decisions; owner question Q-108-3):
   - The item is a one-member block (`BlockKeys.BlockId` of the creating Action, member key `watch`) so the host lists it in `OpenBlocks` and the miss sweep's TaskMissed about it is the lapse.
   - Confirmed close outcome **Completed**; lapsed close outcome **NotApplicable** (no `Lapsed` outcome exists; NotApplicable records no completion Action, matching the schema's "closes as lapsed and records nothing else"). Which happened is in the member key (`/watch/confirmed`, `/watch/lapsed`) and, on lapse, in the recorded lapse Action.
   - Close gate: the item's `closeMode` quick → Auto, confirm → Confirm. Lapse system Action gate: Auto (design 8.1 CreateEvent system Action default).
   - A confirming Action and a lapse in the same Action: the confirmation wins.
   - The rule's own outcomes (CreateEvent, CloseEvent) are planned **on the trigger**, after the item, as for a DeadlineFamily.
6. **FieldDerivation dates** use the formula's due date (the rule's own roll; `none` keeps the computed date). A literal whose kind does not match `valueKind`, or a date write without a formula, is a content defect.
7. **Notice email gate**: Draft or Manual only (`OutcomePlan.Validate` and D-DK-08). Auto or Confirm is reported as a content defect for the whole rule, not silently changed to Draft.
8. **Whole or nothing** for all three types (as task 107 decision 9): any failing outcome plans nothing of the rule; each failure is a diagnostic.

## 3. Golden runner and the synthetic example (hand-offs from 107)

- `GoldenFactsRunnerTests` now evaluates on the **production calendars** (`content/docketing/calendars/`, all six files) instead of FIX-USPTO-as-USPTO and the FIX-EPO retarget. It also asserts that no plan names a `FIX-` calendar. All 11 fixtures green; the CycleSchedule skip is unchanged (109 owns it).
- `rule.valid.synthetic-operator-coverage.json` placed `EPO.R126` directly after the anchor with `effective.from` 2024-01-01, which fails RV033 against the real EPO calendar (excess-extension from 2023-11-01). **Fix: the effective window is now 2020-01-01 to 2023-10-31**, where EPO.R126 is the deemed 10-day fiction and its position is right in both the real and the generated validator calendars. Moving the fiction after `plus` (107's suggestion) was rejected: the validator's generated calendars make every fiction deemed, so the example would then fail RV033 in the validator suite. Description updated.
  - `ValidatorCases` "a fiction that changes kind inside the effective window" now sets `/effective/to` 2025-12-31 (it used to set `/effective/from`, which the example now already has).
  - **Intended snapshot update**: `Explanation/Snapshots/rule.valid.synthetic-operator-coverage.txt`, the `Effective:` line only.
  - New guard `Validation/SyntheticExampleProductionCalendarTests`: must-not-fire (the example against production calendars) and must-fire (the same example with the old window).

## 4. Loop fixtures for task 111 (escalation trigger)

The POML trigger "a completion Action can loop back to itself" fires for the **renewal chain**: `TM.RENEWAL` Completed records `US.TM.RENEWAL.FILED`, which triggers the next-renewal rule, which creates `TM.RENEWAL` again. This cycle is intended (design 8.8) and each turn needs a person's completion, so the engine runs exactly one step per completion (`Reenter` never chains a planned Action into a further evaluation). Fixtures in `tests/unit/Spaarke.Rules.Tests/Evaluation/CompletionActions/Fixtures/`:

| File | 111 must |
|---|---|
| `loop.create-event-self.json` | report a cycle: CreateEvent records the rule's own trigger (automatic, immediate) |
| `loop.watch-lapse-retriggers.json` | report a cycle: the watch's `lapseAction` is its own trigger (automatic, time-gated) |
| `rule.us-tm-renewal-next.json` + `catalog.us-tm-renewal.json` | **not** report as an automatic loop: the cycle passes through a person's completion (Task type completion Action) |

Escalation (owner): confirm that 111 distinguishes person-gated cycles (allowed) from automatic ones (rejected).

## 5. Red to green

- Evaluator tests (`WatchEvaluatorTests`, `FieldDerivationEvaluatorTests`, `NoticeEvaluatorTests`): against the stub files, every trigger test throws `NotImplementedException("owned by task 108")`.
- `CompletionActionsTests` compile only against the new file (new public API).
- `SyntheticExampleProductionCalendarTests.SyntheticExample_PassesAgainstTheRealEpoCalendar`: fails on the old example (RV033 at `/members/0/formula/1`), passes after.

## 6. Hand-offs

| To | What |
|---|---|
| 109 | `CycleSchedule` next period on a completion: the completion Action comes from `CompletionActions.Decide`; the term expiry written by a FieldDerivation is visible through `Reenter`. The test fixture `rule.us-tm-renewal-next.json` (a DeadlineFamily) stands in for the next-period rule until 109 lands. |
| 111 | The loop fixtures above. `RuleTypeOutcomes` keys and the watch's `lapseAction` are the edges a cycle check reads. |
| 401 / 403 | Evaluate every Action through `CompletionActions.Reenter`; feed every recorded Task outcome through `CompletionActions.Decide` and evaluate the returned Action. List open watch items in `OpenBlocks` (rule key and version of the Watch rule; member `watch`). The executor's claim for completion Actions is keyed by the IP contract (right, code, period) for renewals. |
| 411 | A watch item past its lapses-on date is a lapse, not a red miss: emit the TaskMissed about it (it closes silently) and do not route it as a miss. |
| 107 owner | `DeadlineFamilyEvaluator.Closes` reports a defect for any non-DeadlineFamily open block, so a host must not pass watch blocks to `Evaluator.Evaluate` directly (Reenter filters them). The DeadlineFamily and Watch outcome mapping (CreateEvent/CloseEvent) is duplicated in `WatchEvaluator.OutcomeIntent`; extract it when the fence lifts. |
| 413 | A rejected Confirm-gated derived date must recalculate the Tasks a `Reenter` planned from it (decision 3). |

## 6a. Review status and known limits

- **Adversarial review not run**: the launch was refused (concurrent sub-agent limit). A self-review was done instead; the one full adversarial pass for this change set is owed (coordinator's wave review).
- **K (known limit)**: `Reenter` evaluates FieldDerivation rules in a first pass and the rest in a second. A slot that mixes FieldDerivation and other rule types has its hit policy applied per pass, not across the slot. No content does this today; 111 could flag a mixed slot.

## 7. Open owner questions

- **Q-108-1** Fold `Reenter` into `Evaluator.Evaluate` (one entry point) once 107's file may change?
- **Q-108-2** Should a Confirm-gated field derivation be visible to the same Action's rules before confirmation (today: yes)?
- **Q-108-3** Watch: lapse closes as NotApplicable and confirmation as Completed; outcomes run on the trigger. Confirm, or add a `Lapsed` outcome / lapse-time outcomes to the schema.
- **Q-108-4** (escalation) 111 must tell person-gated completion cycles (renewals) from automatic ones; confirm.
- Q-106-1 still stands (system Action as `CreateTaskIntent` with `EventKind = SystemAction`; used for the watch lapse).
