# Task 405d: renewals of a reinstated right

Brief: `tasks/405d-reinstated-rights.poml`. This note covers slices 1 and 2 of nine. Branch `work/spaarke-rules-engine-r1-t405d`, base d84e0af163. The renewal switch stays off. Both slices go into the same deployment: the planner's answers and the row readers' answers belong together.

**The limit** is `asset.renewal.reinstatement.skippedThroughPeriod` of IP fact contract 1.9.0. A period whose last term is at or below it is history. `IpRenewalHistory.IsSkipped` is the one rule; everything below calls it.

## Slice 1: every reader of a period's row

| Reader | With the limit |
|---|---|
| `IpRenewalRowReader.StateOf` | The limit is a required parameter. A row at or below it is `Finished`, also when it is open. An outcome this build does not know stays `UnknownOutcome` |
| `IpRenewalRowReader.ReadPeriodStateAsync` | Reads the right's reinstatement first of all and the row last. Not available: the read failed, and is tried again. Not trusted: `UnknownOutcome`, so no Task, and the row is not read. No row at or below the limit: `Finished`. A row that cannot be read, of a period at or below the limit: the limit alone answers, `Finished`. A row that cannot be read, of a period that starts at or below the limit and by its plan ends above it: tried again. All of this in both positions of the switch |
| `RenewalRightGuard.ReadPeriodRowAsync` | No rule of its own; each of its uses has a test |
| `RenewalInputsReader.AskAsync` and the recording of a plan's inputs | The limit of the same read (`StateAt`) |
| `RenewalInputsReader.FingerprintOf` | An open row at or below the limit is not the lowest open period. What was recorded there still counts |
| `PlanExecutor`, a claim another run holds, and a re-send W3 answers with Settled | Nothing of its own; both have tests, for both kinds of plan |
| `RenewalCheckPeriod` | The executor asks once for the pass's own period, before the intents and whether or not the plan holds one of it, in both positions of the switch. At or below the limit: `rules.exec.period_settled`; not trusted: `rules.exec.period_outcome_unknown`. Nothing of the period is read, written or shown. The code is on the intents of the period (`Refused`) or, without one, in the run's diagnostics with the period as member key. Not available: the pass fails and is tried again. The last term of a period is known from the plan only; without an intent the period itself is asked for |
| A held item (`HeldRenewalItem`: a confirmation of a held Task, an acceptance of a held date) | See "A held item" below |
| A failed read | `IpReinstatementUnreadException` and `RenewalGuardUnavailableException.ReinstatementUnread`: with the switch off a period's row that cannot be read still says nothing about a period above the limit, and about one of a right without a reinstatement. A reinstatement that cannot be read, and the row of a period across the limit that cannot, are tried again in both positions, before anything is written. The same when the read of the facts cannot read the reinstatement: `IpFactSource` names it as the cause, and `AskForReviewAsync` throws for that cause alone. This holds for every run, a held item and a recalculation; any other fault of the facts delays nothing with the switch off |
| `RenewalComparison` | New input `SkippedThroughPeriod`, and `PeriodsCovered` on a row. A period at or below the limit is settled, is no second open period, is not said as moved, missing or to be confirmed, and its history contradicts nothing. Its open Tasks are still reported, with the reason `lapsed_period` |

**Decision records.** The one check of a Decision Record is `ApplicationDecisionRecord.CheckAsync`.

## A held item of a reinstated right

The reinstatement is read first of all, and once more under the renewed lease just before the write. It is never taken from the stored plan. In both positions of the switch, in this order:

| # | The right's reinstatement | Answer |
|---|---|---|
| 1 | cannot be read now | not available, tried again (503) |
| 2 | is not trusted | `rules.renewal.item_out_of_date` (409) |
| 3 | the item's period is at or below the limit, also when nothing else changed | `rules.renewal.held_item_not_needed` (409) |
| 4 | above the limit, and the inputs are not equal or cannot be compared | `rules.renewal.item_out_of_date` (409) |
| 5 | above the limit, equal | goes on |
| 6 | there is none | as before, the confirm's note included |

Any difference between the two reads is out of date too: another limit, another day, other design items, one that was recorded in between, or one that is there no more. `RenewalRightGuard.Session.AreSame` is the one comparison, for a recalculation too. Nothing is written in 1 to 4. The code and the text are chosen in one place (`RenewalItemCodes.CodeOf`, `RefusalTextOf`); the code a run's review item has for another settled period keeps its own text.

**What the texts name.** Out of date: the next calculation of the right replaces the item, or shows that its renewal period is no longer planned. Neither text says to close the item. A held Task is updated in place by the next evaluation that plans its period, and a held date by the next recalculation. For a held date the text goes on: until then the date can be entered by hand. The next recalculation finds that date and leaves it: when it is the date the plan gives, nothing is written; when it is another one, the date of the plan is held anew beside it. For a held Task the sentence is left out, because `RenewalPeriodTaskGuard.FindAsync` counts engine Tasks only.

**Another Action's item (405ae) of a reinstated right** is tested in `RenewalHeldItemTests`, section "Another Action's item, and a right with a reinstatement": above the limit, at or below it, an item of a moved Action, a reinstatement that is not trusted or cannot be read, and a period that ends before the item is compared.

**Closing, cancelling or deleting** a held item by hand records nothing about the period: no payment, no abandonment and no completion.

## Slice 2: the planner

**Order in `CyclePlanner.PlanAccepted`:**

1. The reinstatement, before the open period is used and before a missing fact is reported. `asset.unavailableFacts` names it: `ReinstatementNotTrusted`, nothing planned. `hasDesignItemRows` is true: `ReinstatementDesignItems`, nothing planned. Both are for review. A reinstatement with one of its three facts left out is a missing fact.
2. The stop for an abandoned period by history applies above the limit only.
3. The stop for an abandoned Task the Action names applies above the limit only. The period is read from the member key. A member that is no renewal period stops, as before. A payment for several periods is measured by the last one.
4. An open period is planned again, unchanged. The periods between what counts as done and the open one that had passed are returned beside it.
5. Otherwise: the first period above the highest of last recorded, parent paid and the limit whose last payable day (the grace end, or the due date without grace, rolled) is on or after the day the plan judges by. **That day:** with something recorded above the limit (anything recorded, when there is no limit) it is `reinstatedOn`, so the period is the same on every as-of date. With nothing recorded above it, it is the later of `reinstatedOn` and the as-of date, as for a right with no history. What the parent paid is no record of this right: it does not fix the day. It counts as done all the same, so no period at or below it is planned or listed. Every period passed over is listed. Example: a US patent granted on 2015-02-17, reinstated on 2019-06-03, with no renewal rows, seen on 2026-12-24: the third fee is planned (it can be paid through 2027-02-17), the first two are listed.
6. Where the calendar covers the last payable day, the roll decides. Where it does not, the period has passed only when the computed day and 31 days are before that same day; it is then listed with the computed day and the mark `NotRolled`. Otherwise the plan stops with `OutsideCalendarCoverage` and the period's member key, and no period passed over is returned. A period with no last payable day at all stops the plan as before.
7. Beside an open period the day is `reinstatedOn`, and a last payable day that cannot be worked out stops nothing: the period is listed without a day (`LastPayableDay` is null).

**The 31 days** are `RollReachDays`, the reach `Current()` uses too, and both use the same `LastPayableDay` and `Roll`. A roll that moves a date further, or runs off the calendar's end after that many days, is a content defect and plans nothing. So the bound holds for every calendar, released or not.

**The periods passed over** come back as `OutcomePlan.PassedOver` and `ExpectedRenewalResult.PassedOver`: rule, first and last period, last payable day, and whether that day is not rolled. They come with a planned period, an open period that is planned again, a finished series, and when another rule covers the cycle date; two rules of one slot can then name the same period. They are not in the plan's JSON, so a stored plan keeps its hash and has none when it is read again.

**`ExpectedRenewal`** has the codes `reinstatement_not_trusted` and `reinstatement_design_items`, both "could not plan". A test compares the two ways to a code, and another one that every diagnostic kind has a code of its own.

**The timeline** needed no change: `ProjectionRun` lays its values over the right's facts, so the reinstatement stays in every later step. A test holds it.

**The fingerprint.** `RenewalInputsFingerprint.WhenPresent`: the limit, the day and the design items each have a line, only for a right that has them. `TextFormat` stays 2, and a right without a reinstatement keeps its fixed value `a9d73da319b988cb15e4a96c678dd26e`. A reinstatement that is not trusted, or has a fact left out, gives no value and is named.

**Planner number 3**, with a new pair line. Before the new cases were added, the text of the existing cases gave the hash of number 2 under planner 3, so none of their plans changed. The old lines are unchanged. When the day of step 5 got its second case, before number 3 was in use anywhere, its own line got a new hash and the new cases; the text of every case of a right without a reinstatement is byte for byte the same.

**The sample** `content/docketing/golden/facts/renewal-due-patent-us-reinstated.json` holds a reinstatement; the test that every contract fact has a decision reads it.

**A recalculation** (`RenewalTaskWrites`): a renewal date of a right that has a reinstatement, trusted or not, is written only when its inputs are equal to those of now and this planner made the change set. A change set of other inputs, of another planner, or that does not say of which planner, writes none. Its dates are left with `rules.exec.renewal_superseded`, in both positions of the switch, for the apply, the rollback and its preview. The reinstatement is read for every renewal date, before the facts and once more as the last read before the write; for a rollback the period's own row is read just before it. Two reads that differ leave the date with the same code, also when the inputs are equal. None at both reads is the same: the date is written as before. When either read cannot be made the date waits and the run is tried again.

## For slice 5: what answers "finished" for a period at or below the limit

The later Task for the fee of a lapsed period must not run through these (condition of the review):

| Where | What |
|---|---|
| `Execution/Outcomes/Ip/IpRenewalRowReader.cs:174, 281, 296` | `ReadPeriodStateAsync`, `StateOf`, `StateWithoutRow` |
| `Evaluation/RenewalInputsReader.cs:263, 422` | `AskAsync`, `StateAt` |
| `Execution/Core/RenewalRightGuard.cs:151, 186, 240, 265` | `PassAsync`, `LookAsync`, the last read of a proof, `ReadPeriodRowAsync` |
| `Execution/Core/RenewalRightGuard.cs:292, 300` | `CheckPassRefusalAsync`, `RefusalOf` (check pass and held item) |
| `Execution/Core/PlanExecutor.cs:428, 517, 533, 706, 939` | the check pass, the Settled answer (two places), the choice for a period, `BeforePeriodTaskAsync` |
| `Execution/Core/PlanExecutor.cs:666, 676` | `NoTaskCodeOf`, `CodeOf` |
| `Execution/Core/PlanExecutor.HeldItem.cs:91, 162, 243, 305, 323` | `EndedForHeldItem` and its uses |
| `Evaluation/HeldRenewalItem.cs:278, 317, 346, 358, 375, 422, 430` | the reinstatement at both reads (`StopsFor`), IP's own answer, and the period's row (`EndedCodeOf`), at the comparison and at the last read before the write |
| `Recalculation/RenewalTaskWrites.cs:118, 137, 143, 144` | the first read of the reinstatement and what it stops, a rollback's read of the period's row, and the last read of the reinstatement |
| `Sweeps/RenewalCheck/RenewalComparison.cs:587` | `Settled` |

Also for slice 5: a payment recorded on a period at or below the limit changes the last paid and last recorded lines, so the fingerprint of a later period changes too.

## Binding for the later slices

**Slice 3.** The reinstatement's evaluation lists the right's open held dates for a person and changes none: only dates above the limit whose inputs are no longer equal. Those at or below the limit get the words "not needed". Once for each date and reinstatement, also when the evaluation is repeated or delivered again. Only people who can read the item are told. When the listing fails, the evaluation is not reported as finished.

**Slice 5.**
- A due or grace Task of a skipped period that is closed as Completed without a payment recorded must reach a person.
- Closing, cancelling or deleting a held item of a period is no answer for the period's fee Task.
- The text of `rules.renewal.held_item_not_needed` names the fee Task by its name once that Task exists.

**Slice 6.** Read the periods passed over from the evaluation, not from the stored plan. Count a period of a slot once. A day with `NotRolled` is never given as the exact last payable day. Of a period without a day, say neither that it had passed nor that it could still be paid: a person looks at it. A period before the open one that can still be paid is listed too, with a mark of its own; today `Beside` leaves it out.

**The screen that shows the refusals and the notices.** `rules.renewal.held_item_not_needed` on a run's review item means that the period is settled, for whatever reason; as the refusal of a confirmation or an acceptance it means that the right was reinstated. Before a screen shows it, the two get codes of their own, or the screen shows the server's text. The refusals of a confirmation and of an acceptance carry the item and the period, as ids beside the text: today a confirmation's carries neither, an acceptance's only the item.

**Slice 9.** The daily job finds a right whose reinstatement facts differ from those its last plan was made from, evaluates it, and lists a blocked Task or held date. Should a route be built that withdraws or corrects a reinstatement, its signal and its record are agreed with the IP module first.

## Release step

Before the deployment: count the open held renewal items of each environment. After it: start an evaluation of the Action of each one, because an item of an earlier planner is out of date until then.

## Known limits

- **A block of terms across the limit.** A rule whose period covers several terms, of which the first is at or below the limit and the last above it. No released rule has one. The planner plans no such period: what counts as done is measured by its first term. The readers take the row as it says; when it cannot be read they ask again where the plan says how far the period goes, and otherwise take the period by its first term.
- **"A fee that is still to be paid has its own Task"** (the text of `rules.renewal.held_item_not_needed`) is true from slice 5 on. IP's route for a reinstatement goes into an environment with slice 5, not with slices 1 and 2 alone.
- **A new planner number** makes every open held renewal item of an earlier one out of date until the next evaluation: see the release step.
- **An item closed by hand before the reinstatement was withdrawn or corrected.** Three things together: an item was held before the reinstatement; a person closed it; the reinstatement was then withdrawn, or corrected so that the period is above the limit again. The rule of task 405n stays as it is: the closed item is not made again and is shown. A held Task: `rules.exec.period_blocked_by_closed_item`, until the closed item is deleted; the next evaluation then plans the period. A held date: `rules.field.held_closed_before` or `held_declined_before`, until the date is the one the plan gives. Another version of the rule has a key of its own and is not blocked.

## Decisions in the build

- The 31-day bound is a stop in `Roll`, not a test over the released calendars: one place, and it holds for a calendar that is loaded later.
- A last payable day the calendar does not cover is judged without a roll only when the roll cannot be made. A right with no history and no limit whose first periods lie before the calendar's coverage is therefore planned, with those periods listed as not rolled.
- The day a plan judges by depends on what is recorded of the right itself: a period the parent paid counts as done and does not fix the day.
- The row of a period above the limit that cannot be read is what it is for every other right, also when the right has a reinstatement: the limit says nothing about it.
- A date of a recalculation is judged on its own. When a reinstatement changes between two dates of one Task, the first date is left, and the second is judged with the reinstatement as it is then.
- The refusal of an acceptance names the reinstatement to a person who may edit the Task; agreed in the review.
- `hasDesignItemRows` is a line of the fingerprint too, because it decides the plan.
- A check pass that is refused without an intent says so with a run diagnostic of the kind the review items of a renewal period have: for information when the period is settled, for review when it cannot be told.
- A reinstatement that is another one at the last read than at the first makes a held item out of date, also above the limit.
- One code has one text in the client, so an item that is out of date for any other reason has the new text too.
- The timeline shows the two new states as a content defect with their own message.
- The row reader's guard list (`IpRenewalW5ColumnGuardTests`) is unchanged: the comparison asks `IpRenewalHistory.IsSkipped` itself.

## Seeds

One production change at a time in a scratch copy, restored byte for byte; the baseline ran before and after. "Lib" is `Spaarke.Rules.Tests` in full, "BFF" the classes of the executor's core, the recalculation, the comparison and the run diagnostics; for B22 and later the renewal guard, the held items, the acceptance, the confirmation and the inputs. L1 to L29 and B1 to B21 ran on the first build of the slices, the others on the final code (`Lib` 3110 tests, `BFF` 1072). L30 and L38 take the place of L19. L48 to L56, B46 to B67 and J1 are of the second case of the day, the last reads and the texts, on the code of the runs below (`Lib` 3123 tests, `BFF` 1689: the executor's core, the recalculation, the confirmation, the acceptance, the inputs and the rules routes). L16 is replaced by L48 to L50.

| # | Suite | Change | Fails |
|---|---|---|---|
| L1 | Lib | the untrusted reinstatement is not looked at | 5 |
| L2 | Lib | it is looked at only when no period is open | 3 |
| L3 | Lib | the design items stop nothing | 5 |
| L4 | Lib | history stop without the limit | 7 |
| L5 | Lib | history stop one too high | 4 |
| L6 | Lib | Action stop without the limit | 5 |
| L7 | Lib | Action stop one too high | 0: the second check answers the same; L7a and L7b each fail |
| L7a | Lib | the first stop leaves every renewal period to the second | 1 |
| L7b | Lib | both Action stops one too high | 3 |
| L8 | Lib | a member that is no period does not stop | 4 |
| L9 | Lib | a payment for several periods judged by its first | 2 |
| L10 | Lib | done without the limit | 12 |
| L11 | Lib | done without the parent | 3 |
| L12 | Lib | done without the last recorded | 4 |
| L13 | Lib | the day itself is too late | 4 |
| L14 | Lib | the due date instead of the grace end | 14 |
| L15 | Lib | the last payable day not rolled | 8 |
| L16 | Lib | the as-of date instead of the day | 12 |
| L17 | Lib | passed-over periods not returned | 9 |
| L18 | Lib | not returned with a finished series | 4 |
| L19 | Lib | a day that is not known is passed over | 2 |
| L20 | Lib | a reinstatement without its day | 3 |
| L21 | Lib | the periods are in the plan JSON | 9 |
| L22 | Lib | CodeOf without one kind | 3 |
| L23 | Lib | Reason without one kind | 1 |
| L24 | Lib | the expected period without the passed-over ones | 1 |
| L25 | Lib | the fingerprint without the lines | 2 |
| L26 | Lib | the untrusted one gets the value without | 1 |
| L27 | Lib | the lines also when absent | 35 |
| L28 | Lib | the planner keeps number 2 | 1 |
| L29 | Lib | a projected step without the reinstatement | 1 |
| B1 | BFF | StateOf without the limit | 11 |
| B2 | BFF | the own read does not pass the limit | 2 |
| B3 | BFF | reinstatements that cannot be read count as none | 8 |
| B4 | BFF | a not trusted one is not Unknown | 1 |
| B5 | BFF | no row at the limit is no row | 1 |
| B6 | BFF | AskAsync without the limit | 1 |
| B6a | BFF | a not trusted one does not count in the comparison | 2 |
| B6b | BFF | no row at the limit is no row in the comparison | 1 |
| B7 | BFF | the fingerprint counts skipped open rows | 1 |
| B8 | BFF | the executor does not refuse the check pass | 4 |
| B9 | BFF | it does not refuse for a not trusted one | 1 |
| B10 | BFF | the check pass judges a block by its first term | 1 |
| B11 | BFF | comparison: a skipped open row is open | 4 |
| B12 | BFF | comparison: no row at the limit is not settled | 2 |
| B13 | BFF | comparison: contradictions below the limit | 2 |
| B14 | BFF | comparison: left-over Tasks without their reason | 1 |
| B15 | BFF | comparison: the untrusted code is any other | 1 |
| B16 | BFF | recalculation does not ask the planner | 32 |
| B17 | BFF | it asks only for an earlier planner | 12 |
| B18 | BFF | a set without inputs is this planner's | 2 |
| B19 | BFF | a not trusted reinstatement is none | 13 |
| B20 | BFF | every right counts as reinstated | 13 |
| B21 | BFF | the diagnostic is only information | 1 |
| L30 | Lib | a day the calendar does not cover has always passed | 7 |
| L31 | Lib | 31 days exactly on the day has passed too | 4 |
| L32 | Lib | such a day always stops the plan | 5 |
| L33 | Lib | the mark "not rolled" is not set | 4 |
| L34 | Lib | the shortcut is taken before the roll | 9 |
| L35 | Lib | no list beside an open period | 5 |
| L36 | Lib | beside: what counts as done is listed too | 2 |
| L37 | Lib | beside: the open period is listed too | 2 |
| L38 | Lib | beside: a day that is not known is left out | 2 |
| L39 | Lib | beside: a day that is not known stops the plan | 2 |
| L40 | Lib | no list when another rule covers the cycle date | 3 |
| L41 | Lib | a roll has no bound | 2 |
| L42 | Lib | the bound does not look at a roll off the coverage | 1 |
| L43 | Lib | the plan does not carry the mark | 4 |
| L44 | Lib | the reach is 30 days | 7 |
| L45 | Lib | the reach is 32 days | 5 |
| L46 | Lib | beside: the parent does not count as done | 1 |
| L47 | Lib | beside: the limit does not count as done | 1 |
| B22 | BFF | an apply asks only for another planner | 13 |
| B23 | BFF | an apply asks only when the inputs are not equal | 6 |
| B25 | BFF | a held item in a check pass: the same | 2 |
| B26 | BFF | the exception does not say that it is the reinstatement | 4 |
| B27 | BFF | held item: not looked at before the comparison | 56 |
| B28 | BFF | held item: a period reached at the last read is not refused as such | 4 |
| B29 | BFF | held item: not equal goes on although the right is reinstated | 11 |
| B30 | BFF | held item: another reinstatement at the last read is not seen | 6 |
| B31 | BFF | held item: the last read takes the first answer | 14 |
| B32 | BFF | held item: "not needed" answers as out of date | 54 |
| B33 | BFF | the sentence for a held date goes to a held Task too | 58 |
| B34 | BFF | the sentence for a held date is left out | 2 |
| B35 | BFF | a not trusted reinstatement refuses nothing | 11 |
| B36 | BFF | a block of terms is judged by its first | 1 |
| B37 | BFF | a check pass asks only when the plan holds an intent | 14 |
| B38 | BFF | refused without an intent, the run does not say so | 12 |
| B39 | BFF | a period that cannot be told is only information | 4 |
| B40 | BFF | without an intent an unread reinstatement is not retried | 2 |
| B41 | BFF | the refused intents are not refused | 4 |
| B42 | BFF | the endpoint does not know "not needed" | 1 |
| B43 | BFF | the text of a closed held date names no person to ask | 16 |
| B44 | BFF | the text of a blocked period names no person to ask | 4 |
| B45 | BFF | a held item with an unread reinstatement goes on to the comparison | 18 |
| B24 | BFF | the last read of a proof: any unread is no row (switch off) | 2 |
| L48 | Lib | the day is always the one of the reinstatement | 7 |
| L49 | Lib | the day is always the later of the two | 4 |
| L50 | Lib | with nothing recorded above the limit the as-of date, also when it is the earlier one | 5 |
| L51 | Lib | what the parent paid fixes the day | 2 |
| L52 | Lib | a period recorded at the limit fixes the day | 3 |
| L53 | Lib | without a limit nothing recorded fixes the day | 3 |
| L54 | Lib | whatever is recorded fixes the day, also below the limit | 3 |
| L55 | Lib | beside an open period the later of the two | 3 |
| L56 | Lib | the parent does not count as done when the day is chosen | 4 |
| B46 | BFF | a row of a period behind the limit that cannot be read is a fault | 9 |
| B47 | BFF | a period across the limit is finished without its row | 3 |
| B48 | BFF | its fault does not say that it is the reinstatement | 2 |
| B49 | BFF | the limit answers for a period above it too | 2 |
| B50 | BFF | the last term a held item gives is not used | 1 |
| B51 | BFF | the last term the plan gives is not used | 2 |
| B52 | BFF | the application's identity is read before the reinstatement | 6 |
| B53 | BFF | held item: one that is there no more is not seen | 4 |
| B54 | BFF | none at both reads is a difference | 405 |
| B55 | BFF | the comparison without the limit | 10 |
| B56 | BFF | the comparison without the day | 10 |
| B57 | BFF | the comparison without the design items | 2 |
| B58 | BFF | the comparison takes none as equal to anything | 38 |
| B59 | BFF | recalculation: no last read | 50 |
| B60 | BFF | recalculation: the period's row is read after it | 4 |
| B61 | BFF | recalculation: the first read comes after the facts | 30 |
| B62 | BFF | recalculation: the row answers before the comparison | 12 |
| B63 | BFF | recalculation: only a rollback compares | 18 |
| B64 | BFF | recalculation: a preview does not compare | 14 |
| B65 | BFF | recalculation: a trusted reinstatement does not stop unequal dates | 25 |
| B66 | BFF | the server's text names one outcome only | 1 |
| B67 | BFF | the text of a held date says to close it | 1 |
| J1 | Jest | the client keeps the old text | 1 |

## Runs on the final code

| Suite | Result |
|---|---|
| `dotnet build src/server/api/Sprk.Bff.Api -p:NuGetAudit=false -warnaserror` | 0 warnings, 0 errors |
| `Spaarke.Rules.Tests` | "Passed!  - Failed:     0, Passed:  3123, Skipped:     0, Total:  3123" |
| `Spaarke.Rules.Cli.Tests` | "Passed!  - Failed:     0, Passed:   214, Skipped:     0, Total:   214" |
| `Spaarke.Rules.Migration.Tests` | "Passed!  - Failed:     0, Passed:   275, Skipped:     0, Total:   275" |
| `Sprk.Bff.Api.Tests`, `~Services.Rules`, `~Api.Rules`, `~Seam.Rules`, `~Domain.Rules`, `~DataMutation.Ip`, `~DataMutation.Rules`, `~Mcp.Rules`, `~Services.Ip` | "Passed!  - Failed:     0, Passed:  7798, Skipped:     0, Total:  7798" |
| `Spaarke.UI.Components`, jest, `DocketClosing` | 4 suites, 238 passed |
| `Spaarke.ArchTests`, `~Renewal`, `~DecisionRecord`, `~Rule`, `~Engine`, `~IpClose`, `~IpCreating`, `~IpReinstatement`, `~ADR010`, `~ExecutionFact`, `~RouteAuthorization`, `~AcceptHeldChange` | "Passed!  - Failed:     0, Passed:   983, Skipped:     0, Total:   983" |

The hashes were made on Windows only: this machine has neither a WSL distribution nor Docker. **Open:** run `RenewalPlannerPairTests` and `RenewalInputsFingerprintTests` on Linux.
