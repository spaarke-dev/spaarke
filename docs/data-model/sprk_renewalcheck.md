# sprk_renewalcheck (Renewal Check)

> **Project**: spaarke-rules-engine-r1, tasks 405l and 405m
> **Last Updated**: 2027-01-02
> **Status**: Specified and scripted. **Not live anywhere.** The live apply is a separate step, with the owner's go.
> **Script**: `scripts/rules/Deploy-RenewalCheckTable.ps1` (idempotent, additive; `-PlanOnly`, `-WhatIf`, `-Apply`, `-Verify`). Proof: `tests/scripts/Deploy-RenewalCheckTable.Tests.ps1` (in-memory Dataverse).
> **Reader and writer**: `RenewalCheckStore` (`src/server/api/Sprk.Bff.Api/Services/Rules/Sweeps/RenewalCheck/`). Its columns, kinds and lengths are in `RenewalCheckColumns`; `RenewalCheckColumnsTests` compares them with the script.

## Purpose

The daily renewal check compares the renewal period each right should have with what is stored for it (`RenewalComparison`, task 405k). This table keeps what the check needs from one pass to the next: what it remembers of each right and slot, when each finding was first seen, and how far the pass has come. It is a memory and a report, not a source of renewal facts: periods, outcomes and Tasks are read from their own tables on every pass.

## Ownership and access

| Item | Value |
|---|---|
| Ownership | **Organization-owned** |
| Create, Write, Delete | The BFF application user only; no user role. Registered in `RecordTableRules` as a writer-only table (`CreatedOnlyByItsWriter`), so every generic create, update and delete path refuses it |
| Read | **System Administrator only** |
| Endpoints | None returns the table |
| Roles | The script reads and changes no role |

## What it holds

**Ids, codes, dates and counts only** (ADR-015): no name, reason text, free text or amount. Every column is one of six kinds, and the writer refuses a value its kind does not hold.

| Kind | Column type | Holds |
|---|---|---|
| Id | Text 36 | A row id in D form. Text and not a lookup, because a lookup also returns the target's name, and changes the row when the target is deleted |
| Code | Text of a stated length, at most 100 | A stable code, a version or a fingerprint: letters, digits and `_ . : / + -`, no space |
| Choice | Local choice | One of the listed values |
| Whole | Whole number from 0 | A count or a period number |
| DateOnly | Date only | A date |
| DateTime | Date and time | An instant, to the second |

The primary name `sprk_name` (text 100) is the row's own id.

## Rows

Each row's id is computed from what the row is about, so the same thing is always the same row and the primary key keeps it unique. There is no alternate key.

| `sprk_kind` | One row for each | The id is computed from |
|---|---|---|
| Slot | Right, slot and design item: the remembered period, the state, the inputs fingerprint, and what tasks 405o and 405p keep | Right, slot, design item |
| Finding | Finding of a right and slot | Right, slot, design item, finding code, period, through period, stored and expected through period, member; and the Task or renewal row for a code that is said once for each |
| Accepted date | Due date a person set on a Task that was shown and is accepted | Right, slot, design item, Task |
| Task finding | Open engine Task whose seal is not verified and that no finding of a right names, from the walk over all open engine Tasks. It names the Task and no right | Task |
| Run state | One for the environment | Fixed |
| Office count | Office with rights no renewal rule covers | Office code |
| Identity alert | Application identity | The alert and the current identity |
| Finding Task | Right with a Task that shows its findings to a person: the Task, how often it was made, its state (`making`, `made`, `quieted`), the hash of the text written last, who the check assigned it to and who the last answer is about | Right |
| Finding line | Line of that Task: right, period and which Task of the period, never the kind of finding. The date it shows, its state (`shown`, `quiet`, empty when it is gone) and until when it is quiet. No period and no member: the line about the right as a whole | Right, period, member |

A finding that a pass no longer has keeps its row with no first-seen date and 0 passes. When it comes back it is a new finding with a new first-seen date. A finding that differs in one part of its id is another finding.

A Task finding keeps its row when the code changes: the new code is a new finding with a new first-seen date. A walk that did not see the Task as not verified clears the row: it stays, with no code and no first-seen date.

The reason, the dates and the passes are not part of a finding's id. A slot row whose slot is empty is about the right as a whole.

A right that could not be checked has the state `could_not_check` with the reason on its slot row with an empty slot; its other rows stay as they are. When that row says so already, it is a finding too. The row also keeps the start of the pass, so the next tick finds the right and asks it again, and in First Seen On the start of the first pass that could not check the right. Only a complete check of the right empties that; another reason, release or planner does not. A pass that did not find the row of the right's family moves it on by the time since the pass before, and begins none, so those days are not counted. First Seen On alone does not make a row a finding: a reader also asks for the row kind Finding or Task Finding. On a row with a slot the same state, with the reason `renewal_check.task_not_placed`, says that a Task of the period could not be placed at a right, so whether something is absent is not known; the finding of that Task tells a person. That is the only reason that is said of one period alone: with any other the right counts as not checked.

The inputs fingerprint of a slot row is written only by a tick that decides what to start (mode Raise with the renewals switched on). While nothing can be started a change of the inputs stays a change, and the first tick that decides compares it. A fingerprint of another planner number is not comparable and is asked about in the same way.

Reason Code of the run state has one written form, `renewal_check.memory_unavailable:{number}` with a number from 1. Any other text there is kept as it is, is no reason of anything, and counts as "the number can't be told", which is a case of the alert.

## Reading and writing

- **Only what differs is written**, on the version that was read. Everything for one right is one transaction, because a finding about the right as a whole belongs to each of its slots.
- **A row is used only when this application created it and last modified it**, and it is at the id its own columns give. Any other row is reported and not used.
- **Replacement.** A row at a computed id that a successful read shows someone else created or changed is replaced, once the identity question of the tick is answered "not changed": deleted at the version read and created again at the same id, in one transaction. The new row starts empty and keeps the creator, the last modifier, the version and the state and finding codes of the row it replaced.
- **The identity question** (`RenewalCheckIdentity`) is asked at the start of every tick. "Changed" stops the check and keeps one alert row for the current identity.
- **The state of the pass** is written after each page, on the version that was read. A row that another writer changed meanwhile is not written over, and the tick ends.
- **The alert states are on the run-state row**: the missing seals (`sprk_sealalert`, with the two counts, the periods due soon, the earliest due date and the Tasks with no known period) and the rows that were not the application's own (`sprk_countignored`, `sprk_countreplaced`; each new row names what it replaced). The numbers are those of the pass so far: they are complete when `sprk_passendedon` is set and `sprk_sealcheck` is Checked.
- **System alerts.** After a complete pass in mode Raise, with `Rules:IpRenewals:Enabled`, the check raises `rules:renewal-check-look` when it found something for an administrator, also a right that it could not check for 3 days, and `rules:renewal-findings-unassigned` with `sprk_countfindingunassigned`. The job `system-alert-sweep` reads only `sprk_passstartedon`, `sprk_passendedon`, `sprk_firsttryon` and who wrote the row, for `rules:renewal-check-not-finished`. See the [monitoring guide](../guides/MONITORING-AND-ALERTING-GUIDE.md).
- **Active and inactive rows are read alike.** The check never sets a row inactive.

## Fields

### What the row is about

| Display name | Logical name | Type | Description |
|---|---|---|---|
| Row Kind | `sprk_kind` | Choice (local) | What the row is: what is remembered of one right and slot, one finding, one accepted due date, one finding on a single Task, the state of the pass, the count of one office, the alert about the application identity, the Task that shows a right's findings, or one line of that Task. Slot 100000000, Finding 100000001, Accepted date 100000002, Task finding 100000003, Run state 100000004, Office count 100000005, Identity alert 100000006, Finding Task 100000007, Finding line 100000008. |
| Right Id | `sprk_rightid` | Id (text 36) | The right the row is about. Empty on the rows of the pass, and on a finding whose right is not known. |
| Slot | `sprk_slot` | Code (text 100) | The renewal slot code. Empty when no slot is expected for the right. |
| Design Item Id | `sprk_designitemid` | Id (text 36) | The design item of the right the result is about. Empty when it is about the right as a whole. |
| Finding Code | `sprk_findingcode` | Code (text 64) | The stable code of the finding. Empty on every other row. |
| Period | `sprk_period` | Whole number from 0 | On a Slot row the period remembered as expected; on a finding the period it is about, the first one when it is about several. |
| Through Period | `sprk_throughperiod` | Whole number from 0 | The last of the consecutive periods a finding is about; empty when it is about one. |
| Stored Through Period | `sprk_storedthroughperiod` | Whole number from 0 | The last period the stored renewal row covers, on a finding that compares the periods covered. |
| Expected Through Period | `sprk_expectedthroughperiod` | Whole number from 0 | The last period the rules give, on a finding that compares the periods covered. |
| Member | `sprk_member` | Code (text 32) | The member code of the period the finding is about; empty when it is the whole period. |
| Task Id | `sprk_taskid` | Id (text 36) | The Task, Action or renewal row a finding or an accepted date is about; on a Slot row the Task last seen for it. |

### What the check found

| Display name | Logical name | Type | Description |
|---|---|---|---|
| Check State | `sprk_checkstate` | Code (text 64) | The code of what the last pass concluded for the slot; on a Finding Task or Finding line row its own state. |
| Reason Code | `sprk_reasoncode` | Code (text 100) | A stable code that says more about the state or the finding. A code, never text a person typed. On the run state: `renewal_check.memory_unavailable:` and the number of the rights that this pass could not check and has no row of; empty when there is none. |
| Due Date | `sprk_duedate` | Date only | The date that counts: the expected due date, or on a finding of a passed period the last day it can be paid; on a Finding line row the date the line shows. |
| Stored Date | `sprk_storeddate` | Date only | The due date stored on the row or Task a finding or an accepted date is about. On a Slot row: the due date of the abandoned period a start is decided for, when nothing else is expected of the slot; Due Date is then empty. |
| First Seen On | `sprk_firstseenon` | Date and time (UserLocal) | The start of the pass that first saw the finding. Empty when the last pass did not see it. On a Slot row with an empty slot: the start of the first pass that could not check the right, empty after a complete check. |
| Passes Seen | `sprk_passesseen` | Whole number from 0 | 0 when the last pass did not see the finding, 1 after the first pass that saw it, 2 once a pass that started at least an hour later saw it too. Not counted further. |
| Inputs Fingerprint | `sprk_fingerprint` | Code (text 32) | The fingerprint of the inputs the slot was last planned from. On a Finding Task row: the hash of the text written last. On the run state: the recorded start of sealing that the check saw last, as a UTC time (`2026-11-01T08:00:00Z`). |
| Fingerprint Planner Number | `sprk_fingerprintplanner` | Whole number from 0 | The planner number the inputs fingerprint was computed with. |

### What tasks 405o and 405p keep on the slot row

The walk decides what each slot would start and keeps it in the transaction that records the slot. A later step of the tick, or a later tick, reads the slots whose kind is `evaluate`, `resend`, `check_pass`, `started` or `unread`, decides again on fresh reads, and writes `started` with the run, the time and the count, on the version it read, before it submits the evaluation.

When a right cannot be decided about, its slots that a later tick acts on get the kind `unread`, and their rows are written also when they say so already. The last run, the last attempt and the attempts stay. Starts are made in the order of their due dates; the rights with an `unread` slot come after them, the one whose row was written longest ago first.

What a person has to decide is a finding of the check itself, with the finding code `start_needs_person` and the code of the decision in Reason Code.

The decision of a standing instruction is compared too. `standing_differs` is the state of a slot whose period holds another decision than today's instruction makes: one check pass is started for it. Nothing is started, and a person decides, with these start codes: `rules.check.standing_kept` (IP keeps the decision, because the payment is under way or the abandonment can't be taken back), `rules.check.standing_not_told` (whose decision it is, or which one, can't be told; also a payment step that IP has no name for, whoever decided, an instruction's decision to pay without a payment step, when today's instruction is another one, and a payment under way before a period that was not paid, for which today's plan says no decision) and `rules.check.open_work_not_told` (whether an abandoned period has open work can't be told, and today's instruction still abandons it). An abandoned period without its closed record and without open work is the finding `abandoned_without_record`, and one check pass is started for it. For a period that a person abandoned the Decision Record of that very decision is the record: the same renewal row, person and moment, checked as IP checks it. Every pass looks for it again. Without such a record the period is the finding, and a person decides; while the Decision Records can't be read the right counts as not checked, and the finding stays as it was.

An attempt counts for one change of the inputs: when an instruction returns to an earlier value after a run with other inputs was applied, the next check pass has a number of the same fingerprint that no run has, and a new count begins. So there are at most three attempts since the last run with other inputs was applied, one a day for a slot. A start that left no run is an attempt too; its key may be used once more, because it asks the same question and has the same run. The row keeps one count: once a start for other inputs is made once more, the count is theirs. When today's instruction decides otherwise than an abandoned period holds, the changed instruction gets its one pass, whatever keeps the period's record from being made. Otherwise, for a period without its record the finding stays with its reason, and nothing is started and no attempt is used, while the row that kept the record from being made is there. The next pass is made on the day after that row is gone or closed, at most three times; then the finding is `start_needs_person` with `rules.check.attempts_used`.

Nothing is started for an abandonment that IP keeps or that has lapsed. When its last day to pay has passed, or the payment of a period is under way, the finding stays. When a later period that the check judges itself has ended (it was paid while the right is open, or abandoned) and the same pass compared everything of the right, or a verified reinstatement left the period behind, nobody can change the decision any more: there is no finding, and the log has the period with its right (event 50585, `LeftOut`).

A renewal decision needs the right's family. While it is not known, a period that lacks something has the start kind `wait` with the start code `rules.check.family_unknown`, and while a period of the right is expected or open the right has one finding with the finding code `right_family_unknown`. It is about the whole right, so Period and Member are empty; its Due Date is that of the first period. Both go with the first pass that finds the family.

| Display name | Logical name | Type | Description |
|---|---|---|---|
| Attempts | `sprk_attempts` | Whole number from 0 | How often a start was made once more for what Attempts Of says: a failed run sent again, or a start that left no run (task 405o). A run that ended because the right's family was not known is not counted. Every other attempt is read from the runs. Written before the start is made. |
| Attempts Of | `sprk_attemptsof` | Code (text 100) | What the attempts are counted for: planner number, period and fingerprint, as they begin a check pass key, the Action, and the run the count began after, as the first 8 hex digits of the id of the last run that was applied to the period with other inputs, or `none` (task 405o). 88 characters at most. The count holds only while all of it is the same; a text of another form counts nothing. |
| Start Kind | `sprk_startkind` | Code (text 16) | What the check decided about a start for the slot: `evaluate`, `resend`, `check_pass`, `started`, `wait`, `show`, or `unread` when it could not be decided (task 405o). Empty when there is nothing to start. |
| Start Code | `sprk_startcode` | Code (text 100) | The stable code that says why the slot waits or is shown (task 405o). |
| Start Run Id | `sprk_startrunid` | Id (text 36) | The id of the run that a decided start makes or takes up again (task 405o). Empty once it is started. |
| Last Run Id | `sprk_lastrunid` | Id (text 36) | The id of the run the check started last for the slot (task 405o). |
| Last Attempt On | `sprk_lastattempton` | Date and time (UserLocal) | When the check last started an evaluation (task 405o). |
| Acknowledged Period | `sprk_ackperiod` | Whole number from 0 | The period a person acknowledged (task 405p). The right is the row's own. |
| Acknowledged By | `sprk_ackby` | Id (text 36) | The systemuser id of the person who acknowledged it (task 405p). An id, never a name. |
| Acknowledged On | `sprk_ackon` | Date and time (UserLocal) | When it was acknowledged (task 405p). |
| Acknowledged Grace Date | `sprk_ackgracedate` | Date only | The grace date the person acknowledged (task 405p). |

### The finding Task and its lines

| Display name | Logical name | Type | Description |
|---|---|---|---|
| Finding Task Id | `sprk_findingtaskid` | Id (text 36) | On a Finding Task row: the Task that shows the findings of the right to a person. |
| Finding Generation | `sprk_findinggeneration` | Whole number from 0 | On a Finding Task row: 1, and one more each time the finding Task was deleted. |
| Finding Assignee | `sprk_findingassignee` | Id (text 36) | On a Finding Task row: the contact id the check assigned the Task to. An id, never a name. |
| Finding Assignee Asked | `sprk_findingasked` | Id (text 36) | On a Finding Task row: the contact id the last answer is about. Empty when there is no answer, and it is then asked again. |
| Quiet Until | `sprk_quietuntil` | Date only | On a Finding line row: the day a line that is quiet after a cancel comes back. |

These rows are written only in mode Raise with `Rules:IpRenewals:Enabled` on. The Task itself is an ordinary `sprk_event` Task about the right, with a fixed text; the kind of a finding is kept here and is not on the Task. The check writes the Task only when the id stored here, the Task's own mark (`sprk_closuregroup`), its creator and its right all agree.

### What a replaced row held

| Display name | Logical name | Type | Description |
|---|---|---|---|
| Replaced Row Creator | `sprk_replacedcreator` | Id (text 36) | On a row that replaced another at the same id: the systemuser id of the creator of the row it replaced. |
| Replaced Row Modifier | `sprk_replacedmodifier` | Id (text 36) | On a row that replaced another: the systemuser id that last modified the row it replaced. |
| Replaced Row Version | `sprk_replacedversion` | Code (text 32) | On a row that replaced another: the row version of the row it replaced. |
| Replaced Row State | `sprk_replacedstate` | Code (text 64) | On a row that replaced another: the check state code the replaced row held. |
| Replaced Row Finding | `sprk_replacedfinding` | Code (text 64) | On a row that replaced another: the finding code the replaced row held. |

### The state of the pass

| Display name | Logical name | Type | Description |
|---|---|---|---|
| Pass Started On | `sprk_passstartedon` | Date and time (UserLocal) | When the pass started. Run state and office counts; on a Slot row with no slot the pass that could not check the right last, on a Task finding the last pass that saw it. |
| Pass Ended On | `sprk_passendedon` | Date and time (UserLocal) | When the pass was complete; empty while it is not. |
| First Try On | `sprk_firsttryon` | Date and time (UserLocal) | When the first try since the last complete pass started; a pass that starts again keeps it. Empty when the last pass is complete. |
| Right Position | `sprk_rightposition` | Id (text 36) | The id of the last row the walk over rights has done in this pass; empty at its beginning. |
| Right Walk Done On | `sprk_rightwalkdoneon` | Date and time (UserLocal) | When the walk over rights was complete in this pass; empty while it is not. |
| Task Position | `sprk_taskposition` | Id (text 36) | The id of the last row the walk over open engine Tasks has done in this pass; empty at its beginning. |
| Task Walk Done On | `sprk_taskwalkdoneon` | Date and time (UserLocal) | When the walk over open engine Tasks was complete in this pass; empty while it is not. |
| Action Position | `sprk_actionposition` | Id (text 36) | The id of the last row the walk over Actions has done in this pass; empty at its beginning. |
| Action Walk Done On | `sprk_actionwalkdoneon` | Date and time (UserLocal) | When the walk over Actions was complete in this pass; empty while it is not. |
| Count Planned | `sprk_countplanned` | Whole number from 0 | In this pass: how many rights and slots planned. |
| Count Equal | `sprk_countequal` | Whole number from 0 | In this pass: how many rights and slots whose stored period agrees. |
| Count To Start | `sprk_counttostart` | Whole number from 0 | In this pass: how many periods to start. |
| Count To Show | `sprk_counttoshow` | Whole number from 0 | In this pass: how many findings to show. |
| Count Could Not Plan | `sprk_countcouldnotplan` | Whole number from 0 | In this pass: how many rights and slots that could not be planned. |
| Count Could Not Check | `sprk_countcouldnotcheck` | Whole number from 0 | In this pass: how many rights that could not be checked. |
| Count No Rule | `sprk_countnorule` | Whole number from 0 | In this pass: how many rights no renewal rule covers: of the pass on the run state, of one office on an office count. |
| Count Rows Ignored | `sprk_countignored` | Whole number from 0 | In this pass: how many rows that were not used. |
| Count Rows Replaced | `sprk_countreplaced` | Whole number from 0 | In this pass: how many rows of this table that were replaced. |
| Count Completed Natively | `sprk_countnative` | Whole number from 0 | In this pass: how many Tasks completed without the engine. |
| Count Acknowledged | `sprk_countacknowledged` | Whole number from 0 | In this pass: how many acknowledged periods (task 405p). |
| Count Seal Mismatch | `sprk_countsealmismatch` | Whole number from 0 | In this pass: how many engine Tasks whose seal does not match. |
| Count Before Seal | `sprk_countbeforeseal` | Whole number from 0 | In this pass: how many engine Tasks made before sealing started. |
| Count No Seal | `sprk_countnoseal` | Whole number from 0 | In this pass: how many engine Tasks that have no seal. |
| Count Missing Seal Due Soon | `sprk_countsealduesoon` | Whole number from 0 | In this pass: how many periods due within 30 days among the Tasks whose seal is missing. |
| Count Missing Seal No Period | `sprk_countsealnoperiod` | Whole number from 0 | In this pass: how many Tasks whose seal is missing and whose period is not known. |
| Count Finding Tasks Made | `sprk_countfindingmade` | Whole number from 0 | In this pass: how many finding Tasks were made. |
| Count Finding Tasks Reopened | `sprk_countfindingreopened` | Whole number from 0 | In this pass: how many finding Tasks were opened again. |
| Count Finding Tasks Closed | `sprk_countfindingclosed` | Whole number from 0 | In this pass: how many finding Tasks were closed because nothing is left. |
| Count Finding Tasks Not Own | `sprk_countfindingnotown` | Whole number from 0 | In this pass: how many rights have a row at the finding Task's id that is not the check's own Task; nothing was written there. |
| Count Finding Tasks Without Owner | `sprk_countfindingnoowner` | Whole number from 0 | In this pass: how many finding Tasks were not made because no owner was given. |
| Count Finding Tasks Not Done | `sprk_countfindingnotdone` | Whole number from 0 | In this pass: how many rights whose finding Task could not be brought up to date; the next pass tries again. |
| Count Finding Lines Quiet | `sprk_countlinesquiet` | Whole number from 0 | In this pass: how many finding lines are quiet after a cancel. |
| Count Assignees None | `sprk_countassigneenone` | Whole number from 0 | In this pass: how many finding Tasks have nobody they could be assigned to. |
| Count Assignees Refused | `sprk_countassigneerefused` | Whole number from 0 | In this pass: how many finding Tasks were not assigned after a definite answer about the person. |
| Count Assignees Not Answered | `sprk_countassigneenotanswered` | Whole number from 0 | In this pass: for how many finding Tasks it could not be found out who they are assigned to; the next pass asks again. |
| Count Finding Tasks Unassigned | `sprk_countfindingunassigned` | Whole number from 0 | In this pass: how many open finding Tasks are assigned to nobody. |
| Missing Seal Earliest Due | `sprk_sealearliestdue` | Date only | The earliest due date among the periods whose Task has no seal. |
| Seal Check | `sprk_sealcheck` | Choice (local) | Whether every seal the pass asked for could be checked. Not checked: the start of sealing could not be read. Not checked 100000000, Checked 100000001. |
| Missing Seal Alert | `sprk_sealalert` | Choice (local) | Whether the alert about Tasks with no seal is open. Not raised 100000000, Raised 100000001. |
| Oldest Unchecked Right | `sprk_oldestuncheckedright` | Id (text 36) | Of the rights the pass could not check, the one that is a finding for longest. |
| Mode | `sprk_mode` | Choice (local) | The mode the pass ran in. Off 100000000, Report only 100000001, Raise 100000002. |
| Release | `sprk_release` | Code (text 100) | The id of the rules release the pass used. |
| Office Code | `sprk_officecode` | Code (text 20) | On an office count: the office the count is for. |
