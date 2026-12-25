# Task 405ae: two Actions of one right on one held renewal item

Rule (uac-r2, 2026-12-24, as corrected after the review). Only the Action a held item was made from plans it again. Another Action never writes it and never takes it over. What is said of the item depends on what is of now:

| The plan of another Action meets the item | What the pass does | Shown |
|---|---|---|
| The plan is not of now | nothing | The code an update of its own item would have: `rules.exec.renewal_superseded`, `rules.exec.renewal_inputs_unavailable`, or for another planner `rules.exec.held_item_not_updated`. The same code in both positions of the renewal switch; with it on a plan that is out of date, or can't be compared, ends before the items are read, so its Task has the code and the item is not shown |
| The plan is of now, the item is not | nothing, whatever the dates are; the item's own Action's next evaluation plans it again | `rules.exec.held_item_not_updated` |
| Both are, other dates or types | nothing | `rules.exec.held_item_other_action` |
| Both are, the same dates and types | nothing; the item answers for the Task (`AlreadyApplied`) and is confirmed into the one Task, which keeps the Action it was made from | nothing |
| Whether the item is of now can't be read | switch on: `Failed`, `rules.exec.renewal_inputs_unavailable`, retried; off: nothing is delayed, except that the right's reinstatement (task 405d) can't be read: retried in both positions | off: `rules.exec.renewal_inputs_unavailable` |
| The read that compares the item finds the period ended, or its outcome unknown | nothing; the Task has the period's own code (`EndedForHeldItem`), as for the item's own Action | a check pass, for an ended period: `rules.renewal.held_item_not_needed` |
| The item's own Action is about another right now | the other Action makes its own item | `rules.exec.held_item_action_moved`, in every run that reads the item, once a run |
| The item's own Action was deleted | nothing, and no second item | the Task has `rules.exec.period_task_unproven` with the item's id |

"Of now": what the run recorded for the period equals a read of now (facts, the Action's own type and base date, the right, the period's row, the release content), and the running planner made the plan.

## Finding: how the code decided before this task

1. **Which items are the period's.** `RenewalPeriodTaskGuard.FindHeldAsync` takes the verified, pending rows of the right that cover the period's rule and member and whose source Action is about the right. It does not ask which Action made them.
2. **What an item is to a plan.** `PlanExecutor.JudgeAsync` read the plan of the run the item names, under the item's own source Action (`RunRecorder.ReadPlanOfItemAsync`). Equal inputs: up to date. Otherwise, with the same Task type, the item was out of date for the plan of either Action, and was planned again in place.
3. **What is never written.** The item's intent key, source Action, right and member are identity stamps. `EngineEventWriter.PlanHeldItemAgainAsync` does not write them, whichever Action's run it is. A confirmation (`ClosureService.Confirm`) needs the item's source link, sealed, and that Action to exist and be about the right.

## Finding: what "in force" can be read from

| Case | Stored sign | Usable |
|---|---|---|
| Deleted | Dataverse empties `sprk_sourceaction` (relationship behaviour RemoveLink). The item is then not verified, because its seal covers the link. | Yes: `rules.exec.period_task_unproven` |
| No longer about this right | The Action's own right, read now (`EvaluateActionJobHandler.ActionRightOfAsync`). | Yes: `rules.exec.held_item_action_moved`, and the other Action's run makes its own item |
| Cannot be read | The read throws. | Yes: `rules.exec.period_tasks_unread`, retried; never "not in force" |
| Withdrawn | None. `UndoService` decides and writes nothing. No column says that an Action was withdrawn. | **No** |
| Superseded | None. `sprk_familystatus` has a value Superseded and is a writer-only column, but no code writes or reads it. | **No** |

An Action's status (`statuscode`) is set by people for any Event, is not sealed, and no evaluation asks it. An Action whose status a person changed is therefore in force here.

## What changed

- `PlanExecutor.JudgeAsync` compares the item's source Action with the run's. The same one: as before. Another one: `HeldItemVerdict.AnotherActions` with the code of the table above, or up to date.
- Whether the run's plan is of now comes from the pass that was just made under the lease; no read is added. `NotOfNow` is one answer for this and for `UpdateHeldItemAsync`.
- Whether the item is of now is asked with what the run named on the item recorded, for that run's own Action (`ItemNotOfNowAsync`, `RenewalRightGuard.Session.LookAtRunAsync`): the comparison a confirmation makes, without a lease of its own, without a proof and so without a write. One read of the inputs for each such item, only when the run's own plan is of now.
- When the plan is of now and the period has its Task beside the item, the Task answers and the item is shown for that. A plan that is not of now keeps its own code there too, as an update does.
- A second open item of the period that is another Action's is shown with its code.
- `RenewalPeriodTaskGuard.FindHeldAsync` gives the item of a moved Action with a mark (`HeldPeriodItem.ActionMoved`), after the seal check. It decides nothing, so the period is planned as if it were not there, and it is shown. A row that is not verified is not judged by its Action and stands in the way as before. An ordinary run reads the items of the Tasks it plans; when its period has an outcome it ends before that, for this item as for any other. A check pass reads all items of the period.
- `ExecutorCodes.OtherActionShown(mayReadBoth, itemDue, otherDue)` gives the code and the words for one reader. A reader of both Actions gets the new code and its text; when the other Action's due date is earlier, the text says so and names both dates. Any other reader gets `rules.exec.held_item_not_updated` and its text: no date, and no word about an Action.
- `ExecutorCodes.ActionMovedShown(mayReadAction)`: a reader who may read the item's Action gets the new code and both ways out (delete the item, or move the Action back). Any other reader gets those of an item that was not updated.
- One rule for both kinds of evaluation, the ordinary one and the check pass: it is the one call in `ExecuteAsync`.

**Why one new code.** `rules.exec.held_item_not_updated` stands for several causes, and "move the Action back" would be untrue for the others. So `rules.exec.held_item_action_moved` has its own words.

**Texts.** They name the step that works today: delete the item, then the next calculation makes a new one.

| Code | Where | Change |
|---|---|---|
| `rules.exec.held_item_not_updated` | every place that gives it | "To replace it, delete it; the next calculation of the renewal period makes a new one if the period still needs it." |
| `rules.exec.period_task_unproven` | the Task's outcome | Has a text now: an item that still waits is deleted; for a Task the advice is as before |
| `rules.renewal.period_task_unproven` | a confirmation; the client's words too | The same two cases |
| `rules.closure.no_source_action` | a confirmation of an item that still waits; the client's words, which a close shows too | "Delete it; if it is still needed, the next calculation makes a new one." A row that does not wait keeps the earlier text |

## Binding for later tasks

- **The task that first writes a sign that an Action is withdrawn or superseded.** No such state is stored today, so nothing here asks one. That task decides with uac-r2 what the sign means for the Action's held items, and builds and tests it: the Action's own evaluation must honour the sign as well, and another Action still never takes the item over.
- **405o.** The item's own Action is evaluated again only by the daily check. Its point on held items means the item's OWN Action. An item it can't renew is listed for a person, also the item of a milestone Action whose date differs from the stored one, and an item whose own Action was deleted. Both are criteria in its task file.

## Decisions

- "Date" is what the plans give the item: base, due and final due date. "Type" is the Task type or the Action's type code.
- The precedence of a later rule version is unchanged (`rules.exec.held_item_newer_version`).
- The dates are not put in the run, its diagnostics or a log: the caller of `OtherActionShown` gives them. No surface shows the words of a review entry yet, so the function has no caller outside its test, like the other texts beside the codes. The surface that shows them must ask the reader's access to both Actions first; not known counts as no.
- The item's own Action updates it also when another Action's run planned it last.

## Tests

`RenewalHeldItemTests`; "both" is an ordinary run and a check pass.

- `APlanOfAnotherActionInForce_NeverRewritesTheItem`: each order of the two Actions, both; an earlier due date, a later one, another final date, another type of Action, another Task type; the same delivery repeated; then the own Action plans it again and a person confirms it.
- `TwoActionsWithEqualDates_HaveOneItem`: each order, both, four evaluations in turn, different base dates of the Actions, a later rule version; then the confirmation into the one Task with its own source Action.
- `AnItemOfAnotherAction_NoLongerOfNow_IsShown`: a changed fact, another base date of its Action, another content of the release, another planner, no recorded inputs; each order, both, both switch positions; the confirmation refused; then the own Action plans it again, the other finds it up to date, and it is confirmed.
- `AnOldPlanOfAnotherAction_SaysThatItIsOld`: a changed fact, another content of the release, another planner; before and after the own Action planned the item again; delivered twice; both switch positions, both. `AnOldPlanOfAnotherAction_BesideThePeriodsTask`, `AnOldPlan_MeetsAnItemOfEachAction`.
- `WhenAnotherActionsItemCannotBeCompared_NothingIsSaidOfIt`: both switch positions, both.
- `AnItemWhoseActionMoved_IsShownInEveryRun`: first run, its repeat and two later runs, both switch positions, both; the confirmation and an attempt to accept it refused; the new item confirmed. `AnItemWhoseActionMoved_IsShownWhateverBecameOfThePeriod`, `AMovedActionsRow_ThatIsNoOpenVerifiedItem_IsNotShownAsMoved`, `WhatAReaderOfAMovedItemIsShown`.
- `AnItemWhoseOwnActionWasDeleted_IsLeft_UntilItIsDeleted`: both; two deliveries of one pass and another pass; the confirmation and its words; then the new item and its confirmation.
- `AnOwnActionThatCannotBeRead_IsRetried`: at each single read of that Action, both, and the last delivery.
- `ItsOwnAction_PlansAnItemAgain_WhoeverPlannedItLast`, `AnItemOfEachAction_TheOwnIsUpdated`, `AnItemOfAnotherActionBesideThePeriodsTask_IsShownForThat`, `WhatAReaderIsShown`.
- `AnItemOfAnotherAction_IsUpdated_AndConfirmed`, `AnItemGoesBetweenTwoActions` and `TwoActionsInTurn_UpdateOneItem` said the earlier rule and are replaced by these. Three tests that used an update by another Action as their premise now write it with the real writer (`LastPlannedAsync`); one of them has a new name, `UndoingTheRunTheItemNames_LeavesTheItem`.

## Seeds of the first build

One production change at a time in a scratch copy, restored byte for byte. Filter: `RenewalHeldItemTests` (281 tests, all pass without a seed; 279 when the seeds other than the two marked * ran, two cases were added for those).

| Seed | Fail | Caught by |
|---|---|---|
| A plan of another Action is treated as the item's own | 27 | `APlanOfAnotherActionInForce_NeverRewritesTheItem`, `TwoActionsWithEqualDates_HaveOneItem`, `AnItemOfEachAction_TheOwnIsUpdated` |
| The Action that planned the item last is taken for its own | 2 | `ItsOwnAction_PlansAnItemAgain_WhoeverPlannedItLast` |
| The dates of the two plans are not compared | 14 | `APlanOfAnotherActionInForce_NeverRewritesTheItem` (each date), `AnItemOfEachAction_TheOwnIsUpdated` |
| The type codes of the two Actions are not compared | 4 | `APlanOfAnotherActionInForce_NeverRewritesTheItem` ("another type of Action") |
| The Task types are not compared | 4 | the same ("another Task type") |
| Equal dates are shown as well | 5 | `TwoActionsWithEqualDates_HaveOneItem` |
| The item is shown with `held_item_not_updated` | 20 | `APlanOfAnotherActionInForce_NeverRewritesTheItem` |
| A second open item of another Action is shown with that older code | 2 | `AnItemOfEachAction_TheOwnIsUpdated` |
| A second open item of another Action is not shown | 2 | the same |
| The period's Task beside the item is not asked | 6 | `AnItemOfAnotherActionBesideThePeriodsTask_IsShownForThat`, `AReopenedItemBesideThePlansOwnTask_IsLeft` |
| The reader's access to both Actions is not asked | 2 | `WhatAReaderIsShown` |
| A later date is said to be earlier | 1 | `WhatAReaderIsShown` |
| * An own Action that cannot be read when the items are looked up is taken for gone | 4 | `AnOwnActionThatCannotBeRead_IsRetried` |
| * An own Action that cannot be read when the item is judged is taken for gone | 3 | the same |
| A row of the period that is not verified does not stop a second item | 8 | `AnItemWhoseOwnActionWasDeleted_IsLeft_UntilItIsDeleted`, and tests of 405n |

## Seeds of the corrections

The same way. Filter: `RenewalHeldItemTests` and the confirmation's tests (518 tests, all pass without a seed).

| Seed | Fail | Caught by |
|---|---|---|
| The run is not asked whether it is of now (judging) | 12 | `AnOldPlanOfAnotherAction_SaysThatItIsOld`, `AnOldPlan_MeetsAnItemOfEachAction` |
| The item is asked before the run | 2 | `AnOldPlan_MeetsAnItemOfEachAction` |
| The item is not asked whether it is of now | 26 | `AnItemOfAnotherAction_NoLongerOfNow_IsShown`, `WhenAnotherActionsItemCannotBeCompared_NothingIsSaidOfIt`, `AnItemOfEachAction_TheOwnIsUpdated` |
| The item's planner is not asked | 4 | `AnItemOfAnotherAction_NoLongerOfNow_IsShown` |
| An item with no recorded inputs is taken for of now | 4 | `AnItemOfAnotherAction_NoLongerOfNow_IsShown` |
| An item that cannot be compared is taken for of now | 2 | `WhenAnotherActionsItemCannotBeCompared_NothingIsSaidOfIt` |
| The item is compared with the values of the run's Action | 29 | `APlanOfAnotherActionInForce_NeverRewritesTheItem`, `AnItemOfAnotherAction_NoLongerOfNow_IsShown`, `TwoActionsWithEqualDates_HaveOneItem` |
| A fault of that comparison is a fault of the look-up | 2 | `WhenAnotherActionsItemCannotBeCompared_NothingIsSaidOfIt` |
| Equal inputs make another Action's item up to date | 16 | `AnItemOfAnotherAction_NoLongerOfNow_IsShown`, `WhenAnotherActionsItemCannotBeCompared_NothingIsSaidOfIt`, `AnOldPlanOfAnotherAction_SaysThatItIsOld`, `AnOldPlanOfAnotherAction_BesideThePeriodsTask`, `AnItemOfEachAction_TheOwnIsUpdated` |
| The period's Task answers an old plan | 2 | `AnOldPlanOfAnotherAction_BesideThePeriodsTask` |
| An item beside the own one is shown without its code | 4 | `AnOldPlan_MeetsAnItemOfEachAction`, `AnItemOfEachAction_TheOwnIsUpdated` |
| The planner of the run is not asked | 14 | `AnOldPlanOfAnotherAction_SaysThatItIsOld`, `AnotherPlannersRun_UpdatesNothing` |
| A moved Action's item is an item of the period | 6 | `AnItemWhoseActionMoved_IsShownInEveryRun`, `AnItemWhoseActionMoved_IsShownWhateverBecameOfThePeriod` |
| A moved Action's item is not shown where its Task is planned | 2 | `AnItemWhoseActionMoved_IsShownInEveryRun` |
| A check pass does not show it where nothing is planned | 2 | `AnItemWhoseActionMoved_IsShownWhateverBecameOfThePeriod` |
| It is shown twice in a check pass | 2 | `AnItemWhoseActionMoved_IsShownInEveryRun` |
| A closed one is shown | 2 | `AMovedActionsRow_ThatIsNoOpenVerifiedItem_IsNotShownAsMoved` |
| A reader of a moved item is not asked for | 1 | `WhatAReaderOfAMovedItemIsShown` |
| A Task that no longer waits gets the words of an item | 1 | `NotAnEngineRow_NoSourceAction_Absent` |
| An item that waits gets the words of a Task | 3 | `AnItemWhoseOwnActionWasDeleted_IsLeft_UntilItIsDeleted`, `NotAnEngineRow_NoSourceAction_Absent` |
