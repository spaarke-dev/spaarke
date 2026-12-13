# Current Task State — `spaarkeai-word-add-in-r1`

> **Last Updated**: 2026-12-12 (late evening, by context-handoff). CURRENT state only, rewritten each checkpoint. Standing directives: project `CLAUDE.md`. History: git log and `notes/handoff-history/2026-12.md` (do not load on recovery).

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|-------|-------|
| **Task** | 162 (#4105) copy of a secure canonical → PR #4186; follow-up 162b (hide P's name) → PR #4232 |
| **Step** | Both PRs ACCEPTED by uac-r2; waiting on green CI + the owner's go to merge |
| **Status** | blocked on the owner's merge go |
| **Next Action** | Owner's answer to "merge #4186 and #4232 once CI is green?". On yes: check CI (`mcp__ccd_pr__get_status` / `gh pr checks`), merge each, tell uac-r2 the merge SHAs for the candidate after 81, then mark task 162 done via task-execute Steps 10–11 |

### Critical context
- Session restarted 2026-12-12 under a new Windows account after a crash (~08:52 local zero-filled files). Test results from 08:52 until EXPO was off are void; everything below was re-run after.
- No uncommitted work in `C:\wt162` or `C:\wt162b`. In this main worktree, leave the two `.claude/agent-memory/researcher/*` files alone (another agent's notes).

## PR #4186 — task 162 (branch `task/wai-162-copy-secure-canonical`, worktree `C:\wt162`)
- Accepted head **76d0875dd9** (uac-r2 scoped check accepted 983149234c; 76d0875dd9 is notes only: neutral resolver wording, no bypass condition in public notes, no history rewrite).
- Fix rounds since pass 2: d5126a7c94 (Read+AppendTo on S, OBO; View Only → OFFICE_014), ef1adabcd8 (K4 retry dropped), d74763c5ad (412 ApiException catch), 983149234c (F3: world keeps live-eTag CurrentMetadata; seeding proof with K4 restored fails both theory cases; must-not-fire 403/500 ApiException; notes §13 rewritten).
- Gates on 983149234c (after EXPO off): build 0/0, ArchTests 3415/3415, ~Office|~DriveItemOperations 1660/0/7, host budget PASS, leak IDENTICAL 57/57, format clean.
- Owner-visible effect: a View Only member of S can no longer save a copy of S's document to another record.
- Known limits in PR/notes: I-16 at create (#4202), same-type two roots (#4205), reclaimed-item recycle on double-click, unresolved-entity-set branch untested.

## PR #4232 — task 162b (branch `task/wai-162b-hide-unreadable-filing-name`, worktree `C:\wt162b`)
- Owner decision 2026-12-12: hide P's name. Accepted head **c4c6d2484a** (two uac-r2 Opus passes on 38d3653254; c4c6d2484a is comment only).
- Briefing (`DailyBriefingCollector` Phase 3): one caller-context read of the named regarding matters; unreadable/failed → name+id withheld. Viewer (`VisualizationEndpoints.AuthorizeRowsAsync`): matter/project/invoice hubs checked via `CallerRecordAccessProbe` OBO; not Read/unknown/no probe → generic label, empty RecordUrl.
- Gates (clean builds): ArchTests 3397/3397, ~Briefing|~Narrator|~Visualization 387/0/1, host budget PASS, leak IDENTICAL 57/57, publish +9,516 bytes, IMPORTS finding identical on master.
- Known limits K1–K5 in the PR body (viewer label already generic in prod: real change is the URL; ids kept; names in readable content; silent fail-closed; round-77 gap). Test gaps: no project/invoice hub test, no short-answer probe test.
- Overlap: stale PR #1507 also touches `DailyBriefingCollector.cs`.

## Dev BFF
- Live: candidate 81 (master e919ae9070, LIVE 2026-12-13 03:31:55Z; GATE result due ~04:02Z). Neither PR is in it; both ride the next candidate after merge.
- Procedure per uac-r2 notice: BEFORE → check the range for Office/Communication/Dataverse changes; LIVE + GATE → signed-in probe only with the owner's go (token `az account get-access-token --resource api://1e40baad-e065-4aea-a8d4-4b7ab273458c`).

## Other open items (owner's)
- #3880 (Message Attachment source type) needs the owner's go; rebases onto messaging-r4's CreateFiling PR.
- #3879 follow-up (DI-062): ReconciledEmailFiling through CreateFiling, a new task.
- Deploys pending owner: PCFs CommunicationConnections 1.8.0, RegardingResolver 1.6.12; code pages EmailPage, CommunicationReconciliation, SpaarkeAi; dev backfill; ACME import of 1.3.8.0.
- #3136 waits for the owner's live Generate Profile check; #3907 Codex thread unresolved; flaky #3872 and `CallerChecksConcurrencyTests`.
- WritesEnabled (`EmailDocumentFilingAlignment__WritesEnabled`) stays OFF on dev without a separate owner go.
- After #4186 deploys: live DEV `permanentDelete` check only with the owner's go.
