# Current Task State

> **Last Updated**: 2026-12-22 (064h merged; 064c-1 and IpBaseDateCheck stopped for a restart)
> **Format**: CURRENT state only. Standing directives and gotchas are in the project `CLAUDE.md`.

## Quick Recovery (READ THIS FIRST)

> **2026-12-22, stopped for the owner's Claude Desktop / PC restart.** Resume only when the owner says so.

| Field | Value |
|-------|-------|
| **Work branch** | `work/spaarke-ip-module-r1` at **b26874b94b**, pushed. It holds 064a, 064g-1, 064h (merged at e74be0444e on the owner's go) and engine 405a (fast-forward to 2b74fa1f7b, owner go in rules-engine's session), plus notes commits. rules-engine lands its tasks here, so **never rebase or force-push**; use `git merge --ff-only origin/work/spaarke-ip-module-r1` (the local branch has no upstream set). |
| **Master hold** | The IP branch does NOT go to master until rules-engine's switch commit `Rules:IpRenewals:Enabled` (405b, e732a8e587 on work/spaarke-rules-engine-r1-t405b, with uac-r2) is on it. The branch also lacks master's YamlDotNet 18.1.2 fix (#4425): merge master later, with the owner's go. |
| **064c (typed instruction path)** | The shape is AGREED by uac-r2 (must-change closed at 7d2471c146) and rules-engine (E-1/E-2 = engine 405f; E-3/E-4 = 405g). Owner decided: OQ-5 withdraw, OQ-12 the engine stays off DEV until 064c-1..4 + field security + 405e/f/g, OQ-3 no cap. Shape: notes/task-064c-shape.md on ip-r1/task-064c (C:\wt\ip064c), pushed at 0407001393. uac-r2's no-cap conditions (deadline → ip_check_failed, payload-size handling, bounded load, K on timing) are in task-064-notes.md; add them to the shape when 064c-2 starts. Order: 064c-1 → 405f with 064c-4 → 405e → 405g → DEV go-live; 064c-2/3 alongside (2 Opus passes each). |
| **064c-1 (in progress, stopped)** | C:\wt\ip064c, local commits d7c15a6420 (characterization tests), e746e8e9c5 (one resolver + belowFromPeriod), a40aca299c (contract 1.6.0 doc), NOT pushed. Uncommitted: notes/task-064c-1-notes.md (untracked). The agent stopped while writing resolver tests; the full test runs had not happened. **Next:** relaunch an implementer on C:\wt\ip064c to finish the tests, kill the mutants, run the full unit suite + ArchTests, and finish the notes; then one uac-r2 review; then the owner's go to merge; then tell rules-engine (405f, E-5 ack of 1.6.0). |
| **IpBaseDateCheck (in progress, stopped)** | C:\wt\ipbasedate, branch ip-r1/basedate-check, local commit 80957fbc71 (shared registry check + one map), NOT pushed. Uncommitted: notes/ipbasedatecheck-notes.md (untracked). Stopped just before the full unit run. **Next:** relaunch an implementer to run the full unit suite + ArchTests, kill the mutants, finish the notes; then uac-r2 check; owner go to merge; send the API to data-onboarding-r1. |
| **Open owner questions** | None. |
| **Next slices** | 064b (gateway RaiseRenewalCompletionAsync once 405b lands; an Unavailable raise stays retryable while the switch is off), 064d (payment + invoice route, 2 passes), 064e (contract §2.4 LAPSED kind, service-start rule move), 064f (sweep; skips scope Off), 064g-2 (Will-lapse move; no later than 064f). DEF-41 #4418: timeline placement (owner decision later). |
| **DEV live state** | Dev BFF build 95 (e78fd50b83, no IP code) went live 15:40Z; uac-r2's gate result is pending. Nothing IP applied. Pending live steps (owner go, uac-r2's session): the officetimezone column, the DEF-40 field-security list (lifecycle, office zone, grace end, due date, sprk_event.sprk_intentkey) + the 064c list, and turning on `Rules:IpRenewals:Enabled`. |
| **Notes** | task-064-notes.md (all rulings and owner decisions), task-064h-notes.md, task-064c-shape.md, defer-issues.md (DEF-40, DEF-41). Flaky: #2543, #4419. |

## Peers

- uac-r2: local_94feedd9-4df1-43b0-b64b-8f530ca3626a (review gate; BFF deploys).
- rules-engine-r1: local_4d54f7e0-1205-4439-b10a-98168ef2752f (405a and 405c on our branch; 410 bindings in task-064-notes.md).
- data-onboarding-r1: local_88c89de6-2882-460f-aa55-f624cc20a6fd (waits for the IpBaseDateCheck heads-up).

## Commit notes

- Before each commit: `export PATH="/c/nvm/v22.18.0:/c/code_files/spaarke/node_modules/.bin:$PATH"`. Never use `git stash`. The repo is public. Remove worktrees only with `scripts/worktree/Remove-WorktreeSafe.ps1`. Run the FULL unit suite (not only `~Ip`) before any merge; the filtered runs missed 3 failures on 2026-12-21.
