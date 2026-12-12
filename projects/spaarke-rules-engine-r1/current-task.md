# Current task: spaarke-rules-engine-r1

> State, not history. Checkpoint 2026-12-11 (late evening). Worktree `C:\code_files\spaarke-wt-spaarke-rules-engine-r1`, branch `work/spaarke-rules-engine-r1`.

## Quick recovery (checkpoint 2026-12-11, late)

| Field | Value |
|---|---|
| Owner direction | Run "can start now" tasks, in parallel where safe. Deploy to DEV when needed (uac-r2 gate). Coordinate with blocking projects. |
| Owner questions OPEN | **(1) Docketing administrator role Read depth on sprk_rulesimulation: Basic (recommended by uac-r2 and me) or Organization.** Task 700 must not build the role until answered; the role ships in SpaarkeMaster/Roles. **(2) The two expired person-created outbox rows on DEV:** delete them or not (recommended: delete after the #4168 fix lands); untouched until then. provisioning-r1 is asking the owner whether #4168's role edit rides SpaarkeMaster 1.3.9.0. Not blocking: onboarding 002 push and 003 DEV runs; OQ-408-1. |
| Running agents (own worktrees; commit, no push) | **413a-3 fix RUNNING** (``...-rre-t413a3``; uac-r2 pass 1 F1-1..4, F4-1, F3-1). **418 RUNNING**: c93511e964 pushed (pass-1 fixes); now K4 (marker not inheritable via team) + uac-r2 A1 (generic delete refused on sprk_policy/policyversion) + A2 (in-force columns writer-only incl statecode, pointer, InForceFrom, version, lookup, Mandatory) + B (generic read of sprk_rulesimulation refused, file:line); then uac-r2 pass 2 on whole 418. 413a-2b: pass 2 one-liners fixed in main session 97a76e5f34 (pushed), awaiting uac-r2 scoped check then merge; #4172 filed. #4168 outbox fix: **PR #4178 open** (head 6fb863adea; uac-r2 ACCEPTED all; merge on owner's go with Router + Client lint green and Tier 2 annotations read; follow-ups #4176 (lower Read Deep on existing envs, provisioning) and #4177 (non-Core-User recipients lose notices; rulings in the issue comment; own PR after #4168)) was head 4a27983344 (code accepted by uac-r2 pass 1; Core User keeps only Read Basic (recipient must own the row); gap NOTIFICATIONOUTBOX-4168 for the release after 1.3.9.0; AFTER #4173 merges: merge master, set ``["NOTIFICATIONOUTBOX-4168"] = new Version(1, 3, 9, 0)`` in FeatureRolePrivilegeGuardTests PendingNextReleaseRemovalGaps + the "1.3.8.0" wording, expect a conflict at the gap-list assertion; DEV Read lowered by hand on the owner's go after merge, then -Verify); was: with uac-r2 for two passes (asked: census exception, removing Core User Delete/Share too); provisioning-r1 told writes are app-only (no BFF-first order); PR to master on the owner's go; worktree ``...-rre-outbox`` kept. Slot free: nothing startable until 418/409a/413a merge (421 waits on 418). 409a pass-2 fix DONE d8380907d6 (pushed; uac-r2 scoped check pending, then merge into rules branch; worktree ``...-rre-t409``). in ``...-rre-t409`` (retry uses the STORED completion date, 409 on a different date; require sprk_sourceaction, 422 no_source_action, also in CompletionActionEnqueuer; notes/task-409-closure-endpoints.md "pass 2"); then a scoped uac-r2 check closes 409a and it merges into the rules branch. |
| Work branch state | Done/merged: 419, 408, 506, 505, 422, 500 core + 500b-1, 413a-1, 413a-2, **408b part A** (uac-r2 accepted; merged; Rules/lock tests on the merged branch running in the background). Pushed and with uac-r2: 409a (09f3fed5b1, pass 2 FIX), 413a-2b (68762758b9, pass 1 FIX), 418 (b0e40afb02, pass 1 FIX). |
| Next on each report | Review the report → merge (no-ff) into `work/spaarke-rules-engine-r1` (resolve conflicts on `RouteAuthorizationGuardTests.Ledger.cs` count and the ADR010 ceiling as sums) → TASK-INDEX row → remove the worktree with `scripts/worktree/Remove-WorktreeSafe.ps1`. fix408: after merge, mark 408/419 ✅ and send uac-r2 the 408 diff plus the C1 ArchTest widening. 422: send uac-r2 the diff. |
| Queue (cap 4 agents) | 409a pass-2 fix → 413a-4 (after 2b and 3 accepted; ChangeSetStore gets the singleton app resolver) → 409b (confirm; D2 option 1) → 421 (needed by 407 and 411) → DEV: sprk_candidatepayload apply + the Docketing administrator role (after the depth answer) → waits on the IP lineage on master: 408b part B (anchors only on IsEngineStamped; PlanExecutor refuses when a settings loader is registered but nothing loaded), 500b create kind + store, 406 (IEngineRunConfirmation + the wizard action-code field from ip-module-r1, names pending), 405, 410, 603 → 417/416 wait on onboarding. **Blocked:** 407 (notes/task-407-design-escalation.md: needs 421's map; P2/P5 ruled by uac-r2; P3 deterministic outbox id from intent key + recipient; P4 RulesNotice kind; outbox must be writer-only) and 411 (notes/task-411-design-decisions.md: needs 409a merged, 407a, 421, sprk_officetimezone column; bad zone fails closed). |
| Coordination state | uac-r2: reviews above; 413a master precondition: SpaarkeMaster 1.3.9.0 (carries sprk_rulesimulation) PUBLISHED and imported on every H7c stamp before a control plane with the new restricted-content config deploys; on DEV `Set-CustomerOwnerTeams -Apply`/`-Verify` before the 413a-4 BFF. provisioning-r1 (local_5ce4ec98) building 1.3.9.0, holding L2 deploys carrying the config. sprk_rulesimulation is live on DEV with prvReadsprk_RuleSimulation. Issues filed today: #4159 (origin-1 events), #4168 (outbox forgery). messaging-r4 does not own the notification spine (spaarke-notification-spine-r1, no live session). IP: Known gains the wizard action code. |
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
