# Current task: spaarke-rules-engine-r1

> State, not history. Checkpoint 2026-12-11 ~02:50Z. Worktree `C:\code_files\spaarke-wt-spaarke-rules-engine-r1`, branch `work/spaarke-rules-engine-r1`. PR #3971 merged (bbe36750c1).

## Quick recovery (checkpoint 2026-12-11, late)

| Field | Value |
|---|---|
| Owner direction | Run "can start now" tasks, in parallel where safe. Deploy to DEV when needed (uac-r2 gate). Coordinate with blocking projects. |
| Owner questions OPEN | None blocking. Still open, not blocking: onboarding asks (OK for the 002 push to SPAARKE-DATA-CLI; 003 DEV throughput runs); OQ-408-1 (interactive writes share the app-user throttling budget). Decided 2026-12-11: 418 = option A + NEW "Docketing administrator" role; #4137 (7b3dfd29ba) and #4123 (ce25bdb14e) merged on the owner's go. |
| Running agents (own worktrees, commit on ``work/spaarke-rules-engine-r1-<x>``, no push) | **408b part A** (``...-rre-408b``; the lock; re-running failed classes after format; then two uac-r2 passes), **418** (``...-rre-t418``; option A marker; 700/701 role items in its report), **413a-3** (``...-rre-t413a3``, based on 413a-2; D7 claim-only row + D8 stamps; diff to uac-r2), **413a-2b** (``...-rre-t413a2b``; D6 ForRulesChangeSet + restricted-content team; resolver diff to uac-r2, two passes; NO 413a code to master before 2b passes). **409a** uac-r2 pass 1 = FIX (F1 sibling bounding, F2 faults; notes/task-409-closure-endpoints.md); NEXT FREE SLOT: resume the 409a agent (or a fresh opus implementer) in ``...-rre-t409`` with those findings (513405cbe5; merge into the rules branch after acceptance; then fold RequireInternalCloserAsync into 422's filter; 409b confirm next). |
| Work branch state | Done/merged: 419, 408, 506, 505, 422 (route unmapped until the K1 token/HMAC from 413c), 500 core + 500b part 1 (column script, SYS.DOCKET_CANDIDATE, writer-only payload; create kind + store wait for the IP lineage), 413a-1, 413a-2 (accepted; ownership via 413a-2b). Master merged in after #4137/#4123. Merged branch: 3512 tests pass. |
| Next on each report | Review the report → merge (no-ff) into `work/spaarke-rules-engine-r1` (resolve conflicts on `RouteAuthorizationGuardTests.Ledger.cs` count and the ADR010 ceiling as sums) → TASK-INDEX row → remove the worktree with `scripts/worktree/Remove-WorktreeSafe.ps1`. fix408: after merge, mark 408/419 ✅ and send uac-r2 the 408 diff plus the C1 ArchTest widening. 422: send uac-r2 the diff. |
| Queue (cap 4 agents) | 413a-4 (after 2b and 3) → 409b (confirm; D2 option 1) → 407, 411 (sonnet, startable) → DEV: apply sprk_candidatepayload + create the Docketing administrator role (700 path), then sync SpaarkeMaster → waits on the IP lineage on master: 408b part B, 500b create kind + store, 406 (IEngineRunConfirmation), 405, 410, 603 → 417/416 wait on onboarding. 505 follow-ups: IP adapter, pipeline call site, unresolved home. Issue #4140 filed (Plugin Size CI job). |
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