# Task 107: evaluator core, DeadlineFamily and task blocks

> spaarke-rules-engine-r1, written 2026-12-08. Deviations, decisions and hand-offs for task 107. Code: `src/server/shared/Spaarke.Rules/Evaluation/`. Tests: `tests/unit/Spaarke.Rules.Tests/Evaluation/`.

## 1. What was built

| File | Role |
|---|---|
| `Evaluation/EvaluationContext.cs` | The inputs (FR-03): `EvaluationAction` (with `Regarding` for system Actions about a member), `FactSnapshot`/`FactValue`/`LinkFact`, `CompiledRule`, `EvaluationSettings`, `OpenBlock` (with `BaseDate`), `OpenBlockMember`, as-of date and calendar as-of `Instant`. |
| `Evaluation/Evaluator.cs` | `Evaluator.Evaluate(context) -> OutcomePlan`. Order: closes in open blocks, remedies in open blocks, then triggered rules by slot. Validates the plan before returning it. |
| `Evaluation/RuleMatcher.cs` | Version selection by governing date, trigger, scope, unary tests with each test's null rule. |
| `Evaluation/HitPolicies.cs` | Unique, Priority, Collect per slot. |
| `Evaluation/FormulaEvaluator.cs` | Formula interpreter over the date library (see §3). |
| `Evaluation/BlockKeys.cs` | Block id, closure-group and block close member keys. |
| `Evaluation/RuleRun.cs` | Fact reader (records trace facts), per-rule run, plan builder, diagnostic wording. |
| `Evaluation/RuleTypes/DeadlineFamilyEvaluator.cs` | Block creation on trigger, closes, remedies, outcome intents. |
| `Evaluation/RuleTypes/{Watch,FieldDerivation,Notice}Evaluator.cs` | Stubs: `NotImplementedException("owned by task 108")`. |
| `Evaluation/RuleTypes/CycleScheduleEvaluator.cs` | Stub: `NotImplementedException("owned by task 109")`. |
| `Plans/PlanRollReason.cs` | Plan form of `RollReason` and of `NotificationFictionTrace` (`PlanNotificationFiction`). |
| `Explanation/RollReasonText.cs` | The "because ..." clause, `RuleExplainer.ExplainRollReason`. |

Section 11 (component justification) for the new surface: **existing** none (no evaluator, spec §1; the POML `<justification>`); **extension** the date library (`DateChain`) is reused for arithmetic, rolls and fiction semantics, but its saved-name operators cannot express rule date references, so a thin interpreter is added rather than extending `DateChain` (§3); **cost of doing nothing** no deadlines are computed (FR-03 to FR-05). `PlanRollReason`/`PlanNotificationFiction`: without them the plan drops the roll calendar, the closed days and the fiction detail (review finding 1, FR-09). `BlockKeys`: without a deterministic block id a re-delivered Action stamps a different block (FR-17).

## 2. Working decision OQ-104-1 (owner to confirm)

**Working decision, owner to confirm (OQ-104-1).** The golden corpus is followed: an **excess-extension** notification fiction (EPC R.126(2) style, `documentDateWithExcessExtension`) applies **after the period step and before the roll**; a **deemed** fiction (10-day rule, `documentDatePlusDays`) stays **directly after the anchor**.

- `Validation/RuleChecker.Formula.cs` RV033: the kind of a fiction step is read from the calendar set over the rule's effective window. Deemed (or calendar unknown): rank unchanged. Excess: excluded from the rank loop and checked on its own: no plus/minus after it, no roll before it. A code that is deemed for part of the window and excess for the rest (real `EPO.R126` with a rule effective before 2023-11-01) is reported as RV033 at the fiction step, asking for the version to be split at the change date: no single order is right for both.
- Cases in `ValidatorCases.cs`: must fire (excess directly after the anchor; excess after roll; a fiction whose kind changes inside the window; deemed after the offset, unchanged); must not fire (excess after the offset; deemed directly after the anchor, unchanged; a changing fiction whose window sees only the deemed kind). Fixture calendars gained `TEST.EXCESS` and `TEST.MIXED` (`ReferenceFixtures`).
- Evaluator: runs the steps in the rule's order.
- Worked example as a test (`RemedyAndFictionTests`): document dated 2024-08-28, received 2024-09-07 (10 days, excess 3), 6 months. Excess after the period: **2025-03-03**. The same step directly after the anchor (the old RV033 order): 2025-02-28.
- `ContentReleaseValidator.cs` was not touched.
- Note for the owner: the schema example `rule.valid.synthetic-operator-coverage.json` puts `EPO.R126` directly after the anchor with `effective.from` 2024-01-01. Against the real EPO calendar (excess from 2023-11-01) that example now fails RV033. The validator tests do not see it, because they generate deemed-only calendars. The example should move the fiction after `plus`. Not changed here: the file belongs to the schema set.

## 3. Decisions (deviations from the brief are marked D)

1. **D: own formula interpreter, not `DateChain`.** `DateChain`'s earliestOf, latestOf, cap and window take saved names; rule steps take date references (asset facts, member dates, links) with offsets. `FormulaEvaluator` uses `DateOperators` for arithmetic, `CalendarView.Roll` at `EvaluationContext.CalendarKnownAt` for rolls, and builds `DateTraceStep`s with the same operator and argument text as `DateChain`. That includes the roll line only when the date moved or left coverage, and the fiction line. `TraceStep.Render()` therefore reads like the golden corpus.
2. **Fiction inputs.** The document date is the formula's **anchor date**. The receipt date (excess kind) is the Action fact **`action.receivedDate`**. If it is missing, the plan records a missing fact. Open question Q-107-1.
3. **D: anniversary is a content defect.** The rule form (`of`, `strict`, `leapDay`) names no year count, and nothing defines it. The golden corpus's anniversary takes `years`. The leap-day mapping to `LeapDayPolicy` (task 104 hand-off) is therefore not exercised. Open question Q-107-2.
4. **ruleOutput** (R2) and **actionFactDate** (reserved) references, and the reserved operators, are content defects. So are: an unknown calendar or parameter; a parameter defined in more than one set, with no value for the office or ANY, or not a period; a formula with no roll; two versions in force on one date; versions that disagree on the governing date kind.
5. **Missing vs null.** If the snapshot lacks a fact, the fact is missing. A fact present as null follows the test's null rule: `in`, `bool` and `range` are false; `notIn` uses `matchesNull`; `isNull` tests for it. An empty code list counts as null. A null **anchor** date is a missing fact (there is no date). A null **bound** (earliestOf, latestOf, cap) follows `whenNull`. If a conjunction has a decided false test, the rule is a non-hit and no diagnostic is written for its other missing facts.
6. **Scope.** Offices `ANY`, or else `asset.office.st3Code`. `asset.ipType` is parsed with `ContentEnumNames`. A code that is not a known IP type is out of scope.
7. **Governing date.** `actionBaseDate` is the Action's base date. `assetDate` is the named fact; if it is missing, so is the rule's decision. `cycleDate` uses the Action's base date for now: **hand-off to 109**.
8. **Hit policies.**
   - Unique: two or more hits are a conflict. One hit beside an undecided rule plans nothing and reports the undecided rule's facts.
   - Priority: the highest priority wins. **A tie at the top is a conflict**, because no tie-break is defined. Under the escalation trigger "conflict with no defined resolution", this is reported as a diagnostic rather than resolved. Open question Q-107-3. An undecided rule with priority at or above the best hit makes the result uncertain, so nothing is planned.
   - Collect: all hits in rule key (ordinal) then version order. Undecided rules are reported.
   - Mixed policies in one slot are a conflict. If the version could not be chosen, the slot and priority come from the latest version.
9. **D: block planned whole or not at all.** If any trigger member cannot be dated, the rule plans no intent and writes one diagnostic per failing member. This covers a missing fact, a content defect, and a roll outside coverage (`OutsideCalendarCoverage`, the review finding 3 kind). A block without its bar would be a silent wrong docket.
10. **D: activation.**
    - `trigger` members are created with the block.
    - `on: outcome` and `on: missed` members are **remedies**. They are created when a system Action about that member arrives (`EvaluationAction.Regarding`, Outcome = the activation's outcome, or Missed).
    - `on: action` members are created when that Action type arrives while the block is open.
    - This differs from an earlier draft, which created outcome members up front. The EP Art. 94(3) draft creates its ext tiers on Extended, and design 6.2 says "Remedies exist only on miss or outcome".
    - A remedy already in `OpenBlock.Members` is not planned again.
11. **D: a remedy's `actionBaseDate`.**
    - For an `on: action` remedy, it is the new Action's base date.
    - For an outcome or miss remedy, it is **`OpenBlock.BaseDate`** (the creating communication's date, traced as `block.baseDate`). Without this, EP ext1 would be counted from the extension date. `OpenBlock.BaseDate` was added for this; if it is null, the plan records the missing fact `block.baseDate`.
    - A completion date for the member the Action is about is the Action's base date, unless the host gives one.
    - The remedy's trace effective date is the activating Action's base date.
12. **Closes.**
    - Each closing Action of a closure group gives one `CloseTaskIntent`:
      - Disposition Close;
      - TaskTypes: the group members' distinct task types;
      - Outcome: `closeOutcome`;
      - Gate: the group's `closeGate`.
    - Each block closing Action gives one close of the whole block. **Its gate is Confirm if any member is Mandatory, else Auto.** The rule declares no gate for it. Open question Q-107-4.
    - Member keys come from `BlockKeys`: `{blockId}/{GROUP}/{allOpen|earliestOpen}` and `{blockId}/block`.
13. **Outcomes of a DeadlineFamily rule.**
    - The allowed outcomes are CreateEvent (a system Action with the Action's base date), CloseEvent, SupersedeEvent, CreateRecord and CreateFamilyMembers. Anything else is a content defect.
    - Member keys:
      - CreateEvent: the Action type code;
      - CloseEvent: `close:` plus the task types;
      - SupersedeEvent: `supersede:` plus the task types;
      - CreateRecord: `record:kind:relation`;
      - CreateFamilyMembers: `family:purpose`.
    - A repeated key gets `#n`, where n is the outcome's position.
    - CreateFamilyMembers reads `memberSource` as a code list. **An empty list plans nothing.** Open question Q-107-5.
14. **Plan order and determinism.**
    - The plan lists, in this order:
      1. closes, in block id order;
      2. remedies;
      3. slots, in ordinal order;
      4. within a slot, rules in hit-policy order, each with its members in declared order and then its outcomes.
    - `CalendarVersions` are ordinal, distinct, `id version`.
    - Rule and fact input order does not matter (tested).
15. **Thrown on purpose.** A triggered Watch, FieldDerivation, Notice or CycleSchedule rule throws the stub's `NotImplementedException` until tasks 108 and 109 land.

## 4. Wave 3a review findings (fixed, red to green)

| # | Finding | Fix | Test |
|---|---|---|---|
| 1 | `TraceStep.From` dropped `Fiction` and `Roll`. `Render()` differed for a fiction step ("10-day fiction ...") and for an out-of-coverage roll ("-> missing"). An earlier draft of this task also rewrote the roll argument. | `TraceStep` carries `Roll` (`PlanRollReason`) and `Fiction` (`PlanNotificationFiction`), with the argument unchanged. `Render()` rebuilds the date-library step, so the line is identical. `TraceText` reads the calendar from `Roll` and the fiction detail from `Fiction`, and says "no date (outside calendar coverage)". | `Plans/TraceStepFidelityTests` (10). Red: 6 failed with the old `Render` (the 4 that read only the explanation of an unchanged step passed). |
| 2 | `OutcomePlan.Validate` checked only the counts of `TaskTypes`/`CalendarVersions`. | `RequireEach` on each element. `MissingFacts` elements were also checked: same defect, same method. | `OutcomePlanValidationTests` (6 new cases). Red: all failed. |
| 3 | No diagnostic kind for a roll outside coverage. | `PlanDiagnosticKind.OutsideCalendarCoverage` (and `ContentDefect`) added and used by the evaluator. | `DeadlineFamilyBlockTests.OutsideCoverage_PlansNothing`, `IntentSnapshotTests`. |
| 4 | A plan with diagnostics only showed no assurance tier. | A plan with no intent adds `Assurance: draft - not counsel-verified (no outcome was decided, so no rule version is named)` to the header. | `IntentSnapshotTests.ExplainPlan_NoIntents_NamesTheTier`. Red: failed. **Intended snapshot update: `plan.only-diagnostics.txt`** (one line added). |

IntentId inputs are unchanged.

## 5. Golden runner

`GoldenFactsRunnerTests` runs all 11 fixtures in `content/docketing/golden/facts/` under every trigger of the 8 DeadlineFamily spike drafts. Each fixture is flattened as `asset.` plus the contract path, and `links[]` become `LinkFact`s.

The fixtures carry no expected rule results (their README). The runner therefore asserts the contract:

- the plan is valid;
- the bytes are identical on a second run;
- nothing throws;
- an in-scope draft plans exactly its trigger members with no diagnostic;
- an out-of-scope draft plans and reports nothing.

**Skipped:** the two CycleSchedule drafts (`US-TM-*`), which belong to task 109; their stub would throw. The drafts roll on `USPTO` and `EPO`. The golden calendars `FIX-USPTO` (loaded under the id `USPTO`) and `FIX-EPO` stand in for them; the real `content/docketing/calendars/` files belong to task 204 and are still in progress.

No golden expectation looked legally wrong and none was changed.

## 6. Hand-offs

| To | What |
|---|---|
| 108 | Fill `RuleTypes/{Watch,FieldDerivation,Notice}Evaluator.Trigger(RuleRun, PlanBuilder)`. `FormulaEvaluator`, `RuleRun.Trace`/`IntentIdOf`, `Diagnostics.*` and `PlanBuilder.UsedCalendar` are there to reuse. UpdateField and Notify/Email outcome mapping is not written yet (DeadlineFamily may not use them). |
| 109 | Fill `CycleScheduleEvaluator.Trigger`. Replace the `cycleDate` governing date (today the Action's base date, `RuleMatcher`). Start the next cycle from the computed (unrolled) date: `FormulaResult.Computed`. |
| 106 / 403 | `CloseTaskIntent` has no block id, closure group, target or completion date. They are encoded in the member key (`BlockKeys`), and the completion date is the trace fact `action.baseDate`. Recommend explicit fields. A window's open date (`FormulaResult.WindowOpen`) has no field on `CreateTaskIntent`. |
| 400 | `linkDate` takes every link of the type with a date. Direction and claimed-only selection need the resolver's link model. `action.receivedDate` and `OpenBlock.BaseDate`/`Members` must be supplied by the host. |
| 402 | The plan is validated by the evaluator. `Evaluator` throws only for the 108/109 stubs. |

## 7. Open owner questions

- **OQ-104-1** working decision taken (section 2), owner to confirm. Also: the synthetic schema example needs its fiction moved.
- **Q-107-1** The fiction reads the anchor date as the document date and `action.receivedDate` as the receipt date. Are those the right facts?
- **Q-107-2** What does the rule-form `anniversary` (`of`, `strict`, `leapDay`, no years) mean? Today it is reported as a content defect.
- **Q-107-3** Should a Priority tie at the top be a conflict (today) or have a tie-break?
- **Q-107-4** What is the gate of a block-wide close (today Confirm if any Mandatory member, else Auto)? Should the schema declare it?
- **Q-107-5** Should a CreateFamilyMembers outcome with an empty member list plan nothing (today) or report?
- **Q-107-6** For a remedy on a member's outcome or miss, `actionBaseDate` is read as the block's creating Action's base date. Confirm, or add an explicit anchor kind.
- **Q-107-7** Task 106's earlier question on the system-Action intent kind still stands (CreateEvent plans a `CreateTaskIntent` with `EventKind = SystemAction`).
