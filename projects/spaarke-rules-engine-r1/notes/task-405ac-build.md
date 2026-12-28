# Task 405ac: the notice about an overdue Task that is not verified, as built

Brief: `tasks/405ac-overdue-unverified-task-notice.poml`. Base: `35ed3f5edb`. It builds on "An overdue Task that is not verified" in `task-405h-engine-seal-build.md`. Nothing here ran against any environment.

## What it does

1. **Which Tasks.** The ones that already get the review item `OverdueTaskUnproven`. What chooses them (`MissDecision.Decide`) and the sweep's query are unchanged.
2. **Who.** The Task's slot assignees, resolved as the ordinary notice does: each contact to its one enabled person, then `RulesNoticeDelivery` with its gates (already delivered, external, access to the Task asked at sending, outbox row, ping). No role is looked up when there is none.
3. **What.** Outcome kind `task-unverified`. The words are `RulesNoticeEnvelope.TaskUnverifiedText`, word for word as ruled. An envelope holds ids and codes only (ADR-047), so it holds the kind, the outcome kind, the Task's table and id, and an empty rule key. No date, right, rule or reason. The words are a constant beside the kind, for the surface that shows it.
4. **Once.** The outbox row's id comes from the Task and the person (`MissNotifier.UnverifiedKeyOf`), with no due date. The ordinary notice has its own key and is unchanged.
5. **Read again.** Before each send, after the assignee is resolved, the Task is read again and decided on again: still open, overdue and not verified, and still naming this assignee. If not, nothing is sent and nothing is settled. The gates of point 2 run after that read.
6. **Faults.** A failed read of the assignee, the Task, external or not, or the access, and a failed outbox write, are counted as `miss.task_unproven.notice_retry`; the row counts for the next run. There is no final delivery: it is tried until there is an answer. One assignee's fault holds back neither the others nor another Task, and the notice and the item do not hold each other back.
7. **Nothing else.** The Task is not written, no Action is recorded and no evaluation is started. The sweep's switches stop it before any read.

## The review item

- One per Task, as before, with the same run id. Its code is `miss.task_unproven`, or `miss.task_unproven.nobody_told` while it is settled that none of the people now assigned can be told: no assignee, no single enabled person, external, or no access to the Task. The run's error code stays `miss.task_unproven`.
- It is written again only when that answer changes: once when a person who can be told is assigned later, and once if the Task is then given only to somebody who cannot be told. An answer that is not known (a fault, a changed Task) changes nothing and is never "nobody".
- The words stand beside the codes (`MissDecision.TaskUnprovenDetail`, `TaskUnprovenNobodyToldDetail`), as `SourceLinkEmptyDetail` does. Both say that the item stays when the Task is verified later.

## What a later sweep costs, per such Task

| Case | Cost |
|---|---|
| Everybody told, or known not to be reachable | the read of the item (as in 405h) and one cache read per assignee, at most three. No send, no access check, no write |
| Nobody assigned | the read of the item |
| Once a day per person told | the contact's look-up, one read of the Task, one look-up of the outbox row, which is found |
| Once an hour per assignee who cannot be told | the contact's look-up, and for a person also one read of the Task and the gates. Each time counts one skipped recipient in the telemetry. So a person who is given access is told within about an hour |

What is remembered is an answer per Task and contact in the distributed cache the sweep already uses. If the cache is lost, the outbox row still keeps a person from being told twice.

## Component justification

| New part | Existing | Extension | Cost of doing nothing |
|---|---|---|---|
| `MissNotifier.TellUnverifiedAsync`, its key and its answer | `MissNotifier.NotifyAsync` | Same class, same resolution, same delivery; the ordinary method has a due date, a fallback person and a final delivery, which this notice may not have | The people assigned are not told |
| Outcome kind `task-unverified` and its text | `task-missed` | It extends the envelope's closed list; the shape of the envelope is unchanged | The notice would say that the date passed, which is not verified |
| Code `miss.task_unproven.nobody_told` and the words of both codes | `miss.task_unproven` | One more code of the same item | An item cannot say that nobody was told |
| A cached answer per Task and assignee | The sweep's cursor and first attempt in the same cache | Same cache, one more key prefix | Every sweep looks up every person, the Task and the outbox again |

No table, column, switch, endpoint, package or service registration was added. No guard's list changed.

## Each criterion and its tests

In `MissUnverifiedNoticeTests`, unless another class is named.

| Criterion | Tests |
|---|---|
| One notice per assignee; none after a second or parallel sweep or a changed due date; one for a person assigned later | `EachAssignee_IsTold_AndTheNoticeHoldsTheTasksIdOnly`, `ALaterSweep_AsksNobodyAgain`, `ToldOnce_WhateverChanges` (4), `ParallelSweeps_TellOnce`, `APersonAssignedLater_IsTold`, `AFaultingCache_TellsOnce` |
| No access, no notice; nobody reached is on the item; a failed read is retried and is not nobody | `NobodyWhoCanBeTold_TheItemSaysSo` (5), `OneOfTwoTold_IsNotNobody`, `TheItem_FollowsTheAnswer`, `AnAssigneeGivenAccessLater_IsTold`, `AFault_IsRetried_AndNeverNobody` (5), `AFaultBesideAnAnswer_SettlesNothing`, `OneFault_HoldsNoOtherBack`, `AFailedItem_HoldsNoNoticeBack` |
| The exact text; the Task's id and no date, right or rule | `TheWords`, `EachAssignee_IsTold_AndTheNoticeHoldsTheTasksIdOnly` |
| Closed in between: none; verified later: the ordinary notice and record | `ATaskThatChanged_GivesNoNotice` (5), `ATaskVerifiedLater_HasTheOrdinaryPathInFull` |
| Switch off: nothing read or sent | `ASwitchOff_StopsIt` (3) |
| A person's Task and any other row: nobody is told | `MissUnprovenTaskTests.AnyOtherRow_IsNotShown` (10) |

## Seeds: each condition seen to fail

Each seed changes the production code as described, runs the 343 tests of the miss sweep, and is restored byte for byte. All pass without a seed. A test with no class name is in `MissUnverifiedNoticeTests`.

| Seed | Failing tests |
|---|---|
| The key has the due date in it | 12: `AFault_IsRetried_AndNeverNobody` (5), `ATaskVerifiedLater_HasTheOrdinaryPathInFull`, `MissFallbackTests.ATaskWhoseSourceActionWasDeleted_IsShownToAPerson`, `ToldOnce_WhateverChanges`, `EachAssignee_IsTold_AndTheNoticeHoldsTheTasksIdOnly`, `OneOfTwoTold_IsNotNobody`, `OneFault_HoldsNoOtherBack`, `APersonAssignedLater_IsTold` |
| The key is the ordinary notice's | 13: `AFault_IsRetried_AndNeverNobody` (5), `MissUnprovenTaskTests.AnOverdueTaskThatIsNotVerified_IsShownOnce`, `MissFallbackTests.ATaskWhoseSourceActionWasDeleted_IsShownToAPerson`, `ATaskVerifiedLater_HasTheOrdinaryPathInFull`, `ToldOnce_WhateverChanges`, `EachAssignee_IsTold_AndTheNoticeHoldsTheTasksIdOnly`, `OneOfTwoTold_IsNotNobody`, `OneFault_HoldsNoOtherBack`, `APersonAssignedLater_IsTold` |
| The payload names the row's rule | 1: `EachAssignee_IsTold_AndTheNoticeHoldsTheTasksIdOnly` |
| The notice has the kind of a miss notice | 1: `EachAssignee_IsTold_AndTheNoticeHoldsTheTasksIdOnly` |
| Another text | 1: `TheWords` |
| The Task is not read again | 6: `AFault_IsRetried_AndNeverNobody`, `ATaskThatChanged_GivesNoNotice` (5) |
| The Task read again is not decided on again | 4: `ATaskThatChanged_GivesNoNotice` (4) |
| An assignee since removed is told | 1: `ATaskThatChanged_GivesNoNotice` |
| A changed Task counts as one who cannot be told | 5: `ATaskThatChanged_GivesNoNotice` (5) |
| A failed read of the assignee is an answer | 1: `AFault_IsRetried_AndNeverNobody` |
| A failed access check or outbox write is an answer | 5: `AFault_IsRetried_AndNeverNobody` (3), `AFaultBesideAnAnswer_SettlesNothing`, `OneFault_HoldsNoOtherBack` |
| A failed read of external or not is an answer | 1: `AFault_IsRetried_AndNeverNobody` |
| A refusal counts as told | 3: `NobodyWhoCanBeTold_TheItemSaysSo` (2), `AnAssigneeGivenAccessLater_IsTold` |
| The access is not asked for | 4: `AFault_IsRetried_AndNeverNobody`, `NobodyWhoCanBeTold_TheItemSaysSo`, `AFaultBesideAnAnswer_SettlesNothing`, `OneOfTwoTold_IsNotNobody` |
| A fault settles the answer | 6: `AFault_IsRetried_AndNeverNobody` (5), `AFaultBesideAnAnswer_SettlesNothing` |
| A fault is not retried | 7: `AFault_IsRetried_AndNeverNobody` (5), `AFaultBesideAnAnswer_SettlesNothing`, `OneFault_HoldsNoOtherBack` |
| A fault leaves the loop | 1: `OneFault_HoldsNoOtherBack` |
| A fault leaves the method | 7: `AFault_IsRetried_AndNeverNobody` (5), `AFaultBesideAnAnswer_SettlesNothing`, `OneFault_HoldsNoOtherBack` |
| The answer is not remembered | 6: `NobodyWhoCanBeTold_TheItemSaysSo` (3), `AFailedItem_HoldsNoNoticeBack`, `ALaterSweep_AsksNobodyAgain`, `AnAssigneeGivenAccessLater_IsTold` |
| "Cannot be told" is remembered as long as "told" | 1: `AnAssigneeGivenAccessLater_IsTold` |
| The cache alone keeps a person from being told twice | 17: `AFault_IsRetried_AndNeverNobody` (5), `ATaskVerifiedLater_HasTheOrdinaryPathInFull`, `MissFallbackTests.ATaskWhoseSourceActionWasDeleted_IsShownToAPerson`, `ToldOnce_WhateverChanges` (4), `EachAssignee_IsTold_AndTheNoticeHoldsTheTasksIdOnly`, `AFaultingCache_TellsOnce`, `OneOfTwoTold_IsNotNobody`, `OneFault_HoldsNoOtherBack`, `APersonAssignedLater_IsTold`, `ParallelSweeps_TellOnce` |
| A cache fault stops the notice | 1: `AFaultingCache_TellsOnce` |
| The remembered answer is per Task, not per assignee | 5: `AFaultBesideAnAnswer_SettlesNothing`, `EachAssignee_IsTold_AndTheNoticeHoldsTheTasksIdOnly`, `OneOfTwoTold_IsNotNobody`, `APersonAssignedLater_IsTold`, `TheItem_FollowsTheAnswer` |
| The item never says that nobody was told | 8: `NobodyWhoCanBeTold_TheItemSaysSo` (5), `AFaultBesideAnAnswer_SettlesNothing`, `AFailedItem_HoldsNoNoticeBack`, `TheItem_FollowsTheAnswer` |
| An unknown answer is nobody | 11: `AFault_IsRetried_AndNeverNobody` (5), `ATaskThatChanged_GivesNoNotice` (5), `AFaultBesideAnAnswer_SettlesNothing` |
| An item that is there is never changed | 3: `AFaultBesideAnAnswer_SettlesNothing`, `AnAssigneeGivenAccessLater_IsTold`, `TheItem_FollowsTheAnswer` |
| An unknown answer changes the item | 1: `AFaultBesideAnAnswer_SettlesNothing` |
| Every sweep writes the item | 19: `MissUnprovenTaskTests.ALaterSweep_FindsTheItem` (4), `AFault_IsRetried_AndNeverNobody` (5), `NobodyWhoCanBeTold_TheItemSaysSo` (5), `AFaultBesideAnAnswer_SettlesNothing`, `AFaultingCache_TellsOnce`, `ALaterSweep_AsksNobodyAgain`, `APersonAssignedLater_IsTold`, `TheItem_FollowsTheAnswer` |
| One refusal is enough for nobody | 1: `OneOfTwoTold_IsNotNobody` |
| The item says nothing of its staying | 1: `TheWords` |
| The Task is marked after the notice | 16: `NobodyWhoCanBeTold_TheItemSaysSo` (5), `MissUnprovenTaskTests.AnOverdueTaskThatIsNotVerified_IsShownOnce`, `ATaskThatChanged_GivesNoNotice` (5), `MissUnprovenTaskTests.ParallelSweeps_LeaveOneItem`, `EachAssignee_IsTold_AndTheNoticeHoldsTheTasksIdOnly`, `AFailedItem_HoldsNoNoticeBack`, `ALaterSweep_AsksNobodyAgain`, `ParallelSweeps_TellOnce` |
| The notice goes out with the tenant's switch off | 10: `MissSweepServiceTests.EitherSwitchOff_StopsTheRun` (6), `MissNoticeTests.ASwitchOff_StopsTheNotice` (2), `ASwitchOff_StopsIt` (2) |
| The notice goes out with the deployment flag off | 4: `MissNoticeTests.ASwitchOff_StopsTheNotice`, `MissSweepJobTests.TheRunResult_CarriesRetriesAndTheSwitch`, `MissSweepServiceTests.EitherSwitchOff_StopsTheRun`, `ASwitchOff_StopsIt` |
| An item fault holds the notice back (the item first) | 27: `AFault_IsRetried_AndNeverNobody` (5), `MissUnprovenTaskTests.ALaterSweep_FindsTheItem` (4), `NobodyWhoCanBeTold_TheItemSaysSo` (5), `MissUnprovenTaskTests.AFailedCreate_IsRetriedByTheNextSweep`, `MissUnprovenTaskTests.AnOverdueTaskThatIsNotVerified_IsShownOnce`, `ATaskThatChanged_GivesNoNotice` (5), `MissFallbackTests.ATaskWhoseSourceActionWasDeleted_IsShownToAPerson`, `EachAssignee_IsTold_AndTheNoticeHoldsTheTasksIdOnly`, `AFailedItem_HoldsNoNoticeBack`, `ALaterSweep_AsksNobodyAgain`, `OneOfTwoTold_IsNotNobody`, `OneFault_HoldsNoOtherBack` |

## Runs, as printed

| Run | Result |
|---|---|
| BFF build | 0 Warning(s), 0 Error(s) |
| `Sprk.Bff.Api.Tests`, `~Rules.Sweeps.Miss` | Failed: 0, Passed: 343, Skipped: 0, Total: 343 |
| `Sprk.Bff.Api.Tests`, `~Services.Rules` | Failed: 0, Passed: 4057, Skipped: 0, Total: 4057 |
| `Sprk.Bff.Api.Tests`, `~Notif` | Failed: 4, Passed: 895, Skipped: 1, Total: 900 |
| `Spaarke.ArchTests`, 17 classes about the engine row, its right, the writer, the outbox, the cache and registrations | Failed: 3, Passed: 303, Skipped: 0, Total: 306 |

Each of the seven failures reads files that are not in this sparse checkout:

- `Issue1452_NotificationPlaybookFetchXmlShapeTests` (4: `TheConditionNode_EvaluatesALayer1RenderedNumericLeft`, `TheOldCommaForm_FailsTheSameChecks`, `Discovery_FindsAllSevenNotificationPlaybooks_AndTheInsightsPlaybook`, `CreateNotification_RendersEachItemsTitleRegardingAndMatterName_AfterLayer1`): `projects/spaarke-daily-update-service/notes/playbooks`.
- `RecordOwnerAssignmentCensusTests.ClientRegistryCreateGuardExists`: `noClientRegistryCreate.test.ts`.
- `FeatureRolePrivilegeGuardTests` (2, "046" and "046b"): client sources and notes of other projects that are named as evidence.

Whole `Spaarke.ArchTests`, the client suites and the publish size were not run here. No package was added.

rework: none task 405ac
