# Task 405ag: an Action that is about another right now, or about none

Rule (uac-r2 and IP, 2026-12-25). An Action's right decides which Tasks the engine makes from it. Once deadlines were made from an Action, its right, family and type stay as they are. When an Action is about another right all the same, or about none, a run makes no second Task, leaves none out in silence, and shows what a person has to do until it is settled. Nothing is moved, closed, deleted or given a new date because of it.

The daily check for such Actions is a task of its own (405aj). `Rules:IpRenewals:Enabled`, interactive commit (408b-2) and the first customer environment that evaluates rules wait for both.

## What changed

| Rule | Where | What |
|---|---|---|
| 1. A person's Action | `EngineEventRegardingLock.RefuseUpdateAsync` | A real change of right, family or type is refused when an engine row names the Action or its evaluation run is recorded: `record_update.regarding_locked.has_deadlines` (409). The stored value sent again, and the right's own family as it is now, are written. A read that gives no answer is "try again" (503). The caller's own access is answered first. |
| 1a. The way back | the same; `OwnedChildWrite.PatchEventOnVersionAsync` | The right that every engine row of the Action is verified and sealed to may be written again, with at most that right's family as it is now, on the row version the lock read. The filing route and the Assistant's update tool have it. A refusal doesn't say which condition failed or which right would be accepted. |
| 2. Engine and system events | the same | As before. |
| 3. IP's own Actions | `IpCreatingActionWriter.IsIpAction`, `IsActionOfRight` | Recognised by a version 8 id and by who created them. They take only the right they were made for, under the conditions of 1a, whatever rows exist. |
| 4. A run for the right the Task is sealed to | `RenewalPeriodTaskGuard`, `PlanExecutor` | A verified Task sealed to the run's right is the period's Task, whatever its Action names now: already applied, and one review entry in every run (`rules.exec.period_task_action_moved`). |
| 5. A run for another right | `PlanExecutor.RunIntentAsync` | A verified row that holds the intent's key for another right makes the intent `NotChosen` with `rules.exec.claim_of_another_right` and one review entry in every run. Every kind of intent, open and closed rows. Such a row doesn't keep the open side of a renewal period that stands abandoned: the do-not-pay record is made for the run's right (`ChooseSideAsync`). |
| 6. No right | `SourceActionNow` | `rules.exec.action_without_right`, said before the rows are judged. Nothing is made beside the Action's Task or held item. |
| 7. An Action that can't be read | run, close, confirmation | Retried, or "try again". Never "moved", never "without a right". |
| 8. Just before each write | `RenewalInputsReader.ReadRunActionAsync` | The run's Action is read again before each claim. Another right (`rules.evaluate.right_mismatch`) or none (`rules.evaluate.right_absent`) writes nothing, and the Action is shown once. The intent and all after it stay owed, the plan stops there and the run ends `Failed` with that code, never complete. Taken up again once the Action is back, it resumes its stored plan and makes each missing row once. |
| 9. Two things at one moment | `EngineEventRegardingLock.SignalAfterWrite` | After an accepted change the Action's engine rows are read once more. A row there gives one warning, event id 50536, ids only. The writer's answer doesn't wait for the read. |
| Family | `IpFactSource`, the evaluation, the recalculation, `RenewalRightGuard` | A run reads the facts of its right alone, and the family is the one in the facts. The family in a payload or a stored run is a record. A family a person names is compared with the right's family now. A family that can't be read is tried again; the last delivery ends with `rules.facts.family_unreadable`. Preview and timeline answer 503. |
| Event side pane | `EventDetailSidePane/src/services/eventService.ts` | A changed type goes with the filing through `PATCH /api/v1/events/{id}/filing`, before the other fields. A refusal writes nothing and shows the server's sentence. |

Close, confirmation and review entry take their words from one place (`ExecutorCodes.*Shown`). The way out they name is: move the Action back, and record a new one on the other right. None of them names a delete or a next calculation, and neither does `rules.exec.held_item_not_updated`: a run that is complete is not made again. For one of IP's own Actions the words are only "Move the Action back". `rules.renewal.period_task_unproven` now names an administrator, on the server and in the client.

## Why the new parts (CLAUDE.md section 11)

- **Codes.** Each stands for a case whose way out differs from that of the codes there were: `regarding_locked.has_deadlines`, `period_task_action_moved`, `action_without_right`, `claim_of_another_right`, `rules.facts.family_unreadable`, `rules.interactive.family_unreadable`, `rules.timeline.family_unreadable`. Without them the person would be shown a step that does not help.
- **`SourceActionNow`, `EngineEventAcceptedChange`.** One answer each to a question several callers had: what an Action is about now, and which change a writer must have looked at again.
- **Two type columns on the filing route.** The type is held to the same rule as the filing, so it goes through the same route. No new route, registration, package, column or table.

## Decisions

- A run counts as "the rules were run" when it is the Action's evaluation (pass key `evaluate`).
- Rule 8 covers notices, email drafts and field changes too: "no row for the run's right" holds for all of them. Recalculation and the confirmation of a held item have checks of their own and are unchanged.
- **An Action that is not about the run's right stops the plan** (rule 8), on the final delivery too. The answer is the same for every later write of the run, so walking on would only read the Action once more for each intent. It uses the state and codes of an intent that is still owed: the first is `Failed` and the later ones `NotReached`, all with the Action's code, which is also the run's, whatever was owed before it. The same holds for an Action that claims to be the engine's and is not verified.
- **What the job does with it.** A delivery that is not the last leaves the run open and is delivered again. When the Action is still not about the right, that delivery's start check ends the run `Failed` with the code, writes nothing else and is not repeated. When it is back, the stored plan is resumed. The last delivery ends the run `Failed` with the code. A `Failed` run may be submitted again at any time; listing such runs and doing that is task 405aj's.
- **A period that stands abandoned, with another right's open Task.** The record is made for the run's right, and that Task's key is not asked for, so this run shows nothing about it. The daily check (405aj) finds it.
- An Action that was deleted answers as before.
- No second read is made after the way back, or after the family of an Action that has rows is brought up to date: rows exist there by definition.
- A new version of a rule gives new keys, so the right an Action is about now can get its own Task beside the earlier right's. Each right has one.
- In a period with a due and a grace Task where only the due Task exists and is another right's, the due Task is shown and the grace Task is made for this right.
- Review entries for ordinary Tasks use the kind `RenewalPeriodReview`.

## Binding for later tasks

- **The notices screen (#4477)** shows the words of the review entries. It asks the reader's access to the Actions first; not known counts as no. It needs neutral words for ordinary Tasks, because the present ones speak of a renewal period.
- **Task 406.** `IEngineRunConfirmation.VerifyAsync` compares with the right's family now. A separate "try again" exists before a real implementation is registered, and is given only once the caller is known to be the intent's confirmer.
- **Any code that makes an event with a version 8 id** needs an entry in `IpActionIdGuardTests`; only IP's creating Action may have one.
- **Any new writer that asks the lock** hands the accepted change to `SignalAfterWrite` after its write; the census asks for it.
- **Deployment.** The event side pane is a web resource of its own and is deployed together with the server part: an older server answers 400 to the type columns.

## Tests

| Rule | Tests |
|---|---|
| 1, 1a, 2, 3 | The lock's own tests and the access, contract and data-mutation tests of every writer that asks it; `IpActionIdGuardTests`; the census of the lock's callers |
| 8, through the job | `DoNotRenewExecutionTests.MovedAction.cs`: back before the next delivery; not back, then taken up again; during the last delivery; after a period that is owed. For another right and none, an ordinary and a renewal plan |
| 5, a period that stands abandoned | `AnOpenSideOfAnotherRight_DoesNotKeepTheOpenSide`, `AnOpenSideWithATaskOfTheRunsRight_Stays` |
| 4, 6, 7, 10 | `MovedActionTests`, `ClosureRightTests`, `RenewalHeldItemTests` |
| 5, 8 | `MovedActionTests` (`AClaimOfAnotherRight…`, `AnActionMoved…`, `AnActionEmptied…`, `AnActionUnreadable…`, `ARecalculationAndAConfirmation…`), the notice seam test |
| 9 | The signal's cases in each writer's tests; the census of the signal |
| Family | `ARunWhoseRightChangedFamily`, `FactsOfAnotherRight`, `AFamilyAPersonNames`, `AnUnreadableFamily_IsTryAgain`, `AnUnreadableFamily_IsRetried`, `SecureStateAndRecipients_…` |
| Side pane, closing client | `childRecordWrites.test.ts` and the pane's save tests; the DocketClosing tests |

Changed expectations, because the rule changed: `ALookalike_DoesNotSuppressTheTask`, `ATaskOfAnotherType_IsToldApart`, three tests of `RenewalHeldItemTests`, `AClaimAboutAnotherRight_IsNotAskedAgain`, `ADeliveryOfAnotherRun_TouchesNothing` and `AnOwnActionThatCannotBeRead_IsRetried`.

## Seeds

One production change at a time, restored afterwards. The number is the number of tests that failed. The seeds of the family part ran in batches, so tests were matched to them by subject.

| Part | Seeds |
|---|---|
| Lock (1,666 tests) | the same value counts as a change 41; a closed row doesn't count 11; an unverified row doesn't count 5; the run doesn't count 11; another pass's run is read 6; an unreadable read allows 13; the person isn't asked first 18, a failed read of that passes 7, that answer is dropped 1; one writer asks no person 2 each (output mapping, Update Record, push); own family refused 6; any family accepted 12; a value left out of the re-file 7; not in the lock's words 1; not 409 5; a communication takes a type 2 |
| Way back | a row of another right 17; an unverified row 1; the first page only 2; with a type 6; any family 4; the right is gone 2; a writer without the version 5; the rows aren't asked 26; written on no version 5; 412 isn't "try again" 2 |
| IP's own Actions | any id version 1; any creator 2; on behalf of a person 3; any right 4; the rows decide 16 |
| Runs of the Task's own right, texts (1,347 tests) | 27 seeds, each caught: moved row taken for a look-alike 14; no right taken for moved 28; a read fault swallowed by a run 8, by a close 3; IP's Action not told 5; "can't be told" taken for a person's 2; delete advised for a closed row 2; a second item beside one without a right 7; the reader's access not asked 3 and 2; shown more than once a run 6; not shown in a check pass 22; an unverified row counted as applied 28; not verified taken for no right 62; and 13 more |
| Another right's claim, the read before a write | the holder's right isn't compared 20; shown as applied 13; not shown 20; renewals only 7; closed rows ignored 6; no read before an ordinary write 14; one read a run 13; no check in the renewal pass 16, only with the switch on 7; another right passes 10; no right called moved 10; unreadable taken for fine 8 and 6; not verified passes 3; planned again without the code 2; the Action isn't shown 18; three seeds of the texts 1, 4, 2; also for recalculation and confirmation 4; a second read 5 |
| Fix round 1: a run whose Action is not about its right (902 tests) | the code isn't taken in the renewal pass 26, before an ordinary write 20, for a held item that is planned again 2; the plan walks on 22; not owed, so the run is complete 48; `NotChosen` instead of `Failed` 48; the later intents carry no code 22; an earlier owed code wins 1; the Action isn't shown 46; the held item isn't named 2 |
| Fix round 1: the open side of a period, texts (902 tests) | a Task of any right keeps the open side 2; only one of another right does 15; a delete named for an item that was not updated 3, a moved item 3, a moved Task 7, a claim of another right 5 |
| Signal | the call removed 40; before the write 44; after a failed write 1; without a row 31; no second read 40; rows were there before 2; on the way back 2; an ordinary change not handed over 46; family after a run 1; type alone 6; a failed read not logged, with the event id, or with the fault's text 9 each; the fault reaches the writer 20; another event id 16; IP's own Action too 1; the writer waits 4 |
| Side pane and client | type keys stay with the other fields 15; case-sensitive key 4; no route error counts as an answer 4; status 0 counts as one 1; no code shows the server's sentence 2; every code does 4 |

Four seeds were not caught at first ("also for recalculation and confirmation", "a second read", "IP's own Action too", "the writer waits"). A test was added or made stricter for each, and the seed then failed.

## Checks

- Complete run on the head that landed, on the IP branch at 333f91f8f4: 0 failed. ArchTests 4,612; `Sprk.Bff.Api.Tests` 82,527 (49 skipped); `Spaarke.Rules.Tests` 3,180, `Rules.Cli` 215, `Rules.Migration` 275, `Core` 64, `Scheduling` 90; `Spe.Integration.Tests` 450 (19 skipped) and `Sprk.Bff.Api.IntegrationTests` 424, both without the live tests and `DataverseRecordShareRoundTripTests`.
- Fix round 1: the rules and IP suites of `Sprk.Bff.Api.Tests` 11,919 and the 21 ArchTests classes about the changed code 229, 0 failed. No client file changed.
- Client: event side pane 63, DocketClosing 250, 0 failed. `tsc` is clean. The event side pane has no ESLint setup.
- Publish size: 46,188,788 bytes (zip, linux-x64), 16,114 more than the IP branch at 333f91f8f4. 185 files, as before.
- `dotnet list package --vulnerable --include-transitive`: none. No package was added.
- Nothing ran against a live environment.

rework: fix-round-1 task 405ag
