# Task 042: start an import stage

Status 2026-12-30: plan, sent to uac-r2. No code yet. The rules in the task file stay binding; this note says how they are met and lists the points where the plan differs (section 5).

## 1. What a start does

`POST /api/admin/onboarding/batches/{batchId}/stages/{stage}/start`. The body is empty, or `{ "voidApproval": true }`; no other member is accepted.

1. **Caller.** The filter with `OperateBatch`, as the policy route has it. An unknown batch and one the caller may not operate get the same 404.
2. **Rollback role.** While the migration user holds the rollback role, or when that cannot be read, or when the migration user is not configured: 409 `ONBOARDING_ROLLBACK_ROLE_HELD`.
3. **Batch.** Read once, with its row version. Its status must allow the stage (section 2).
4. **Runs.** Read after the batch. An open run of any stage of the batch is settled first (section 3), or refuses the start.
5. **Run.** `OnboardingStageRunCreator` creates the next attempt: Queued, with the caller as its person. On an Approved batch the run also names the voided approval: its Decision Record id, the two hashes and the mapping version.
6. **Batch write.** One write on the row version of step 3: the stager, and what the move clears (section 2). When it is lost, the run of step 5 is closed as Failed and the answer is 409 `ONBOARDING_BATCH_CHANGED`.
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

- "Validation cleared": the report hash, the mapping version and the expanded policy. "Approval cleared": every column of `ImportBatchStore.ApprovalColumns`. The policy request and the chosen fallback team stay.
- Every start writes the stager, the status and its time in one write, also when the batch stays Staged.
- An Approved batch without `voidApproval` is 409 `ONBOARDING_APPROVAL_WOULD_BE_VOIDED`.
- `sprk_triggerpolicyrequestedby` is never written.
- The move is a method of its own on the store. It takes a value that only the BFF can make; an ArchTest shows that no job code reaches it, and that nothing else moves a batch into Staged.

## 3. An open run

| Run | What the start does |
|---|---|
| Queued, younger than 15 minutes | 409 `ONBOARDING_STAGE_ALREADY_RUNNING` |
| Queued, older | Closes it as Failed, on its row version. The job adopts a run only while it is Queued, so a closed run never starts work. |
| Running, its execution found and ended (Succeeded, Failed or Stopped) | Closes it as Failed |
| Running, its execution found and not ended | 409 `ONBOARDING_STAGE_ALREADY_RUNNING` |
| Running, no execution found, and started longer ago than the job's own replica time-out plus one hour | Closes it as Failed |
| Running, anything else, or Azure cannot be read | 409 `ONBOARDING_STAGE_ALREADY_RUNNING` |

An execution belongs to a run when its arguments name that run's id. Nothing is started again by itself. Attempts run from 1 without a gap; a history that is not clear is 409 `ONBOARDING_STAGE_RUNS_UNCLEAR`. At the limit of runs that the approval can judge, a start is refused.

## 4. The call to Azure

- Target: `OnboardingAdmin:JobResourceId` only, checked at start-up to be a `Microsoft.App/jobs` id. Not configured: 503, nothing written. Token: the BFF's managed identity. No new package.
- Three calls, the ones task 047's role allows: read the job, start it, list its executions. Pages of the list are followed only on the same host and for the same job, up to a bound.
- The start body holds `containers` with one container. The API accepts six members for it: `name`, `image`, `command`, `args`, `env`, `resources` (Microsoft Learn, Jobs - Start, version 2026-07-01, read 2026-12-30). All are copied from the job except `args`.
- Nothing starts when the job has another number of containers than one, an init container, or a container member that the start body cannot carry.
- Arguments: `--stage`, the stage, `--batch`, the batch id, `--correlation-id`, the run id: six separate values.
- 200 or 202: started. After a 202 the execution is looked up by run id; not found gives 202 with `startConfirmed: false`.
- Refused, failed or timed out: the run is closed as Failed with `ONBOARDING_STAGE_START_FAILED`, and the answer is 502. When it cannot be closed because the job has already adopted it, the start did work and the answer is 202. There is no second start call.
- Templates, start bodies and Azure's error texts are neither logged nor returned.

## 5. Differences from the task file, for uac-r2 to judge

1. **The run is created before the batch is written** (task file: after). Both are committed before the start, as before.
2. **An open run of any stage blocks a start** (task file: of the same stage).
3. **A Queued run is closed without looking for its execution** (task file: its execution is proven to have ended).
4. **Map and validate may also start on a Validated batch**, with the same clearing as extract. Only extract may start on an Approved one.
5. **Only the four built stages are in the list.** The criteria on `load` move to 037, those on `rollback` to 062.
6. **The start sends a template** (point 6 of 2026-12-25 allows a start without a body): the arguments are how an execution is matched to its run.
7. **The rollback role is looked for by name**, both as the user's own role and through the user's teams.

## 6. Slices, one pull request each

| Slice | Content | Live effect |
|---|---|---|
| 1 | Shared store: the BFF's move into Staged with its clearing, closing a run, the open runs of a batch; the person columns locked against generic writes; ArchTests | None: no caller |
| 2 | `OnboardingJobStarter` and its options: read, start, list | None: not configured |
| 3 | The service and the route, the rollback role check, census and ledger entries, contract and auth tests, guide | 503 until the job is configured |
| 4 | The `extract-refusal` report: written by the job, read through the validation report's route | None until a job runs |

Slices 1 to 3 are one change for the review of the start; the two full adversarial passes come after slice 3, together with task 047's role. Slice 4 adds a third staging read by the BFF and goes to uac-r2 on its own.

## 7. Placement and component justification

- **Placement:** in the BFF, because the caller's own identity is recorded and the batch's access check is there. The work itself stays in the job (ADR-052).
- **Existing:** the admin route group, filter, options, run creator and store are extended. **New:** one service and one starter, because the BFF starts no Container Apps job today. **Cost of doing nothing:** no stage can be started in a way that records who started it.
