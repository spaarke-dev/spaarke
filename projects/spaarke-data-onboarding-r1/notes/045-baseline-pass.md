# Task 045: the baseline pass of a batch

## Part 045a: codes on a lookup column

A rule of the trigger policy can test a code on a column that is a lookup to a reference table. Validation, the bulk writer's Don't Monitor stamp and the baseline pass give the same answer. The handler of the pass is part 045b, below.

### What is stored

The canonical policy gets one optional section, which sorts first:

```json
"codeColumns": { "sprk_matter": { "sprk_mattertype": { "column": "sprk_code", "table": "sprk_mattertype_ref" } } }
```

- It holds exactly the lookups that a rule tests: `in`, `notIn`, and `statusIn` when the status column is a lookup. The approved hash covers it.
- A policy that tests no lookup has no section. Its text and hash are as they were. The schema version stays 1.
- The codes of such a rule are stored as the reference table spells them, trimmed. Two codes of a rule that become the same both stay, as two equal codes in a document do.
- The table and the match column come from the code list of the batch's mapping version that fills the column. An operator's document may have the section; it must then name the same place.

### The fact

`RowFacts.FromValues` is the one conversion, and the caller hands in the texts it read (`ReferenceTexts`). For a lookup that `codeColumns` names there are three answers:

| The row's value | Fact |
|---|---|
| a lookup to a row with a text, active or not | the trimmed text; compared exactly |
| empty | missing: no rule on it holds |
| a lookup to a row that is not there or has a blank text, a lookup without an id, or a value that is no lookup | unreadable: the caller's exception |

### Who refuses what

| User | When | What |
|---|---|---|
| Parser (`TriggerPolicyValidator`) | every parse | a section it can see is wrong. It does not know that a column is a lookup, so it does not ask for a missing one |
| Validation (`PolicyStep`) | makes the policy | the metadata both ways, the mapping's place, the type, each code. The report is blocked, with `ONBOARDING_TRIGGER_POLICY_INVALID` and the codes below |
| Validation | each accepted row | an unreadable lookup: the row is in `undecided` and the report is blocked |
| Bulk writer | before any write | a tested lookup without its section, or an unreadable one: `dont-monitor-fact-unreadable`, the whole request |
| Baseline pass | every call, before anything is evaluated | the metadata both ways, the proof of secured columns, each code |
| Baseline pass | a row of the batch | an unreadable lookup: the policy fails (`policy_failed`) and nothing is written for it |

Codes of the trigger policy:

| Code | Meaning |
|---|---|
| `trigger-policy-code-column-not-tested` | `codeColumns` names a column that no rule tests |
| `trigger-policy-code-column-missing` | a tested lookup has no entry |
| `trigger-policy-code-column-mismatch` | an entry for a column that is no lookup to the stated table; a match column that is no text column, or a table without a state; an entry that differs from the mapping |
| `trigger-policy-code-type-unsupported` | a code is tested on a column whose type has none, or whose type is not known |
| `trigger-policy-code-list-missing` | no code list of the mapping fills the tested lookup |
| `trigger-policy-code-lists-differ` | the code lists that fill it have different tables or match columns |
| `trigger-policy-code-not-found` | a code names no active row; in the pass also one that the row spells otherwise |
| `trigger-policy-code-ambiguous` | a code names more than one active row, without regard to letter case |

Other faults of the section have the parser's existing codes (`-unknown-column`, `-wrong-kind`, `-missing-property`, `-unknown-property`, `-duplicate-property`, `-invalid-value`).

Reasons of a refused pass:

| Reason | Meaning |
|---|---|
| `code_column_not_comparable` | a tested lookup without its entry, or a type without a code |
| `code_column_mismatch` | `trigger-policy-code-column-mismatch` |
| `policy_column_not_proven` | a column that a live rule tests (code, status or date) or a match column is field-secured, and no field security profile grants this connection Read on it. Also when the metadata does not say whether it is secured, or the proof cannot be read |
| `code_not_resolved` | a code is not exactly one active row with exactly the stored spelling |

Errors and log lines name tables, columns, rules and the place of a code in its list, never a code or a record's value.

### Types

One set of types has a code: choice, state, status, text and memo, and a lookup with its entry. Validation and the pass use the same check (`TriggerPolicyCodeColumns.CheckColumnsAsync`).

A boolean, a decimal and a whole number have one code in validation and in the writer, which is tested per type. An id column takes no value from a load. No table has a code column of these four, so a rule on one blocks the report.

### Reads

- Validation streams the accepted rows of a table once more when the policy tests a lookup of it, and then reads the reference rows they name.
- The writer reads the texts once for a request, for its own ids, and only for lookups that a rule for the stamp tests. The connection is the one it reads with otherwise.
- The pass reads them for the rows of the batch and keeps them for the call.
- All of them ask for 500 values in a query and follow every page.

### Known limits

- A reference row whose text starts with spaces is not found by its code: Dataverse compares the stored text. Validation reports the code as not found. For the same reason a second active row that differs only by such spaces is not seen as a duplicate; both rows have the same fact.
- The writer does not resolve the codes again. When the text of a reference row changes between validation and load, the rule no longer matches it, and the pass refuses the policy (`code_not_resolved`) after the rows are written.
- The key column of a reference table is its name with `id`, as for every table here.
- A table that the batch does not load can be named in a custom policy. A rule on a lookup of it has no code list and is invalid.

### Component justification (CLAUDE.md section 11)

| New surface | Existing | Extension | Cost of doing nothing |
|---|---|---|---|
| `codeColumns` with `TriggerPolicyCodeColumn` | the `columns` section gives a kind only | a kind has no place for a table and a column, and the hash of every policy would change | nobody knows which text a code is |
| `TriggerPolicyCodeColumns` | `TriggerPolicyValidator` is pure | its callers use it without a connection | validation approves what the pass refuses |
| `ReferenceTexts`, `ReferenceRows` | the job's `CodeListTranslator` reads the id of a text | the writer and the BFF cannot reference the job | three readings of one code |
| `ImportTriggerPolicy.ColumnsTestedBy` | a private copy in `SignalBaseline` | moved, not added | two answers to which columns a rule tests |

### Tests and proofs

`ReferenceCodeCase` is the one set of cases for a code on a lookup; both test projects compile it, and validation, the writer and the pass judge each case.

Each line is a change that was made, tested and taken back.

| Point | Broken | Tests that failed |
|---|---|---|
| 3 | A tested lookup without its section passes `CheckColumnsAsync` | `ALookupWithoutItsPlace_IsRefusedWhenARuleTestsIt`, `Baseline_ARuleThatTestsACodeOnALookupWithoutItsCodeColumn_IsRefused` (2) |
| 3 | An entry for a column that is no lookup passes | `ADocumentThatNamesItsOwnPlace_NamesTheMappings`, `Baseline_ACodeColumnThatIsNotWhatThePolicySays_IsRefused` ("a customer") |
| 3 | The lookup's table is not compared | `ACodeThatCannotBeBound_MakesThePolicyInvalid`, `Baseline_ACodeColumnThatIsNotWhatThePolicySays_IsRefused` ("a lookup to another table") |
| 6 | Unreadable becomes missing | 18: the shared cases "row gone", "no text" and "blank text" of the writer, the pass and validation, and three more |
| 6 | The id is the fact | 36, in all three users |
| 6 | Only an active row gives a text | 16, in all three users |
| 8 | No proof of secured columns | 7: `Baseline_ASecuredColumnOfALiveRule_NeedsItsProof`, `Baseline_AProofThatCannotBeRead_IsRefused` |
| 8 | The codes are not resolved again | 7: `Baseline_ACodeThatIsNotExactlyOneActiveRow_IsRefused`, `Baseline_ACodeWhoseRowIsSwitchedOffBetweenTwoCalls_IsRefusedInTheSecond` |
| 8 | The spelling is not compared | 1: `Baseline_ACodeThatIsNotExactlyOneActiveRow_IsRefused` ("other letters") |

## Part 045b: the pass of a batch

Task 062 starts a pass and confirms its result. This part builds what runs between: one queue message a page, until a call that began at the first policy counts N and M. No route and no caller is built here.

### The run

- A pass is one stage run of the stage `baseline` on `sprk_processingjob`. It is no stage of `ImportBatchStageStarts.Stages`, so no start route takes it. Statuses: Queued, Running, Completed or Failed.
- Its state is the progress in `sprk_result` (`ImportBatchBaselineProgress`): the last page that is done, how many Signals were written, the times, the open call and, at the end, the numbers and their file. Ids, codes, numbers and times only.
- Every write to the run is conditional on its row version. A message that loses reads again and decides again.
- Payload of a page (`OnboardingBaselinePage`): `RunId`, `BatchId`, `PolicyHash`, `Page`, `Cursor`, `Attempt`, `WaitingSince`. Key: the run and the page. A copy has the same key; the page's mark on the run ends it, not the queue.

### One message

1. Read the run. It has ended, or the page is done: nothing to do.
2. The numbers of an earlier delivery are on the batch already: complete the run.
3. The cap is set.
4. The batch is in Baselining, and the hash of its policy, its stored hash and the hash in the message are the same.
5. `sprk_releasedby` is set, is the person of the run, and is an enabled person, never an application user. Asked again just before the file.
6. The nightly run starts in less than 30 minutes: the same page again, 5 minutes after that start.
7. Note the start of the call, then call `SignalBaseline.BaselineBatchAsync`.

| Answer of the call | What follows |
|---|---|
| Completed, from the first policy on | the finish |
| Completed, from a cursor | the next page, from the first policy, only to count; at most 5 of these |
| More | the next page, from the cursor |
| Busy | the same page in 5 minutes; it uses no attempt |
| Failed, `ran_too_long`, something written | the next page, from the cursor |
| Failed otherwise, or an exception | the same page in 5 minutes, as its next attempt; 5 attempts |
| Refused | the end |

At the end of a page the nightly run is looked after first, then the next page is sent, and only then the page is marked done. A process that stops in between repeats a step and leaves none out.

### The finish

1. The numbers and the id and hash of the file are noted on the run.
2. The file is stored under the batch (`ImportReport`, for the person who releases).
3. N, M and the time are stored on the batch, on the row version that was counted (`ImportBatchStore.RecordBaselinePassAsync`).
4. The batch is read back. It holds these numbers: the run is Completed, with the new row version (`Numbers.RecordedVersion`). Otherwise it ends as stopped.

The batch stays in Baselining. A page that is repeated after step 3 does step 4 only. A page that is repeated between step 2 and 3 counts again: equal numbers give the same file, with the time of the first call; other numbers give a new file, and the run names only that one.

The file is JSON: `schemaVersion`, `batchId`, `runId`, `policyHash`, `batchVersion`, `countedOn`, `n`, `m`, `refused`, `passedOver` (policy codes), `pastDue` and `liveButBaselined` (policy code, table and id of each). M covers every record, not only those of the batch. N and M can hold the same hit.

### Ends of a run

| Code | When |
|---|---|
| none (Completed) | the counts are on the batch |
| `ONBOARDING_BASELINE_NOT_CONFIGURED` | `OnboardingAdmin:BaselineCap` is not set |
| `ONBOARDING_BATCH_WRONG_STATE` | no such batch, or it is not in Baselining; nothing was written |
| `ONBOARDING_TRIGGER_POLICY_CHANGED` | the policy is not the one of the pass; nothing was written |
| `ONBOARDING_BATCH_CHANGED` | the batch changed during a call that had written nothing |
| `ONBOARDING_BASELINE_STOPPED` | one of these three after Signals were written, or between the count and its storage |
| `ONBOARDING_BASELINE_NO_PERSON` | step 5 |
| `ONBOARDING_BASELINE_COUNT_LIMIT` | 5 calls only to count were not enough |
| `ONBOARDING_BASELINE_BUSY` | a page waited for 12 hours |
| `ONBOARDING_BASELINE_TOO_LONG` | a call ran as long as it may and wrote nothing |
| `ONBOARDING_BASELINE_FAILED` | 5 attempts of a page failed |
| `ONBOARDING_BASELINE_MESSAGE_FAILED` | the message came to its last delivery |
| `ONBOARDING_BASELINE_NO_PROGRESS` | a person ended a silent run |
| `ONBOARDING_BASELINE_CODE_COLUMN_NOT_COMPARABLE`, `_CODE_COLUMN_MISMATCH`, `_POLICY_COLUMN_NOT_PROVEN`, `_CODE_NOT_RESOLVED` | the refusals of part 045a |
| `SIGNALS_DONTMONITOR_UNREADABLE` | the proof of the evaluation's reads was refused or failed |

The reason of the call is in `StopReason` of the progress. A release needs the newest run Completed and its counts on the batch (task 062; `ImportBatchStateMachine.BaselineConfirmed` checks the counts). The counts alone do not say it: `_STOPPED` and `_MESSAGE_FAILED` can follow after they were stored. Signals that were written stay; a new pass does not write them again.

A run can always end. What the messages do not end, a person can: `ImportBatchStageRuns.HasNoProgress` is true after 13 hours without a sign of life (the limit of waiting plus one hour), and `CloseOpenAsync` closes such a run, with that code only. Waiting for the nightly run and for another evaluation count toward the same 12 hours. A message that arrives later does nothing.

### The batch during a call

Nothing locks the batch. `SignalBaseline` reads it again before each policy, before the first write and before every 200 writes. Another status, hash or row version: nothing more is written, and the answer is Refused with `batch_changed` and the number written. A read that fails is Failed. The pass for one record (task 046) asks nothing.

Who else can touch a batch in Baselining:

| Who | Answer today |
|---|---|
| Load, and the start of any stage | refused (`ImportBatchStateMachine`, `OnboardingStageStartService`) |
| Trigger policy request, fallback team | refused (`ImportBatchStore`) |
| This handler | writes the batch's row once, with the counts |
| Rollback | the move is permitted, and there is no code for it; constraints are in 061 and 062 |

### The nightly run

- A start is skipped when it lies within a call of the pass that held the lease. That is every call whose answer is not Busy before the first policy. The start of the call is on the run before the call, its end after it. A call without an end counts up to the next message.
- The schedule and the switch are those of the job's definition. Switched off: logged, not started.
- The run is started through `ScheduledJobHost.TriggerNowAsync`, once for each skipped time (`CaughtUpTo`), before the next page is sent and before the run ends.
- It cannot start now: a delayed message (`OnboardingBaselineCatchUp`) tries every 5 minutes, for 12 hours, and then logs an error.
- Its result is read later: failed is an error in the log, still running is looked at again, and not found is a warning.

### Leftovers

`liveButBaselined` lists the hits that are live by the policy of this batch, whose latest Signal stands as Baselined, which no rule raises now, and of which the subject or a witness is a row of this batch. They are listed only. The list does not hold:

- a row that is no hit today;
- a row of a policy that is switched off, or that no pass evaluates here.

When such a row is a hit later, the planner treats it as any Baselined one:

| Lane | It raises |
|---|---|
| Decide, `Existence` and the like | only on a witness dated after the baseline |
| Decide, `Threshold` | only after the condition was seen false once, and then holds again |
| Do | only when its due date changed |

Otherwise it stays hidden, also after the release. Tests: `Baseline_ALeftoverThatIsNoHitNow_IsNotListed_AndRaisesLaterOnNewEvidenceOnly`, `Plan_DecideBaselined_RaisesOnlyOnAWitnessDatedAfterIt`, `Plan_DoBaselined_RaisesOnlyOnAChangedDate_WhateverTheEvidence`, `Run_ThresholdBaselined_RaisesOnlyAfterItWasSeenClearedAndCrossesAgain`.

### Settings

| Setting | Meaning |
|---|---|
| `OnboardingAdmin:BaselineCap` | the most Signals one call writes. No default: without it no pass runs. It is chosen from a measurement, so that a call ends well within its time limit. Must be above 0 |

### Known limits

- Rules that are changed, or flags that are cleared, after the count and before the release are not in N and M (041).
- A message that is lost during a call over the start of the nightly run, in a run that a person then ends: that nightly run is not made up for. The next night evaluates the same records.
- The result of a started run is known only to the process that ran it. After a restart it is logged as unknown.
- The run that makes up for a nightly one takes the lease, so the pages wait for it.
- A schedule that starts the nightly job more often than every 30 minutes leaves no time for a page. The pass then ends as busy.
- A file that an earlier delivery stored, and that the run does not name, stays under the batch.
- Two deliveries of one page at the same time can leave the noted start of a call open for longer. At most one more nightly run is started for it.

### Guards

- Only the pass writes the closed Signals, and only from `SignalBaseline`: `SignalBaselineRunGuardTests`.
- Who starts, closes and claims stage runs: `StageStartCallerGuardTests` and `StageForRunCallerGuardTests`. They cover condition K-c; no new guard was needed.
- Both job types have a line in `MigrationGuardConsumers.baseline.txt`.
- The resolution value: `Baselined_IsTheOptionOfThePackagedColumn` compares `SignalWriter.ResolutionBaselined` with the packaged column. It was there already.

### Placement and component justification (CLAUDE.md sections 10 and 11)

The pass runs in the BFF as an ADR-004 queue handler: the Signal rules, their writer and the nightly job are there. No hosted service, no timer, no package.

| New surface | Existing | Extension | Cost of doing nothing |
|---|---|---|---|
| `OnboardingBaselinePassJobHandler` | `SignalEvaluationTriggerHandler` evaluates one subject | it has no batch, no pages and no counts | a release has nothing to confirm, or raises a Signal for every old condition |
| `OnboardingBaselineCatchUp` | `ScheduledJobHost` skips a start whose lease is taken | only the holder of the lease knows that it was a pass; a job may not depend on the host (ADR-036) | a pass over midnight leaves the Signals of every record a day late |
| `ImportBatchStageRuns`: read, note and end of a baseline run | `CompleteAsync` is the job's, for the run its process adopted | the messages of a pass run in several processes | no state between two pages |
| `ImportBatchStore.RecordBaselinePassAsync` | `SetFallbackTeamAsync` | other columns and another status rule | no counts to confirm |
| `ISignalBaselineScope.MayWriteAsync`, `OfScopeAsync` | the batch is read once, at the start | added to the scope that exists | Signals are written for a batch that has changed |
| `OnboardingAdmin:BaselineCap` | none of the options limits a pass | an option in the section that exists | the size of a call is a guess in the code |

### Tests and proofs (part 045b)

`BaselinePassWorld` holds the batch, the run, the queue and the nightly job in memory, with the real handlers, stores, stored files and scheduler host. Only the call of the Signal baseline is a stand-in; `SignalBaselineTests` tests that one.

Each line is a change that was made, tested and taken back.

| Broken | Failed | Tests |
|---|---|---|
| The policy hashes are not compared | 3 | `ABatchThatIsNotTheApprovedOne_OrNoCap_EndsTheRunBeforeAnyCall`, `ABatchThatChangesAfterSignalsWereWritten_StopsThePass` |
| A page that is done runs again | 2 | `TwoDeliveriesOfOneLongPage_GiveOneNextPage`, `APageThatIsDone_IsNotDoneAgain` |
| A message of an ended run goes on | 1 | `AMessageOfAnEndedRun_DoesNothing` |
| No cap is a default cap | 1 | `ABatchThatIsNotTheApprovedOne_OrNoCap_EndsTheRunBeforeAnyCall` |
| No person check before the call | 7 | `WithoutItsEnabledPerson_ThePassDoesNotRun` |
| No person check before the file | 1 | `APersonWhoIsDisabledDuringTheCall_GetsNoFile` |
| The person need not be the one of the run | 2 | `WithoutItsEnabledPerson_ThePassDoesNotRun` |
| No margin before the nightly run | 2 | `NoCallStartsShortlyBeforeTheNightlyRun` |
| The call is not noted before it runs | 11 | `ANightlyRunThatACallMadeBeSkipped_IsStartedWhenThePassEnds`, `ANightlyRunThatCannotStartNow_IsTriedAgain_AndDoesNotHoldThePass` and 4 more |
| The batch is not read before a policy | 5 | `Baseline_ABatchThatChangesDuringTheCall_StopsIt_BeforeAnythingIsWritten`, `Baseline_ABatchThatCannotBeReadDuringTheCall_IsAFailure_AndNoChange` and 1 more |
| The batch is not read before the writes | 5 | `Baseline_ABatchThatChangesDuringTheCall_StopsIt_BeforeAnythingIsWritten`, `Baseline_ABatchThatCannotBeReadDuringTheCall_IsAFailure_AndNoChange` and 1 more |
| The batch is read before the first write only | 1 | `Baseline_ABatchThatChangesBetweenTwoGroupsOfWrites_StopsTheCall_WhichSaysHowManyItWrote` |
| The version that was counted is not compared before the file | 1 | `ABatchThatChangesAfterItWasCounted_GetsNoCounts` |
| The counts go on the version that is stored now | 1 | `RecordBaselinePass_OnAVersionThatIsNotTheStoredOne_WritesNothing` |
| The counts are stored in any status | 1 | `RecordBaselinePass_OutsideBaselining_WritesNothing` |
| A page after the counts calls again | 1 | `AStopAfterTheCounts_IsFinishedByTheNextDelivery_WithoutAnotherCall` |
| One file id for a run | 1 | `AStopBetweenTheFileAndTheCounts_LeavesFileHashAndCountsInAgreement` |
| The page is marked done before the next is sent | 13 | `NoCallStartsShortlyBeforeTheNightlyRun`, `AMessageThatCannotBeFinished_EndsTheRunAtItsLastDelivery` and 8 more |
| No look at the nightly run at the end | 9 | `ANightlyRunThatACallMadeBeSkipped_IsStartedWhenThePassEnds`, `ANightlyRunThatCannotStartNow_IsTriedAgain_AndDoesNotHoldThePass` and 3 more |
| A skipped start is made up for more than once | 1 | `ASkippedStartThatIsMadeUpFor_IsNotMadeUpForAgainByTheNextPage` |
| A nightly run that is switched off is started | 1 | `WithoutASkippedNightlyRun_NoneIsStarted` |
| The last delivery does not end the run | 3 | `AMessageThatCannotBeFinished_EndsTheRunAtItsLastDelivery`, `ARunWhoseProgressCannotBeRead_IsEndedAtTheLastDelivery` and 1 more |
| Waiting lasts a day | 1 | `APageThatWaitsTwelveHours_EndsThePass` |
| Fifty calls only to count | 1 | `APassThatMustCountTooOften_Ends` |
| An ended run takes notes | 7 | `NoteBaseline_WritesOnARunningRunOnly`, `EndBaseline_EndsAnOpenRun_InOneWrite` and 2 more |
| Any run counts as silent | 3 | `ARunThatNotedNothing_IsJudgedByItsOwnTimes`, `ARunWithoutProgress_IsOneThatWasSilentLongerThanAnyWait` |
| Any code closes a silent run | 1 | `ARunWithoutProgress_IsEndedWithItsOwnCodeOnly` |
| Leftovers that raise anyway are listed | 1 | `Baseline_ALiveHitThatRaisesAllTheSame_IsNotListed` |
| Leftovers of other batches are listed | 1 | `Baseline_ALiveHitThatStandsAsBaselined_IsListed_WhenARowOfItIsOfTheBatch` |
