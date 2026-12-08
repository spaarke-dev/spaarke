# D-ON-23: task changes (2026-12-08)

Owner decision D-ON-23 (`decisions.md`) confirms the per-batch trigger policy, D-ON-22 (the mixed-row rule, Don't Monitor, baseline pass with confirmation) and uac-r2's design (server-only Don't Monitor, server-side rollback with four-eyes, a window-only rollback role). This note lists every task touched or created to carry it out. Planning only: no code, test, script or schema changed.

Inputs folded in: rules-engine-r1's `RowFacts` shape; ontology-r1's answers (build on our branch, schema in the same PR as its reader, 11-table list, five review conditions); ebilling-r1's answers (no flag on `sprk_billingevent`, conditions on invoice, budget and budget revision).

## Tasks created

| Task | Title | Why | Deps | Reviewers |
|---|---|---|---|---|
| 040 | `ImportTriggerPolicy` shared contract: RowFacts, LiveDecision, validator, presets, hash | The policy is one contract read by the job (validate, load), the BFF (approve, baseline pass) and the rules engine. Its shape is rules-engine-r1's `RowFacts` (string-keyed `Codes` and `Dates`, ordinal keys, unknown key is an error, "missing <field>", first rule decides, `DontMonitor` gives not-live "Don't Monitor", absolute cutoffs, pure and invariant-culture), with "initial-import" and "delta" presets expanded into the stored document and a SHA-256 over canonical JSON. | none | rules-engine-r1 (signatures) |
| 041 | Signals baseline mode, Baselined resolution, batch and Don't Monitor guard terms | Baselined resolution in `SystemResolutions` and excluded from every count and lane; compiler terms (unreleased batch excluded unless it is the pass's batch; "not flagged" = `ne true` OR null inside the witness links); the mixed-row live rule; `SignalBaseline` (batch and record, under a lease); `DontMonitorFlagColumnGuardTests`. Covers ontology-r1 review conditions 1, 2, 4 and 5. Ships with the 012 Don't Monitor section in one PR. | 012, 040 | ontology-r1 (`Services/Signals/**`) |
| 042 | BFF stage-start route: person committed, stage run created, job started with the batch id only | D-ON-18/20: the person comes from the BFF, never from the job. The route commits `sprk_stagedby` and a Queued run, then starts the job through ARM with only `--stage --batch --correlation-id`. | 036, 048 | uac-r2; two adversarial passes |
| 043 | Don't Monitor server-only lock and the "Monitoring administrators" team | uac-r2 design: field-secured flag in `AccessColumns` on the 11 tables, excluded from mapping; owner team with a server-side membership check; ebilling-r1's conditions as negative criteria (no eBilling read path filters on the flag, kept out of the external SPA invoice projection, the PR names the column for ISS-067 #3934). | 012, 036 | uac-r2 |
| 044 | Bulk writer's Create-only Don't Monitor stamp, flagged count and one Decision Record per batch | The migration writer may stamp the flag only on its own Create targets when the policy says so; a caller-supplied value is refused; one Decision Record per batch. | 012, 014, 021, 036, 040 | uac-r2 (Create-only stamp) |
| 045 | Batch baseline pass: queued handler, policy hash check, N baselined / M will raise | D-ON-22 (4): the pass reports counts and waits for a person. ADR-004 `IJobHandler`, cursor continuation, counts recomputed, past-due list to a stored file. | 036, 040, 041 | ontology-r1 |
| 046 | Don't Monitor set/clear route | uac-r2 design: write as the user through OBO plus team membership, a 10–500 character reason, Decision Record written last; clearing baselines first (ontology condition 4). Fixes the Decision Record subject for memo, budget and budget revision (ontology condition 3; the PR says which option). | 036, 041, 043 | uac-r2 (route census #1312, team check) |
| 047 | Bicep: custom "onboarding job start" role on the one job, assigned to the BFF identity | 042 needs the BFF to start the job; least privilege (ADR-028) means a custom role with only start and read on that one job. | 018 | owner go for what-if and deploy |
| 048 | BFF batch create and trigger-policy request routes | The batch and its policy request must be written by the BFF (person, owner). The BFF cannot load the job's descriptors, so it stores the request and the job validates it at the validate stage. | 036, 040 | uac-r2 |

Split rationale: the 036 re-run showed that a task of about 170–190 steps fails the implementer limit (about 100). The D-ON-23 work was therefore cut into scoped tasks: 045 (pass orchestration) out of 041; 046 (route) out of 043; 047 (Bicep) and 048 (create and policy routes) out of 042. 062 is expected to split again at Step 0.5 (release and confirm; rollback request and four-eyes; rollback stage and role).

## Tasks amended

| Task | What changed | Why |
|---|---|---|
| 011 | Adds the Baselining status (100000010); `sprk_triggerpolicyrequest`, `sprk_triggerpolicy` (multiline, 100,000), `sprk_triggerpolicyhash` (text 64); four field-secured person lookups (`sprk_stagedby`, `sprk_releasedby`, `sprk_rolledbackby`, `sprk_createdbyperson`; BFF writer profile, approver-team reader profile); `sprk_flaggedrowcount`, `sprk_baselinedcount`, `sprk_willraisecount`, `sprk_baselinepasscompletedon`. No four-eyes column: it is per-environment config. Runs after 036a's script edit lands. | D-ON-23 (1) and (3); D-ON-18 importer identity |
| 012 | Adds `-IncludeDontMonitorFlag`: the flag on the 11 `EvaluatorGlobalReadableEntities` tables, not on `sprk_billingevent`; Writer (BFF) and Stamp (migration identity, Create only) field-security profiles; Entity.xml edits. Ships in 041's PR. The owning projects are told first; owner OK table by table. | D-ON-22 (2); ontology-r1 (b), (c); ebilling-r1 (1) |
| 016 | Baselining is suppressed. Signals readers are guarded by 041's compiler term (016 does not edit `Services/Signals`). The post-release verdict for each To Do generator (`TodoGenerationService` rules, `EligibleApproverRefreshJob`); any rule that would fire on imported history is escalated. | D-ON-23 (1), D-ON-22 (2) |
| 017 | The dispatcher re-reads the batch and adopts the Queued run matching `--correlation-id`; otherwise exits 1 `ONBOARDING_STAGE_RUN_NOT_QUEUED`. The job never creates runs or writes a person; `--person` exits 2. | D-ON-18/20; 042 |
| 030 | Descriptor `triggerPolicy` block; `Registry/TriggerPolicyColumnCatalog.cs` implements 040's catalog. | 040 needs the declared columns per table |
| 031 | Extract and profile check allowed states; no person writes. | 017 amendment |
| 034 | The validate stage expands and validates the stored policy request into `sprk_triggerpolicy`; hash and counts in `summary.json`; `ONBOARDING_TRIGGER_POLICY_MISSING` blocks Validated. | Policy request (048) validated by the job |
| 036 | State model (Baselining; Verified → Released removed; 11 x 11 matrix). 036b round 2: Routed run create with the owner passed by the BFF caller, Queued runs, `FindQueuedAsync` / `MarkRunningAsync` / `CompleteAsync`. 036c: policy hash at approval, four-eyes switch (`ONBOARDING_STAGER_UNKNOWN` 409, `ONBOARDING_FOUR_EYES_REQUIRED` 403), Decision Record facts. Same scope recorded in `tasks/036-BLOCKED.md`; Q-O7 answered. | D-ON-23; Q-O7 |
| 037 | The load gate checks the policy hash, passes the policy to the writer, writes `sprk_flaggedrowcount`. | 044 |
| 048 (own) | Correction kind refused at create; kind stored once as `sprk_batchkind`. | Consistency with 060 |
| 060 | Note only: `--kind` can no longer reach the job; re-scope at Step 0 to read the kind from the batch (set by 048). | Conflict found while amending 080 |
| 062 | Release: Verified → Baselining, `sprk_releasedby`, enqueue 045, Don't Monitor Decision Record when flagged count > 0. Confirm route: Baselining → Released only when the pass is complete and N and M match. Rollback: server-side, `sprk_rolledbackby`, started through 042, four-eyes by a second confirmer; deletes only rows stamped with this batch and Created by it, children first; skips and reports rows modified since import or now secure; deletes the batch's Signals (Baselined included) and stage runs except its own; lists Baselined Signals outside the batch. Separate window-only rollback role on the migration app user; `-Verify` reports it if left on; the migration role never holds Delete. | D-ON-22 (3); D-ON-23 (3) |
| 070 | The `sprk_ipright` descriptor's `triggerPolicy` block declares the IP facts. Codes: IP type, office, filing-type code, lifecycle status. Dates: filing, earliest priority, registration or grant, expiry, and next renewal due when imported. Engine-only facts (`renewal.*`, `parentChain`) are excluded. | rules-engine-r1 IP-facts note; those columns were not in 070's scope |
| 080 | `Start-OnboardingStage.ps1` calls 042's route (no `az containerapp job start`). New actions: create batch, set policy, release, confirm release (N/M typed back), rollback request and confirm, Don't Monitor set and clear. The runbook covers presets, record cutoff vs cutover instant, Baselining, four-eyes, Don't Monitor and rollback. | D-ON-23; 042, 046, 048 |

`TASK-INDEX.md` has rows for 040–048, updated dependencies and gates, groups M–R, and a D-ON-23 wave block.

## Open dependencies on other sessions and the owner

| Who | Open item |
|---|---|
| ontology-r1 | Review 041 (`Services/Signals/**`), 045 and 046's clear path. Confirm the column name `sprk_dontmonitor`. The Baselined option value (100000005 unless DEV holds it) is checked read-only at execution, so no answer is needed now. |
| uac-r2 | Gates on 042, 043, 044, 046, 048. Confirm "only the BFF creates stage runs; the owner is passed into the shared store" (036b round 2). Census dispositions for the new routes and person columns. Rollback role scope and the app identity that holds it (062). |
| rules-engine-r1 | None open. Send it the final 040 signatures when the task lands. |
| ebilling-r1 | None open. Tell it before the column lands on invoice, budget and budget revision; the 043 PR names the column for ISS-067 #3934. |
| Intake, comms, finance owners | Tell them before the column lands on `sprk_servicerequest`, `sprk_communication`, `sprk_budget` and `sprk_budgetrevision` (ontology-r1 (c)). |
| Owner | Each live schema apply (table by table), creating the "Monitoring administrators" team and its membership, the four-eyes switch value per environment, the 047 what-if and deploy, each rollback-role assignment and removal, and 062 step 1 (b): list updated rows only, or also reset `sprk_importbatch`. |

## Undecided (recommendations)

1. **Where the policy is validated.** The BFF stores the request and the job validates it at validate (034), instead of moving descriptors into the shared library. Recommended: keep it this way; it keeps descriptors in one place.
2. **A batch with no policy.** Recommended: it cannot reach Validated (`ONBOARDING_TRIGGER_POLICY_MISSING`); the operator must pick a preset explicitly.
3. **Who creates stage runs.** Recommended: only the BFF, with the owner passed in; the job adopts the run. Needs uac-r2 confirmation.
4. **`sprk_stagedby` is the last pre-approval stager.** An earlier stager is not checked by four-eyes. Recommended: accept for r1 and say so in the runbook.
5. **Rollback app identity.** Recommended: the job's migration application user, holding the rollback role only for a window.
6. **Rollback four-eyes.** Recommended: a second approver-team member confirms, different from `sprk_rolledbackby`.
7. **"Modified since import".** Recommended: the conservative test (another `modifiedby`, or `modifiedon` after Loaded).
8. **Stage-run deletion on rollback.** Recommended: keep the rollback's own runs as the audit trail.
9. **Column name.** `sprk_dontmonitor`, pending ontology-r1.
10. **Decision Record subject for memo, budget and budget revision.** Recommended: a Decision-Record-only map entry (Option B), as for the import batch, rather than the generic fallback.
11. **Post-release To Do generators.** Recommended: they honour the flag. 016 escalates each rule that would fire.
12. **Batch kind (060).** Recommended: set at create (048), read by the job from the batch; drop `--kind`.
