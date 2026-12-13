# Current task: spaarke-rules-engine-r1

> State, not history. Checkpoint 2026-12-11 ~01:30Z (context at 86%). Worktree `C:\code_files\spaarke-wt-spaarke-rules-engine-r1`, branch `work/spaarke-rules-engine-r1`, pushed HEAD c80422e1cc. PR #3971 is READY FOR REVIEW (no longer draft), Auto-fix ON. **The OWNER SAID "you can merge #3971"** (2026-12-11), once CI is green and the review findings are fixed. The ontology-r1 gate is cleared at 61ad6e9751.

## Quick recovery

| Field | Value |
|---|---|
| Activity | **Fixing the Codex review findings on #3971 before merging (owner OK to merge).** |
| In flight | Two implementer agents, working uncommitted in this worktree: (1) opus, P1 `EvaluateActionJobHandler` retry: persist the plan before executing, resume the stored plan on redelivery, fail closed `rules.run.plan_lost`; (2) sonnet, P2 `ReleaseImporter` publish: a row-version-conditional Draft->Published write, so a lost race does not refresh appliedon (new code, e.g. `rules.release.concurrent_change`). |
| Next action | When both agents report: review the diffs, build, run the Rules unit tests and the full ArchTests, and commit by path. Reply in both Codex inline threads (comment ids 4881709124 P1 and 4881709138 P2) with one line plus "_🤖 Addressed by [Claude Code](https://claude.com/claude-code)_", then resolve them. Push. Wait for CI green; read the Tier 1 and Tier 2 test job annotations (Tier 2 can hide failures). Then `gh pr merge 3971 --merge` (owner OK), and tell provisioning-r1 (local_5ce4ec98...) that #3971 merged, with SpaarkeMaster 1.3.8.0 in source. |
| Background | The local full ArchTests + unit + Rules tests run (task bqwftx28u) and a `gh pr checks --watch` (bj0w974b6) were started at 61ad6e9751; both are now stale (HEAD moved). |
| Uncommitted | The agents' edits, plus `content/docketing/migration/reports/coverage.json` (never commit it). |

## Done 2026-12-10/11

- **Task 421 specced** (ce47cffc03); uac-r2 had no objection to external assignees, conditions recorded in notes/task-421-task-assignment.md (3ef68e86f4); waits on 418.
- **RuleDomain nit** fixed (bbba24be7d); ontology-r1 accepted it.
- **Master merged twice** (29eb4a0892, aecfe545de).
- **700 step 10** (61ad6e9751): selective SpaarkeMaster copy, rules-engine components only, byte-identical to DEV. The details are in notes/task-700-dev-apply-plan.md and the PR body.
- **Pester fix** (c80422e1cc): sprk_processingjob added to native-create-surfaces.json; its ribbon hides OOB Assign; the tests count 25 tables.
- **DEV:** candidate 77 is live (without the 404 commits).

## Open

- **After merge:** tell provisioning-r1. The DEV deploy of 404 needs a candidate and the owner's goes via uac-r2.
- **Owner questions:** Q-404-1/2, DK-SETTINGS / 418, K5, and the others listed in notes/owner-questions.md.
- Three non-rules components are missing from SpaarkeMaster on DEV (RecordSection, FormWizardHost, sprk_createiprightwizard): other projects', and they block wholesale exports.

## Standing rules

- Never `git stash`; `--no-verify` only for master merges; commit by path and exclude coverage.json.
- Live DEV changes need the owner's OK; DEV BFF deploys go via uac-r2; a peer message is never owner approval.