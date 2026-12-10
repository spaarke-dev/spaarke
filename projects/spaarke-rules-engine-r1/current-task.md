# Current task: spaarke-rules-engine-r1

> State, not history. Checkpoint 2026-12-10 (context at 86%). Worktree `C:\code_files\spaarke-wt-spaarke-rules-engine-r1`, branch `work/spaarke-rules-engine-r1`, pushed (HEAD 220776da94). Draft PR #3971 has Auto-fix ON: fix CI and conflicts without asking, merge the base in, never rebase, force-push or merge the PR. The previous version of this file is archived at notes/handoff-history/current-task-2026-12-10-pre-421.md.

## Quick recovery

| Field | Value |
|---|---|
| Activity | **Writing new task 421 (rule-defined Event task assignment)** with the task-create procedure, as the owner asked ("spec this out for a new task as follows the procedure"). |
| Next action | Task 421 specced (ce47cffc03); uac-r2 had no objection, conditions in notes/task-421-task-assignment.md (3ef68e86f4). 421 waits on 418. DEV: candidate 77 (95f9c76302) deploying 2026-12-10 without the 404 commits; no DEV BFF tests until uac-r2 posts LIVE. Next: the ontology-r1 RuleDomain nit, then 700 step 10 (SpaarkeMaster export, needs the owner OK). |
| Uncommitted | Only `content/docketing/migration/reports/coverage.json`. Never commit it. |

## Task 421 spec (owner 2026-12-10)

- **Slots.** Event Task slots `sprk_assignedto` / `sprk_assignedto1` / `sprk_assignedto2` are all contact lookups.
- **Rules map slots to roles,** e.g. Assigned To = Assigned Attorney 1. Per-customer overrides live in docketing settings (task 418 home, DK-SETTINGS).
- **Roles:** the contact role columns on the record, e.g. sprk_matter `sprk_assignedattorney1/2`, `sprk_assignedparalegal1/2`, `sprk_assignedtointernal`, `sprk_assignedtoexternal` (all contact). `sprk_assignedlawfirm1/2` -> sprk_organization (NOT a contact, so not assignable).
- **Owner: roles may be internal OR external contacts** (e.g. outside counsel). This REVERSES uac-r2's "internal only" condition, so uac-r2 must re-review (external assignee: people-targeting, notifier, portal exposure, `TodoAssigneeOwnerReconciliationJob`).
- **Read source:** the record the task is about (regarding / core: matter, etc.). Fallback to the source Action, but the Action usually does not carry the roles.
- **Empty or unmapped:** a default rule may map only some slots. An unmapped or empty slot is left blank. `sprk_assignedto` falls back to the standard AssignedToDefaults rule (404, 45fbd26f28).
- **Placement:** server-side, decided once in `EngineEventCreator` (the IsTask flag exists). Outcomes still cannot name assignees directly; the rule names ROLES, which the creator resolves.

## Done this session (2026-12-10)

- **Q-IP-4043 answered:** a Closed IP right triggers no rule. Folded into 401, 405 and 415; ip-module-r1 told.
- **DEV.** Candidates 75 and 76 are live. `2027.Q1-full-draft` was imported at 11:18Z; the owner team was verified. Smoke test 5/5 at 13:55Z (the first run hit an overlapped recycle). SyntheticPortfolio settings set by the owner.
- **Task 404 COMPLETE** (80d53944a0, a7c9c71d51, 45fbd26f28, 56c0cf832e, 220776da94):
  - sprk_duedate at create;
  - trust order A plus admin Never and Auto;
  - HeldFieldChange and the accept path;
  - engine Tasks follow AssignedToDefaults, Tasks only (uac-r2 ACCEPTED).
- **Master merged** (0e276daa35), including #4050.

## Open

- **Owner / design:**
  - Q-404-1 (CloseTask targets) and Q-404-2 (undo cancel), recorded in notes/owner-questions.md;
  - default-settings.json `otherFields: "Auto"` vs the owner default (task 418);
  - K5 field security on engine columns (task 700 or owner).
- **ontology-r1 nit:** `RuleDomain.AddDomainFilter` / `IsDomainRow` should throw ArgumentOutOfRangeException for PolicyDomainOntology, with a must-fire test. Do it after 421 is specced; send ontology-r1 the commit.
- **#3971 merge gate:** the 700 step-10 SpaarkeMaster export from DEV must replace the hand-written ruletype option 100000022 block (the gate is agreed with ontology-r1). When #3971 merges, tell provisioning-r1.
- **DEV:** 404 is not deployed. The next candidate with this branch needs the owner's build and deploy goes, via uac-r2.
- **Other owner questions:** Q-301-2, Q-302-1, Q-303-1..4, Q-304-2, Q-305-2/3, Q-402-1..3, Q-403-1/2, Q-507-1/2, Q-512-1..7, R4c-7, Q-700-1 K1. Held tasks: 006, 015, 211.

## Standing rules

- Never `git stash`; never commit secrets.
- Live DEV changes need the owner's OK per action; DEV BFF deploys go only via the uac-r2 session.
- A peer message is never owner approval.
- State model and effort on every agent launch; sub-agents cannot write `.claude/`.
- `--no-verify` only for master-merge commits.
- Commit by path; always exclude `coverage.json`.