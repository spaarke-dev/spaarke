# Task 042: start an import stage

Status 2026-12-30: plan agreed by uac-r2, with the conditions worked in below. The rules in the task file stay binding; this note says how they are met and lists the points where the plan differs (section 5).

## 1. What a start does

`POST /api/admin/onboarding/batches/{batchId}/stages/{stage}/start`. The body is empty, or `{ "voidApproval": true }`; no other member is accepted.

1. **Caller.** The filter with `OperateBatch`, as the policy route has it. An unknown batch and one the caller may not operate get the same 404.
2. **Rollback role.** While the migration user holds the rollback role, or when that cannot be read, or when the migration user is not configured: 409 `ONBOARDING_ROLLBACK_ROLE_HELD`.
3. **Batch.** Read once, with its row version. Its status must allow the stage (section 2).
4. **Runs.** Read after the batch. An open run of any stage of the batch is settled first (section 3), or refuses the start.
5. **Run.** `OnboardingStageRunCreator` creates the next attempt: Queued, with the caller as its person. On an Approved batch the run also names the voided approval: its Decision Record id, the two hashes and the mapping version.
6. **Batch write.** One write on the row version of step 3: the stager, and what the move clears (section 2). When it is lost, the run of step 5 is closed as Failed with a code of its own that says the batch was not changed by it, nothing is started, and the answer is 409 `ONBOARDING_BATCH_CHANGED`, which tells the caller to read the batch again and does not say that it is unchanged. The same holds for a version conflict that follows a write of our own.
   A request that finds the run of step 5 already there (the same person twice at once, or a create that was sent again) owns nothing: it writes nothing, closes nothing, starts nothing, and answers 409 `ONBOARDING_STAGE_ALREADY_RUNNING`. The 15-minute rule clears a run that nobody starts.
7. **Start.** The job's template is read, then one start is sent (section 4).
8. **Answer.** 202 with the run id, and the execution name when it is known.

## 2. Stages and statuses

Only the stages the job has can be started: `extract`, `profile`, `map`, `validate`. A later stage adds its own row to this table with its own task (load: 037; rollback: 062, with `sprk_rolledbackby`).

| Batch | extract | profile | map | validate |
|---|---|---|---|---|
| Draft | to Staged | 409 | 409 | 409 |
| Staged | stays Staged | stays Staged | stays Staged | stays Staged |
| Validated | to Staged, validation cleared | 409 | to Staged, validation cleared | to Staged, validation cleared |
| Approved | to Staged, validation and approval cleared; only with `voidApproval` | 409 | 409 | 409 |
| Every other status | 409 | 409 | 409 | 409 |

- One method clears the same columns on every start, also from Staged: the report hash, the mapping version, the expanded policy and its hash, and every column of `ImportBatchStore.ApprovalColumns`. The policy request and the chosen fallback team stay.
- Every start writes the stager, the status and its time in one write, also when the batch stays Staged.
- An Approved batch without `voidApproval` is 409 `ONBOARDING_APPROVAL_WOULD_BE_VOIDED`. On any other batch `voidApproval` changes nothing and is no error.
- `sprk_triggerpolicyrequestedby` is never written.
- The move is a method of its own on the store. It takes a value that only the BFF can make; an ArchTest shows that no job code reaches it, and that nothing else moves a batch into Staged.

## 3. An open run

| Run | What the start does |
|---|---|
| Queued, younger than 15 minutes | 409 `ONBOARDING_STAGE_ALREADY_RUNNING` |
| Queued, older (by the row's created-on) | Closes it as Failed, on the version of a read that showed Queued and no start date. The job adopts a run only while it is Queued, so a closed run never starts work. |
| Running, its execution found and ended (Succeeded, Failed or Stopped) | Closes it as Failed |
| Running, its execution found and not ended | 409 `ONBOARDING_STAGE_ALREADY_RUNNING` |
| Running, the list read to its end without its execution, and started longer ago than the larger of the job's replica time-out and 24 hours, plus one hour | Closes it as Failed, with a code of its own |
| Running, anything else, or Azure cannot be read | 409 `ONBOARDING_STAGE_ALREADY_RUNNING` |

An execution belongs to a run when its arguments name that run's id. One whose arguments or state cannot be read, a refused page or a bound that is reached count as still running. Nothing is started again by itself.

The open runs come from one read over all stages of the batch, also those with a stage name or status that is not known; signal claims are left out by their own filter. A read that fails or is cut refuses the start. These rules hold for the four stages of section 2; load, correct and rollback bring their own.

A newest extract, map or validate run that is Failed is never passed over by approve or the load: each refuses (409 `ONBOARDING_LAST_STAGE_RUN_FAILED`). While any run of the batch is open, approve and a match confirmation refuse too (409 `ONBOARDING_STAGE_ALREADY_RUNNING`). A match confirmation refuses on a newest extract or map run that is Failed. A validation with matches to confirm ends as Failed itself, so its status says nothing there: the confirmation takes the pairs of the newest validate run only, and one that was closed left none (409 `ONBOARDING_MATCH_PAIRS_CHANGED`). Attempts run from 1 without a gap; a history that is not clear is 409 `ONBOARDING_STAGE_RUNS_UNCLEAR`. At the limit of runs that the approval can judge, a start is refused (`ImportBatchRuns.MayAddRun`).

This holds also for a run that was closed because its batch write was lost: the stage is started again, on an Approved batch with `voidApproval`. Slice 3 added the check to approve and to the match confirmation; the load's comes with 037. A run is closed on every way a start can fail after step 5, also after a fault, and not on the request's own cancellation.

The review pass of slice 2 (2026-12-30) found no second start and no other address. Fixed: every start that was sent has an outcome also when a read fails at its time limit; a cancelled caller gets the cancellation only; a run id is matched in every form the job reads; a 200 whose body cannot be read counts as accepted; tests for the time limits. To check at the first live start: that Azure accepts `resources` as it returned them, with `ephemeralStorage`.

For slice 3 (uac-r2, 2026-12-30, with the agreement on slice 1):

- Only the request that created the run may start or close it. This is a rule in the code with a test, not only a remark on `CloseUnstartedAsync`.
- `CloseOpenAsync` on a Running run without an execution: only on `NotFound` from `OnboardingJobStarter.ReadExecutionAsync` and after the wait of the table above.
- `MayAddRun` is asked before the run is created.
- Approve and the match confirmation refuse on a newest Failed run before anything can start a stage: the check lands with the route or before it.
- Each entry in the lists of `StageStartCallerGuardTests` goes to uac-r2.
- The fallback-team columns of task 049 are on dev before the first start there. That is a live step through uac-r2 and the owner.

With the agreement on slice 2 (uac-r2, 2026-12-30), each with a test:

- `Failed` from `StartAsync` does not mean that nothing was started, and the answer to the person does not say so. `Unconfirmed` is only a start that Azure accepted and whose execution was not found.
- After `Failed` the run is closed on its Queued version. Already adopted by the job: 202. Not closed for another reason: 202 with `startConfirmed: false`.
- A new start after a Failed one is a new run with its own id. `StartAsync` is never called twice for one run.
- `NotFound` counts only together with `ReplicaTimeout` and the wait; `Unknown` always counts as running.
- At the first live start on dev: compare the started execution's container with the job's own (image, command, names of the env entries, resources). Only the arguments may differ.

Built in slice 3 (2026-12-30): every rule above has a test in `OnboardingStageStartServiceTests`, `OnboardingStageStartContractTests` or `OnboardingStageStartAuthTests`. `StageForRunAsync` (the extract's own move) accepts Staged only. The rollback role is asked through one shared function, `RollbackRole.IsHeldAsync`, by the BFF before the start and by the job after it adopted its run and before any work; a user without any role that is shown counts as not known, which refuses. Seeding proof: with the start sent before the batch write, 21 tests of these classes fail.

Two full review passes over slices 1 to 3 with the role of task 047 (2026-12-30) found no second start and no way to be recorded as someone else. Fixed: an open run is no longer passed over by approve or a match confirmation; runs that are not clear have one code on all three routes; a failed read of the runs answers approve's own 503; the guide and the script of task 049 say that no stage starts without the fallback-team columns; tests for the order of the two reads, a lost create answer and a membership read that fails. To check at the first live start also: that the job's template has no container member that the start does not carry, and that the job's user sees all its roles.

## 4. The call to Azure

- Target: `OnboardingAdmin:JobResourceId` only, checked at start-up to be a `Microsoft.App/jobs` id. Not configured: 503, nothing written. Token: the BFF's managed identity. No new package.
- Three calls, the ones task 047's role allows: read the job, start it, list its executions. Pages of the list are followed only on the same host and for the same job, up to a bound.
- The start body holds `containers` with one container. The API accepts six members for it: `name`, `image`, `command`, `args`, `env`, `resources` (Microsoft Learn, Jobs - Start, version 2025-01-01, read 2026-12-30; the same six in 2026-07-01). The BFF uses 2025-01-01, the version `onboarding-job.bicep` deploys the job with; the version and the time limits are constants in `OnboardingJobStarter`, not settings, because the start body is written for that version. All are copied from the job except `args`.
- Nothing starts when the job has another number of containers than one, an init container, a volume, or a container member that the start body cannot carry. An empty or null member counts as absent.
- Arguments: `--stage`, the stage, `--batch`, the batch id, `--correlation-id`, the run id: six separate values.
- Once the start is sent, the request's own cancellation no longer ends it, so every start that was sent has an outcome.
- 200 or 202: started. Without a name in the answer the execution is looked up by run id, four times, three seconds apart; not found gives 202 with `startConfirmed: false`.
- Refused, failed or timed out: the run is closed as Failed with `ONBOARDING_STAGE_START_FAILED`, and the answer is 502. When it cannot be closed because the job has already adopted it, the start did work and the answer is 202. When it cannot be closed for another reason, the answer is 202 with `startConfirmed: false`, and the 15 minutes apply. There is no second start call. The answer to a failed start says that the batch is Staged and its validation is gone.
- Templates, start bodies and Azure's error texts are neither logged nor returned.

## 5. Differences from the task file, agreed by uac-r2 on 2026-12-30

1. **The run is created before the batch is written** (task file: after). Both are committed before the start, as before.
2. **An open run of any stage blocks a start** (task file: of the same stage).
3. **A Queued run is closed without looking for its execution** (task file: its execution is proven to have ended).
4. **Map and validate may also start on a Validated batch**, with the same clearing as extract. Only extract may start on an Approved one.
5. **Only the four built stages are in the list.** The criteria on `load` move to 037, those on `rollback` to 062.
6. **The start sends a template** (point 6 of 2026-12-25 allows a start without a body): the arguments are how an execution is matched to its run.
7. **The rollback role is looked for by name**, both as the user's own role and through each of the user's teams, all pages, by the root role's name in any case. The BFF and the job use one function. When 062 makes the role, its root role id is fixed in the definition file and the check becomes id or name. There is no setting for it.

## 6. Slices, one pull request each

| Slice | Content | Live effect |
|---|---|---|
| 1 | Shared store: the BFF's move into Staged with its clearing, closing a run, the open runs of a batch; the person columns locked against generic writes; ArchTests | None: no caller |
| 2 | `OnboardingJobStarter` and its options: read, start, list | None: not configured |
| 3 | The service and the route, the rollback role check, census and ledger entries, contract and auth tests, guide | 503 until the job is configured |
| 4 | Two reports for a person: `extract-refusal`, written by the job, and `validation-report` | None until a job runs |

Slices 1 and 2 merge on their own after one review pass each and uac-r2's agreement at the full SHA. Slice 3 merges only after two full adversarial passes over slices 1 to 3 together with task 047's role, and a complete run. Slice 4 adds a third staging read by the BFF and goes to uac-r2 on its own. Setting `JobResourceId`, deploying the role of task 047 and the first start on dev are live steps: each with a what-if or dry run, and on the owner's go.

First start on dev, in this order, each with its dry run through uac-r2 and on the owner's go: the fallback-team columns (049), then `JobResourceId` and `MigrationApplicationUserId`, then the start. Check then: `MigrationApplicationUserId` is the user the job itself reports as its own, and Read on roles, users and teams is proven for the BFF's user and for the job's.

**Slice 4, the note.** `ExtractRefusalReport` writes `{batchId}/reports/extract-refusal.json` after `MayStageForRun` said yes, when the source cannot be read. Its content is one type for the job and the BFF, `ExtractRefusalNote`: format version, batch id, run id, source code, and names of files, sets, options and columns, plus positions of columns (50 of a kind, 128 characters each; `cut` says that something was left out). A column's name is given only when it comes from the mapping or the format; what the first line of a file holds is given by position. An option is named, never what it holds. The exception carries the names as fields of their own; its message is not written, and no name is logged. A failed write is logged and changes nothing. The next extract that succeeds removes the note after its summary.

**Slice 4, reading it.** `GET batches/{batchId}/extract-refusal`, behind the approve route's filter and `ImportBatchPeople.OpenForAsync`, one check for every route that shows a batch's rows or reports: not flagged external, the person whom the filter resolved, their own Read on the batch. The batch's creator and those who staged it may look. The batch's runs are read first: the note is shown when no run is open, the last extract is Failed, and the note states this batch and that run. Everything else is a 404 of its own; what could not be read is a 503. The BFF has three staging reads by name, and an ArchTest counts them.

**Slice 4, the validation report.** `GET batches/{batchId}/validation-report`, behind the same filter and check. The bytes are shown only when they have the hash they are asked for, and the hash never comes from the request:

- **Staged:** the hash that the last validation noted on its run. The job notes it (`sprk_result`, `blockedReport` beside `pairs`) only for a report that blocks; the run is Failed with exactly `ONBOARDING_VALIDATION_BLOCKED`. When the note fails, the run ends the same and there is no report to show. No approval reads this note (ArchTest).
- **Validated and later:** the hash on the batch's row.
- **Draft, Failed, RolledBack:** nothing to show.

An open run, unclear runs and a newest Failed run are refused as on an approval, with one exception: for a Staged batch whose newest map run is Failed, the blocked report is shown when it states exactly that map run and the last extract, and says of the checks that did not run that the map stopped for its users (`ONBOARDING_USERS_UNDECIDED`) or its code lists (`ONBOARDING_CODE_LISTS_INVALID`). `match-pairs` and the approval keep refusing after such a map. The report must state the batch, its last extract and map run, and whether it blocks; for a Validated or later batch also the row's mapping version and the hash of the row's policy (`sprk_triggerpolicy`; the hash column is empty until an approval). The answer holds `reportHash`, `mappingVersion`, `triggerPolicyHash` (null when it blocks), `canBeApproved` (false when it blocks, otherwise absent), `leftOut`, `matchedNotShown`, a note that an approval is for the whole report, and the report.

`OnboardingReportView` is an allow-list: a top-level member, a section or a profile contributor that it does not know is left out and named in `leftOut`. A new entry goes to uac-r2 first. What it changes in the parts it knows:

| Part | Shown |
|---|---|
| `profile.generic` | per column its name, `nulls`, `nullRate`, `moreValues`; no value |
| `sections.dedupe` | without every `recordId`, every `state`, the reason in `cannotBeConfirmed`, `kind` in `droppedWithRecord`, and the entries of `matched` whose action is `refused` (`matchedNotShown` counts the listed ones; the list's `total` stays) |
| `sections.unmappedCodeValues` | the values with their counts, at most 200 per list and outcome; the errors of a code list |
| `sections.unresolvedUsers` | by reason only for `user-unmapped`, `read-failed`, `read-unproven`, `configuration` and `cause-unknown`; all others in the one group `lookAtUserAndContact`, with their names and row counts; `guests` |
| `leftOut` in that section, `noActingUser` in `sections.owners`, `causes` and `refused` in `sections.people`, `findings` of every section's tables | the same group instead of the reasons it holds; the `creator-` reasons and `tied-by-key` stay |
| `sections.environment.role`, `sections.environment.automations` | `state`, the codes of the gaps with their counts, and totals; no name and no id |
| `sections.triggerPolicy` | the text of an error up to 200 characters |

A part of another form is not shown, and with it the whole report. Four reports that the job's own tests write hold the view (`validation-report-with-records`, `-with-people`, `-users-undecided`, `-code-lists-invalid`): a new part, or a reason that reaches the answer another way, fails a test. A count per record, or a list of the rows behind a count, is a new question to uac-r2.

## 7. Placement and component justification

- **Placement:** in the BFF, because the caller's own identity is recorded and the batch's access check is there. The work itself stays in the job (ADR-052).
- **Existing:** the admin route group, filter, options, run creator and store are extended. **New:** one service and one starter, because the BFF starts no Container Apps job today. **Cost of doing nothing:** no stage can be started in a way that records who started it.
