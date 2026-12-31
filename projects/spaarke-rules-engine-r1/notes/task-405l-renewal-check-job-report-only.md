# Task 405l: the daily renewal check (report only)

> L1 is the table, its store and the identity question. L2a is the reader and its two seams (see "What L2a built"). L2b is the service that compares and records a page of rights (see "What L2b built"). L3a is the job that runs them once a day (see "What L3a built"); it is registered and ships off. L3b adds the lists about ended periods, failed runs and office zones, and the dry-run list (see "What L3b built").

## What L1 built

| Part | Where |
|---|---|
| Table `sprk_renewalcheck` | `scripts/rules/Deploy-RenewalCheckTable.ps1`, `tests/scripts/Deploy-RenewalCheckTable.Tests.ps1`, `docs/data-model/sprk_renewalcheck.md` |
| Columns, their kinds, the ids of the rows | `Services/Rules/Sweeps/RenewalCheck/RenewalCheckColumns.cs` |
| Row types and what a read gives | `RenewalCheckRows.cs` |
| Read, write, trust and replacement; the state of the pass | `RenewalCheckStore.cs` |
| Has this application's identity changed? | `RenewalCheckIdentity.cs` |
| Settings `Rules:RenewalCheck` | `RenewalCheckOptions.cs` |
| Writer-only registration | `RecordTableRules.cs`, and the lists that name every writer-only table |

## Choices

1. **Several findings of one right and slot: one row for each finding**, beside the slot's own row. The comparison gives several results for a slot in one pass, and each has its own first-seen date and its own count of passes; in one row they would need a list in a text column, which this table does not have. A finding's id is computed from the right, slot, design item, finding code, period, through period, stored and expected through period, and member, so a result that differs in one of them is a new finding with a new first-seen date. For the seven codes that `RenewalComparison` says once for each Task or row, the row's id is part of it too. The reason and the dates are not.
2. **The slot row keeps the state.** A result that asks for nothing, a start or another look is the state of the slot; every other result is a finding. When there are only findings, the state is the code of the first.
3. **A finding that is gone keeps its row**, with no first-seen date. Seen again, it is a new finding. No row is ever deleted except to be replaced.
4. **Two passes, then no more counting.** The second pass counts when it started at least an hour after the first. After that the count stays 2, so a pass that finds the same writes nothing.
5. **Accepted due dates are rows** (right, slot, design item, Task; stored and expected date), because the comparison remembers a list of them. They need the column `sprk_storeddate`.
6. **Ids are text, not lookups.** A lookup also returns the name of its target, adds a relationship to every table it names, and changes the row when the target is deleted.
7. **Column kinds are closed** (id, code, choice, whole number, date, instant) and `RenewalCheckColumns.ValueOf` is the one way a value reaches the table. The state and finding codes copied from a replaced row are copied only when they are codes of the check; anything else is `not_a_code`.
8. **One transaction for a right**: creates, conditional updates and replacements together, all or nothing. L1 had one for each slot; L2b changed it, because a finding with no slot belongs to every slot of its right.
9. **Where a row that is not ours is replaced.** Only at a computed id. A row that is not at the id its own columns give is reported, not used and left as it is.
10. **Three walks on the run-state row**, each with a position and a time it was complete: rights by right id, open engine Tasks by row id, Actions by row id. The last one is for task 405aj; nothing walks it yet.
11. **Offices with rights no rule covers are rows** (kind Office count), one for each office code, written in the transaction of the run-state row.
12. **The store takes the identity answer, not an id.** Every read and write throws unless the answer is "not changed", so no caller can use or replace a row without having asked.
13. **An identity question that one known application user already answers** is answered "changed", also when another creator cannot be read.
14. **A result about the right as a whole has no slot.** With no slot expected, the caller passes the slot of each Task, and a finding is kept under the slot of its own rows. An accepted date is kept once for each Task of a right: in the row it is remembered in, else under the slot it is written for. Of the records of a right that hold a date of one Task, the one that compares the Task says what it is. Of two stored rows of one Task the one that names a slot is read, then the lowest id, and the other is emptied.
15. **The finding rows hold no list of rows.** The Tasks and rows a finding names are read again on each pass.
16. **What later tasks keep** (405m: finding Task, generation, notices; 405o: attempts, cancel fingerprint; 405p: acknowledgement) is on the slot row, read here and left as it is by a pass. Those tasks add their own writes.

## Component justification (root CLAUDE.md section 11)

| New | Existing | Why not extended | What fails without it |
|---|---|---|---|
| Table `sprk_renewalcheck` | `sprk_processingjob` (runs), `sprk_docketreminder` | A run row is one evaluation and a reminder row belongs to one Task; neither holds a right and slot over many passes | A finding has no first-seen date, a pass cannot continue after a restart, and an acknowledgement has no place |
| `RenewalCheckStore`, `RenewalCheckColumns`, `RenewalCheckRows` | `ReminderStore`, `ChangeSetStore` | Each is the typed writer of its own table | The table has no writer |
| `RenewalCheckIdentity` | `RunRecorder.IntegrityOf`, `ApplicationUserCheck` (both used) | They judge one row or one user; this one asks about the application, before any row is judged | A changed identity is not told apart from a row someone else changed |
| `RenewalCheckOptions` | `MissSweepOptions` | Each job has its own section | No mode, start time or threshold can be set |

`RunRecorder.NameBasedId` and `VersionNumberColumn` changed from private to internal: they are the one name-based id and the one column name, shared and not copied.

Placement: in the BFF (ADR-052). It is the memory of a scheduled job that reads the same rows with the same identity as the rules engine.

## Live commands (for the coordinator, with the owner's go; not run in this slice)

```powershell
pwsh scripts/rules/Deploy-RenewalCheckTable.ps1 -PlanOnly
pwsh scripts/rules/Deploy-RenewalCheckTable.ps1 -WhatIf
pwsh scripts/rules/Deploy-RenewalCheckTable.ps1 -Apply
pwsh scripts/rules/Deploy-RenewalCheckTable.ps1 -Apply      # again: "created : 0"
pwsh scripts/rules/Deploy-RenewalCheckTable.ps1 -Verify     # exit 0
```

After the apply, on dev, one proof that Dataverse accepts a delete and a create at the same id in one transaction (a change set is one transaction). It makes one marked test row, replaces it and deletes it:

```powershell
$url = 'https://spaarkedev1.crm.dynamics.com'
$h = @{ Authorization = "Bearer $(az account get-access-token --resource $url --query accessToken -o tsv)"; 'OData-Version' = '4.0'; Prefer = 'return=representation' }
$id = [guid]::NewGuid().ToString(); $set = "$url/api/data/v9.2/sprk_renewalchecks"
$old = Invoke-RestMethod "$set" -Method Post -Headers $h -ContentType 'application/json' -Body (@{ sprk_renewalcheckid = $id; sprk_name = "TEST 405l $id"; sprk_attempts = 1 } | ConvertTo-Json)
$n = "`r`n"
$body = "--b$n" + "Content-Type: multipart/mixed; boundary=c$n$n" +
  "--c$n" + "Content-Type: application/http$n" + "Content-Transfer-Encoding: binary$n" + "Content-ID: 1$n$n" + "DELETE $set($id) HTTP/1.1$n" + "If-Match: $($old.'@odata.etag')$n$n$n" +
  "--c$n" + "Content-Type: application/http$n" + "Content-Transfer-Encoding: binary$n" + "Content-ID: 2$n$n" + "POST $set HTTP/1.1$n" + "Content-Type: application/json$n$n" +
  (@{ sprk_renewalcheckid = $id; sprk_name = "TEST 405l $id" } | ConvertTo-Json -Compress) + "$n--c--$n--b--$n"
Invoke-RestMethod "$url/api/data/v9.2/`$batch" -Method Post -Headers $h -ContentType 'multipart/mixed; boundary=b' -Body $body
Invoke-RestMethod "$set($id)?`$select=sprk_attempts,createdon,versionnumber" -Headers $h      # sprk_attempts is empty: it is the new row
Invoke-RestMethod "$set($id)" -Method Delete -Headers $h
```

After the table is exported to the solution source: remove its entry from `WriterOnlyTablesNotYetLive` (`FeatureRolePrivilegeGuardTests`) and the `live` flag in `native-create-surfaces.json`.

## Criteria

| Criterion | L1 |
|---|---|
| Table: idempotent script, refuses a conflicting column, adds to the solution, changes no role; organization-owned; ids, codes, dates and counts only | Met (Pester, in-memory Dataverse). Live apply open |
| Data-model document gives Read to System Administrator only | Met |
| A row that is not this application's own is not used, and is replaced in one transaction at the same id; the new row starts empty and keeps ids and codes of the old one | Met in memory; the live proof above is open |
| A read that faults, an unknown or a changed identity replaces nothing; a version conflict writes nothing | Met |
| A run-state row a person changed is replaced and the pass starts from the beginning | Met (`ARunStateOfAPerson`) |
| Identity changed, not changed, cannot be read; one alert row and one log entry | Met (`IdentityChanged`, `IdentityUnknown`) |
| A second pass that finds the same writes no right row | Met for the store |
| One alert state and one log entry for the rows replaced in a pass | Met (`RowsOfAPerson`) |
| Mode, daily start and threshold | Met (see "Criteria of L3a") |
| Every other criterion of the task | In "Criteria of L2b" and "Criteria of L3a", with its test or with the slice that has it |

## What L2a built

| Part | Where |
|---|---|
| The reader: a page of rights, what each needs, and the runs of one right | `Sweeps/RenewalCheck/RenewalCheckReader.cs`, `RenewalCheckReader.Runs.cs` |
| What a read gives, and the "could not check" codes | `RenewalCheckRead.cs` |
| The one place that asks a Task's seal | `RenewalTaskSealCheck.cs`, held by `RenewalTaskSealSeamGuardTests` |
| The one place the newest attempts come from | `RenewalAttemptSource.cs` |
| The planner for a right without an Action | `RenewalInputsReader.PlanRightAsync`, `RenewalRightPlan.cs` |
| All renewal rows of a right, with creator, modifier, outcome, due date and version | `IpRenewalRowReader.ReadForCheckAsync` |

The reader takes the background caller, the release, the tick's seal check and the attempt source; it creates none of them. It writes nothing.

### Choices

1. **`PlanRightAsync` is an additive member of `RenewalInputsReader`.** It asks the same resolver, the same `ExpectedRenewal.For` and the same fingerprint as a run, for every slot, and takes no Action. The members that were there did not change.
2. **A right gives one code or everything.** The Tasks of a page are one query, so its fault is said of every right of the page; every other fault is the right's own.
3. **Facts and rows that disagree** are "could not check" (`renewal_check.facts_and_rows_differ`), except when the facts say that the right's own history cannot be relied on. That one is the right's own result.
4. **A start of sealing that cannot be read** leaves only the Tasks without a seal unclassed. A seal that is there is judged without the start.
5. **A Task whose source Action is empty** is delivered with its seal answer as it is and with a mark of its own (`SourceActionEmpty`).
6. **A Task whose rule is in no slot of the release** is delivered with the slot name `NoSlot`. The runs give the slot when a trusted run planned the Task.
7. **The runs are a second call.** They are found from the source Actions of the right's Tasks, from the right's Actions of a type that a renewal rule answers, and from the run id a Task records. Only a trusted run counts.
8. **A run that applied something and does not hold its plan or all of its outcomes** is `renewal_check.run_incomplete`.
9. **A Task that a trusted run names and that is not among the right's own** is read by its id. One that is there is delivered with the slot, period and member of the run's plan. A Task of the right that is not verified gets the slot, period, member and rule of that plan too, so it is compared where it was planned.

### Component justification (root CLAUDE.md section 11)

| New | Existing | Why not extended | What fails without it |
|---|---|---|---|
| `RenewalCheckReader` | `RenewalInputsReader`, `IpRenewalRowReader`, `RunRecorder` (all used), `RenewalPeriodTaskGuard` | The guard answers one question about one plan; the others each read one kind of row of one right | The comparison has no input |
| `RenewalTaskSealCheck` | `EngineRowSeal`, `EngineSealStart` (both used) | One trusts a row for a write, the other gives a moment | Each read would put the two together itself |
| `RenewalAttemptSource` | None: no attempt is stored yet | - | Task 405s has no place to give its attempts, and a fault of it could not be told from "none" |
| `RenewalInputsReader.PlanRightAsync` | `ReadRuleSlotsAsync`, `PlanOwnPeriodAsync` | Each starts from an Action or a stored plan | A right without an Action has no expected period |
| `IpRenewalRowReader.ReadForCheckAsync` | `ReadRightAsync`, `ReadAsync` | They give only the rows that are this application's own, one by one or without the due date | A row that is not trusted, or a design item's, is not seen |

Placement: in the BFF (ADR-052), beside the job it is for, with the same identity as the rules engine.

### Guard lists with an entry for L2a

| Guard | Entry | Why |
|---|---|---|
| `EngineRowSealGuardTests` | `RenewalTaskSealCheck.Ask` as a check, and as a user of `HasSeal`; its column list as a user of `With` | It asks `Verify` itself and tells a seal that does not match from no seal |
| `EngineRowSealGuardTests` | `RenewalCheckReader.TasksOf`, `ActionsOf`, `NamedRight` name a sealed column | Two filters and one grouping; every Task goes through the check after it |
| `EngineRightStampGuardTests` | `RenewalCheckReader.cs`, `RenewalCheckReader.Runs.cs` | Filters by the right; nothing is written |
| `OverriddenCreatedOnWriteGuardTests` | `RenewalTaskSealCheck.cs`, one mention | Selects the column for `MissingSealKind` |
| `EventReaderInventoryGuardTests` | `RenewalCheckReader.cs`, engine check | One method reads events |
| `IpRenewalW5ColumnGuardTests` | `RenewalCheckReader` as a row reader | It delivers the state of each row and writes none |

### Limits

- A closed right is one whose facts say so (`asset.status.lifecycle`). The state of the record is not asked.
- A refused close is stored nowhere, so `CloseRefusedNoRow` is always false.
- A stored fingerprint keeps the planner number and not the text format, so only the number is compared.
- A right whose history cannot be relied on is delivered without the ids of the rows it is about: the facts name none.
- A run whose Action and Tasks are all gone is not found: a run holds no lookup to its right.

## What L2b built

| Part | Where |
|---|---|
| The service: one page of rights, compared and recorded | `Sweeps/RenewalCheck/RenewalCheckService.cs` |
| What it is called with, what it answers, and the codes of the check itself | `RenewalCheckResults.cs` |
| One write for a right, the findings of the check itself, "could not check" | `RenewalCheckStore.RecordAsync`, `RecordNotCheckedAsync` |
| When a finding may be shown | `RenewalFindingRow.IsReadyToShow` |

`CheckPageAsync(rightIds, tick, ct)` takes the release, the identity answer, the tick's seal check, the background caller and the start of the pass. It answers one entry for each right (a code when it could not be checked, else a result for each slot and the findings as they are stored) and the counts of the page. It starts nothing, tells nobody and writes only `sprk_renewalcheck`.

### Choices

1. **Each Task is compared once**: in its slot when that slot is expected today; else in the slot the check has a row for; else with the right as a whole.
2. **A slot that is not expected any more is compared as "nothing is due"** (`renewal_check.slot_not_expected`), or with today's answer when that is about the whole right. What was remembered of it is said until it is settled. A remembered period that another slot expects today is compared there and is not said as moved, because IP has one row for a right and period; an open Task of the earlier slot is still said.
3. **Three codes are kept once for the right, with no slot**: `two_open_periods`, `history_unreadable`, and `could_not_plan` when it is about the whole right or about an outcome this build does not know. Every slot gives them for the same reason.
4. **The runs are read once, for a right with any result but agreement or "nothing due", or with an unverified Task.** The first answer is not recorded. With an unreadable history they are not read: nothing is compared, so no run changes the result.
5. **An unverified Task is a right's only when a trusted run of that right names it.** Every other one is in `UnplacedTasks` with its id, its code and the right a run gives, if any. While one without a right is open for a period, the check does not say that something of that period is absent: the state is `could_not_check` with `renewal_check.task_not_placed`, and nothing is to be started.
6. **Codes of the check itself**: `source_action_empty` (an open Task without its source Action, beside its seal's answer), `plan_for_review` (what the plan reports for review beside a planned period, reason `content_defect`), `abandoned_without_record` and `could_not_check`. The comparison keeps its own list. A period the engine never raised (its row names no rule, and no engine row of the right names the period) is in no list, this one included.
7. **What stands for an abandoned period**: an open Task, a do-not-pay Task, or a Task that was closed with an answer. "Missed" is no answer. Closed rights are asked too. A right whose renewals the engine does not manage, a period the reinstatements leave behind and a period with a Task that is not placed are not.
8. **A right that could not be checked** gets the code on its row with no slot, and everything known of it stays. When that row says so already it is a finding with the earliest due date known of the right. A pass that checks the right clears both.
9. **When what is remembered cannot be read**, the right is not read either and nothing is recorded: the code is in the answer and in the log. A right with too many rows does not take the others of its page with it.
10. **An unreadable history is the only result.** The remembered period stays; earlier findings are settled and are new when a readable pass finds them again. The finding names the rows that are not trusted or whose outcome is not known.
11. **Ready to show** is worked out from the stored row: two passes at least an hour apart, or a due date within 30 days or past. A missing seal needs no second pass. It is a method and not a column.
12. **The planner number is stored with today's fingerprint.** What the inputs are against the stored ones is worked out before that and is in the answer; another number is "not comparable". `RenewalInputsFingerprintTests.FixedInputs_FixedValue` pins the text for one fixed input, and its message now says that a change of the text raises the planner number too.
13. **Counts.** Planned, equal and to start are for each slot; everything else as `RenewalPassCounts` says. A right of a type with no renewal fee has the state `no_renewal_rule` and is not counted for its office.

### Component justification (root CLAUDE.md section 11)

| New | Existing | Why not extended | What fails without it |
|---|---|---|---|
| `RenewalCheckService` | `RenewalCheckReader`, `RenewalComparison`, `RenewalCheckStore` (all used) | The reader writes nothing, the comparison reads nothing and the store decides nothing | The comparison has no caller and nothing is recorded |
| `RenewalOwnCodes`, `RenewalServiceReasons` | `RenewalCheckCodes`, `RenewalReadCodes` | One is the comparison's closed list with a next step for each code, the other is what a read gives | Four results have no code, and a refused write has none |

### Guard lists with an entry for L2b

| Guard | Entry | Why |
|---|---|---|
| `RenewalOutcomeReadersGuardTests` | `RenewalCheckService.IsAbandoned` as a reader | It answers for every value of the outcome; `RenewalCheckServiceTests` has its answer to each |

### Criteria of L2b

The tests are in `RenewalCheckServiceTests` unless named otherwise, and run the real reader, planner, comparison and store on an in-memory Dataverse. The world of the rights has no write, so a write of anything but the check's own table faults.

| Criterion | Test |
|---|---|
| A period that agrees; a quiet second pass | `APeriodThatAgrees_IsRecordedOnce`, `AFindingThatStays_IsQuietAfterTheSecondPass` |
| Seen on one pass, under an hour, after an hour, due within 30 days | `ReadyAfterTwoPasses`, `ReadyWhenDueSoon` |
| A failed run gives its own code (`ip_renewal.changed`) | `TheRuns_AreReadOnceAndDecide` |
| `Review` of a planned period, from IP's stored instruction to the finding | `AnUnknownInstruction_IsAFindingOfThePeriod` |
| A row that is not ours is not used, is reported and replaced once | `ARowAPersonChanged`; a created one in `RenewalCheckStoreTests` |
| A faulting read replaces nothing; a version conflict writes nothing and the next pass tries again | `AMemoryThatCannotBeRead`, `ARowThatChangedMeanwhile` |
| The newest attempt: none, one, a fault | `TheNewestAttempt_JudgesThePeriod` |
| Not applicable, Extended and Waived over three passes, with no row and with an untrusted one, and with a paid row | `ClosedWithoutARow_OverThreePasses` |
| Unreadable history; pending links | `AnUnreadableHistory_IsTheOnlyResult`, `PendingLinks_AreNotChecked` |
| An inactive Task | `AnInactiveTask_IsThePeriodsTask` |
| One right that faults; a second failure; clearing it | `ARightThatFaults` |
| A write that faults | `AWriteThatFaults` |
| No rule for each office; types without a fee | `RightsWithoutARule_AreCountedPerOffice` |
| Changed, made before the seal, no seal: own codes and counts, and none is the period's Task | `ATaskThatIsNotVerified` |
| A changed Task that names another right; one that nothing places | `AChangedTask_IsOfTheRightItsRunNames`, `AChangedTaskThatNothingPlaces` |
| A person's look-alike | `ALookAlike_DoesNotCount` |
| Completed natively | `CompletedNatively` |
| A faulting fact or Task read is never "equal" or "nothing due" | `ARightThatFaults`, `TasksThatCannotBeRead` |
| Abandoned with neither its open Tasks nor its record | `AnAbandonedPeriodWithoutARecord`, `WhatStandsForAnAbandonedPeriod` |
| Empty source Action | `ATaskWithoutItsAction_IsShown` |
| A lower and a higher planner number | `AnotherPlannerNumber_IsNotComparable` |
| Two open periods; design items | `TwoOpenPeriods_AreOneFinding`, `RowsOfDesignItems_AreCounted` |
| Decided to pay, with no open Task | `ADecisionToPay_WithoutAnOpenTask` |
| An outcome this build does not know | `AnUnknownOutcome_CouldNotBePlanned` |
| Slots that go, closed rights, rights not managed | `ASlotThatIsNotExpectedAnyMore_IsSettled`, `APeriodThatAnotherSlotExpects_IsNotMoved`, `ARightThatIsNotPlannedAnyMore` |

Twenty-three faults were put into the service, the store and the row types one at a time (among them: runs not read, runs that could not be read ignored, an unplaced Task taken by its own row, an earlier slot dropped, a refused write taken as kept, a cancellation kept as a code, 31 days for 30, a first failure as a finding). Each made at least one of these tests fail, the cancellation one after its test asked at every place a fault can come from.

Left to L3, and now in "Criteria of L3a" or open there: the acknowledged term and the one alert for replaced rows; the finding Task after a replacement; the identity alert on a tick and the stop when the identity cannot be read; the modes; the order, end and continuation of a pass, the 10 minutes and the retry of a right; engine Tasks that are no renewal's; the threshold of the missing seals and an incomplete pass; the start of sealing in the report; `no_period_claim`, `period_not_recorded`, completions without a run or an Action, runs that ended Failed on their last delivery, and a completed period with neither a claim nor a next one; the office zones; the dry run. Kept decisions and a changed instruction are ordinary findings, with a code and a period; nothing gives them a code yet.

### Limits

- `CloseRefusedNoRow` stays false: the closing path is a later task.
- "Closed" is the lifecycle of the facts.
- An unreadable history without a row that is not trusted or not known has no row ids: a row that is not at its period's id, a design item's row and a parent's row are not among them.
- The attempts of a slot that is not expected any more are not read.
- The Tasks of a page are one query, so its fault is said of every right of the page.
- A right that could not be recorded either has its code in the answer and in the log only.

## What L3a built

| Part | Where |
|---|---|
| The scheduled job: schedule, scope, the background caller, the report as JSON | `RenewalCheckJob` |
| One tick: when a pass opens, goes on and ends; the two walks; what is asked again; the alert states | `RenewalCheckSweep` |
| Registration, options validated at startup | `RulesModule.RenewalCheck.cs`; one slot in `RulesModule.cs` |
| The rights to ask again, the Task findings, the ids for the log entry; the start of sealing on the run-state row | `RenewalCheckStore`, `RenewalCheckRows`, `RenewalCheckColumns` |
| The page of open engine Tasks, through the seal seam | `RenewalCheckReader.ReadOpenTasksAsync` |

Mode is Off by default: a tick then reads and writes nothing. ReportOnly and Raise do the same: they write `sprk_renewalcheck` and nothing else. No column was added to the table; four descriptions say what is now kept in the column.

**A tick, in order:** mode; the identity question; the run-state row; whether a pass is open or due; the release in force; the start of sealing; the state is written; the rights to ask again; the walk over the rights; the walk over the open engine Tasks. The state is written after every page, with the alert about missing seals as it stands by then, so what is evaluated at the end of a tick is evaluated at every point a tick can end. A tick with nothing due asks the identity question, reads the rows of the state and writes nothing.

### Changes to files of the slices before

| File | Change | Why |
|---|---|---|
| `RenewalCheckStore` | A right that could not be checked keeps the start of the pass on its row with no slot; a record of the right as a whole clears it | The next tick finds the right again without a new column (one failure, then a finding) |
| `RenewalCheckResults`, `RenewalCheckService` | `RenewalRightResult.CodeIsKept` | A right of which nothing could be recorded is in no row; the tick asks it again itself |
| `RenewalTaskSealCheck` | `StartedOn` | The report shows the recorded start of sealing |
| `RenewalCheckRows` | `RenewalPassState.SealStart` and `IsComplete`, `RenewalPassCounts.Plus` and `MissingSeals`, `RenewalFindingRow.IsShownByItself`, the Task findings | The state of the pass and what the alert folds |
| `RenewalCheckColumns` | The key of a Task finding: the Task | Left to this slice by L1 |

### Choices of L3a

1. **An open pass is gone on with, also past the next daily start.** Every right is then checked in every pass, also when a pass takes longer than a day; the next pass opens on the tick after this one ends. When a finding was first seen is on the finding's own row, so two passes that saw it count whichever way was chosen.
2. **Another release in force starts the pass again,** with its own start and from the first right. The run-state row names the release the pass uses, and all its counts are of that one release. Rejected: finishing with the first release, which may not be loadable any more.
3. **A right is asked again once in a pass.** The first failure is kept on its row with the start of the pass; the next tick asks it again, before it goes on with the walk. Then it was checked, or it is a finding, and a right that is a finding is asked once in each pass. So a right is asked at most twice in a pass, and the walk goes on whatever it answers.
4. **The walk over the rights is done** when all pages were read and no right is left that failed once. Rights that are findings do not hold it: they are in `couldNotCheck`, and `OldestUncheckedRight` is the one that is a finding for longest.
5. **A right is counted once.** When it is asked again it is taken from `couldNotCheck` and counted by what it gives then.
6. **The walk over the Tasks begins after the walk over the rights,** so that a Task a right's finding names is known by then. It is reported and counted there and not again. A Task of a right that this pass could not check is counted by this walk, because the right's own count is missing; its finding stays the right's.
7. **One place writes the Task findings: the walk.** `RenewalPageResult.UnplacedTasks` is not written from the page: an open one is met by the walk in the same pass, and a closed one has no Task finding. What a trusted run says of its right is not kept on the row.
8. **A Task finding has one row for each Task.** Another code is a new finding. What a walk did not see as not verified is cleared at its end, without a read of the Task: it is verified, closed or gone, or a right's finding names it.
9. **Which Tasks:** every row this application created for nobody, in a status of open work, active or not, with a rule key or a member key. That is what the overdue sweep looks at, without its conditions on zone, date and confirmation. A docket candidate has neither key.
10. **An open Task without a seal whose period has an outcome** is no finding of its right (L2b). The walk reports it as a Task finding, because every open engine Task is in the seal check.
11. **The start of sealing cannot be read:** the second walk waits for it, at most an hour after the first walk ended. It then goes on, names no Task without a seal, leaves what is stored of it, and the pass is marked as one in which not every seal was checked. Such a pass does not close the alert.
12. **The alert's numbers are the pass's own counts.** They begin again with each pass, and are complete when the pass has ended and every seal was checked. An open alert stays open until then.
13. **The start of sealing the check saw last** is kept in `sprk_fingerprint` of the run-state row, as a UTC time. That column is empty on that row otherwise. A column of its own needs uac-r2's answer first (the task's escalation rule); it can take its place without a change of anything else.
14. **Rows replaced or not used:** the alert state is the two counts on the run-state row; one log entry when the pass ends, with the counts and the first 50 ids of each kind. Each new row names what it replaced.
15. **`Success = false`** when the tick could not do its work, and when rights are to be asked again, as the two other sweeps do. The code says which.

### Component justification of L3a (root CLAUDE.md section 11)

| New | Existing | Extension | Cost of doing nothing |
|---|---|---|---|
| `RenewalCheckJob` | `MissSweepJob` and `ReminderSweepJob`, the same shape for other sweeps | One job is one schedule and one run history (ADR-036) | Nothing runs the check |
| `RenewalCheckSweep` | `RenewalCheckService` checks one page | The page service keeps nothing between pages, and a job type decides nothing | No pass opens, goes on or ends |
| `RenewalCheckReader.ReadOpenTasksAsync` | `MissQuery.Page`, for overdue Tasks with a zone | Its conditions leave out rows the seal check has to see | The Tasks that are no renewal's are not checked |
| The store's five methods | None reads by Task, by state or over all rights | Added to the one reader and writer of the table | No retry, no Task finding, no list of ids for the log entry |

`OfficeReleaseLoad` (the running release, already registered) is used as it is.

### Guard lists with an entry for L3a

| Guard | Entry | Reason |
|---|---|---|
| `CreatorPersonProvenanceOnlyGuardTests` | `RenewalCheckReader.cs` names `sprk_createdbyperson` once | The query's filter "no creator person", as in the two other sweeps; `sprk_event` only, and nobody's access is decided by it |
| `IOptionsDriftTests` | `RenewalCheckOptions` demands no key at startup | The defaults Off, 02:00 and 20 are valid in every mode |
| `EventReaderInventoryGuardTests` | `RenewalCheckReader.cs` names the table on 2 lines (1 before) | The second query is the page of open engine Tasks |
| `MigrationGuardConsumers.baseline.txt` | `RenewalCheckJob`: not a consumer | It writes only its own table, starts nothing, changes no landing row and tells nobody. To be decided again with 405m and 405o |

### Criteria of L3a

The tests are in `RenewalCheckJobTests`. Each runs the real job, sweep, service, reader, planner, comparison, identity question and store over one in-memory Dataverse with a clock of the test's; every tick is a new instance. Dataverse there has no write but the check's own table, so any other write faults.

| Criterion | Test |
|---|---|
| The job is registered with everything its services take | `TheRulesModule_RegistersTheCheck` |
| Off reads and writes nothing | `Off` |
| ReportOnly, and Raise with the renewal switch off and on, write only `sprk_renewalcheck` | `EveryModeWritesTheCheckOnly` |
| Identity changed, with a run-state row and without one: one alert, one log entry, no right read, a second tick says nothing more | `IdentityChanged` |
| Identity not changed: a run-state row of a person; many unreadable histories raise no alert | `ARunStateOfAPerson` |
| Identity that cannot be read | `IdentityUnknown` |
| Before the daily start; a completed pass is not opened again the same day | `TheDay` |
| 10 minutes, and the position; a new instance checks every right exactly once | `TenMinutes` |
| A pass open at the next daily start; two passes that saw a finding | `OpenAtTheNextStart` |
| Another release; no release | `AnotherRelease`, `NoRelease` |
| One right that faults, asked again on the next tick; a second failure is a finding; the oldest one | `AskedAgain`, `FailsTwice`, `AskedAgainWhileTheWalkGoesOn`, `NothingRecorded` |
| A failed and a partial pass leave no pass end | `TenMinutes`, `HalfAPassBelowTheThreshold` |
| A fault at any point; a version conflict on the run-state row | `AFaultAnywhere` (every call of a pass, one at a time), `AFailureOfAPageThatWasNotKept`, `ASecondFailureThatCannotBeRecorded`, `AnotherWriterOfTheState` |
| A quiet second pass | `AQuietPass` |
| An open engine Task that is no renewal's, with its due date empty, past or far; never a person's | `ATaskThatIsNoRenewal` |
| The finding of a Task is cleared | `ClearedTasks` |
| Not reported twice; reported without a right when no trusted run places it | `ATaskOfARight`, `TasksOfARightThatCouldNotBeChecked` |
| The threshold, both sides, in any mix, a mismatch by itself | `TheThreshold` |
| A period due within 30 days above the threshold; counted once for its Tasks | `DueSoon`, `TwoTasksOfAPeriodDueSoon` |
| A pass stopped halfway; an open alert | `HalfAPass`, `HalfAPassBelowTheThreshold` |
| The start of sealing in the report; not valid; another one; cannot be read | `TheStartOfSealing`, `TheStartCannotBeRead` |
| Rows a person changed and made: one count and one log entry, no acknowledgement, the acknowledged term shown | `RowsOfAPerson`, `TaskFindingsOfAPerson` |
| Rights without a rule by office; the job's result has the same numbers | `TheCounts` |

**Seeded faults.** Thirty-four faults were put into the sweep, the store and the reader and run one at a time, against `RenewalCheckJobTests` and `RenewalCheckStoreTests`; with none of them every test passes. Thirty-three make a test fail. With one the tests do not end, which was seen by stopping them.

| Fault | Tests that fail |
|---|---|
| Off goes on | `Off` |
| A changed identity goes on | `IdentityChanged` |
| 20 minutes for 10 | `AskedAgainWhileTheWalkGoesOn`, `OpenAtTheNextStart`, `TenMinutes`, `TheCounts` |
| The position is not kept | The tests do not end: the same page comes again, on a clock that stands |
| Opened again the same day | `FailsTwice`, `TheDay` |
| The daily start is not waited for | `TheDay` |
| Goes on with the first release | `AnotherRelease` |
| The walk ends with rights to ask again | `AFaultAnywhere`, `ASecondFailureThatCannotBeRecorded`, `AskedAgain`, `FailsTwice`, `TasksOfARightThatCouldNotBeChecked` |
| A right asked again is counted twice | `AFaultAnywhere`, `ASecondFailureThatCannotBeRecorded`, `AskedAgain`, `AskedAgainWhileTheWalkGoesOn`, `FailsTwice`, `NothingRecorded`, `TasksOfARightThatCouldNotBeChecked`, `TwoTasksOfAPeriodDueSoon` |
| No right is asked again | `AFaultAnywhere`, `ASecondFailureThatCannotBeRecorded`, `AskedAgain`, `AskedAgainWhileTheWalkGoesOn`, `FailsTwice`, `TasksOfARightThatCouldNotBeChecked`, `TwoTasksOfAPeriodDueSoon` |
| A right of the next page is asked twice | `AFailureOfAPageThatWasNotKept` |
| Findings are asked again on every tick | `FailsTwice` |
| The lowest id is taken for the oldest | `FailsTwice` |
| The alert at the threshold | `HalfAPass`, `TheThreshold` |
| An incomplete pass closes the alert | `HalfAPass`, `TheStartCannotBeRead` |
| Only a complete pass raises the alert | `HalfAPass` |
| The next pass forgets the alert | `HalfAPass`, `TheStartCannotBeRead` |
| The Task of a right is counted twice | `AFaultAnywhere`, `ATaskOfARight`, `DueSoon`, `HalfAPass`, `TheThreshold` |
| The Task of a right that was not checked is not counted | `TasksOfARightThatCouldNotBeChecked`, `TwoTasksOfAPeriodDueSoon` |
| The Task of a right is reported again | `ATaskOfARight`, `DueSoon`, `TasksOfARightThatCouldNotBeChecked`, `TheThreshold` |
| What the walk did not see is not cleared | `ATaskOfARight`, `ClearedTasks`, `TaskFindingsOfAPerson` |
| An unread start of sealing is not waited for | `TheStartCannotBeRead` |
| A seal that was not asked counts as checked | `TheStartCannotBeRead` |
| Another start of sealing is not said | `TheStartOfSealing` |
| No log entry for replaced rows | `RowsOfAPerson`, `TaskFindingsOfAPerson` |
| The offices of the last page only | `TheCounts` |
| A state another writer changed is passed over | `AnotherWriterOfTheState` |
| A person's Task is asked | `ATaskThatIsNoRenewal` |
| A closed Task is asked | `ATaskThatIsNoRenewal`, `ClearedTasks` |
| A Task without its rule key is passed over | `ATaskThatIsNoRenewal` |
| A right that failed does not keep the pass | `AFaultAnywhere`, `ASecondFailureThatCannotBeRecorded`, `AskedAgain`, `AskedAgainWhileTheWalkGoesOn`, `FailsTwice`, `TasksOfARightThatCouldNotBeChecked`, `TheRightsToAskAgain`, `TwoTasksOfAPeriodDueSoon` |
| A right that was compared keeps the mark | `TheRightsToAskAgain` |
| Another code keeps the first day | `ClearedTasks` |
| One period due soon is counted for each Task | `TwoTasksOfAPeriodDueSoon` |

**Open then, built by L3b:** the lists about ended periods, completion Actions, failed runs and office zones, and the list of the dry run (see "What L3b built"). **Open, 405m:** the finding Task used again after a replacement, and no second notice: nothing makes such a Task yet; that the new row carries neither number is in `RenewalCheckStoreTests`. **Live step:** the table in an environment, the mode, and the dry-run proof.

### Checks of L3a

| Check | Result |
|---|---|
| BFF, its tests and the ArchTests, `-warnaserror` | No warning |
| BFF tests of Services.Rules, Services.Ip and Seam | 14,110 pass, 20 are skipped, none of them of this task; then the 465 tests of this area again, with the registration test, all pass |
| BFF tests of Auth.Rules and Auth.Mcp.Rules | 553 pass |
| `Spaarke.Rules.Tests`, `Spaarke.Scheduling.Tests` | 3,772 and 95 pass |
| `Deploy-RenewalCheckTable.Tests.ps1` | 27 pass |
| `Spaarke.ArchTests` | Full run on `6d3530b67b`: 5,228 of 5,229 pass. The one that failed asked for the entry of `RenewalCheckOptions` in `IOptionsDriftTests`; with the entry (`5e94f33a40`) that class passes, 9 of 9. The full run on the last commit of L3a, `0850a10e2a`, passes: 5,229 of 5,229 listed, 0 failed, 0 skipped |
| Publish size, `Compress-Archive`, 185 files on both sides | Base `13f25521c1` 46.31 MB, L1 to L3a 46.43 MB: +0.12 MB |
| Packages | None added; none with a known vulnerability |

### Limits of L3a

- When an instance stops between the record of a right that is asked again and the write of the state, the counts of that pass keep the right as "could not check". The findings are right.
- When a tick faults between the end of a pass and the log entry about rows that were not the application's own, that entry is not written. The alert state on the run-state row is.
- A right of which not even that it could not be checked could be recorded is asked once more in the same tick, when it has time. It is then counted, and asked again by the next pass.
- When a person changes an office count in the middle of a pass, that office counts from there on for this pass. The total of the run-state row is whole.
- A finding of a right that was deleted stays stored; a Task it names is taken as that right's.
- While the mode is Off an open pass stays open. When the mode is on again it goes on, and the next pass opens after it.

## What L3b built

| Part | Where |
|---|---|
| The Actions of a page and which of them have a failed run; the claims, completion Actions and stored outcomes of each right | `RenewalCheckReader`, `RenewalCheckRight` |
| What is stored of an ended period where something is not there | `RenewalCheckReader.Completions.cs`: `ReadCompletionsAsync` |
| Every trusted run of a right with how it ended, beside what the comparison is told | `RenewalCheckReader.Runs.cs`: `RenewalCheckRuns.Known` |
| The seven findings, each only where the comparison does not say it | `RenewalCheckService`: `RightCheck.With` |
| The codes and their reasons | `RenewalOwnCodes`, `RenewalCompletionReasons` |

The check still only reports: it writes `sprk_renewalcheck` and nothing else, starts nothing and tells nobody. No column was added. What the comparison says, and when each finding was first seen, did not change.

### The seven findings

Each is about the right as a whole and one period, and names ids only.

| Code | Said when | Not said when | Reasons |
|---|---|---|---|
| `no_period_claim` | IP has the period as paid, paid by another channel, not payable or abandoned, the engine raised it, and there is no verified claim row | The engine never raised it, whatever its outcome; a later period stands; a block that has ended covers the period; the period is a paid or not payable last one of a series that is complete by today's plan; its completion Action was kept when the source Action was deleted | `deleted_by_person`, `claim_not_verified` |
| `period_not_recorded` | A verified completion Action says the period is paid or not payable, and IP's row is open or on hold | `needs_confirming` or `completed_natively` names the period; the Action says abandoned; a block that has ended covers the period; the right is closed | `action_unresolved` |
| `completion_action_without_run` | A verified completion Action has no trusted run; the row names the Action | A verified row shows that a run made it from the Action; a run is in progress or failed; the right is closed | |
| `no_completion_action` | The period has its claim and an outcome, and no completion Action of that outcome | The Action is there, or was kept; the outcome is stated as a mistake; the period was abandoned under the client's standing instruction; its Task type declares no Action for an abandonment; a block that has ended covers the period | `later_period_stands`, `action_not_verified`, `action_unresolved`, `deleted_by_person` |
| `renewal_run_failed` | The last run of a period failed; or the last run of an Action failed and planned no known period (the row names the Action) | `run_not_applied` says it; a later run applied the period; the period the run was for has an outcome, at its own row or at the row of a block that covers it; a later run of the same Action ended well, or a later period stands (no known period); the known plan has no renewal; the right is closed | The run's own code |
| `period_without_office_zone` | An open, held or abandoned period whose rule names an office calendar has no zone. The rule is the running release's; when that release does not hold the row's rule and version, it is the one in the release the period's verified claim is stamped with | The rule names no calendar; the row names no rule; the rule is not running and there is no verified claim, or the claim's release does not hold it; the period is paid or not payable; a block that has ended covers the period; the right is closed | |
| `period_office_zone_invalid` | The same periods, with a zone that is none | The same | |

`no_completion_action`, `completion_action_without_run` and a `renewal_run_failed` with no period are kept without a due date, so each is shown only after two passes: what they say can be so for a moment while a job waits. The others have their period's date.

A right whose renewals the engine does not manage, and one whose history cannot be relied on, has none of these.

### Choices of L3b

1. **A period with neither a claim nor a next one** is `no_period_claim`, and so is a period without a claim row: two criteria of the task, the same cause, one finding. They are met by the period whose follow-up is missing. A later period stands by a trusted row (of a later period, or of an earlier one that covers a later period), a verified claim or a Task that counts; that today's plan expects one is not enough.
2. **The last period of a complete series.** Paid or not payable, it needs no claim: nothing follows. When it cannot be told whether the series is complete (no plan, or something for review) it is listed. An abandoned one is listed in both cases.
3. **One finding for one cause.** `no_completion_action` is asked only of a period with its claim, `no_period_claim` only of one without. A paid last period of a complete series with its claim and without its Action is in `no_completion_action`.
4. **Periods closed by hand.** IP's gateway does not take the raise of such a close yet, so each one that has a claim is in `no_completion_action`. That is the stored state. When a later period stands the reason is `later_period_stands`, before every other reason, so that 405m can fold those.
5. **Closed rights** have `no_period_claim` and `no_completion_action` for abandoned periods only, as `abandoned_without_record` does. The other five leave closed rights out. When the right is active again the next pass sees them.
6. **A row proves a run** when it is verified and its key is the one a run gives a Task or a claim of that Action. Any other row proves nothing, and then the runs of the Action are read.
7. **A failed run is settled by the period it was for.** The outcome of the period whose completion Action started it does not settle it.
8. **What the comparison is told of runs did not change.** The runs of completion Actions that no renewal rule answers are read for these findings only.
9. **Trust** is asked through `RenewalTaskSealCheck`, `RunRecorder.IsTrustedRunOf`, the marks and `SourceDeletedAction`, as before. That an Action has a failed run is a lead to its runs and proves nothing.

**A left-out Task** (a person's choice; task 408b-2) must not become a finding through any of these lists. On master only the evaluator's part of that choice exists: no host fills `EvaluationContext.LeftOut` and nothing stores a choice, so there is nothing to read here and no test of it yet. A renewal Task cannot be left out by that task's design. The change that stores the first choice adds a test that `no_period_claim`, `no_completion_action` and `period_not_recorded` stay silent beside one.

### A refused completion raise is not stored

`IpRenewalCompletionIntake.RaiseAsync` asks IP's row first. When the row has no outcome or is on hold it ends with `rules.ip_completion.period_not_recorded` before it closes a Task or records an Action; it returns that answer and logs it. `ARaiseThatIsNotBorneOut_IsRefused` and `ARaiseBeforeTheRecord_IsLoggedAsAnError` hold that nothing is written. So no stored row shows a refused raise, and the check does not read the log. What is stored is the state itself, and three codes cover it: the period's Task closed through the engine beside an open row is `needs_confirming`, one closed natively is `completed_natively`, and a completion Action beside an open row is `period_not_recorded`, the case that was missing.

### Reads that L3b adds

| When | Reads |
|---|---|
| Every page of 50 rights | 1 for the Actions of all its rights; 1 for each 50 of those Actions, for the failed runs |
| A quiet right | 0. The release a claim names is read once in a tick, whatever number of rows name it |
| A right with an Action whose run failed | The runs of the right, as today for a right that differs |
| A period without a zone whose rule is not running | The release of its claim, once in a tick |
| An abandoned period without a record whose row names no rule | The right's period rows, 1 read, shared with the line below |
| An ended period without a claim | 1 for the right, then 1 for the mark of each such period, and 1 more for kept Actions when there is a mark |
| An ended period without its completion Action | 1 for the right, then for each such period 2 to 6 for the statements about mistakes, and 1 for the mark of the outcome |
| A completion Action without a row that proves its run | 1 for each such Action |

**The worst page.** Every right of the page has something off. A missing claim is asked for the last period only, so that part stays at 2 or 3 reads a right. The missing completion Actions count: a right with 10 such periods needs 21 to 71 reads, and a page of 50 such rights 1,050 to 3,550. At 50 ms a read that is 1 to 3 minutes. That is a page of rights whose periods were all closed by hand after the engine raised them. The rule of the tick holds: no new page after 10 minutes, and a page in progress ends. If the dry run shows such pages, the statements can be read once for a right in place of once for a period, in `RenewalMistakeStatements`.

### Changes to files outside the check

No behaviour changed; each answers what it answered.

| File | Change |
|---|---|
| `IpRenewalCompletionIntake` | `WasNeverRaised` takes the rows and whether the row has a rule; which raise asks stays with the intake. `DeletedProblemAsync` and `KeptAsync` can be called without an instance; `ClaimIn` is the part of `ClaimOf` after the check of the row |
| `CorrectedCompletionActions` | `DueTaskTypeOf` is a method of its own; `TypeOf` and `IsType` are internal |
| `RenewalInputsReader` | `NamesACalendar` of one rule is internal |
| `IpRenewalRowReader` | The check's read has the stored outcome, the rule and the office zone |
| `RunRecorder` | `FindActionsWithFailedRunAsync` |

`CompletionActionEnqueuer` is unchanged.

### Component justification of L3b (root CLAUDE.md section 11)

| New | Existing | Extension | Cost of doing nothing |
|---|---|---|---|
| `RenewalCheckReader.ReadCompletionsAsync` | The intake's and the corrections' own methods, all used | They answer one raise or one correction, and act on it | The six criteria about ended periods and completion Actions have no result |
| `RunRecorder.FindActionsWithFailedRunAsync` | `FindRunsOfActionAsync`, one Action at a time | A page has hundreds of Actions | A failed run of a right that agrees otherwise is not seen |

No registration, table, column or package is new. The reader takes `RenewalMistakeStatements` and `ReleaseRulesReader`, both registered.

### Guard lists with an entry for L3b

| Guard | Entry | Reason |
|---|---|---|
| `IpRenewalCorrectionIntakeCallerGuardTests` | `RenewalCheckReader` asks `RenewalMistakeStatements.OfPeriodAsync` | Reading only, no decision: a period stated as closed by mistake is left out of the report |
| `EngineRowSealGuardTests` | `RenewalCheckReader.HoldersAsync`, `WithoutClaimAsync`; the reason of `ActionsOf`; `IpRenewalRowReader.ReadForCheckAsync` | A query's filter, whose answer is checked; a reason only, after the check; another table, IP's renewal row |
| `EngineRightStampGuardTests` | `RenewalCheckReader.Completions.cs` names the engine's right | A query's filter for the Actions of a page; never written |
| `RenewalOutcomeReadersGuardTests` | `RenewalCheckRight.EndOf` | It names every outcome and has no default |

### Criteria of L3b

The tests are in `RenewalCheckEndedPeriodTests`, through the real job, sweep, service, reader, planner, comparison and store over the in-memory Dataverse, and in `RenewalCheckReaderCompletionsTests` for what the reader gives and costs.

| Criterion | Test that must fire | Test that must not |
|---|---|---|
| A period without a claim row is `no_period_claim`, each of the four outcomes | `NoClaim_Fires`, `NoClaim_Reasons` | `NeverRaised_IsNoFinding`, `NoClaim_OtherOutcomes` |
| A completion that is not recorded is `period_not_recorded` | `PeriodNotRecorded_Fires`, `PeriodNotRecorded_NotResolved` | `PeriodNotRecorded_AnotherActionOrAClosedRight`, `PeriodNotRecorded_TheComparisonSaysIt` |
| A completion Action without a run | `WithoutRun_Fires`, `WithoutRun_WhatIsARun` | `WithoutRun_WhatIsARun`, `WithoutRun_ProvedByARow` |
| An outcome without a completion Action | `NoCompletionAction_Fires`, `NoCompletionAction_Reasons`, `NoActionDeclared` | `StandingInstruction_IsNotMissed`, `StatedAsAMistake_IsNotMissed`, `AKeptCompletionAction_Counts`, `NoActionDeclared` |
| A completed period with neither a claim nor a next one; not one whose next one stands | `NoClaim_Fires`, `NoClaim_OfTheLastPeriod` | `NoClaim_ALaterPeriodStands`, `NoClaim_OfTheLastPeriod` |
| A run that ended Failed, with its code, also with no period or no row | `FailedRun_OfAPeriod`, `FailedRun_AfterOneThatApplied`, `FailedRun_OfNoKnownPeriod` | `FailedRun_WhoseOutcomeSettlesIt`, `FailedRun_TheComparisonSaysIt`, `FailedRun_TheComparisonTellsOfTheAction`, `FailedRun_NotOfARenewal` |
| No office zone, or one that is not valid, a code for each | `OfficeZone` | `OfficeZone`, `OfficeZone_WhenNoneIsNeeded` |
| Closed rights; rights the engine does not manage | `ClosedRight_AbandonedOnly` | `ClosedRight_AbandonedOnly`, `NotManaged_IsNotJudged` |
| A quiet right stays quiet, and costs no read | | `AQuietRight_StaysQuiet`, `WhatIsThere_CostsNoRead`, `TheRelease_IsReadOnce`, `ThePage_AsksOnce` |
| Two passes give the same answer | `TwoPasses_AnswerTheSame` | |
| Each finding is gone with its cause | In the test that fires, at its end | |
| A fault of a new read is "could not check" | `AFault_IsCouldNotCheck` (ten reads), `AFaultOfThePagesReads_IsSaidOfEveryRight` | |
| Ids, codes, dates and counts only | | `AFinding_HoldsNoText` |

**Waiting for task 405w, not built:** rights at an office with no known zone, and periods with a provisional zone counted per office; open Tasks whose zone differs from the office's zone in the applied release.

### Seeded faults of L3b

Forty-seven faults were put into the reader, the service, the store, the renewal row's reader and the run reader, one at a time, and the tests of `Sweeps.RenewalCheck` were run against each; with none of them all 566 pass. Each of the forty-seven makes a test fail. Four were not found by the first run; the tests got a case for each and find them now: a run in progress, a holder about another right, a known plan without a renewal, and a failed run of a right that agrees with its plan.

| Fault | Tests that fail |
|---|---|
| Later period does not silence a claim | `NoClaim_ALaterPeriodStands`, `NoClaim_OfTheLastPeriod` |
| The plan is taken as a later period | `AFault_IsCouldNotCheck`, `AKeptCompletionAction_Counts`, `Cancellation_IsThrown`, `ClosedRight_AbandonedOnly`, `FailedRun_OfNoKnownPeriod`, `NeverRaised_IsNoFinding` and 7 more |
| An untrusted later row stands | `NoClaim_ALaterPeriodStands` |
| Complete series is listed | `NoClaim_OfTheLastPeriod` |
| Complete when it cannot be told | `NoClaim_OfTheLastPeriod` |
| Never raised is listed | `NeverRaised_IsNoFinding` |
| Claim not verified counts | `ClaimsAndCompletions_ComeWithThePage`, `NoClaim_ALaterPeriodStands`, `NoClaim_Reasons` |
| Deleted period without its reason | `AKeptCompletionAction_Counts`, `NoClaim_Reasons` |
| Unreadable mark is no claim | `AFault_IsCouldNotCheck` |
| Closed right asked for paid periods | `ClosedRight_AbandonedOnly` |
| Not payable is not an ended period | `NeverRaised_IsNoFinding`, `NoActionDeclared`, `NoClaim_Fires`, `NoClaim_OfTheLastPeriod`, `NoCompletionAction_Fires` |
| A right not managed is judged | `NotManaged_IsNotJudged`, `WhatStandsForAnAbandonedPeriod` |
| Standing abandonment expects an Action | `StandingInstruction_IsNotMissed` |
| Abandoned with none declared is listed | `NoActionDeclared` |
| A stated mistake is listed | `StatedAsAMistake_IsNotMissed` |
| A mistake that cannot be told is not stated | `AFault_IsCouldNotCheck` |
| Later period is not the reason | `NoCompletionAction_Reasons` |
| Unverified holder is the Action | `AKeptCompletionAction_Counts`, `NoCompletionAction_Reasons` |
| Deleted outcome without its reason | `NoCompletionAction_Reasons` |
| Pending release is no answer | `AFault_IsCouldNotCheck` |
| Abandoned Action beside an open row | `PeriodNotRecorded_AnotherActionOrAClosedRight` |
| Beside an open row of a closed right | `PeriodNotRecorded_AnotherActionOrAClosedRight` |
| The comparison's period is said twice | `PeriodNotRecorded_TheComparisonSaysIt` |
| A run in progress or failed is none | `WithoutRun_WhatIsARun` |
| Any run is a run | `WithoutRun_WhatIsARun` |
| A row proves no run | `AQuietRight_StaysQuiet`, `WhatIsThere_CostsNoRead`, `WithoutRun_ProvedByARow` |
| An unverified row proves a run | `ActionsWithRows_AreProvedByTheirKey`, `WithoutRun_ProvedByARow` |
| Without-run shown at once | `WithoutRun_Fires` |
| The store ignores the flag | `FailedRun_OfNoKnownPeriod`, `NoCompletionAction_Fires`, `WithoutRun_Fires` |
| A later applied run does not clear | `FailedRun_OfAPeriod` |
| An earlier applied run clears | `FailedRun_AfterOneThatApplied`, `FailedRun_OfAPeriod`, `FailedRun_OfNoKnownPeriod` |
| An outcome does not settle a run | `FailedRun_WhoseOutcomeSettlesIt` |
| Run_not_applied is said twice | `FailedRun_TheComparisonSaysIt`, `TheRuns_AreReadOnceAndDecide` |
| Known plan without a renewal is listed | `FailedRun_NotOfARenewal` |
| A later period does not clear an unknown one | `FailedRun_OfNoKnownPeriod` |
| A run of another Action clears | `FailedRun_OfNoKnownPeriod` |
| The failed runs are not asked for | `FailedRun_OfARightThatAgrees` |
| A completion run counts in the comparison | `FailedRun_OfNoKnownPeriod`, `RunsOfACompletionAction_AreKnownAndNotCompared` |
| Zone of a rule without a calendar | `OfficeZone_WhenNoneIsNeeded` |
| A rule not in the release says nothing | `OfficeZone_WhenNoneIsNeeded` |
| Zone of a row with no rule | `AChangedTask_IsOfTheRightItsRunNames`, `ADecisionToPay_WithoutAnOpenTask`, `ADeletedTask_IsSaid`, `AFindingThatIsGone_IsSettled`, `AFindingThatStays_IsQuietAfterTheSecondPass` and 23 more |
| A zone that is none is a zone | `OfficeZone` |
| Zones of a closed right | `OfficeZone_WhenNoneIsNeeded` |
| The reads that fail say nothing | `AFault_IsCouldNotCheck` |
| The page's fault has the wrong code | `AFaultOfThePagesReads_IsSaidOfEveryRight`, `AFault_IsCouldNotCheck` |
| Runs that did not fail are told | `AFaultOfThePagesReads_IsSaidOfEveryRight`, `AFault_IsCouldNotCheck`, `AQuietRight_StaysQuiet`, `ActionsWithFailedRun_AreTold`, `ThePage_AsksOnce` |
| A holder of another right is the Action | `NoCompletionAction_Reasons` |

### The dry run (for the coordinator)

After the table is there and the mode is ReportOnly. Nothing below changes a record outside `sprk_renewalcheck`. `$bff`, `$org` and the two header sets are the operator's own.

```powershell
# 1. One pass. A tick runs every 15 minutes by itself; this asks for one now. Repeat until the last run's code is "renewal_check.completed".
Invoke-RestMethod "$bff/api/admin/jobs/rules-renewal-check/trigger" -Method Post -Headers $bffHeaders
(Invoke-RestMethod "$bff/api/admin/jobs/rules-renewal-check/status" -Headers $bffHeaders) | ConvertTo-Json -Depth 12

# 2. The findings of the pass, by code and reason.
$fetch = @'
<fetch aggregate="true"><entity name="sprk_renewalcheck">
  <attribute name="sprk_renewalcheckid" alias="n" aggregate="count" />
  <attribute name="sprk_findingcode" alias="code" groupby="true" />
  <attribute name="sprk_reasoncode" alias="reason" groupby="true" />
  <filter><condition attribute="sprk_kind" operator="in"><value>100000001</value><value>100000003</value></condition>
          <condition attribute="sprk_firstseenon" operator="not-null" /></filter>
</entity></fetch>
'@
(Invoke-RestMethod "$org/api/data/v9.2/sprk_renewalchecks?fetchXml=$([uri]::EscapeDataString($fetch))" -Headers $orgHeaders).value | Sort-Object n -Descending | Format-Table code, reason, n

# 3. The states of the slots, by state and reason: the same with sprk_kind = 100000000 only, sprk_checkstate for sprk_findingcode, and no condition on sprk_firstseenon.
```

**Read in this order.** Each step has to be explained before the next one is worth reading.

1. **The pass itself.** `code` is `renewal_check.completed`, `mode` is `ReportOnly`, `release` is the applied one, `sealsChecked` is true and `sealStart.valid` is true.
2. **`rowsIgnored` and `rowsReplaced`** are 0 in the first pass.
3. **`couldNotCheck`** is 0. Otherwise the reasons of the state `could_not_check` say which read; a second pass must bring it to 0.
4. **`couldNotPlan`, the measure.** Every `could_not_plan` has a reason that the right's own data explains: a date or a type that is missing, an instruction the engine does not know. One without such an explanation ends the dry run: it is a defect until it is explained.
5. **`noRuleByOffice`** names only offices the release has no renewal rule for.
6. **`planned`, `equal`, `toStart`.** With the renewal switch off until now, `toStart` is the number of periods the engine would start. It has to be the number the docketing lead expects.
7. **The history first:** `history_unreadable`, `two_open_periods`, `period_passed_over`, `contradicts_payment`, `right_not_planned`. A right with one of these is not judged on the rest.
8. **Runs:** `run_not_applied`, `renewal_run_failed`, `completion_action_without_run`. Group them by reason: one reason is usually one cause.
9. **Ended periods:** `period_not_recorded`, `needs_confirming`, `close_refused_no_row`, `completed_natively`, `no_period_claim`, `abandoned_without_record`.
10. **Closed by hand, a group of its own:** `no_completion_action`. Until IP's gateway takes the raise of a period closed by hand, each such period with a claim is in it. Give two numbers: those with the reason `later_period_stands`, which wait for nothing, and the rest. Among the rest, `action_unresolved` is about the release's content and `action_not_verified` about a row.
11. **Dates, Tasks and zones:** `other_due_date`, `period_moved`, `other_periods_covered`, `duplicate_task`, `task_missing`, `deleted`, `open_tasks_left`, `period_without_office_zone`, `period_office_zone_invalid`, `source_action_empty`, `plan_for_review`.
12. **Seals:** `task_changed_outside`, `task_made_before_seal`, `task_has_no_seal`, `look_alike_task`, `row_id_taken`, and the alert.

**The check by hand: 30 rights, or all when there are fewer.** The person who checks does not see the check's date first: they work out the next period and its due date from the office's own rule and the right's dates, and then compare the period, the date and the end of the grace period.

- 15 that agree or are to start, spread over the rules: first one right of each office and rule, the ones with the most rights first; among them one before its first period, one after a payment, one inside its grace period, and one whose date falls on a day the office is closed.
- 5 with nothing due: a complete series, a closed right, one that is not managed.
- 10 with a finding: one of each code that is there, the most frequent first.

Every period and every date has to match. With one that does not, take 10 more rights of the same office and rule, and report the cause before the mode is changed.

**The second pass,** a day later or at least an hour after the start of the first: the same state, reason, period and date for every right whose data did not change; the same count for each code; each finding with the same first-seen date and 2 passes. A finding that is new or gone is explained by a change of the right's data between the passes, or by a job that ended in between. A third pass writes no row of a right.

### Checks of L3b

| Check | Result |
|---|---|
| BFF, its tests and the ArchTests, `-warnaserror` | No warning |
| BFF tests of Services.Rules, Services.Ip and Seam | 14,212 pass, 0 fail, 20 are skipped, none of them of this task |
| BFF tests of `Sweeps.RenewalCheck` | 566 pass, 0 skipped |
| BFF tests of Auth.Rules and Auth.Mcp.Rules | 553 pass |
| `Spaarke.Scheduling.Tests` | 95 pass |
| `Deploy-RenewalCheckTable.Tests.ps1` (one column's description now names an Action too) | 27 pass |
| `Spaarke.ArchTests` | Full run on `f2bda95369`, after the last commit with code: 5,229 of 5,229 pass, 0 failed, 0 skipped |
| Publish size, `Compress-Archive`, 185 files on both sides | Base `13f25521c1` 46.31 MB as measured for L3a, L1 to L3b 46.46 MB: +0.15 MB, of which L3b +0.03 MB |
| Packages | None added; none with a known vulnerability |

### On master

The branch was put on master as one commit after the move of the renewal rows' types to `Spaarke.Rules.Data` (task 414c). `RenewalInputsReader` holds both new members, `CheckPassFactsAsync` (task 405ap) and `PlanRightAsync`. The golden file of `RefuseAppOnlyWriteCharacterizationTests` was made again by its own test: the new table is the only difference. The numbers of the complete run on that commit are in its pull request; the ones above are of the slices.

### Limits of L3b

- **Keys with a mark.** A completion Action's key can carry a mark (task 405ah). Nothing records one yet; the check looks for the key without one.
- **Kept Actions.** A completion Action whose source Action was deleted counts as the period's Action. It is not asked for a run, and not compared with an open row.
- **An Action that is gone.** A failed run of an Action that no row of the right names, and that is of no type a renewal rule answers, is not found.
- **More than one read gives** (50 runs of one Action, the failed runs of 50 Actions, the rows of a right's periods): "could not check", with its code.
- **A finding by period and by Action** can stand side by side when two runs of different Actions failed. They have two causes.
- **A zone nobody can ask about.** A period whose rule is not in the running release, and that has no verified claim or whose claim's release does not hold the rule, has no `period_without_office_zone`: nothing stored says that its rule needs a zone. A zone that is none is still said.
- **A failed run beside one in progress.** `renewal_run_failed` of an older run is said while a newer run is still in progress. It goes once the newer run has ended well.
- **Open Tasks left after a payment.** When the date is near, `open_tasks_left` is ready after one pass. A payment recorded between two reads of one pass can make it ready once; the next pass does not have it.
- **A Task finding that could not be written.** When its write fails twice in one pass it starts again as new: the first-seen date and the count of passes begin again.
- **Periods due soon.** The count in the missing-seal alert counts a period once in a tick. A period whose Tasks are walked in two ticks of a pass counts twice.
- **A row someone else created or changed.** The task file says that it is ignored, not overwritten, and reported. What is built: it is not used, it is reported, and at a computed id it is replaced (the delete at the version read and the create at the same id, in one transaction); the new row starts empty and keeps, as ids and codes, what the old one held. The difference is deliberate and stays: a row's id is computed from its own key columns, so that id is where the pass keeps what it finds of that key. A row that is not at the id its own columns give is left as it is (L1, choice 9).

## For the next slices

**405m (showing).**
1. What may be shown: `RenewalFindingRow.IsReadyToShow` and `IsShownByItself(today, alert open)`; for Task findings the same two on `RenewalTaskFindingRow`.
2. The alert states are on the run-state row. Its numbers are the running pass's: read them with `IsComplete`.
3. A Task finding names the Task and no right. It is for the rules administrator.
4. The findings that name open Tasks after a decision not to pay, and periods with an earlier closed Task, go only to people who may read the right.
5. The seven codes of L3b are findings of the right as a whole. `no_completion_action` with the reason `later_period_stands` can be shown as one group: nothing waits for it. `no_completion_action`, `completion_action_without_run` and a `renewal_run_failed` without a period have no due date, so they are never "due soon".
6. `renewal_run_failed` and `completion_action_without_run` name an Action in `sprk_taskid`; what the reader of the finding opens is that row.
7. `MigrationGuardConsumers.baseline.txt` has the check as "not a consumer" because it tells nobody. Showing something changes that.

**405o (starting).** `RenewalSlotResult.ToStart` says which periods would be started; the page answer has it, the table only the state. Raise is the mode to act on, behind the renewal switch, inside the 10 minutes of a tick and after the page is recorded. None of L3b's findings is a reason to start: a period with `no_period_claim` or `no_completion_action` has an outcome, and what starts its next one is the completion Action, which this check does not make. A period to start whose last run failed has `run_not_applied` or `renewal_run_failed` beside it.

**Settings:** `Rules:RenewalCheck:Mode`, `DailyStartUtc` and `MissingSealAlertThreshold`. The coordinator turns the mode on after the table is there (see "Live commands").
