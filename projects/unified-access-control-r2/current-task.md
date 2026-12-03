# Current Task State — `unified-access-control-r2`

> **Format:** CURRENT state only. Rewrite at each checkpoint (never prepend); keep ≤ 10 KB.
> - **Standing rules:** project `CLAUDE.md`. **Decisions:** `notes/decisions.md`. **Defer list:** `notes/defer-issues.md`.
> - **History:** git log of this file. **Earlier checkpoints:** `notes/handoff-history/2026-11.md`, `notes/handoff-history/2026-12.md`.
> - **NOTE:** master is ahead of this work branch on project files. Read master's TASK-INDEX and README for task status.

> **Last Updated**: 2026-12-03 ~03:45Z (desktop session `uac-r2`). Private: `~/.claude/projects/c--code-files-spaarke-wt-unified-access-control-r2/private-*.md` (never copy into repo text).

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|---|---|
| **Mode** | Wrap-up, extended (round 90). `uac-r2` is authoritative: it reviews peers as an access gate and runs EVERY dev deploy. Live actions need the owner's go IN THIS SESSION, for an exact SHA. A go relayed by another session is not a go. ≤ 2 agents at once. |
| **Latest** | **Dev BFF `c2bcac4773` live ~02:59Z 2026-12-03** (owner "Go c2bcac4773"; `C:/wtdep55` = 37c0881fae + master addef12fb3: #3574, #3577, #3578), **GATE PASS 02:54-03:32Z**: 176 req, only 5xx = my /healthz/catalog probe; one background HttpClient 100 s timeout (3-4/day all week, pre-existing); jobs clean except #3391 + census; EXTERNAL-TEAM-SHARE incomplete at its usual ~20% rate; no external calls. after55 == after54 shape. BEFORE/LIVE/GATE notices sent (incl. provisioning-r1). Rollback now `37c0881fae` (`C:/wtdep54`). Intake 021c-5 submit ceiling ruled (b) `SubmitServiceRequest` (decisions.md 2026-12-03; workforce role has no Write on sprk_servicerequest). mcp-r2 049 test send already PASSED (17:00Z). |
| **Previous** | **Dev BFF `37c0881fae` live ~22:16Z** (owner "Go 37c0881fae"; `C:/wtdep54` = e0d810b019 + master a27d25104e: #3558, #3560, #3563, #3564, #3553), **GATE PASS 22:10-22:50Z**: 170 req, only 5xx = my own /healthz/catalog probe; 0 exceptions; jobs clean except #3391 + census; anonymous 401 probes (/swagger, /api/settings, /.well-known) refused as designed; external = notification-poll tab only. mcp-r2's checks pass (compose_email description, email-compose resource == build). GATE notices sent. Rollback now `e0d810b019` (`C:/wtdep53`). **UpdateRelatedButton 1.0.2** packed from master ffb92ce24d in `C:/wtpg54` (bundle FA8929EB…, 18,117 B with CRLF = theme session's build; dev serves 1.0.1 120E291E…, 1.1 MB): **IMPORTED 23:10-23:11Z** on the owner's go here ("Go UpdateRelatedButton"): solution 1.0.2, served bundle == build (pcfcmp54 SAME); theme session and provisioning-r1 told. Rollback 1.0.1. |
| **Earlier** | **Dev BFF `e0d810b019` live ~20:41Z** (owner "Go e0d810b019"; deploy started 20:33Z), **GATE PASS 20:33-21:14Z**: 123 req, 0 5xx; failures = one client-cancel 499 + pre-existing 401s (warm-up probe, unsigned spe-doc-changed webhook); exceptions = #2549 x3 + one cancel tied to the 499; jobs clean except #3391 (fails every run) and the accepted census. External calls: spa-r4's partner check 20:46:30-20:51:05Z + a notification-poll SPA tab since 16:39Z (not spa-r4's; likely the owner's, spa-r4 asked the owner), all 200/204. GATE notices sent (incl. provisioning-r1: ACME BFF step now theirs on the owner's go). |
| **Cleanup done** | Owner "Yes, remove both": 90 idle worktrees removed (Remove-WorktreeSafe) + 72 plain folders deleted, 0 failures, prune clean; free space 161.3 → 331.7 GB (18:03-23:39Z). 23 `C:wt*` folders remain (keep list + peers' new ones). |
| **Candidate** | **`bacb39b0a7`** (`C:/wtdep56`) = live c2bcac4773 + master a9f61cabdb (spa-r4 R4 wrap-up fixes b9d4bf1020/57a777a09f: event `canDelete` + DenyRoot reasonCode; access review PASS). Patch-ids: server/widgets == master range 003259627a; dev-only 28f83e6137. build56: 0 warn/err, widgets byte-identical to live, MCP 1007 pass, external-event 198 pass, ArchTests 2991 pass. after56/gate56/q56 ready in scratchpad. **Awaiting owner "Go bacb39b0a7".** |
| **Next action** | (1) Owner go → deploy bacb39b0a7 per recipe (BEFORE notices, t0-56, deploy56.log, after56, LIVE, gate56 + q56, GATE incl. provisioning-r1); tell spa-r4 it's live. (2) Owner scope ruling on spa-r4's hand-off of 10 issues (#3433 #3313 #2687 #2688 #2854 #3153 #2270 #3154 #2800 #2278); relayed "fix, not defer" is not a go here; reply to spa-r4 per issue after. (3) Wait: intake-r1 task 021 PR (== b65d9e8946 + run-state size fix only), mcp-r1 #3563 result. |

## Dev state
- **BFF live: `c2bcac4773`** (`C:/wtdep55`) = 37c0881fae + master addef12fb3. Publish 43.65 MB. Dev-only patch-id 28f83e6137… unchanged.
- **Rollback:** `37c0881fae` (`C:/wtdep54`, gate PASS). Before: `e0d810b019` (`C:/wtdep53`; server tree == master e4c53c0001, the ACME BFF gate reference), `e95ba7d7a8` (`C:/wtdep52`).
- Lineage: master + specialist spike 999b061224 + mcp-r2 file probe, as local merge commits, never pushed. Keep the spike and probe until the owner says remove.
- `RecordRepair:Pass:GoLive` stays UNSET on dev.
- Client: 13 PCFs from 53a2a180ba + 5 Communication PCFs from 3ccfc43ae2 (MessageActions 1.0.10, Timeline 1.0.9, TimelineRegarding 1.0.7 at 17:16Z; CommunicationActions 1.3.31, ConversationPanel 1.18.11 at 18:29-18:31Z; served sha256 == build for all); web resources from e767345bdc; UpdateRelatedButton 1.0.2 (23:11Z, ffb92ce24d); SemanticSearch PCF 1.1.96 + `sprk_documentuploadwizard` (theme session); invoice pages 9689a36915. **SPA: b3968a45eb** (spa-r4, owner go in its session, 20:41Z; rollback e767345bdc). Do NOT deploy SemanticSearch v1.1.95 (#3482).
- **ACME:** production slot runs gated 3e619c5ed0. provisioning-r1 owns the next ACME step (BFF content dev-gated by e0d810b019; intake 019 option 100000006 not on dev — asked intake-r1; UpdateRelatedButton 1.0.2 held by theme-r3).
- **Deploy notice list (BEFORE / LIVE / GATE):** code-reuse-r1, "Shared document UI for DRV and SemanticSearch (#3093)" (doc-twins), specialist-legal-agents-r1, mcp-r2, mcp-r1, ontology-r1, field-mapping-r1, word-add-in-r1, spa-r4, intake-pipeline-r1, ebilling-r1. GATE also to provisioning-r1. specialist pauses pilot runs during restart + gate.

## Candidate recipe (next BFF)
1. Fresh `C:/wtdepNN` detached at the live build; `git -c core.hooksPath=/dev/null merge --no-ff <master SHA>`. List conflicts with the spike/probe: union (master entries, then spike).
2. Verify: `git diff <live> <cand> -- src/server src/client/widgets | git patch-id --stable` == master range's; `git diff <master> <cand>` patch-id == previous dev-only patch-id.
3. Build: scratchpad `buildNN.sh` (5 widgets incl. email-compose, Release build, unit-test build, MCP-filter tests, ArchTests). DLL at `bin/Release/net10.0/linux-x64/`.
4. Owner exact-SHA go → `pwsh -ExecutionPolicy Bypass -File scripts/Deploy-BffApi.ps1 -Environment dev -AppServiceName spaarke-bff-dev -ResourceGroupName rg-spaarke-dev` (background, from the candidate worktree; t0-NN.txt, deployNN.log) → afterNN.ps1 → LIVE → gateNN.sh (sleep 1860, gate-now; its jobs line has a quoting bug, so run qNN.ps1 for jobs/failures/exceptions/external) → GATE → checkpoint.

## Reviews (access gate)
- Candidate 37c0881fae diff reviewed: #3563 telemetry scope only (no auth decision reads it); #3564 adds `sprk_organizationname` to the existing caller-scoped firm read + a nullable prefill DTO; #3558 confidence threshold → Unknown goes to review (stricter); #3560 description + sizeBytes; #3553 widget vite config (dist byte-identical per code-reuse-r1). No concerns.
- **intake-r1 task 021** (021b release + 021c-3/4/5): full access diff 82f6e0d8ec..b65d9e8946 reviewed 2026-12-03, **PASS** (no F-class). Note sent: pre-021b outputs lack the until-return marker → a re-run holds (fail closed), needs a re-drive sentence in the PR. Rulings: requester-content mirror (12-02), submit ceiling (b) (12-03). 021b F3 argument still comes in the PR; not clear-cut → owner. 021a writes no access column.
- **ebilling-r1:** #3543, #3551 live; #3558 merged (27fdbf5270), in 37c0881fae; job has no producer until intake task 042. **PR #3581** (DEF-030 #2145 override/return shrink path + DEF-025 #2108) access review PASS 2026-12-03 at 754f66e79b; merge needs owner go.
- intake task 017: merge SHA patch check vs 8565639919. Door tasks 021/022/040/044: door switch default fail-open, check at their PRs. word-add-in-r1 task 144: owner decides A vs B; I gate the code.

## My next fix round (wrap-up rule)
- #3444 part 1; #3264 D-43; #3265 D-44 + #3315 D-47; secure-child `record_owner_parent_unresolved` should not fail the run.

## Waiting on the owner
- Confirm the 16:39Z partner-SPA notification tab is theirs (spa-r4 asked).
- #3323 ruling; #3424 enable (SHA + setting go); standalone invoice wizard browser check; #3423 second-identity check; hand checklists (`notes/owner-test-checklist-2026-11-13.md`, ebilling W/X, word-add-in 136-138). Scrollbar browser check (hide-until-hover) not done.
- Known issues on dev: #3391, #2549, #2142/#2776/#2850. Quality alerts #1821, #1906, #2866: mention only.

## Scratch
- Keep: `C:/wtdep56` (candidate bacb39b0a7), `C:/wtdep55` (live), `C:/wtdep54` (rollback), `C:/wtdep53`, `C:/wtdep52`, `C:/wtpg54` (UpdateRelatedButton pack), `C:/wtdep51`, `C:/wtdep50`, `C:/wtpg53`, `C:/wtpg52`, `C:/wtpg48`, `C:/wtpg46`, `C:/wtpg45`, `C:/wtpg42`, plus the cleanup keep list in `wtsel.ps1` (wt-sla-spike, wt147, wt186, wtfirm, wtvite, wt148, wtmail; dirty wtrev045, wtrv2965 kept). Remove worktrees only via `scripts/worktree/Remove-WorktreeSafe.ps1`.
- Scratchpad helpers: build53/54.sh, after53.ps1, gate53.sh, gate-now.ps1, q53.ps1 / q53b.ps1 / q53c.ps1 (KQL; `--offset` for windows > 1h), PCF recipe buildpcf53b/packpcf53b/pcfcmp53b/importpcf53b/pcfafter53b.ps1.
- Leave the untracked 0-byte `tests/integration/data-mutation/ExternalAccess/DirectMessageParticipantSharesTests.cs` alone.
