# Current Task State — `unified-access-control-r2`

> **Format:** CURRENT state only. Rewrite at each checkpoint (never prepend); keep ≤ 10 KB.
> - **Standing rules:** project `CLAUDE.md`. **Decisions:** `notes/decisions.md`. **Defer list:** `notes/defer-issues.md`.
> - **History:** git log of this file. **Earlier checkpoints:** `notes/handoff-history/2026-11.md`, `notes/handoff-history/2026-12.md` (the full 27 KB state as of 2026-12-01 10:25Z, archived verbatim).
> - **NOTE:** master is ahead of this work branch on project files. Read master's TASK-INDEX and README for task status.

> **Last Updated**: 2026-12-01 ~10:25Z (desktop session `uac-r2`). Private: `~/.claude/projects/c--code-files-spaarke-wt-unified-access-control-r2/private-*.md` (never copy into repo text).

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|---|---|
| **Mode** | Wrap-up, extended (round 90). `uac-r2` is authoritative: it reviews peers as an access gate and runs EVERY dev deploy. Live actions need the owner's go IN THIS SESSION; a deploy needs the owner to name the exact SHA here. A go relayed by another session is not a go. ≤ 2 agents at once. |
| **Active work** | **Dev BFF 95a90cd362 LIVE, 30-min gate running** (owner go here "Go 95a90cd362"; t0 10:17:34Z). Gate output: scratchpad `gate45.log` (ends `GATE_DONE`). Then: read the gate, send GATE notices to the 11 peers (list below), checkpoint. |
| **Next action** | When `gate45.log` ends GATE_DONE: compare with gate44 (a2ae130777: 61 req, 0 5xx, 4 4xx; #3391 flagsUnreadable; #3483 BadImageFormatException in deploy window). New 5xx or exceptions outside the deploy window → fix or file. |

## Dev state
- **BFF (CURRENT): `95a90cd362`** from `C:/wtdep45` = spike fbe263eda5 (= spike 0f4c830dbc + master 569cfe88f8; merge-tree = tip tree, patch-id 6a4d371e5f4a) + mcp-r2 probe cherry-pick (range-diff 1=1, patch-id 570cc08044cb). issecured 0. 42.61 MB, 4 critical files hash-match, healthz 200. Live DLL BAFBD146…7FC7 = local. Smoke = usual (catalog 503, spike 404, preview-url unknown id 403, bogus route 404, MCP 10 tools, decisions widget sha 8A2D8B4E… = dist).
  - **BFF rollback:** `a2ae130777` in `C:/wtdep44` (gate pass 02:50Z).
  - Server diff since a2ae130777 (66ffa8f3ef..569cfe88f8) read for access: RAG delete pages with Skip and keeps tenantId, SemanticSearchAuthorizationFilter change comment-only, SearchOptions.MaxLimit 50. No finding.
  - Settings present (names only): `RecordRuleSetRetireSweep__Apply`, `ServiceBus__IntakeEngineCompletionQueueName`, `IntakePipeline__Engine__StagingBlobEndpoint`. `RecordRepair:Pass:GoLive` stays UNSET.
- **SemanticSearch PCF 1.1.96 + `sprk_documentuploadwizard`**: deployed 10:16–10:17Z by the theme session ("Theme and record-modal review", local_26cca126…; branch work/spaarke-mda-darkmode-theme-r3 at 9689a36915, which contains 569cfe88f8, e7caa4f6d1, 8ea5976465, d30edf207b; verified). Served (verified here by wrhash): `cc_Sprk.SemanticSearchControl/bundle.js` 1,208,376 B sha 816b674b…0272; `sprk_documentuploadwizard` 1,620,925 B sha 14252452…d737. **Do NOT redeploy either from master until master carries 1.1.96 (when the theme branch merges)**: a master build rolls back the version and the theme. My own 569cfe88f8 builds in `C:/wtpg45` (bundle e8a9fdfd…, page 98241b8f…) are fallback only.
- **Pages:** `sprk_semanticsearch` from 227a632987 (`C:/wtpg42`). Invoice pages live from 2aa4d01cc4 (`C:/wtpg43`): sprk_invoicereviewpage d7154426…, sprk_createinvoicewizard 42b2263a…; rollback `C:/wtpg39` (9bf61cb93d).
- **SPA:** b5caaae5c3 (spa-r4 048).
- **Deploy notice list (BEFORE / LIVE / GATE):** code-reuse-r1 (relays to doc-twins), "Shared document UI for DRV and SemanticSearch (#3093)", specialist-legal-agents-r1, ontology-r1, ebilling-r1, intake-pipeline-r1, field-mapping-r1, word-add-in-r1, mcp-r1, "mcp-r2: project-pipeline and Phase 0", spa-r4.

## Candidate recipe (next BFF)
1. Ask specialist-legal-agents-r1 to re-merge master into `spike/specialist-agents-phase0`; verify tip tree = `git merge-tree --write-tree <oldtip> <master>` and `git diff <master> <tip> | git patch-id --stable` = 6a4d371e5f4a.
2. Fresh `C:/wtdepNN` detached at the tip; cherry-pick fe9df633b4 (mcp-r2 file probe; keep until the owner says remove); range-diff 1=1, patch-id 570cc08044cb.
3. Pre-build `src/client/widgets/spaarke-decisions` (`npm install --legacy-peer-deps --no-audit --no-fund` + `npm run build`) and the BFF Release build.
4. Read the master server diff since live for access. Ask the owner for the exact SHA here.
5. Deploy: issecured 0 → BEFORE → `pwsh -ExecutionPolicy Bypass -File scripts/Deploy-BffApi.ps1 -Environment dev -AppServiceName spaarke-bff-dev -ResourceGroupName rg-spaarke-dev` (background, log to scratchpad) → t0 → livecheck + afterNN → LIVE → background `sleep 1860` then gate-now, gatesdap, moNN, post3390, livecheck, wrhash → GATE → checkpoint.

## Waiting on others
- **ontology-r1:** rerun of the budget inquiry check with internal-only recipients (task 242; 243 already passes). LIVE notice sent for 95a90cd362.
- **mcp-r2:** task 019 (/api/agent removal: route census + HandoffUrlBuilder signing) still coming for access review. ADR-052 amendment PROPOSED until the owner's security sign-off.
- **intake-pipeline-r1 task 017:** diff gated PASS; next = merge SHA patch check vs 8565639919. Review note for door tasks 021/022/040/044: door switches default to ENABLED when absent (fail-open); check at their PRs.
- **word-add-in-r1 task 144:** owner decides A vs B; under A, the conditions sent (all-or-nothing mirror, lock order, contact-plane veto, R1 checks). I gate the code.

## My next fix round (wrap-up rule: impacts uac-r2 or a significant real-path bug)
- #3444 part 1: RI outbox targets the team ownerid; resolve a person; named skip; test.
- #3264 D-43; #3265 D-44 + #3315 D-47.
- A secure-child `record_owner_parent_unresolved` should not fail the run.

## Waiting on the owner
- **#3323:** D-3181 scope for the other AppendTo-only name copies; ruling needed before any fix.
- ADR-052 amendment security sign-off (mcp-r2).
- #3424 enable: needs an exact-SHA go plus a setting go here.
- Browser check of the standalone invoice wizard; live second-identity check of #3423.
- Dev hand checks: `notes/owner-test-checklist-2026-11-13.md`; ebilling W/X checklist; word-add-in 136-138.
- Quality alerts #1821, #1906, #2060, #2067: mention only.

## Scratch
- Keep: `C:\wtdep45` (live 95a90cd362), `C:\wtdep44` (BFF rollback a2ae130777), `C:\wtpg45` (fallback PCF/page builds at 569cfe88f8), `C:\wtpg43` (live invoice pages), `C:\wtpg42` (semanticsearch page), `C:\wtpg39` (invoice page rollback). Can go, only via `scripts/worktree/Remove-WorktreeSafe.ps1`: `C:\wtdep42`, `C:\wtdep43`, `C:\wtfix3428` (#3435 merged), `C:\wtpg44`, older `C:\wtdep8..41`, `C:\wtpg35..38`, `C:\wtirp*`, `C:\wt3120`, `C:\wt3317`.
- Scratchpad (session dir): `issecured.ps1`; `livecheck.ps1 -LocalDll <deploy/api-publish/Sprk.Bff.Api.dll>`; `after45.ps1` / `mo45.ps1` (sed copies of 44 with the worktree path); `gate-now.ps1 <t0>`; `gatesdap.ps1 <t0>`; `post3390.ps1`; `wrhash.ps1` via `pwsh -Command "& ./wrhash.ps1 -Names @('a','b')"` (comma args via -File fail); `wrwho.ps1` (page modifier + solution history, orderby desc top 60).
- The untracked 0-byte `tests/integration/data-mutation/ExternalAccess/DirectMessageParticipantSharesTests.cs`: leave it alone.
- Peer pipes: ebilling `cc-msg-c8f5bbc4…`, mcp-r1 `cc-msg-6ad27070…`, word-add-in `cc-msg-6723e836…`, field-mapping `cc-msg-833ddee7…`, ontology `cc-msg-c1a1d83c…`, intake `cc-msg-db5f17bc…`, mcp-r2 `cc-msg-fb73a77b…`, search `cc-msg-a716f66a…`; spa-r4 = session `local_32df59f7-3d57-49c9-9808-75fb87513600`; specialist-legal-agents-r1 by name.
