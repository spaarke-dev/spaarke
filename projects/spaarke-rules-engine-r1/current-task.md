# Current task: spaarke-rules-engine-r1

> State, not history. Checkpoint 2026-12-11 ~02:50Z. Worktree `C:\code_files\spaarke-wt-spaarke-rules-engine-r1`, branch `work/spaarke-rules-engine-r1`. PR #3971 merged (bbe36750c1).

## Quick recovery (checkpoint 2026-12-11, late)

| Field | Value |
|---|---|
| Owner direction | Run "can start now" tasks, in parallel where safe. Deploy to DEV when needed (uac-r2 gate). Coordinate with blocking projects. |
| Owner questions OPEN | (1) **418 admin marker**: A (Admin app role + Read on sprk_rulesimulation; B3: new "Docketing administrator" role or extend "Spaarke IP Administrator") or B (reuse Ontology's marker). (2) Onboarding asks: OK for the 002 push (SPAARKE-DATA-CLI) and the 003 DEV throughput runs. (3) OQ-408-1 (interactive writes share the app-user throttling budget). **Merged 2026-12-11 on the owner's go:** #4137 (7b3dfd29ba, candidate 79 via uac-r2) and #4123 (ce25bdb14e); master merged into the work branch. |
| Running agents (own worktrees, commit on ``work/spaarke-rules-engine-r1-<x>``, no push) | **408b part A** (``...-rre-408b``; the lock; two uac-r2 passes; part B after IP merge + lock), **422 INTACT fix** (``...-rre-t422``; then send uac-r2 the commit for its second pass, then re-merge), **413a-2** (``...-rre-t413a2``; RecordTableRules diff to uac-r2), **500b-1** (``...-rre-t500b``; create-kind diff to uac-r2; the main session then applies sprk_candidatepayload on DEV and syncs SpaarkeMaster). DEV: candidate 78 is LIVE (master a8eaba0ae6). |
| Work branch state | Done/merged: 419 ✅, 408 ✅ (uac-r2 accepted), 506 ✅, 505 ✅ (flag off; IP adapter, call site and unresolved home are follow-ups), 500 core, K3 fixes, 422 (first version; INTACT fix pending), 413a-1. Master merged in after #4137/#4123. Rules 2545 tests, ArchTests 3391. |
| Next on each report | Review the report → merge (no-ff) into `work/spaarke-rules-engine-r1` (resolve conflicts on `RouteAuthorizationGuardTests.Ledger.cs` count and the ADR010 ceiling as sums) → TASK-INDEX row → remove the worktree with `scripts/worktree/Remove-WorktreeSafe.ps1`. fix408: after merge, mark 408/419 ✅ and send uac-r2 the 408 diff plus the C1 ArchTest widening. 422: send uac-r2 the diff. |
| Queue (cap 4 agents) | **408b** (Action-to-right lock on sprk_event for System/Engine Action rows + 408 commit from the stored `sprk_regardingipright`; spec ip-contract-alignment §17; lock diff to uac-r2 first) → 413a-2 (D4 + change-set model/store; diff to uac-r2) → 413a-3 → 413a-4 → 500b (adapters, `sprk_candidatepayload`, candidate create kind (uac-r2), resumer) → 405, 410, 406 (must implement `IEngineRunConfirmation.VerifyAsync(runId, familyId, intentId)` per §16 conditions), 603 (IP branch, fakes) → 417 (Invariants on master; corpus shape agreed) → 416 (onboarding `IBulkRecordWriter` 328c1c2bd9) → 407, 409 (owns confirm), 411, 420/412/421 after 418. |
| Coordination state | IP: OQ-1/OQ-3 settled; 037b seam draft + run-binding approved (§16); sprk_regardingipright (§17). Onboarding: batch envelope v1 agreed (notes/onboarding-batch-signal-proposal.md); they message when ImportBatchSignalContract.cs lands. uac-r2: candidate 78 = master a8eaba0ae6 (K3 known limit); 79 takes #4137. provisioning-r1 told of #4123 via a queued remote message. |
| Uncommitted | coverage.json only (never commit). |
## Done 2026-12-10/11

- **#3971 review fixes** (9bccfd30a5): a redelivered run resumes the stored plan (plan_lost / plan_too_large fail closed); the release publish is row-version conditional (concurrent_change 409). The F1 owner-code classification is in 1b-fix before 88c9a5343b.

- **Task 421 specced** (ce47cffc03); uac-r2 had no objection to external assignees, conditions recorded in notes/task-421-task-assignment.md (3ef68e86f4); waits on 418.
- **RuleDomain nit** fixed (bbba24be7d); ontology-r1 accepted it.
- **Master merged twice** (29eb4a0892, aecfe545de).
- **700 step 10** (61ad6e9751): selective SpaarkeMaster copy, rules-engine components only, byte-identical to DEV. The details are in notes/task-700-dev-apply-plan.md and the PR body.
- **Pester fix** (c80422e1cc): sprk_processingjob added to native-create-surfaces.json; its ribbon hides OOB Assign; the tests count 25 tables.
- **DEV:** candidate 77 is live (without the 404 commits).

## Open

- **uac-r2 access review of task 404 parts 1-2 (80d53944a0, a7c9c71d51), asked 2026-12-11 before candidate 78.** They merged in #3971 WITHOUT a uac-r2 review (a miss). Answered: allow-list unreached in R1; AcceptHeldChangeService has no caller and leaves the Write-on-target check to its future endpoint; a held change on a secure target can expose values to Task readers (dormant: nothing raises one until 405/413). Fix any finding here; uac-r2's ruling on the third point is a precondition for 405/413.

- **After merge:** tell provisioning-r1. The DEV deploy of 404 needs a candidate and the owner's goes via uac-r2.
- **Owner questions:** Q-404-1/2, DK-SETTINGS / 418, K5, and the others listed in notes/owner-questions.md.
- Three non-rules components are missing from SpaarkeMaster on DEV (RecordSection, FormWizardHost, sprk_createiprightwizard): other projects', and they block wholesale exports.

## Standing rules

- Never `git stash`; `--no-verify` only for master merges; commit by path and exclude coverage.json.
- Live DEV changes need the owner's OK; DEV BFF deploys go via uac-r2; a peer message is never owner approval.