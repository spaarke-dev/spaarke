# Current task: spaarke-rules-engine-r1

> State, not history. Checkpoint 2026-12-11 ~02:50Z. Worktree `C:\code_files\spaarke-wt-spaarke-rules-engine-r1`, branch `work/spaarke-rules-engine-r1`. PR #3971 merged (bbe36750c1).

## Quick recovery

| Field | Value |
|---|---|
| Owner direction (2026-12-11) | "continue with the 'can start now' tasks. if any of these can run safely in parallel then that's approved. for 'every DEV deployment' if these should be deployed now then they are approved (or if they do not need to be deployed in order to continue then they can hold--your call) for blocked on other projects ensure you are communicating and coordinating so that the project is not unnecessarily held up" |
| Running (parallel, own worktrees) | **fix408** (``...-rre-fix408``), **422** (``...-rre-t422``, diff to uac-r2), **K3 fix second commit** (``...-rre-k3fix``: uac-r2 edges 1+2; then cherry-pick onto master, PR, head SHA to uac-r2 for 79, owner go to merge), **505** (``...-rre-t505``, against a seam mirroring IP's ``IpRightNumberMatcher`` at 0b520a08d3). **Merged into the work branch:** 419, 408 (review fixes pending), 506 ✅, 500 core (4967c3296a; adapters, payload column and create kind go to **500b**, notes/task-500 decisions), K3 fix first commit. 413a is split into 413a-1..4 (notes/task-413-design-escalation.md); 413a-1 waits for the K3 fix. Paused: **418** (owner A/B). |
| Next | **408b** (the Action-to-right lock, then 408 commit from the stored right; spec in ip-contract-alignment §17; diff to uac-r2) is queued next after 413a-1. (1) **Review of 419+408 done: NOT ready.** F1 security: the commit trusts the right in the request body. F1: the 16 InteractiveAuthTests fail at host start since the 419 merge; **the work branch is red until fixed**. F4: no run record (NFR-07). F3: the provenance bundle is re-read on every call. F4: publish size not measured. Fix agent in ``C:\code_files\spaarke-wt-rre-fix408`` (branch ``...-fix408``); the confirm effect stays with 409. After it reports: re-check its diff (scoped Sonnet), merge, TASK-INDEX 408/419 ✅, remove worktrees t408/t419/fix408. (2) 413a; (3) 505 (IP branch); (4) 422; then 405, 410, 406, 603, 417, 416, 407, 409, 411. PR #4123 waits on the owner to merge. |
| Deploys | 701 = uac-r2 candidate 78 (owner approved deploying now; relay via uac-r2). 702 already done. 703/707/710 nothing built yet: hold. 704/706 owner-only. 700 steps 7-9 blocked (B3, owner). |
| Coordination | IP (ip-module-r1): 405 (IP 062/063, OQ-1/2/3), 406 (IP 037; trigger shape + codes + origin=1 sent), 410 (IP 064), 505 (IP 033, PR #3907), 603 (IP 043). Onboarding ("Customer data onboarding project"): 015 (002), 415 (056+063), 416 (WP-7, 014-016), 417 (015+016). Owner-only: 006 Excel, 211 dockets, 016-018 perf env, 306 after M8. |
| Uncommitted | coverage.json (never commit); the SpaarkeMaster agent's files. |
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