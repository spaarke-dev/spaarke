# 041 — Signals baseline and Don't Monitor: plan against the code of 2026-12-30

Status: part A (scripts, write refusal) is merged; nothing live. C1 (evaluator) is built, not merged. B and C2 are not built. Agreed with ontology-r1, uac-r2 and ebilling-r1.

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
