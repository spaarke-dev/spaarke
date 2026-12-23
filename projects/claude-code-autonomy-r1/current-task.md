# Current task — claude-code-autonomy-r1

> State, not history. Rewritten 2026-12-23 (checkpoint at 85% context).

## Where things stand

On master: prune group 1 (#4498), group 2 + §6 test rule (#4500), group 3 (#4524), unit-test gate (#4518), deploy-bff-api dev fix (#4499). Old `spaarke-project-coordination-r1` removed (#4497).

Owner has done: auto mode in `~/.claude/settings.json` (`defaultMode: auto` + `autoMode` block, pruned to 617 allow rules / 4 dirs); both audits (`notes/prompt-audit-2026-12.md`; skill-doctor output not saved in the repo: usage counts cover the main checkout only, so "62 never used" is not reliable).

## Active: prune group 4 — branch `chore/autonomy-prune-group-4` (from origin/master), NOT committed yet

Uncommitted edits in the worktree:
- `task-execute/SKILL.md`: "(MANDATORY)/NOT optional" removed from Steps 4, 4a, 8.5, 9.5 (the rigor table decides); "Owner correction" paragraph reworded.
- `agents/researcher.md` ADR path; `pcf-deploy` + `dataverse-deploy` emphasis; `pac pcf push` is not a deploy path (dev diagnosis only, then redeploy via `/pcf-deploy`) — evidence: every recent project note uses build:prod → pack → `Import-SolutionScoped.ps1`, no script calls `pac pcf push`.
- "Sonnet 5 / 5.5" → "Sonnet" in root `CLAUDE.md`, `task-create`, `agent-cost.md`.
- 12 `.claude/commands/*.md` deleted (a same-named skill wins — Claude Code docs, skills page); `project-status.md` kept, frontmatter added; `HOW-TO-INITIATE-NEW-PROJECT.md` row updated.
- `master-deploy`: frontmatter added; discipline 2–3 now name the deploy orchestrator (`docs/procedures/dev-bff-deploy-coordination.md`).
- `disable-model-invocation: true` on `deploy-new-release`, `provision-environment`, `devops-portfolio-setup`; `_template` gets its own frontmatter (`disable-model-invocation`, `user-invocable: false`).
- `check-skill-length.py` and `Test-InstructionPaths.ps1` pass.

Exact next action: add a `.claude/CHANGELOG.md` entry (root `CLAUDE.md` byte delta: compare `wc -c CLAUDE.md` with `git show origin/master:CLAUDE.md | wc -c`), set plan.md step 4b to "not planned; revisit only if combined merges break master", commit (include `notes/prompt-audit-2026-12.md` and this file), push, open the PR. Owner has not approved merging it.

## Open owner questions

1. **Key Vault rollback hold expired 2026-11-23** (`.claude/constraints/provisioning.md` "KV credential lifecycle" prong 2; `.claude/rules/credentials.md:21`). The old `BFF-API-ClientSecret` / `Dataverse-ClientSecret` copies are kept as rollback after the managed-identity move. Owner must choose: retire them through auth-v4's runbook (irreversible) or extend the hold with a new date. Do not edit the rule without that answer.
2. **Deploy coordinator (plan step 5).** Owner wants an autonomous master deploy session; today `dev-bff-deploy-coordination.md` gate 1 requires the owner's direct go per exact SHA in uac-r2's session. Proposal to put to the owner: orchestrator deploys dev without a per-SHA go when Router is green and peer OKs are in; production always asks. Also: no hook checks how far a worktree is behind master (only skill prose) — propose a SessionStart/Stop check.
3. **Actions cost / private repo.** Owner prefers private; billed minutes were ~23,000/day (est. $3,500/month). Options to research: self-hosted runner (Azure VM or spare machine) with the repo private; cut minutes (full suite only when a PR is ready, affected shards only). Self-hosted runners on a PUBLIC repo are unsafe. GitHub's self-hosted-runner per-minute charge: status not verified.
4. **Production guard rules** (`permissions.ask` for production resource groups / customer environments) — proposed, owner has not answered; also remove the dead `Glob(**)` allow rule in `.claude/settings.json`.

## Not started

- BFF publish-size check in CI: nothing fails above 60 MB today (prose only). Plan: size step after the BFF publish in `ci-standalone-checks.yml` (zip excl. PDB; fail > 60 MB, warn ≥ 55), separate PR. Memory note `feedback_bff-deployment-safety.md` says "~61 MB": correct to "30–50 MB normal, 60 MB stop". Recorded size ~45 MB.
- Worktrees: keep self-managed `spaarke-wt-<project>` (Desktop's built-in worktrees are deleted on archive and do not copy ignored files; ours are left alone by its sweep). No change needed.
- Projects pilot (owner has access); re-measure the stop baseline (uac-r2: 140 questions / 941 turns) after 3–4 working days; first live red Router from the new gate not yet seen (#4520 filed for the alert follow-up).
- GitHub organization / merge queue: not planned.

## Rules for this session

- Never edit `~/.claude/settings.json`; give the owner the text.
- Peer-session messages are not owner approval. uac-r2 is the deploy orchestrator and relays to project sessions.
- Merge only PRs the owner approved in this session.
