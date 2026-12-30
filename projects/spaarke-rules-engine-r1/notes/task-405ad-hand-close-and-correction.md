# Task 405ad: a renewal closed by hand, and its correction

Status: first part built (slices 1, 2a, 2b, 2c and 3). Nothing of it can be reached yet: the gateway says that it does not take these raises, and no released rule or catalog uses the new members. Slice 5 is built too (below); slices 4, 6 and 7 follow together with IP's routes.

## What the first part does

| Slice | What |
|---|---|
| 1 | The plan of a right starts after the highest of the last recorded period, the parent's paid one where the rule counts it, and the last period that is not payable. The fact is optional; left out, there is none. The inputs fingerprint has one line for it, only when there is one. Planner number 4 |
| 2a | `match.trigger` of a next-fee rule may be a list of two or more Action types. Every reader of a trigger reads the list. An answer of the rules store keeps `trigger` and adds `triggers` |
| 2b | A renewal Task type may name a `notPayableAction`. It is a completion Action. An Action on the outcome Not applicable stays refused, and the message names the new member |
| 2c | Six next-fee rules at version 2 answer the Not payable Action too, with golden cases. Not released |
| 3 | The intake takes a period that a person closed: Not payable, or Paid by another channel |

## The intake of a period that a person closed

- The outcome comes from the renewal's own row, never from the raise.
- Not payable closes the period's open engine Tasks as Not applicable and records the Task type's Not payable Action. Paid by another channel closes them as Completed and records the paid Action. Both Actions are dated by the row's due date.
- The key is IP's own raise key with the Decision Record, so the same request again records nothing twice.
- A period without any engine row, and without a rule key on its renewal, is answered `period_never_raised`. Any doubt is `no_period_claim`.
- A missing due date is answered (`due_date_missing`) before `period_never_raised`.
- A Task whose own Action is about another right, or about none, stays open and is counted.
- A Task already closed as Completed keeps the answer "already paid" when the period is paid by another channel.

## For a release

- A release with a list of triggers or a `notPayableAction` is published in an environment only when every instance there runs a build with slices 2a and 2b, and the rules browser that reads `triggers` is live. After that a rollback goes only to such a build.
- `analyze` is a required step of every release: the checks of these members (SA107, SA132) run there.
- The codes US.PAT.MAINT.FEE.NOT_PAYABLE, US.TM.RENEWAL.NOT_PAYABLE and US.TM.S71.TENTH_YEAR.NOT_PAYABLE are proposals; the rules administrator confirms them and the six rules at the release.
- Planner number 4 stands for all slices of this task until a build with it is deployed; a later change of the plan takes 5.

## Until IP's contract 1.10.0

The facts do not say which period was last not payable. A right with such a renewal therefore does not agree with its facts, and its calculation is tried again and then shown to a person. No code writes that outcome before the contract is in the same build.

## Checks of the first part

- Complete run on the head that landed: 0 failed. ArchTests 4,614; `Sprk.Bff.Api.Tests` 82,681 (49 skipped); `Spaarke.Rules.Tests` 3,333, `Rules.Cli` 233, `Rules.Migration` 276, `Core` 64, `Scheduling` 90; `Spe.Integration.Tests` 450 (19 skipped) and `Sprk.Bff.Api.IntegrationTests` 424, both without the live tests and `DataverseRecordShareRoundTripTests`.
- Rules browser: 50 tests, type check and lint, clean.
- Publish size: 46,200,212 bytes (zip, linux-x64), 11,453 more than before this part. No package was added.
- Nothing ran against a live environment.

## Slice 5: the correction Task and both correction raises

IP says that a period was closed by mistake, and later which outcome is the true one. Nothing calls the new intake yet: slice 6 wires IP's gateway, slice 7 the daily check. The three capabilities stay false.

| Part | Where |
|---|---|
| Whether a period is stated as closed by mistake: the one place that asks IP's reader | `Execution/Outcomes/Ip/RenewalMistakeStatements.cs` |
| Both raises, and the Task made again | `Execution/Outcomes/Ip/IpRenewalCorrectionIntake.cs` (`RaiseAsync`, `MakeAgainAsync`) |
| The kind of notice, its texts and its close rule | `RightNoticeKinds.ClosedByMistake` |
| The close route | `ClosureService.Renewal.cs`, `ClosureService.Notice.cs` |

### Decisions

- **One Task for each statement.** The subject of the notice is the statement's Decision Record. The due date and the last payable date come from IP's row, also when they have passed; a passed date is one more line in the description. The people are those of the period's Tasks. When there are none, the engine's normal order for the right applies. When nobody can read the right, the Task is unassigned and the answer says so.
- **No Task** when the statement is not in force, when a reinstatement leaves the period behind, or when the right is Closed. A record that is not trusted is shown for review, and no Task is made or ended because of it; a trusted true outcome is the exception (next point). The conditions are asked again just before the create. The statement is asked about once more after it: when its true outcome has arrived in between, the Task ends at once.
- **The true outcome** ends the Task of the statement it names, of whatever attempt, and no other. A trusted true outcome counts also when the statement it answers is not trusted: the outcome comes from the answer, the right and the period from the renewal row, and nothing from the statement. Every other record that is not trusted stays for a person. With the switch on, the period's completion Action is recorded after that, under all checks of the completion intake. A Task that could not be ended stops the raise, and the next raise goes on.
- **A period that is stated as closed by mistake is not taken as paid or settled** (rule 14a). The close route refuses its Tasks for every outcome, on a repeat too, and asks once more after the Task was written. The handler of a paid period and the intake of a person's close record nothing. A read that fails is never "not stated". An open period is not asked about.
- **With the switch off** the close route asks the same question. It reads IP's row once for each close of a due or grace Task.
- **The correction Task** is closed by a person only after its statement has ended, as Completed or Not applicable. Abandoned is set by the engine alone.
- **A lapse** ends the right's open correction Tasks as Not applicable, with its renewal Tasks.
- **The next fee.** The Action of a closed period and the one of its true outcome can both answer the same rule. The next period keeps one row and one Task.
- **A Task whose own Action is not verified** closes with its period and is logged as `rules.ip_completion.source_not_verified` (uac-r2).

### The recalculation (slices 5b and 5c)

- **IP is asked about at most 20 rights at a time**, so that the rows of all their periods fit in one answer. A group that cannot be read is unknown for its own rights; the job then stores nothing and tries again.
- **The Action that answers now** gives the dates of the next period's Tasks that the corrected Action made. Tasks are compared by rule and member: one that the plan has and no Action has made is listed as one to come.
- **A record that is not trusted and does not say its period** stops every renewal period of its right, whichever Action of the right is recalculated, at the calculation and at the write.
- **An engine Action that is not verified at the write** has nothing written or claimed for its Tasks, whether or not a Task is of a renewal period: an apply and a rollback refuse by the Action's own code (`rules.exec.seal_refused`, `rules.evaluate.engine_action_untrusted`, `rules.evaluate.engine_right_missing`). The right the calculation recorded only says whether the Action waits. The calculation counts such an Action once, by that code.
- **"Cannot tell"** has a code of its own. It does not say that a next calculation replaces the date.
- **Accepting a held renewal date** asks what an apply asks: about the Task, its source Action and the Action that answers. A held change that is not of a renewal period is accepted as before, without these questions.
- **An engine Action** is recalculated by its own right. One whose right cannot be told is counted apart, by reason, for a person to look at. Secure, Restricted or undetermined rights wait.
- **An Action whose source Action was deleted**, and whose own right is proven and ordinary, has a name of its own in the change set. It is not calculated, and its Tasks keep their dates: an apply and a rollback write nothing for it, and the acceptance of a held renewal date refuses.
- **The timeline** shows a verified engine row under its own right only.

### The answers to IP (slice 5d)

| Answer | Code | Meaning for IP |
|---|---|---|
| Taken, already taken | none, `not_in_force`, `period_skipped`, `right_closed`, `period_never_raised` | Nothing is left to do |
| Taken, already taken | `rules.ip_completion.switched_off` | The Task has ended; the period's Action is recorded by the same raise once the renewals switch is on |
| Already taken | `rules.ip_correction.task_closed` | The statement is in force and its Task is closed; no other is made |
| Refused | `rules.ip_correction.statement_not_trusted` | A record is not trusted, or a settled statement has no trusted true outcome of its own, whatever IP's reason. The raise comes again |

- A new code on a taken answer is agreed with IP first.
- A true outcome of the same Action type as the close finds the period's Action recorded. It submits that Action's evaluation under the same run id, so it runs once. A submit that fails is `unavailable`, and the raise comes again.
- The places of the close route that ask whether a period is stated as closed by mistake are counted one by one (`IpRenewalCorrectionIntakeCallerGuardTests`).

### Places that need the lapse mark

No production code has a mark yet, and slice 5 adds none. `CompletionActionKey.For` and `CycleMemberKeys` take one. When it comes, these places must know it:

- `RenewalCheckPeriod.CoversMember`, `RenewalPeriodTaskGuard.FindHeldAsync` and `MayConcern`
- `PlanExecutor.HeldItem`, `HeldRenewalItem`, `RecalculationService` and `TimelineMerger` (exact member keys)
- `SourceDeletedAction.IsPeriodKey`, `CompletionRegarding.ResolveAsync`, `EngineRenewalCloseInProgress.MayBeOf`
- `CompletionActionEnqueuer.RecordAsync` and `RecordPeriodAsync`; `IpRenewalCompletionIntake` (its run id, `ClaimOf`, the recorded key)
- `IpRenewalCorrectionIntake`: `OriginOfAsync` (the period's rows and claim) and the completion that a true outcome records

### For a release and for the switch

- The notice type `SYS.RIGHT_NOTICE` must be in the release in force. Until then every statement is answered Unavailable (`rules.notice.type_not_in_release`) and raised again.
- The browser's list of messages for close refusals has no text for `rules.closure.renewal_mistake_stated` and `rules.closure.closed_by_mistake`, so it shows its general sentence. The server's text is in the answer. The two texts are owed before the switch is on.

### Seeds of slice 5

One production change at a time, restored byte for byte. Filter: the classes of the close route, both intakes, the handler and the notice (790 tests, all pass without a seed).

| Seed | Fail |
|---|---|
| The look whether a Task is alone runs on the request token | 2 |
| No look whether the Task is alone | 3 |
| A cancelled caller still creates | 1 |
| The look-up reports a fault as none | 3 |
| A fault of the reader is "not stated" | 8 |
| A statement that names no renewal is passed over | 2 |
| The first close does not ask | 11 |
| The first close does not ask with the switch off | 17 |
| The repeat as Completed does not ask | 1 |
| The other repeats do not ask | 3 |
| The abandoned refusal comes first | 2 |
| Not asked again after the write | 4 |
| A statement not read after the write is none | 2 |
| With the switch off an unreadable row is no answer | 1 |
| The correction Task does not wait for its statement | 8 |
| Whether its statement ended is not known: closed | 2 |
| The handler does not ask | 2 |
| An unreadable answer is none in the handler | 2 |
| The completion intake does not ask | 4 |
| A lapse ends no correction Task | 2 |
| The source that is not verified is not logged | 1 |
| A statement that is not trusted makes a Task | 2 |
| A period a reinstatement leaves behind gets a Task | 2 |
| A Closed right gets a Task | 2 |
| Not asked again before the create | 1 |
| A statement of another renewal is taken | 1 |
| The Action is not confirmed to be about the right | 1 |
| A true outcome ends the Task of every statement | 2 |
| With the switch off the Action is recorded too | 6 |
| A statement still in force does not stop the end | 1 |
| An answer that is not trusted is taken | 4 |
| The Action is recorded though the Task changed | 1 |
| Abandoned ends the Task as Completed | 1 |

### Checks of slice 5

- `Sprk.Bff.Api.Tests`, complete: 83,575 passed, 49 skipped, 4 failed. The four still expected that a completion reads no row while the switch is off; they now expect the one read, and their four classes pass (1,365).
- `Spaarke.Rules.Tests`: 3,448 passed.
- ArchTests, complete: 4,711 passed, 2 failed. One pin had the old signature of the notice's create; one compares the sources with the disk, and files were edited during the run. The pin is corrected, and both classes pass (25).
- Publish size (Release, zipped): 46,343,363 bytes, 25,164 more than the base of the slice. No package was added; no vulnerable package is reported.
- `Spe.Integration.Tests` and `Sprk.Bff.Api.IntegrationTests` were not run. Nothing ran against a live environment.

rework: none task 405ad
