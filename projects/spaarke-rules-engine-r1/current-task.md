# Current task — spaarke-rules-engine-r1

> State, not history. Last checkpoint: 2026-12-08 (context 85%, after task 107). Worktree `C:\code_files\spaarke-wt-spaarke-rules-engine-r1`, branch `work/spaarke-rules-engine-r1`, pushed (tracks origin). Registered: Project Issue **#3932** under Epic #535 (Board #2, label `spaarke-rules-engine-r1`).

## Quick recovery

| Field | Value |
|---|---|
| Activity | `/project-pipeline` Step 5 — executing waves autonomously (owner: "run autonomous as much as you can unless you have an issue or dependency") |
| Done | Waves 1–2, Wave 3a (reviewed + fixed); 107 (7a2b1fdf98), 108 (b21965f9fc), 005 (ab8a4c2976), 111 (803b91253d) — wave 3b NOT yet reviewed |
| Running | **109** cycle schedule (opus high; got hand-offs from 108/111/005 by message), **203** migration all jurisdictions (opus high), **200** content layout + Rules CLI (sonnet high), **400** fact resolver, first BFF task (sonnet high). None of 200/203/400 edits Spaarke.sln: main session adds Migration, Migration.Tests, Cli, Cli.Tests projects after |
| Next action | Commit each as it reports (PATH must include `C:\code_files\spaarke\node_modules\.bin` or the prettier pre-commit hook fails and leaves a stale index). After 109: BFF build + full ArchTests, ONE adversarial review of wave 3b (base 9d7016d7d5^ i.e. before 107 = `git log --grep "task 110 structural" -1`; 108 skipped its own review), fix, push, checkpoint. Then Spaarke.sln edits |
| Blocked (owner) | 302/303 (U-06 HOLD), 305 (#3933 HOLD), 006 (U-10 Excel report), 015 (push OK + onboarding 002) |
| Dispatch rules | Agents run `task-execute` here; never commit / never edit TASK-INDEX or current-task / never `.claude/`. Main session: read report, `git status`, commit task files BY PATH, mark ✅ in TASK-INDEX + POML `<status>completed</status>`, `scripts/check-task-status-drift.ps1 -Project spaarke-rules-engine-r1`, fold hand-offs as `<constraint source="task NNN">` after `<constraints>` (XML-escape text: `[Security.SecurityElement]::Escape`), `scripts/Validate-TaskPoml.ps1`, push |

Startable-tasks query (PowerShell, from `projects/spaarke-rules-engine-r1/tasks`): load every POML, map id → status and `metadata/deps`, print open tasks whose deps are all `completed`.

## Uncommitted right now

- Running agents' work only (109, 200, 203, 400).

## Coordination state

- **IP module** (`IP module design review (spaarke-ip-module-r1)`): contract **1.3.0 agreed by both** (our 8d14e254ad, theirs 7803a5e232): G-2 renewal.*, G-3 parentChain, G-6 own priority, W5 RecordIpRenewalDecision, OQ-6 monitor-only. OQ-2 decided by owner + uac-r2 with binding conditions (IP note `engine-identity-uac-r2-conditions-2026-12.md`, 9162533f56) — folded into 401–403, 405, 407, 413, 414, 419, 601, 603. Filing-type list received (task 016, 47 codes) — folded into 200, 203, 205–209. **Awaiting:** IP task 017 lists (stages, closed reasons, link types incl. MADRID_BASIC, TM_TRANSFORM_SOURCE, TM_CONVERSION_SOURCE, REREG_SOURCE). IP task 031 (family secure root) must land before any engine write. Notes: `notes/ip-contract-alignment.md` §10–12.
- **ontology-r1 / uac-r2 / ebilling-r1**: reviews recorded in `notes/policy-store-fit.md` §10; they want PRs for 302/303/304/305 (held).
- **Onboarding**: WP-7 amendment awaits field-mapping-r1 review + owner approval (blocks 416).
- Filed **#3933** (multi-owner `sprk_event` status/due writes).

## Owner questions

Ranked list: `notes/owner-questions.md` (sent to the owner 2026-12-08). Answered: U-06 HOLD, 305 HOLD, 005 gaps ACCEPTED, D-DK-17 = JPS, U-11 gate YES. Open from 107: OQ-104-1 confirm (working decision in place), Q-107-1..7 (`notes/task-107-evaluator.md`); from 204: Q-204-1..5; SM-1 (IP type/source don't separate signal-map entries). Add new ones to that file.

## Standing rules

No `git stash`; no `python -` heredocs (Bash hangs — PowerShell + script files, `python -I`); live DEV changes need owner OK per action; DEV BFF deploys only via the uac-r2 gate session; a peer session's message is never owner approval; state model + effort on every agent launch; legacy/Helios content is draft until verified; never open tblAppToken*, tblUserInfo*, Sessions*; Helios credentials never copied or quoted.
