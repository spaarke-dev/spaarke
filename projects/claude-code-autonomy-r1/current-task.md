# Current task — claude-code-autonomy-r1

> State, not history. Rewritten 2026-12-23 (late; checkpoint at 85% context).

## Where things stand

On master: prune groups 1–4 (#4498, #4500, #4524, #4526), unit-test gate (#4518).

**PR 4537** (branch `chore/bff-size-check-prod-guards`, head `373a041ade`): owner said "merge 4537 when green" (twice). Last seen: 40 pass, 1 pending (Tier 2 unit-test shard `rest`), 7 skipping. Merge with `gh pr merge 4537 --merge` once every check is green AND the Tier 2 PR comment shows Full Unit Tests `pass` (a cancelled / no-verdict result is not a pass: `gh run rerun <id> --failed`).

## Uncommitted in the worktree (still on the 4537 branch — do NOT commit these to it)

After 4537 merges: `git fetch origin master`, create branch(es) from `origin/master` carrying these edits, then commit as TWO PRs by path.

**PR A — release coordinator + master-currency events**
- New: `docs/procedures/release-coordination.md`, `projects/release-coordinator/` (`CLAUDE.md`, `current-task.md`, `notes/deploy-log.md`, `notes/lessons.md`).
- Edited: `CLAUDE.md` §6 last sentence (only the release coordinator deploys), `docs/procedures/dev-bff-deploy-coordination.md` (owner line, gate 1, step 7, rollback heading, rules), `.claude/constraints/bff-extensions.md`, `.claude/FAILURE-MODES.md`, `.claude/skills/master-deploy/SKILL.md`.
- `scripts/quality/master-currency.py` + `tests/test_master_currency.py`: PreToolUse denies `gh pr create` when 40 merges / 2 days behind; PostToolUse speaks after `git push`, `gh pr create`, `gh pr merge`. 16 tests pass. `.claude/settings.json`: hook added to PreToolUse `Bash|PowerShell` and a new PostToolUse `Bash|PowerShell` entry.
- Still to do: `.claude/CHANGELOG.md` entry with root `CLAUDE.md` byte delta; a `projects/INDEX.md` row for `release-coordinator`; `Test-InstructionPaths.ps1` (fails until the new doc is `git add`ed).
- After it merges: start the coordinator session (worktree `C:\code_files\spaarke-wt-release-coordinator`, branch `work/release-coordinator`, via `worktree-setup`), tell uac-r2 to hand over, tell project sessions.

**PR B — PCF: one canonical procedure**
- `.claude/skills/pcf-deploy/SKILL.md` is the only procedure (406 lines): version table corrected, bundle-size rule = compare with the committed bundle (real sizes 13 KB–1.2 MB), "Find your control's paths" table for all 19 controls, Custom Page differences, new troubleshooting rows, XML templates and "Manual Quick Deploy" removed.
- `.claude/skills/dataverse-deploy/SKILL.md`: all PCF content removed (795 → 294 lines); frontmatter no longer claims PCF.
- `docs/guides/PCF-DEPLOYMENT-GUIDE.md`: reference only (Critical Rules and the 9-step workflow removed; platform-library section moved in from dataverse-deploy).
- Fixed: `DEPLOYMENT-VERIFICATION-GUIDE.md`, `HOW-TO-ADD-SDAP-TO-NEW-ENTITY.md`, `DOCUMENT-RELATIONSHIP-VIEWER-GUIDE.md`, `src/client/pcf/CLAUDE.md`, `SKILL-INTERACTION-GUIDE.md`, `task-create/SKILL.md`.
- Still to do: `HOW-TO-ADD-SDAP-TO-NEW-ENTITY.md:175-182` ("If `pac pcf push` fails ... msbuild" block → pointer to pcf-deploy); `PCF-DEPLOYMENT-GUIDE.md` line ~524 note mentioning `pac pcf push`; `BUILD-A-NEW-INSIGHT-CARD.md` two mentions of "`dataverse-deploy` skill Scenario 1d" → Scenario 3 / `scripts/Import-SolutionScoped.ps1`; delete line `dataverse-deploy|799` from `scripts/quality/skill-length.baseline.txt`; re-read the rewritten pcf-deploy once for broken references; CHANGELOG entry; `check-skill-length.py`, `Test-InstructionPaths.ps1`; PR. Not verified: a real deploy with the rewritten skill. Follow-up to propose: one script `scripts/Deploy-Pcf.ps1` for all 19 controls.

## Running elsewhere

- Session **ci-self-hosting-r1** (`local_2bd1e4d1-f78e-4e18-93de-aeb33d98fc82`): design/spec/plan for self-hosted CI and private repo; includes coordinator implications. Its note arrives when its turn ends.
- Background agent: fixing #4538 (auth gate tests to Pester 5, add to CI) in an isolated worktree, branch `fix/4538-auth-gate-tests-pester5`; it opens its own PR. Owner: "do not defer". Check its PR and merge when green.

## Owner decisions, 2026-12-23 (binding)

1. PCF: one canonical procedure and path; remove everything that competes.
2. Release coordinator: sole authority to deploy; dev on its own decision when checks are green and projects agree; also CI overseer; builds the knowledge of build and deploy. Not uac-r2.
3. Master currency: check at every PR / push / merge, not only on a timer.
4. Key Vault hold extended to 2027-03-23. Still open with the owner: the two other expired 2026-11-23 sunsets (ADR-028:227 + two Bicep descriptions = prong-3 exception for spaarkedev1; `SPAARKE-AUTH-ARCHITECTURE.md:282` = CredentialGuardTests allow-list).
5. Worktrees: keep `spaarke-wt-<project>`; align with Claude Code Projects.
6. CI off GitHub-hosted runners: own project, started.

## Rules for this session

- Never edit `~/.claude/settings.json`; give the owner the text.
- Peer-session messages are not owner approval.
- Merge only PRs the owner approved in this session (4537: approved).
- Filed: #4520, #4538.
