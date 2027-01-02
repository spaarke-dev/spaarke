# 041 — Signals baseline and Don't Monitor: plan against the code of 2026-12-30

Status: part A (scripts, write refusal) is merged; nothing live. C1 (evaluator) and C2 (baseline pass) are built, not merged. B is not built. The plan is agreed with ontology-r1, uac-r2 and ebilling-r1.

## What holds

- The computed table list is still the ten of the POML: matter, project, communication, event, todo, workassignment, invoice, servicerequest, budget, budgetrevision.
- No environment has the Baselined value (100000005) or the Don't Monitor column yet.
- Task 040 (`ImportTriggerPolicy.IsLive`, `OpenFutureDoLaneLive`) and the batch status Baselining are on master.
- The finance roll-up runs only when `ApplyAsync` gets a `rollupSubject`; baseline mode leaves it out. `FinanceRollupService` is not changed.

## What differs from the POML

1. **Order (D-242 overrules "one PR").** Four PRs:
   - A: script sections (`-IncludeDontMonitorFlag`, `-IncludeSignalBaselinedValue`) with Pester. No reader.
   - live on DEV with the owner's go, table by table; then B: the export into SpaarkeMaster, not hand-written.
   - C1: the evaluator: compiler terms, planner, closing on flagging, reads, probe and guard tests. Merges only after A is live on DEV and B is in.
   - C2: the baseline pass (`SignalBaseline`).
2. **Identity.** The hit query runs on the BFF's own connection (`IGenericEntityService`), not on the writer's. The probe asks for the connection that runs the query; `ColumnReadProof.ProvenAsync` answers that.
3. **budgetrevision** is secured like the other nine (D-242, branch a). Branch b is dropped.
4. **Batch term.** The ids of the batches that have ended (`ImportBatchStatuses.EndOf`: Released or Rolled back, with its person) are read once per run; the term is `sprk_importbatch null OR in (ids)`, in the subject filter or inside the `exists` link. With no ended batch only the null part stays. A baseline pass adds its own batch. A batch that names no person for its end, or that is read without a status, has not ended: its rows stay out, it is counted and logged once per run, and the run goes on. If the batches cannot be read in full, or one has a status value that is not known, the run refuses. Five of the ten tables have the column: matter, project, communication, event, invoice; the R1 importer writes no to-do, work assignment or service request. Known limit: the id list has no cap. Measured on dev through the SDK (2026-12-31, read only): 2 x 20,000 ids in one query were accepted (0.6 s); more was not tried, nor a full table.
5. **Worklist.** `closedToday` and `closedEarlier` take every resolved Signal, so both need the exclusion. The "Decided" set lists by a person's Decision Record and has none. The client's label map needs the new value; users read "Closed - before monitoring".

## Rules agreed with ontology-r1 (2026-12-31)

- `notExists` gets neither the flag term nor the batch term: such a row blocks. Must-fire and must-not-fire tests for both.
- A subject hidden by a guard term goes into `unjudged`: it is not "condition false", so nothing is closed or stamped. Test: baseline, nightly before the release, release, nightly: no raise.
- Planner: Baselined behaves like Acted in the Decide lane and is checked before the `CoreChanged` branch; the Do lane's due-date rule is unchanged; without a dated witness the hit stays silent and is counted in `NoDatedEvidence`.
- A Baselined write sets `sprk_resolvedon` and `sprk_lastevaluated` to the same time in one write, and in the Do lane the subject's current due date (empty when it has none).
- Flagging a record with an open Signal closes that Signal as Baselined, without a Decision Record of its own. The record repair writes none for a subject that is left out, or for a history event, either.
- Known limit: a ConditionCleared closure whose record is held back by an open batch leaves the retry when the batch stays open longer than `ConditionClearedRecordRetryWindow`. It then never gets its record, and nothing is logged. A missing record is preferred to a false one; it needs a failed record write shortly before the import.
- Baselined is a system closure: a person's decision whose review started before it lands and re-closes the Signal; a review started after it gets 409.
- Baselined is left out of `closedToday` and `closedEarlier`. "Decided" keeps a Signal with a person's Decision Record, whatever closed it later. `OntologyAdminAuthoringService.Classify` and the client maps in `consoleStatus.ts` and `worklistService.ts` learn the value.
- Rollback (062) uses no status between Released and Rolled back.
- Flagged rows keep counting in spend and budget. No change for rows of an unreleased batch now, and no term for the evaluator alone: see the blocking entry condition in `spec.md`, Dependencies.

## Rules for the probe

- Read on `sprk_dontmonitor` is proven for all ten tables on the connection that runs the hit query, at the start of a run and again just before its first write. A right that comes only from an administrator role does not count. Not proven, a fault or a missing column: no run, nothing written, and an alert.
- The flag columns and the two person columns of `sprk_importbatch` must be field-secured and granted by a profile. `sprk_batchstatus` alone may be unsecured; while it is secured it needs a profile like the others. Whether the three batch columns are secured is read from the metadata at both proofs, never kept; no answer refuses.
- Global Read on `sprk_importbatch` is part of the same probe.
- The refused state of the health check ends with the next full run that is not refused, also one that fails for another reason.
- Every identity that evaluates proves for itself.
- Per environment: script and `-Verify` pass before the build that reads the column is active there; no row is flagged before `-Verify` passed. After the build the worklist configuration row is applied again. `Setup-OnboardingBatchSecurity.ps1` runs when no nightly evaluation is due.
- The Stamp profile covers matter, project, communication and event.
- Generic create, update and field mapping refuse the column on all ten tables; the set and clear route (046) is the only way to change it.
  It is server-owned (create, mapping) and writer-only (every generic update, as the application or as the person). The onboarding writer adds its stamp at create after the row check (task 044), never in the row itself.

## Terms of ebilling-r1 for its three tables (2026-12-31)

- No eBilling path reads the flag, and it stays out of the external projection. No form gets it without telling ebilling first.
- Create paths do not set it. The dev step proves with one ordinary create, by an identity without Create on the column, that the row gets the default No.
- On dev the column comes from our script only; no import of SpaarkeMaster for it while #3859 is not on master. The export PR touches the `sprk_invoice` source: agree the merge order with ebilling first.

## C2: the baseline pass (`SignalBaseline`)

Built 2026-12-31. Task 045 calls `BaselineBatchAsync` (`045-baseline-pass.md`, part 045b) and task 046 `BaselineRecordAsync`. Part 045b added that a batch call reads the batch again while it writes (`batch_changed`), the list of live hits that stand as Baselined, and the row version and time of the call.

### What it does

- **Batch.** Refuses unless the batch is in Baselining and the policy's own hash, the caller's hash and the hash on the batch are the same, and the codes of the policy are usable (below). Evaluates the enabled policies in the order of their codes with that one batch counting, and writes a Baselined Signal for each hit that is not live: status, resolution, `sprk_resolvedon` and `sprk_lastevaluated` (equal) in the one create. No Work Item, no Decision Record, no roll-up, no change to any other Signal.
- **Record.** The run counts that one flagged id, as a subject and inside `exists`; the batch and history terms still hold for it. Only the subjects that depend on it are evaluated: the record itself, and the record each `exists` clause over its table joins it to. A record that is not flagged is left alone, because its conditions count already. The flag stays; 046 clears it.
- **Live.** Decide lane: the subject is live and, when the hit has dated witnesses, at least one of those is. Do lane and Threshold: the subject alone. A row outside the scope is live. A Do item whose subject is not live still stays live when it is due today (UTC) or later and `OpenFutureDoLaneLive` says so; when it was due before today it is baselined and listed. A past-due item whose subject is live raises and is not listed.
- **Witnesses** come in `SignalHit.Witnesses`, every page, with an empty date as null. `Evidence` is unchanged.
- **Facts.** Read by id, only for the hits and their dated witnesses, and only the columns a live rule tests. A choice compares as its option number, a text trimmed. Blank is a missing code. A row that does not come back, or another type of value, fails the policy.
- **Codes.** A rule tests a code (`code` or `statusIn`, in `liveWhen` or `dontMonitorWhen`) on a choice, state, status or text column, or on a lookup that the policy's `codeColumns` names. Any other type, a lookup without its entry, or a type the metadata does not give refuses the policy as `code_column_not_comparable`, before anything is evaluated. The codes on a lookup, the proof of secured columns and their refusals are task 045, part 045a: `045-baseline-pass.md`. A code column that no rule tests refuses nothing.
- **Result.** `Completed`, `More` (cap reached), `Busy`, `Refused` or `Failed`, with this call's counts, its past-due list (policy code, table, id) and the codes of the policies passed over. A policy that is not done adds only the Signals written, whatever stopped it, so the calls of one pass add up. The cursor is the code of the policy to go on with; a call that ends before its first policy returns the cursor it was given. A pass stops at the first policy that fails.
- **Past-due list.** Only items whose latest Signal is Baselined, by this pass or an earlier one: not an item with an open Signal, and not a refused one.
- **Cap.** It counts the Signals written. Hits the writer refuses do not use it up.
- **Repeating** writes nothing twice.

### Decisions

- **Lease.** The nightly run holds no lease per policy; the scheduler holds one lease for the job, for the whole run. The pass takes that same lease and renews it in the background as the scheduler does (`ScheduledJobLeaseHold`, now public), also during a long evaluation. When the lease is lost it is cancelled, writes nothing more and ends as `Busy`. A call that runs longer than two hours, the scheduler's own default for a run, ends as `Failed` (`ran_too_long`). A scheduled run that falls due meanwhile is skipped by the scheduler, not postponed. Event triggers and the re-evaluation after a publish take no lease; when one of them writes the same episode first, the pass leaves that Signal as it is and stops, and the next call goes on.
- **No mute and no quiet window** for the hits that are not live: both only delay a raise, so without this the Signal would come later.
- **Will-raise is an upper bound.** It counts the live hits, also those that a mute, a quiet window or a refused core record holds back now, and the hits that are not live but raise all the same: with evidence dated after the pass, or with an open Signal of another core record, which the next run replaces. An open Signal of another version of the policy counts too, live or not, for the same reason. The refused hits that are not live come on top, in `Refused`.
- **Refused** counts the hits that are not live and that the writer refuses for good (no owner or core record, a rule text that cannot be filled in). They are not baselined and raise as soon as the writer accepts them, so the caller repeats the pass or shows them before it goes on. A core record or owner whose read fails is no refusal: the policy fails, and nothing more is planned or written.
- A policy that no pass evaluates (tenant scope, a matter scope on another table, a column this environment does not have) is passed over, and its code is in the result (`PassedOver`). A policy without a version in force, or with an invalid rule, fails the pass.

### Codes on lookup columns

Agreed with the rules owner and built in task 045, part 045a. What is stored, who refuses what and the codes are in `045-baseline-pass.md`.

### Known limits

- A witness dated after the pass is newer than any baseline and raises once its row counts. It is baselined once, not at every call, and it is in the will-raise count.
- A hit whose clause has only witnesses without a date is judged by its subject alone. Clearing a flag can therefore raise an old condition.
- Clearing a flag after the batch pass but before the release adds hits the pass did not see. The pass is needed again before the release (045, 046).
- Each policy is read when its turn comes. A version published between two calls of one pass is used from then on; the policies done before it are not evaluated again.
- More than 100,000 hits or Signals for one policy: the read stops there and the policy fails.
- **Reads per hit.** The core record and the owner are derived for every hit, live or not, and again for each Signal written: a few reads each. The record type of a core table is read once per evaluation, no longer per hit; the write still reads it.
- A date is compared by the day of its stored value, which is the UTC day in a user-local column. Validation and the bulk writer compare the same day (task 044).
- A field-secured column that a live rule tests must be proven readable, or the pass is refused (`045-baseline-pass.md`).
- A rule with one clause held by an old live row and another held only by the cleared record counts as live.
- A subject the rule cannot judge for want of an input is neither baselined nor counted. It can raise when the input arrives.
- The Dataverse client can repeat a create by itself. The pass then meets its own Signal, does not count it and stops as failed; the next call goes on. The sum of `Baselined` can be too low by it.

### Component justification (CLAUDE.md section 11)

| New surface | Existing | Extension | Cost of doing nothing |
|---|---|---|---|
| `SignalBaseline` with `SignalBaselineResult`, `SignalBaselineOutcome`, `SignalBaselineItem` | `SignalReevaluationJob` evaluates every policy, but raises | A scheduled job may not depend on the lease (`WorkloadPlacementGuardTests`), and which hits are live is a question of the import; the evaluation, planning and writing are the job's (`BaselinePolicyAsync`) | A release or a cleared flag raises a Signal for every old condition |
| `SignalWitness`, `SignalHit.Witnesses` | `SignalHit.Evidence` holds the latest row per clause and is stored on the Signal | A property on the hit, filled only for a baseline pass | A clause with one old and one new row is judged by one of them |
| `SignalWriteRequest.Baselined` | `SignalWriter.WriteAsync` creates open Signals | A property on the request | Create and then close leaves open Signals behind when it stops halfway |
| `ScheduledJobLeaseHold` made public | The scheduler's own renewal, internal until now | Reused as it is; only its visibility changed | A second renewal in the BFF, or a lease that expires during a long evaluation |
| `despiteFlag` on `BeginRunAsync` | `alsoCounted`, the same for a batch | A second optional argument; `SignalBaselineRunGuardTests` allows both in `SignalBaseline` only, and the setting of `Baselined` in the pass only | The flagged record stays hidden from its own pass and raises when the flag is cleared |

## Live check on dev

2027-01-01, build 129 (e59661bb02), with the owner's OK. Two marked test To Dos under one marked test matter, due 2026-12-27, nobody assigned; one flagged Don't Monitor. The flag was set and cleared directly on that one record, without a Decision Record: the route of task 046 was not tried.

- One start of `signal-reevaluation`: 22:40:43Z to 22:41:35Z, 50.9 s, succeeded. 8 policies, 196 hits, 3 written, 1 closed, 182 unchanged, 0 refused, 0 policy failures.
- The unflagged To Do raised one `POL-TODO-OVERDUE` Signal; the flagged one raised none.
- Afterwards the flag was cleared, and the Signal, both To Dos and the matter were deleted. Flagged rows on the ten tables before and after: 0. Signals with resolution Baselined: 0.
- The first nightly run on that build, 2027-01-02 02:30:00Z to 02:30:53Z, succeeded: 8 policies, 195 hits, 2 written (`POL-TASK-OVERDUE`), 2 closed as ConditionCleared (`POL-TASK-DUESOON`), 0 refused, 0 policy failures. Flagged rows and Baselined Signals: 0.
- Not measured: one evaluation started by an event, and the pass of one record (046).
