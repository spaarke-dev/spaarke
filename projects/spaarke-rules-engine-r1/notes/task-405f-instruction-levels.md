# Task 405f: every instruction level, and the standing decision on the renewal

Branch `work/spaarke-rules-engine-r1-t405f`, on 405k with 405i merged. Brief: `tasks/405f-instruction-levels-standing-decision.poml`. No endpoint, registration, package, column or Dataverse access.

## What was built

| Part | Where |
|---|---|
| The instruction of a period: from the first level down to the one that covers its first term, with that level's code and service start date | `CyclePlanner.InstructionFor`, `StandingInstruction` |
| `RaiseRenewalIntent.StandingDecision` and its four values | `Plans/PlanIntent.cs` (`RenewalStandingDecision`), checked in `OutcomePlan.Validate` |
| The same decision on the expected period of the daily check | `ExpectedRenewalResult.StandingDecision` |
| The two lower holders may now be read by the planner; the fingerprint's text and values are unchanged | `RenewalInputsFingerprint` |
| The rule golden compares the decision; a case that leaves `standingDecision` out expects `NONE` | `RuleGoldenSuite` |

## `standingDecision` in a stored plan

- A string member of the `RaiseRenewal` intent: `PAY_AUTO`, `DO_NOT_RENEW`, `PAID_OTHER_CHANNEL` or `NONE`, spelled exactly.
- It is the resolved instruction code, not what became of it. `PAY_AUTO` before the service start is still `PAY_AUTO`.
- `NONE`: ASK, no level that covers the period, a code the engine does not know, and Monitor only.
- The evaluator always writes it. Absent means a plan stored before this task: it reads as null and is written back without the member.
- An explicit null, another text or a value that is not a string is refused at `/intents/{i}/standingDecision`. A reader built before this task refuses the member itself, so a reader that knows it is deployed one build before this writer.
- It is not part of the intent id, the member key or a Task key.
- A fifth value needs its own reader, deployed one build before the value is first written.

## An instruction code the engine does not know (uac-r2 2026-12-22)

The period is planned as for ASK, `standingDecision` is `NONE`, and the plan also carries one `ContentDefect` with the member key of the period (`period:{N}`). Its message names the fact and the code. Only the level that covers the period is reported. ASK, no covering level and Monitor only report nothing.

`ContentDefect` is the kind the engine already gives for a fact it cannot use ("The fact ... is not a code"). Its text now says that this one case stands beside a planned period. Every reader of diagnostics was checked:

| Reader | What it does |
|---|---|
| `RunDiagnostics` | Review severity, so the run ends `CompletedWithDiagnostics`; the plan is executed as usual. The run's short form keeps kind, rule and member, no message |
| Interactive preview, commit, and the two rule tools | The intents are shown and applied; the diagnostic is a row without its message. The rule list says "plans N item(s); also ContentDefect" |
| `ExpectedRenewal` | `Planned`. The diagnostic is in the new `ExpectedRenewalResult.Review`, empty otherwise |
| `RenewalComparison` | Compares the period as any planned one. It does not read `Review`: 405l decides how to show it |
| `ProjectionRun` | Projects as for ASK and reports a `ContentDefect` at each period the code covers |
| `IntentText` | Changed: a diagnostic about an intent the plan holds is under "Planned, and for review", not under "Reasons nothing was decided" |
| Rule golden | A case with such a code fails, as for any diagnostic it does not expect |

The code follows the rule for a renewal scope code (`ScopeOff`): it is in the plan's message, and not in a log, the run's short form or the preview.

**What the engine sees.** IP's fact document gives `ASK` for a stored option value it does not map (`IpFactReadModel.InstructionCodeOf`, and the shared cases `right-unknown-code*`). The engine cannot tell that from a real ASK, so it reports a code only when the document carries one. Showing an unmapped option value to a person is for IP's side.

## Who reads the value; null is "not known"

Nothing decides on it in this branch. `RaiseRenewalIntent.StandingDecision` is copied to `ExpectedRenewalResult.StandingDecision` (null stays null), checked in `OutcomePlan.Validate`, printed, and compared by the rule golden. The RaiseRenewal handler does not pass it to W3. The first consumer (405n's guard, and what is handed to W3) must pin with a test that null neither sets nor clears a standing on the period.

The explanation of the renewal says the instruction in plain words (`IntentText.StandingInstruction`): null is "not known", never the text of `NONE`, and the text of `NONE` names no cause. `PAY_AUTO` for a period due before the service start says "pay automatically, from service start {date}": the instruction decides nothing yet, and the reader is told from when it does. The date is the one the renewal's own trace names for the covering level, compared with the due date on the renewal (the rolled one). A period due on the date is in service, as in W5 (`IpFactCodes.IsBeforeServiceStart`: `due < start`), and the text names no date.

## A held item confirmed after this change

A held item is judged by the plan of the run that created it, so a newer plan of the same right with another hash does not refuse it. Paths are under `Services/Rules`.

- **Confirm** reads the plan of the item's own run (`Closures/ClosureService.Confirm.cs:139`, `Closures/ClosureService.cs:599`) and records that plan's hash (`ClosureService.Confirm.cs:198`).
- **Who confirmed** compares the recorded hash with that same run's stored hash (`Evaluation/RunRecorder.Confirmation.cs:228`).
- **The run's plan is fixed** once execution began: a later delivery resumes it and does not evaluate again (`Evaluation/EvaluateActionJobHandler.cs:468`).
- **Accepting a held field change** reads no run and no plan hash; it compares the field with the value the change was raised over (`Execution/EngineEventWriter.cs:541`).

Pinned by `ClosureConfirmerTests.APlanStoredBeforeTheMember_IsJudgedByItsOwnRun`, and for the field change by `HeldChangeAcceptAuthTests.InternalUser_WithWriteAndRead_AcceptsTheHeldChange`, whose Dataverse double answers no run read.

## Choices

- **When a level is read.** The first level's code and from-period are needed for every engine-managed cycle, as before. A lower level is asked for only after the period is selected, so a right with nothing to plan never needs one.
- **What is missing.** An absent level is named by its holder (`asset.renewalInstruction.belowFromPeriod`, or the same once more). A null holder means there is no further level. An absent service start date is missing only where it decides: `PAY_AUTO`, or a rule with parameter 14b.
- **The trace** names the levels asked, down to the covering one, whenever `standingDecision` is not `NONE`, whether or not the rule declares an instruction Task; and for every code, `NONE` included, in a rule that declares one, because the answer decided whether somebody is asked. The service start date is named where it was compared: for `PAY_AUTO`, with or without an instruction Task, and for parameter 14b. A level with no service start date has none to name. Monitor only names nothing. The level is named by its place in the document, not by `source`: the fingerprint does not count `source`, so a plan must not depend on it.
- **Parameter 14b** stays refused (RV069). Its code uses the covering level's date and the rolled due date, and Do not renew goes first. The tests reach it by calling the planner's private `PlanAccepted` through reflection (`PlannerProbe`); the same test asserts that the ordinary call and the evaluator still refuse the rule.

## Which plans change

- **A stored plan** keeps its bytes, hash and intent ids.
- **A new plan of an unchanged right** has the new member on its `RaiseRenewal` intent, so its hash differs from the hash of the plan stored before. Its intent ids are the same. Plans without a renewal are byte for byte the same. The fingerprint of the inputs is the same.
- **The trace facts of the standing instruction** are the only other difference, and only in a plan of a rule with no instruction Task type whose decision is `PAY_AUTO` or `PAID_OTHER_CHANNEL`: its trace names the levels, and for `PAY_AUTO` the service start date. Dates, Tasks, `standingDecision` and the other members of `RaiseRenewal` do not depend on it. So two plans that rest on different levels, or on different service start dates, have different hashes. The trace of `DO_NOT_RENEW`, of `NONE` and of every rule that declares an instruction Task is as described under Choices and adds nothing here.
- **The reader.** The trace facts are the existing `name` and `value` members, so no kind, value or member is new, and a reader that knows `standingDecision` reads them. `tests/fixtures/rules-plans/405f-pay-auto-lower-level` is such a plan, with a lower level and its service start date: `StandingInstructionTests.AStoredPlanWithALowerLevel_IsRead`, and `StoredPlanFixtureTests` for the whole folder. It was written by the evaluator of the commit that adds it: `US-PAT-MAINTENANCE` of `InstructionLevelCases.Rule` without its instruction Task, period 4 due 2026-06-02, ASK from period 5, below it `PAY_AUTO` from period 2 with service start 2099-01-01.
- A preview whose plan hash was taken on the earlier build does not match a commit on the new one; the preview is taken again.
- **In substance** three kinds of period are planned differently, as the brief asks: one before a level's from-period, `PAY_AUTO` due before the service start of its level, and `PAID_OTHER_CHANNEL`. The last two now get the instruction Task when the rule declares one.

## Golden plans

All 1050 plans that `golden content/docketing` evaluates were written in canonical form before and after. 924 are identical. 126, all with a renewal, differ only by `standingDecision`: 124 `NONE`, 2 `DO_NOT_RENEW`. Naming the level for every decision that is not `NONE` changes none of them.

Two golden cases of `US-PAT-MAINT-FEE.json` were edited: `do-not-renew` expects its decision, and `do-not-renew-from-a-later-period` states that no lower level exists (`belowFromPeriod` null), which a 1.6.0 document always says. Its expected Tasks and dates are unchanged.

The pinned hash of the eligible plan in `CycleScheduleTests` moved for the added member only: the test removes the member and compares with the earlier pin.

## The shared cases

All 57 cases, 150 periods, go through the planner and the evaluator (`StandingInstructionTests.SharedCase`); `TheWholeTableIsRun` compares the counts with the file and fails on an empty one. Two periods (`no-due-date-top` 4 and `no-due-date-nested` 4) have no due date on their row. The engine dates every period it raises, so for these two the level, code and date go through the planner and the standing is asked of the planner's own rule with no date.

## Seeded defects

Each was put in the file, the suite run, and the file restored.

| Seed | Shared cases that fail | Among them, or another test |
|---|---|---|
| The rule of before this task: first level only, no service start date, `PAID_OTHER_CHANNEL` decides | 43 | |
| Stops at the first level, whatever `belowFromPeriod` holds | 30 | `three-levels-three-dates` |
| Takes the first level's service start date for a lower level | 16 | `due-on-start-nested-parent` |
| Compares the computed due date, not the rolled one | 13 | `service-start-between-unrolled-and-rolled-due` |
| Keeps `PAID_OTHER_CHANNEL` as a decision | 2 | `right-paid-other-channel` |
| Reads a due date on the service start date as before it | 6 | `due-on-start-right` |
| Do not renew waits for the service start | 2 | `do-not-renew-before-service-start` |
| Says what became of the instruction, not its code | 25 | `StandingDecision_Values` |
| The daily check's result leaves the decision out | 57 | |
| The evaluator leaves the field out | 57 | |
| Reads an absent level as ASK | 0 | `ANeededLevelThatIsAbsent_IsMissing` |
| Does not report an absent service start date | 0 | `AMemberOfANeededLevelThatIsAbsent` |
| Monitor only says the code | 0 | `StandingDecision_Values` |
| Parameter 14b with the computed date; 14b before Do not renew | 0 | `ServiceStartFlag_PastItsRefusal` |
| A value outside the four is accepted | 0 | `AnUnknownValue_IsRefused` |
| An unknown code is not reported | 0 | `AnUnknownCode_IsReported`; `InteractiveRulesServiceTests.AnUnknownInstructionCode_IsPlanned_AndForReview` |
| ASK is reported too | 51 tests in all | `NothingToReport` |
| The daily check reads the reported period as could not plan, or drops the diagnostic | 0 | `AnUnknownCode_IsReported` |
| An absent member is filled in with `NONE` on reading | 0 | `APlanStoredBeforeTheMember_IsJudgedByItsOwnRun` |
| Takes the instruction of a block's last term | 0 | `ABlock_HasTheInstructionOfItsFirstTerm` |
| The daily check's `Review` takes a diagnostic of another rule, or of another member | 0 | `ADiagnosticOfSomethingElse_IsNotOfThisPeriod` |
| The explanation takes a diagnostic of another rule, or of another member, for the period's | 0 | `ADiagnosticOfSomethingElse_IsNotOfThisPeriod` |
| The text reads a due date on the service start as before it, names the date always, or takes the first level's | 0 | `PayAuto_SaysItsServiceStart` |
| The trace leaves out the level of `PAID_OTHER_CHANNEL`, or names one for `NONE` | 0 | `TheLevelItRestsOn_IsNamed`; `None_NamesNoLevel` |
| The trace names the service start only in a rule that asks somebody | 0 | `PayAuto_SaysItsServiceStart` |

## For the tasks that build on this

- **405l, 405m:** `ExpectedRenewalResult.StandingDecision` is set when the period is planned and null otherwise. `missing_fact` can now name a lower level. `RenewalComparison` does not compare the decision. `Review` holds what a person must look at beside a planned period.
- **405n and W3's check:** compare `RaiseRenewalIntent.StandingDecision` with the decision of today's facts. Null means an older plan: not known, never `NONE`.
