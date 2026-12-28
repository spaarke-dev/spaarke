# Task 037b slice b4: no completion Action or trigger in R1 (2026-12-15)

Rigor STANDARD. Branch `ip-r1/task-037b4` (worktree `C:\wt\ip037`), cut from `work/spaarke-ip-module-r1` at `8151ee70da`. No production behaviour changed, nothing deployed, nothing written to Dataverse.

## Owner decision (2026-12-15)

b4 is reduced to "a completed run raises no creating Action and no `rules.evaluate` trigger in R1". Why (from `task-037b4-prereqs.md`):
- The wizard creates every member Planned and writes only `sprk_targetfilingdate` (`IpFamilyWizardService.cs:511, 760, 1160`). No member has a base date at completion.
- rules-engine-r1 ruled: a Planned member gets no creating Action (no rule triggers on a planned or target date; never set `sprk_basedate` from `sprk_targetfilingdate`); the Action is raised when the right gets its filing or entry date, through the single-right path.
- So b4 has no member to act on. The creating-Action writer, the filing-type code column and the trigger move to task 062, with uac-r2's writer and idempotency rulings and rules-engine's answers (carried into `tasks/062-engine-seam-and-stub-engine.poml` as constraints).

## Contract wording

rules-engine a4ed923b40 applies only to members that get a creating Action at completion (created already filed or entered, with the base date set); in R1 the wizard creates none, so completion raises no trigger; Planned members are triggered later by 062 when their base date is set.

This narrows 037 POML constraints 55 (trigger once per member on completion) and 56 (member creating Action written by the job). Both are superseded for R1 by this decision; the main session decides how to word that on the 037 POML (not edited here: 037 is not marked complete).

## The test (KEEP path `tests/integration/data-mutation/Ip/IpWizardRunCompletionJobTests.cs`)

The harness gained a recording queue: a `Mock<JobSubmissionService>` (the same idiom as `IpFamilyWizardCommitTests`) registered in `Services()`, recording all four submit/schedule methods into `_submitted`. Creates were already recorded (`_created`, plus `Records` for the Decision Record writer's own harness).

| Test | Asserts |
|---|---|
| `ACompletedRun_WritesNoSprkEvent_AndSubmitsNoRulesEvaluate_OnTheFirstDeliveryAndOnARecordOnlyRedelivery` (theory: `false`, `true`) | Created tables are exactly `sprk_iprightlink` and `sprk_decisionrecord` (a closed set, so any `sprk_event` fails); no job of type `rules.evaluate`; no job of any type. The `true` case first completes the run, then delivers again (the record-only pass) and checks the same. |
| `AFailedRun_WritesNoSprkEvent_AndSubmitsNoRulesEvaluate` | Final delivery with every create faulting: run Failed, only the Failed Decision Record created, no `sprk_event`, no job. |
| `TheHarness_SeesARulesEvaluateSubmission_AndASprkEventCreate_IfTheJobsServicesAreUsedThatWay` (must-fire control) | A `rules.evaluate` submission and a `sprk_event` create, made through the services the job holds, are visible to the recorders. |

Result: `IpWizardRunCompletionJobTests` 70 passed, 0 failed (4 new test cases).

### Mutation proof (not vacuous)

Temporary edit to `IpWizardRunCompletionJobHandler.RecordDecisionAsync` (the helper every final-run path goes through), restored byte for byte afterwards (file hash `07714af864` before the mutation and after the restore; the doc-comment edit came after):
- Mutation A, `CreateAsync(new Entity("sprk_event", ...))` before the record write: both Completed cases failed ("Expected CreatedTables ... but {sprk_iprightlink, sprk_event, sprk_decisionrecord}"); the Failed case also failed (here because the create itself faulted under `_failCreate`, so the Failed record was never written; it fails, but not on the `sprk_event` assertion).
- Mutation B, `JobSubmissionService.SubmitJobAsync(EvaluateActionJobHandler.CreateJob(... "ipmember" ...))` in the same place: all three failed on the `_submitted` assertions (the `rules.evaluate` assertion for Completed, the empty-queue assertion for Failed).

## Which guard stops a future `sprk_event` write from the job (checked by mutation)

- `IpWizardRunJobWriterGuardTests` pins the job's own Dataverse members to `RetrieveMultipleAsync`, so a create or update from the job class fails there. It does NOT stop the link writer: the link writer is pinned to `RetrieveMultipleAsync`, `CreateAsync` and `GetCurrentIdentityIdAsync`, so a `sprk_event` create through its `CreateAsync` passes this guard.
- Temporary mutation: `new Entity("sprk_event", id)` handed to `CreateAsync` in `IpWizardLinkWriter.cs` (restored). Two existing guards failed: `RecordOwnerAssignmentCensusTests` ("UNLISTED create of sprk_event in IpWizardLinkWriter.cs"; `sprk_event` is in `ChildTables`) and the registry-create guard (task 061 FR-27: "IpWizardLinkWriter.cs creates sprk_event"). `IpWizardRunJobWriterGuardTests` stayed green, as expected.
- A `rules.evaluate` submission: on this branch only the new test stops it. `EvaluateActionProducerGuardTests` (IL pin of `CreateJob`, the `EvaluateActionPayload` constructor and the "rules.evaluate" literal to `CompletionActionEnqueuer`, #4358) is on `origin/master` but not on this branch; once master is merged here it stops it too. No new guard added (none fits in a few lines of an existing family).

## Comment-only changes

- `IpWizardRunCompletionJobHandler.cs` remarks: "Out of scope here ... (b4)" replaced by a "No creating Action, no rules trigger" paragraph; component-justification line (3) no longer says the job feeds the rules engine.
- `IpWizardLinkWriter.cs` summary: "b4's creating-Action writer joins it" replaced.
- `IpWizardRunJobWriterGuardTests.cs` Maintenance remark: same stale "b4's creating-Action writer joins this family" replaced (comment only; it names the guards that stop a `sprk_event` create).

## Moved to task 062

`tasks/062-engine-seam-and-stub-engine.poml` background corrected (037 left no no-op call point) and constraints added: the wizard-member Action contract, uac-r2's writer rulings, idempotency (b), rules-engine's answers (including the open question of the entry point: rules-engine-owned entry point vs uac-r2's "S2 allow-list" suggestion, to be settled at 062 start), and the filing-type code column with codes proposed from `sprk_route` (list to rules-engine for confirmation; DEV apply and seed need the owner's OK). TASK-INDEX row 062 now says it owns the wizard-member creating Action.
