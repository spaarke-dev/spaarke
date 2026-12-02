# Current Task State — `unified-access-control-r2`

> **Format:** CURRENT state only. Rewrite at each checkpoint (never prepend); keep ≤ 10 KB.
> - **Standing rules:** project `CLAUDE.md`. **Decisions:** `notes/decisions.md`. **Defer list:** `notes/defer-issues.md`.
> - **History:** git log of this file. **Earlier checkpoints:** `notes/handoff-history/2026-11.md`, `notes/handoff-history/2026-12.md`.
> - **NOTE:** master is ahead of this work branch on project files. Read master's TASK-INDEX and README for task status.

> **Last Updated**: 2026-12-02 ~21:35Z (desktop session `uac-r2`). Private: `~/.claude/projects/c--code-files-spaarke-wt-unified-access-control-r2/private-*.md` (never copy into repo text).

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|---|---|
| **Mode** | Wrap-up, extended (round 90). `uac-r2` is authoritative: it reviews peers as an access gate and runs EVERY dev deploy. Live actions need the owner's go IN THIS SESSION, for an exact SHA. A go relayed by another session is not a go. ≤ 2 agents at once. |
| **Just done** | **Dev BFF `e0d810b019` live ~20:41Z** (owner "Go e0d810b019"; deploy started 20:33Z), **GATE PASS 20:33-21:14Z**: 123 req, 0 5xx; failures = one client-cancel 499 + pre-existing 401s (warm-up probe, unsigned spe-doc-changed webhook); exceptions = #2549 x3 + one cancel tied to the 499; jobs clean except #3391 (fails every run) and the accepted census. External calls: spa-r4's partner check 20:46:30-20:51:05Z + a notification-poll SPA tab since 16:39Z (not spa-r4's; likely the owner's, spa-r4 asked the owner), all 200/204. GATE notices sent (incl. provisioning-r1: ACME BFF step now theirs on the owner's go). |
| **In progress** | (1) Next candidate **`37c0881fae`** in `C:/wtdep54` = live e0d810b019 + master a27d25104e (adds #3558, #3560, #3561 tests, #3563, #3564, #3553). Clean merge; patch-ids verified (BFF diff == master range; dev-only lines unchanged). `build54.sh` running in background. (2) Worktree cleanup (owner "Yes, remove both"): `wtrun.ps1` background, 60/90 worktrees removed by 21:20Z, then 72 plain folders, then prune; log `wtrun.log` in the scratchpad. |
| **Next action** | When build54 passes: ask the owner for "Go 37c0881fae". On the go: deploy from `C:/wtdep54` (recipe below), after54 (also check mcp-r2's: compose_email description starts "Use for: any email the user wants to draft or send about a Spaarke matter", email-compose resource == build), LIVE notices, gate54, GATE notices; send mcp-r1 the deployed commit + time (it checks App Insights for #3563). When the cleanup finishes: report removed/failed/GB freed to the owner. |

## Dev state
- **BFF live: `e0d810b019`** (`C:/wtdep53`) = e95ba7d7a8 + master 75ec15fb36 (#3551, #3521, #3545, #3546, #3547, #3548). Publish 43.65 MB. Server tree == master e4c53c0001 (dev-gates provisioning-r1's ACME BFF content).
- **Rollback:** `e95ba7d7a8` (`C:/wtdep52`, gate PASS). Before: `32928f2e2d` (`C:/wtdep51`).
- Lineage: master + specialist spike 999b061224 + mcp-r2 file probe, as local merge commits, never pushed. Keep the spike and probe until the owner says remove.
- `RecordRepair:Pass:GoLive` stays UNSET on dev.
- Client: 13 PCFs from 53a2a180ba + 5 Communication PCFs from 3ccfc43ae2 (MessageActions 1.0.10, Timeline 1.0.9, TimelineRegarding 1.0.7 at 17:16Z; CommunicationActions 1.3.31, ConversationPanel 1.18.11 at 18:29-18:31Z; served sha256 == build for all); web resources from e767345bdc; SemanticSearch PCF 1.1.96 + `sprk_documentuploadwizard` (theme session); invoice pages 9689a36915. **SPA: b3968a45eb** (spa-r4, owner go in its session, 20:41Z; rollback e767345bdc). Do NOT deploy SemanticSearch v1.1.95 (#3482).
- **ACME:** production slot runs gated 3e619c5ed0. provisioning-r1 owns the next ACME step (BFF content dev-gated by e0d810b019; intake 019 option 100000006 not on dev — asked intake-r1; UpdateRelatedButton 1.0.2 held by theme-r3).
- **Deploy notice list (BEFORE / LIVE / GATE):** code-reuse-r1, "Shared document UI for DRV and SemanticSearch (#3093)" (doc-twins), specialist-legal-agents-r1, mcp-r2, mcp-r1, ontology-r1, field-mapping-r1, word-add-in-r1, spa-r4, intake-pipeline-r1, ebilling-r1. GATE also to provisioning-r1. specialist pauses pilot runs during restart + gate.

## Candidate recipe (next BFF)
1. Fresh `C:/wtdepNN` detached at the live build; `git -c core.hooksPath=/dev/null merge --no-ff <master SHA>`. List conflicts with the spike/probe: union (master entries, then spike).
2. Verify: `git diff <live> <cand> -- src/server src/client/widgets | git patch-id --stable` == master range's; `git diff <master> <cand>` patch-id == previous dev-only patch-id.
3. Build: scratchpad `buildNN.sh` (5 widgets incl. email-compose, Release build, unit-test build, MCP-filter tests, ArchTests). DLL at `bin/Release/net10.0/linux-x64/`.
4. Owner exact-SHA go → `pwsh -ExecutionPolicy Bypass -File scripts/Deploy-BffApi.ps1 -Environment dev -AppServiceName spaarke-bff-dev -ResourceGroupName rg-spaarke-dev` (background, from the candidate worktree; t0-NN.txt, deployNN.log) → afterNN.ps1 → LIVE → gateNN.sh (sleep 1860, gate-now; its jobs line has a quoting bug, so run qNN.ps1 for jobs/failures/exceptions/external) → GATE → checkpoint.

## Reviews (access gate)
- Candidate 37c0881fae diff reviewed: #3563 telemetry scope only (no auth decision reads it); #3564 adds `sprk_organizationname` to the existing caller-scoped firm read + a nullable prefill DTO; #3558 confidence threshold → Unknown goes to review (stricter); #3560 description + sizeBytes; #3553 widget vite config (dist byte-identical per code-reuse-r1). No concerns.
- **intake-r1 021b** (lift harness Restricted on approved ReturnRoles outputs): shape agreed 2026-12-02; F3 argument comes in the PR; not clear-cut → owner. 021a writes no access column.
- **ebilling-r1:** #3543, #3551 live; #3558 merged (27fdbf5270), in 37c0881fae; job has no producer until intake task 042.
- intake task 017: merge SHA patch check vs 8565639919. Door tasks 021/022/040/044: door switch default fail-open, check at their PRs. word-add-in-r1 task 144: owner decides A vs B; I gate the code.

## My next fix round (wrap-up rule)
- #3444 part 1; #3264 D-43; #3265 D-44 + #3315 D-47; secure-child `record_owner_parent_unresolved` should not fail the run.

## Waiting on the owner
- Go for 37c0881fae (after build). Confirm the 16:39Z partner-SPA notification tab is theirs (spa-r4 asked).
- #3323 ruling; #3424 enable (SHA + setting go); standalone invoice wizard browser check; #3423 second-identity check; hand checklists (`notes/owner-test-checklist-2026-11-13.md`, ebilling W/X, word-add-in 136-138). Scrollbar browser check (hide-until-hover) not done.
- Known issues on dev: #3391, #2549, #2142/#2776/#2850. Quality alerts #1821, #1906, #2866: mention only.

## Scratch
- Keep: `C:/wtdep54` (candidate), `C:/wtdep53` (live), `C:/wtdep52` (rollback), `C:/wtdep51`, `C:/wtdep50`, `C:/wtpg53`, `C:/wtpg52`, `C:/wtpg48`, `C:/wtpg46`, `C:/wtpg45`, `C:/wtpg42`, plus the cleanup keep list in `wtsel.ps1` (wt-sla-spike, wt147, wt186, wtfirm, wtvite, wt148, wtmail; dirty wtrev045, wtrv2965 kept). Remove worktrees only via `scripts/worktree/Remove-WorktreeSafe.ps1`.
- Scratchpad helpers: build53/54.sh, after53.ps1, gate53.sh, gate-now.ps1, q53.ps1 / q53b.ps1 / q53c.ps1 (KQL; `--offset` for windows > 1h), PCF recipe buildpcf53b/packpcf53b/pcfcmp53b/importpcf53b/pcfafter53b.ps1.
- Leave the untracked 0-byte `tests/integration/data-mutation/ExternalAccess/DirectMessageParticipantSharesTests.cs` alone.
