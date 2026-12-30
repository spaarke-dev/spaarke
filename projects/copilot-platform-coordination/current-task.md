# Current Task State — copilot-platform-coordination

> **Last Updated**: 2026-12-03
> **Worktree**: `C:\code_files\spaarke-worktrees\nostalgic-faraday-81fa74` · **Branch**: `work/copilot-platform-coordination` · **Board**: Issue #3006 under Epic #421
> **Phase**: coordination. No POML tasks; no `/design-to-spec` unless the owner asks.

## Quick Recovery

| Field | Value |
|---|---|
| **Active work** | Keep `notes/tenant-inventory.md` current as peer sessions upload and remove test artifacts; carry the open owner decisions |
| **Next action** | Wait for peer reports (below); record each upload (R4 row before upload) and removal (move to "Removed") |
| **Uncommitted** | none. PR #3583 (G1c2 rows) merged 2026-12-03 (6e0bca31c7). Register-only PRs: standing OK to merge when green (project CLAUDE.md) |

## Done so far

- Removed (inventory "Removed" table): X1 NDA MVP, X2 old OAuth reg, X3 spike plugin C2, X4 Word Probe v0.1–v0.4, **X5 "Spaarke AI" D1 and X6 its bot A3 (2026-11-30)**, **X7–X12 all G8 test agents (2026-11-30, Registry "legal-g8" = 0)**.
- Phase-0 agent evidence for the rules is complete: G8-P2 (R1′) passed in Chat, Word, Teams and the leak check; V1 (catalog updates, ~40 min delay); V2 (dynamic discovery + OAuth).
- Admin-center finding (2026-11-27): an app id already used by a Cowork › Customize › Plugins upload is refused, even after removal (CLAUDE.md gotcha).
- Card task_6aa2b204 (retire `/api/agent` gateway) done as a session; the code removal ships in mcp-r2 draft PR #3259.

## Open owner items

1. **Rules R1–R8 APPROVED 2026-11-30** (dev tenant only; R7 kept). Enforcement in `.claude/constraints/copilot-tenant.md` (guard, hook, §17 row) — merged PR #3453 2026-12-01; builders told to wire `--package` 2026-12-03. Wired: spaarke plugin build (mcp-r1 PR #3584, merged 2026-12-03 defa4b8235); accelerator (Word Probe hard gate; NDA `--for-upload`) in PR #3592, not merged.
2. Runbook: S5 removed (X13). D6/D7: owner said delete (not yet done). D5: recommend delete (`notes/dataverse-access-paths.md` §4). D2–D4 sharing (All users) until their replacement ships.
3. Word edition: owner chose the full Word review 2026-11-30 (per acclerator-r1); rule 4.2 withdrawn for Word; routing risk tested in WP-10. Specialist D-A13 still to reconcile. Rows before WP-8, WP-9, WP-10, AD-1 (AD-1 also waits on the app-id scheme decision). Dataverse paths: `notes/dataverse-access-paths.md` proposed rule 1–4 awaiting owner.

## Waiting on other sessions

- **acclerator-r1**: P1b (Word Probe v0.8, app id `9248c601…`, updated in place 2026-11-29) removal after WP-7. P1 (old id) has nothing installed. Rows before WP-8..10 / AD-1 if approved.
- **specialist-legal-agents-r1**: 8 G1/G2/G5 packages installed, scope + load check passed for owner and demo@; removed at task 031. PAT-cw (task 025) PLANNED: installed/removed reports. G1c2-chat + G1c2-cw (task 031) PLANNED 2026-12-03, PR #3583.
- **mcp-r1**: T1 spike tools on the dev BFF go away at the next master deploy; close T1 then.

## Standing directives

See `CLAUDE.md` (owner does all tenant actions; inventory first; never stash; never python3; agents name a model).
