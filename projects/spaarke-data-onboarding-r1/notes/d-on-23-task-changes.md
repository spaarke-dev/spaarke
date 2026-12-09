# D-ON-23: task changes (2026-12-08)

Owner decision D-ON-23 (`decisions.md`) confirms three things:
- the per-batch trigger policy;
- D-ON-22: the mixed-row rule, Don't Monitor, and a baseline pass that waits for confirmation;
- uac-r2's design: server-only Don't Monitor, server-side rollback with four-eyes, and a window-only rollback role.

This note lists every task touched or created to carry it out. It is planning only: no code, test, script or schema changed.

Inputs folded in:
- rules-engine-r1's `RowFacts` shape.
- ontology-r1's answers: build on our branch; schema in the same PR as its reader; five review conditions. Its corrections of 2026-12-08:
  - 10 tables, not 11;
  - "not flagged" is never inside a `notExists` link;
  - Option B with no generic fallback;
  - the column name is confirmed.
- ebilling-r1's answers: no flag on `sprk_billingevent`; conditions on invoice, budget and budget revision.
- uac-r2's answers of 2026-12-08:
  - stage runs;
  - the rollback identity;
  - rollback four-eyes;
  - four-eyes against every stage run;
  - the Decision Record budget lookups.

## Tasks created

| Task | Title | Why | Deps | Reviewers |
|---|---|---|---|---|
| 040 | `ImportTriggerPolicy` shared contract: RowFacts, LiveDecision, validator, presets, hash | The policy is one contract, read by the job (validate, load), the BFF (approve, baseline pass) and the rules engine. Its shape is rules-engine-r1's `RowFacts` (see the 040 POML). The "initial-import" and "delta" presets are expanded into the stored document, and it is hashed with SHA-256 over canonical JSON. | none | rules-engine-r1 (signatures) |
| 041 | Signals baseline mode, Baselined resolution, batch and Don't Monitor guard terms | Adds the Baselined resolution to `SystemResolutions`, excluded from every count and lane. Compiler terms: an unreleased batch is excluded unless it is the pass's batch; "not flagged" (`ne true` OR null) goes on the subject and inside `exists` witness links ONLY, never inside `notExists` (a flagged counter-witness still blocks). Must-fire and must-not-fire tests (a)–(c). Also the mixed-row live rule, `SignalBaseline` (batch and record, under a lease) and `DontMonitorFlagColumnGuardTests`, whose list is computed from code. Covers ontology-r1 review conditions 1, 2, 4 and 5. Ships with the 012 Don't Monitor section in one PR. | 012, 040 | ontology-r1 (`Services/Signals/**`) |
| 042 | BFF stage-start route: person committed, stage run created, job started with the batch id only | D-ON-18/20: the person comes from the BFF, never from the job. The route commits `sprk_stagedby`, creates a Queued run through the BFF run creator (the owner is resolved inside it), refuses while the rollback role is held, then starts the job through ARM with only `--stage --batch --correlation-id`. | 036, 048 | uac-r2 gate; two adversarial passes |
| 043 | Don't Monitor server-only lock and the "Monitoring administrators" team | uac-r2 design: the flag is field-secured and in `AccessColumns` on the 10 tables, and excluded from mapping. An owner team with a server-side membership check. ebilling-r1's conditions are negative criteria. | 012, 036 | uac-r2 gate |
| 044 | Bulk writer's Create-only Don't Monitor stamp, flagged count and one Decision Record per batch | The migration writer stamps the flag only on its own Create targets in the 10 tables, and only when the policy says so. A caller-supplied value is refused. One Decision Record per batch. | 012, 014, 021, 036, 040 | uac-r2 gate |
| 045 | Batch baseline pass: queued handler, policy hash check, N baselined / M will raise | D-ON-22 (4): the pass reports counts and waits for a person. An ADR-004 `IJobHandler`, with cursor continuation and recomputed counts. | 036, 040, 041 | ontology-r1 |
| 046 | Don't Monitor set/clear route | uac-r2 design: write as the user (OBO) plus team membership, a reason, and a Decision Record written last; a clear baselines first. Decision Record subject for budget and budget revision follows Option B, with no fallback:<br>- two new lookups on `sprk_decisionrecord`, in the DR-only map, in a new `-IncludeDecisionRecordBudgetLookups` section of `Setup-OnboardingBatchSchema.ps1` shipped in 046's PR;<br>- `SecureChildLineage` regarding rows added by OUR PR, live first;<br>- the core stamped through `CoreAncestorResolver`;<br>- guards updated from code;<br>- secure-team tests. | 036, 041, 043 | uac-r2 gate (route census #1312, lineage); two adversarial passes; ontology owner approves the schema |
| 047 | Bicep: custom "onboarding job start" role on the one job, assigned to the BFF identity | 042 needs the BFF to start the job. Least privilege (ADR-028) means a custom role with only start and read, on that one job. | 018 | owner go for what-if and deploy |
| 048 | BFF batch create and trigger-policy request routes | The batch and its policy request are written by the BFF (person, owner). The job validates the request at the validate stage. | 036, 040 | uac-r2 gate; two adversarial passes |

**Split rationale.** The 036 re-run showed that a task of about 170–190 steps fails the implementer limit (about 100). The D-ON-23 work was therefore cut into scoped tasks:
- 045 (pass orchestration) out of 041;
- 046 (route) out of 043;
- 047 (Bicep) and 048 (create and policy routes) out of 042.

062 is expected to split again at Step 0.5.

**Schema location for the Decision Record budget lookups.** They go in 046's own section, not in 012's. 012's section ships with 041, which does not read these lookups, and schema ships with its reader.

## Tasks amended

| Task | What changed | Why |
|---|---|---|
| 011 | Adds:<br>- the Baselining status (100000010);<br>- the policy request, policy and hash columns;<br>- four field-secured person lookups;<br>- the flagged, baselined and will-raise counts and the pass-completed time.<br>There is no four-eyes column; four-eyes is config. | D-ON-23; D-ON-18 |
| 012 | `-IncludeDontMonitorFlag` puts `sprk_dontmonitor` (confirmed; checked live read-only before the PR) on 10 tables:<br>- subjects: matter, project, communication, event, todo, workassignment, invoice, servicerequest;<br>- witness-only: budget, budgetrevision.<br>Not on `sprk_memo` or `sprk_billingevent`. Two field-security profiles; Entity.xml edits; ships in 041's PR; owner OK table by table. | D-ON-22 (2); ontology-r1 correction 2; ebilling-r1 (1) |
| 016 | Baselining is suppressed. Signals readers are guarded by 041. The post-release verdict for each To Do generator is recorded; any rule that would fire is escalated. | D-ON-23 (1) |
| 017 | The dispatcher adopts the run through ONE conditional update, Queued → Running, matching the run id (correlation id) AND the batch id. No match, another batch or a lost race fails closed: exit 1, nothing created. No person is written (`PersonLessWriters`). It refuses any non-rollback stage while the rollback role is held (`ONBOARDING_ROLLBACK_ROLE_HELD`). One negative test per case. | uac-r2 2026-12-08 (1), (2) |
| 030 | Adds the descriptor `triggerPolicy` block and `TriggerPolicyColumnCatalog`. | 040 |
| 031 | Extract and profile check allowed states; no person writes. | 017 |
| 034 | The validate stage expands and validates the policy request; hash in `summary.json`; a missing policy blocks Validated. | 048 |
| 036 | State model with Baselining. 036b round 2:<br>- runs are created only by a BFF `OnboardingStageRunCreator`, which resolves the owner itself through `RecordOwnershipResolver` over the run's `sprk_importbatch` lookup (as `IntakeRunStore`); no caller passes an owner id;<br>- the shared store loses its public create, with an ArchTest;<br>- the creator stamps the person (`PersonBearingWriters`);<br>- the job keeps only find, adopt and complete.<br>036c four-eyes: the approver is checked against `sprk_createdbyperson` on EVERY stage run; a run with no person refuses. Same scope recorded in `notes/036-split-and-rulings.md`. | uac-r2 2026-12-08 (1), (4) |
| 037 | The load gate checks the policy hash and writes the flagged count. | 044 |
| 048 (own) | Correction kind refused at create; kind stored as `sprk_batchkind`. | 060 |
| 060 | Note only: re-scope at Step 0 so the kind is read from the batch. | `--kind` cannot reach the job |
| 062 | Release and confirm, via Baselining. Rollback:<br>- server-side, with `sprk_rolledbackby`;<br>- the confirmer's membership is read at confirm time; an unknown requester refuses; the four-eyes switch covers rollback;<br>- a row with ANY child not created by the batch is reported, never deleted, with its ancestors; children first;<br>- modified or now-secure rows are skipped and reported;<br>- the batch's Signals and stage runs (except the rollback's own) are deleted.<br>Rollback role:<br>- an operator assigns it, never an agent, on the owner's go; its removal is verified and recorded;<br>- its depth stays in the app user's unit (NFR-05);<br>- 014's send guard refuses `DeleteRequest` outside the rollback class (must-fire seed). | D-ON-22 (3); uac-r2 2026-12-08 (2), (3) |
| 070 | The `sprk_ipright` descriptor declares the IP trigger-policy facts; engine-only facts are excluded. | rules-engine-r1 |
| 080 | Stages start only through 042's route. New actions: create, policy, release confirm, rollback confirm, Don't Monitor. The runbook covers:<br>- presets, and the record cutoff vs the cutover instant;<br>- Baselining and four-eyes against every stage run;<br>- that later BFF stamp or reconcile writes count as "modified", so some rows are reported, not deleted, and that is expected;<br>- that foreign children are never deleted;<br>- that only an operator assigns the rollback role. | D-ON-23; uac-r2 2026-12-08 (3), (4) |

`TASK-INDEX.md` has rows for 040–048, updated dependencies and gates, groups M–R, and a D-ON-23 wave block.

## Fail-open gap and repo declarations (ontology-r1 2026-12-08)

**The gap.** `sprk_dontmonitor` is field-secured. Dataverse returns null for a secured column the caller cannot read, and the term is "ne true OR null". So an evaluating identity without Read would treat every flagged row as unflagged and raise Signals on history.

| Task | Change |
|---|---|
| 012 | A third profile, "Spaarke Monitoring Flag Reader" (Read only), separate from Writer (BFF set/clear) and Stamp (migration, Create). Named members: the ontology writer UAMI (`Ontology:Writer:ManagedIdentityClientId`; `SignalEvaluator`, nightly) and the BFF identity (045, the BFF Signals reads). Both `sprk_budgetrevision` branches are written in as pending the ontology owner's decision; the live apply skips that table until then. |
| 041 | (i) The Reader profile on every evaluating identity. (ii) Fail closed: a field-permission probe (extending `SignalEvaluatorHealthCheck` or as a startup and per-run probe); while Read is missing or the probe faults, the evaluator, nightly and `SignalBaseline` refuse with `SIGNALS_DONTMONITOR_UNREADABLE` and never evaluate with nulls. Must-fire and must-not-fire tests and a seeding proof. (iii) Step 7.5: a live check on DEV, pending owner OK and a release blocker, that a flagged row is not a hit when the real evaluator runs as the writer identity. The Entity.xml must declare the Baselined option and the flag column exactly as the script creates them, and the repo is diffed against a fresh export after each live apply. |
| 043 | The `sprk_budgetrevision` lock under each branch. Under (b), `AccessColumns` plus the 046 route are the whole lock, and its must-fire test is mandatory. |
| 045 | The pass calls the probe first; while the column is unreadable it refuses, writes no Signals and no counts, and the confirm route stays closed. |
| 046 | Hand-declares `sprk_RegardingBudget` and `sprk_RegardingBudgetRevision` in `sprk_DecisionRecord/Entity.xml`, matching the script (casing, targets, relationship names, cascade), copied from an existing `sprk_Regarding*` lookup. A test compares script and XML, and a fresh export is diffed after the live apply. Merging before the apply is fine; no BFF build that writes the lookups deploys where the columns do not exist yet. |

Deploy order everywhere: schema → roles and profiles → BFF.

**Pending on the ontology owner: field security on `sprk_budgetrevision`.** Ontology's rules forbid field-security profiles on that table.
- (a) An exception for this one column.
- (b) The column without field security, locked only by the 046 route and the `AccessColumns` refusal. Under (b), the Reader-profile and fail-closed conditions do not apply to that table.

Recommendation: (b). The flag on a witness-only table is locked by the server-side writers, and (b) avoids an exception to ontology's rule. Under (a), the fail-closed probe would gate the nightly on one more profile assignment.

## Open dependencies on other sessions and the owner

| Who | Open item |
|---|---|
| ontology-r1 | Review 041 (`Services/Signals/**`, the fail-closed probe), 045, and 046's clear path and DR map entries. Its owner decides field security on `sprk_budgetrevision` ((a) exception or (b) none; pending), approves the two new `sprk_decisionrecord` lookups (046) and `sprk_dontmonitor` with each table's schema approval, and gives the OK for 041's live acceptance check. Resolved: the column name, the 10-table list, the `notExists` placement, Option B with no fallback. The Baselined option value is checked read-only at execution. |
| uac-r2 | Review gates on 042, 043, 044, 046 and 048 (two adversarial passes on 042, 046 and 048), and on 062. Resolved 2026-12-08: stage-run creation, the rollback identity, rollback four-eyes, four-eyes against every run, and the treatment of the DR lineage rows (OUR 046 PR adds them; uac-r2 reviews). |
| rules-engine-r1 | None open. Send it the final 040 signatures. |
| ebilling-r1 | None open. Tell it before the column lands on invoice, budget and budget revision; the 043 PR names the column for ISS-067 #3934. |
| Intake, comms, finance owners | Tell them before the column lands on `sprk_servicerequest`, `sprk_communication`, `sprk_budget` and `sprk_budgetrevision`. Memo is out, so there is no extra owner. |
| Owner | Each live schema apply, table by table. The Monitoring administrators team and its membership. The four-eyes switch per environment. The 047 what-if and deploy. Each go for an operator to assign or remove the rollback role. 062 step 1 (b): list updated rows only, or also reset `sprk_importbatch`. |

## Decisions (formerly undecided)

1. **Where the policy is validated.** The BFF stores the request; the job validates it (034). Recommended, open for the owner.
2. **A batch with no policy** cannot reach Validated. Recommended, open for the owner.
3. **Who creates stage runs.** RESOLVED (uac-r2 2026-12-08):
   - only the BFF creates runs, with the owner from `RecordOwnershipResolver` over the run's batch lookup, never passed in;
   - the job adopts by a conditional update on run id + batch id;
   - the census counts the BFF create (`PersonBearingWriters`) and the job's writes (`PersonLessWriters`).
4. **Four-eyes vs `sprk_stagedby`.** RESOLVED (uac-r2 2026-12-08). "Last stager only" is NOT accepted: the approver is checked against `sprk_createdbyperson` on every stage run, and a run with no person refuses.
5. **Rollback app identity.** RESOLVED (uac-r2 2026-12-08). The migration app user is acceptable, on these conditions:
   - only an operator assigns the role, for a window, on the owner's go, and its removal is verified and recorded;
   - the send guard refuses deletes outside the rollback class;
   - no stage starts on any batch while the role is held (042, 017);
   - Delete depth stays in the user's own unit.
6. **Rollback four-eyes.** RESOLVED (uac-r2 2026-12-08):
   - a second confirmer, whose membership is read at confirm time;
   - an unknown requester refuses;
   - the switch covers rollback;
   - foreign children are reported, never deleted.
7. **"Modified since import".** The conservative test (another `modifiedby`, or `modifiedon` after Loaded). uac-r2 accepted it: the runbook says later BFF writes make rows "modified".
8. **Stage-run deletion on rollback.** Keep the rollback's own runs. Recommended.
9. **Column name.** RESOLVED (ontology-r1 2026-12-08): `sprk_dontmonitor`, checked live before the PR.
10. **Decision Record subject for budget and budget revision.** RESOLVED (ontology-r1, uac-r2 2026-12-08):
    - Option B, two DR-only lookups in 046's schema section;
    - lineage rows in our PR, live first;
    - core stamp through `CoreAncestorResolver`;
    - deploy order schema → roles → BFF.

    Memo needs none.
11. **Post-release To Do generators.** They honour the flag; 016 escalates each rule that would fire. Recommended.
12. **Batch kind (060).** Set at create (048) and read from the batch. Recommended.
