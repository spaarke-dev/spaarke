# Current Task State — `unified-access-control-r2`

> **Format:** CURRENT state only. Rewrite at each checkpoint (never prepend); keep ≤ 10 KB.
> - **Standing rules:** project `CLAUDE.md`. **Decisions:** `notes/decisions.md`. **Defer list:** `notes/defer-issues.md`.
> - **History:** git log of this file. **Earlier checkpoints:** `notes/handoff-history/2026-11.md`, `notes/handoff-history/2026-12.md` (the previous version of this file is archived verbatim at its end).
> - **NOTE:** master is ahead of this work branch on project files. Read master's TASK-INDEX and README for task status.

> **Last Updated**: 2026-12-02 ~17:20Z (desktop session `uac-r2`). Private: `~/.claude/projects/c--code-files-spaarke-wt-unified-access-control-r2/private-*.md` (never copy into repo text).

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|---|---|
| **Mode** | Wrap-up, extended (round 90). `uac-r2` is authoritative: it reviews peers as an access gate and runs EVERY dev deploy. Live actions need the owner's go IN THIS SESSION, for an exact SHA. A go relayed by another session is not a go. ≤ 2 agents at once. |
| **Just done** | **3 Communication PCFs from master 3ccfc43ae2 (#3538) imported on dev 17:16-17:18Z** (owner "Go 3ccfc43ae2 PCFs"): built in `C:/wtpg53` (13/13 PASS), Import-SolutionScoped each exit 0, served bundle sha256 == build for all 3 (MessageActions 1.0.10 5F19A602…, Timeline 1.0.9 5C35379D…, TimelineRegarding 1.0.7 3324FF90…). Report to owner not yet written. |
| **Next action** | 1) Tell the owner the PCF import result (plain text). 2) Wait for peers: mcp-r2 049 test send (owner does it in Copilot; mcp-r2 checks Dataverse), intake-r1 021b access diff, ebilling-r1 merges (#3551 merged in master 5c3fc5ea35; #3558 PASS, unmerged). 3) Next BFF candidate only on owner ask: live e95ba7d7a8 + master (now includes #3551, #3546, #3548, #3545, #3521, #3547). |

## Dev state
- **BFF live: `e95ba7d7a8`** (`C:/wtdep52`; owner go here; deployed 15:25Z; **GATE PASS 15:25:51-16:01:46Z**: 178 req, 0 5xx, 0 external; 4 Create_Task_From_Email schema 400s = #2142/#2776/#2850, pre-existing; 1 BadImageFormat #2549; job failures only #3391 + the task-144 isolation census (root-BU dev users, accepted). Publish 43.65 MB (+0.41). spaarke_send_email `_meta.ui.visibility` = ["app"]). = live 32928f2e2d + master 3ede489696 (#3537 mcp-r2 Phase 3; includes #3543, #3530). 6 list conflicts with the spike/probe resolved by union (+ SpikeReturnFileToolTests list).
- **Rollback:** `32928f2e2d` in `C:/wtdep51` (gate PASS). Before: `2fe93e583f` (`C:/wtdep50`), 641fa7e5b2 (`C:/wtdep49`).
- Lineage: master + specialist spike 999b061224 + mcp-r2 file probe, as local merge commits, never pushed. Keep the spike and probe until the owner says remove.
- `RecordRepair:Pass:GoLive` stays UNSET on dev.
- Client: 13 PCFs from 53a2a180ba (11:14-11:20Z) + 3 Communication PCFs from 3ccfc43ae2 (17:16Z); web resources from e767345bdc; SemanticSearch PCF 1.1.96 + `sprk_documentuploadwizard` (theme session); invoice pages 9689a36915; SPA e767345bdc. Do NOT deploy SemanticSearch v1.1.95 (#3482).
- **ACME:** production slot runs gated 3e619c5ed0 (DLL d2d020d2… == publish; both slots /healthz 200). Nothing past it on ACME. Closed.
- **Deploy notice list (BEFORE / LIVE / GATE):** code-reuse-r1, doc-twins, specialist-legal-agents-r1, mcp-r2, mcp-r1, ontology-r1, field-mapping-r1, word-add-in-r1, spa-r4, intake-pipeline-r1, ebilling-r1. GATE also to provisioning-r1.

## Candidate recipe (next BFF)
1. Fresh `C:/wtdepNN` (next: wtdep53) detached at the live build; `git -c core.hooksPath=/dev/null merge --no-ff <master SHA>`. Expect list conflicts with the spike/probe in McpModule.cs, Sprk.Bff.Api.csproj, MCP tool/resource list tests: resolve by union (master entries, then spike), one csproj ItemGroup each, one ArchTest regex.
2. Verify: BFF diff vs live (`git diff <live> -- src/server src/client/widgets`) patch-id == master range's; dev-only lines (`git diff <master> HEAD`) unchanged apart from list lines.
3. Build: scratchpad `build52.sh` (5 widgets incl. email-compose, Release build, unit-test build, MCP-filter tests, ArchTests). DLL is at `bin/Release/net10.0/linux-x64/`.
4. Owner exact-SHA go → `pwsh -ExecutionPolicy Bypass -File scripts/Deploy-BffApi.ps1 -Environment dev -AppServiceName spaarke-bff-dev -ResourceGroupName rg-spaarke-dev` (background; t0-NN.txt, deployNN.log) → afterNN.ps1 → LIVE notices → `gateNN.sh` (sleep 1860, gate-now, jobs via q52.ps1 style KQL with `--offset`) → GATE notices → checkpoint.

## Reviews (access gate)
- **intake-r1 021b** (lift harness Restricted on approved ReturnRoles outputs): shape agreed 2026-12-02 (own marker with single setter like OwnNarrowingUntilEmailIdentified; DecideDocument plan in CoreAncestorResolver; parents' floor; hold on undetermined; ExecuteTransaction + If-Match; approver checked as user and recorded; tests (a)-(g); live gate). The F3 argument comes in the PR; not clear-cut → owner. 021a writes no access column: no review.
- **ebilling-r1:** #3543 PASS (live); #3551 PASS (merged to master, not on dev); #3558 PASS (unmerged; job has no producer until intake task 042).
- **mcp-r2:** #3537 live; #3550 (Deploy-BffApi embed check covers 3 of 5 widgets) theirs. 727c73301d (#3496) rides a later candidate.
- intake task 017: merge SHA patch check vs 8565639919. Door tasks 021/022/040/044: door switch default fail-open, check at their PRs. word-add-in-r1 task 144: owner decides A vs B; I gate the code.

## My next fix round (wrap-up rule)
- #3444 part 1; #3264 D-43; #3265 D-44 + #3315 D-47; secure-child `record_owner_parent_unresolved` should not fail the run.

## Waiting on the owner
- #3323 ruling; #3424 enable (SHA + setting go); standalone invoice wizard browser check; #3423 second-identity check; hand checklists (`notes/owner-test-checklist-2026-11-13.md`, ebilling W/X, word-add-in 136-138). Scrollbar browser check (hide-until-hover) not done.
- Known issues on dev: #3391, #2549, #2142/#2776/#2850. Quality alerts #1821, #1906, #2866: mention only.

## Scratch
- Keep: `C:/wtdep52` (live), `C:/wtdep51` (rollback), `C:/wtdep50`, `C:/wtpg53`, `C:/wtpg52`, `C:/wtpg48`, `C:/wtpg46`, `C:/wtpg45`, `C:/wtpg42`. Can go, only via `scripts/worktree/Remove-WorktreeSafe.ps1`: `C:/wtdep49` and older, `C:/wtrv-r2`, `C:/wtfix3428`, `C:/wtpg43`, `C:/wtpg39`, `C:/wtpg35..38`, `C:/wtirp*`, `C:/wt3120`, `C:/wt3317`.
- Scratchpad helpers: build52.sh, after52.ps1, gate52.sh, gate-now.ps1, q52.ps1 / q52b.ps1 / q52c.ps1 (KQL; use `--offset` for windows > 1h), meta52.ps1 (tool `_meta`), buildpcf53/packpcf53/pcfcmp53/importpcf53/pcfafter53.ps1 + pcfmap53.txt (PCF recipe).
- Leave the untracked 0-byte `tests/integration/data-mutation/ExternalAccess/DirectMessageParticipantSharesTests.cs` alone.
