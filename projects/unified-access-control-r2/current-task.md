# Current Task State — `unified-access-control-r2`

> **Format:** CURRENT state only. Rewrite at each checkpoint (never prepend); keep ≤ 10 KB.
> - **Standing rules:** project `CLAUDE.md`. **Decisions:** `notes/decisions.md`. **Defer list:** `notes/defer-issues.md`.
> - **History:** git log of this file. **Earlier checkpoints:** `notes/handoff-history/2026-11.md`, `notes/handoff-history/2026-12.md` (the full 27 KB state as of 2026-12-01 10:25Z, archived verbatim).
> - **NOTE:** master is ahead of this work branch on project files. Read master's TASK-INDEX and README for task status.

> **Last Updated**: 2026-12-01 ~11:40Z (desktop session `uac-r2`). Private: `~/.claude/projects/c--code-files-spaarke-wt-unified-access-control-r2/private-*.md` (never copy into repo text).

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|---|---|
| **Mode** | Wrap-up, extended (round 90). `uac-r2` is authoritative: it reviews peers as an access gate and runs EVERY dev deploy. Live actions need the owner's go IN THIS SESSION; a deploy needs the owner to name the exact SHA here. A go relayed by another session is not a go. ≤ 2 agents at once. |
| **Active work** | **Dev BFF 95a90cd362 GATE PASS** (owner go here "Go 95a90cd362"; t0 10:17:34Z; window to 10:54Z). 156 req (6 external, 0 ext errors); the only 5xx is the catalog 503; 15 4xx = doc-twins test probes; all 16 exceptions at 10:25:48Z = tail of the #3488 hung search (per-row cancel caught and logged; sent to doc-twins for the #3488 fix); DLL match; secure-child jobs OK; assigned-access = #3391. GATE notices sent to all 11. |
| **Next action** | Idle until a peer PR or an owner ask. Next candidate carries: #3490 MERGED 119c67ae04 (patch check PASS, patch-id 51814bb17ab9 = reviewed c5066c9751; ontology re-checks briefing after LIVE). #3493 MERGED 2e81b4f844 (patch check PASS, patch-id dcbd03f1b917 = reviewed 05cfa5e6e5). Next candidate base = master 2e81b4f844+ (ask the owner before building). Filed #3495 (schema scripts default to SpaarkeCore, fail -Verify on stamps). Still to come: #3491 auth fix (theme; touches @spaarke/auth, review before merge), intake 024 PR (depends on #2393 off dev). |

## Dev state
- **BFF (CURRENT): `95a90cd362`** from `C:/wtdep45` = spike fbe263eda5 (= spike 0f4c830dbc + master 569cfe88f8; merge-tree = tip tree, patch-id 6a4d371e5f4a) + mcp-r2 probe cherry-pick (range-diff 1=1, patch-id 570cc08044cb). issecured 0. 42.61 MB, 4 critical files hash-match, healthz 200. Live DLL BAFBD146…7FC7 = local. Smoke = usual (catalog 503, spike 404, preview-url unknown id 403, bogus route 404, MCP 10 tools, decisions widget sha 8A2D8B4E… = dist).
  - **BFF rollback:** `a2ae130777` in `C:/wtdep44` (gate pass 02:50Z).
  - Server diff since a2ae130777 (66ffa8f3ef..569cfe88f8) read for access: RAG delete pages with Skip and keeps tenantId, SemanticSearchAuthorizationFilter change comment-only, SearchOptions.MaxLimit 50. No finding.
  - Settings present (names only): `RecordRuleSetRetireSweep__Apply`, `ServiceBus__IntakeEngineCompletionQueueName`, `IntakePipeline__Engine__StagingBlobEndpoint`. `RecordRepair:Pass:GoLive` stays UNSET.
- **SemanticSearch PCF 1.1.96 + `sprk_documentuploadwizard`**: deployed 10:16–10:17Z by the theme session ("Theme and record-modal review", local_26cca126…; branch work/spaarke-mda-darkmode-theme-r3 at 9689a36915, which contains 569cfe88f8, e7caa4f6d1, 8ea5976465, d30edf207b; verified). Served (verified here by wrhash): `cc_Sprk.SemanticSearchControl/bundle.js` 1,208,376 B sha 816b674b…0272; `sprk_documentuploadwizard` 1,620,925 B sha 14252452…d737. **Do NOT redeploy either from master until master carries 1.1.96 (when the theme branch merges)**: a master build rolls back the version and the theme. My own 569cfe88f8 builds in `C:/wtpg45` (bundle e8a9fdfd…, page 98241b8f…) are fallback only.
- **Pages:** `sprk_semanticsearch` from 227a632987 (`C:/wtpg42`). **Invoice pages LIVE 10:33Z from 9689a36915** (theme tree + master 569cfe88f8; `C:/wtpg46`; owner go here "Yes deploy this new build with #3454 and #3460"). Read-back = build: sprk_invoicereviewpage 2,112,864 B d52608ad…f035; sprk_createinvoicewizard 1,033,662 B 1d08b9b0…be30. Why: the theme session's 04:10Z / 05:07Z page batch was built from 276df22730 (no 2aa4d01cc4) and overwrote my 01:37Z #3454/#3460 deploy (served then 858fb247… / 9b7d82b2… = rollback). ebilling re-runs checklist AF/AG. Theme session told to build these from 9689a36915+ only.
- **SPA:** 690006cb04 (spa-r4 D-53, 2026-12-01).
- **Deploy notice list (BEFORE / LIVE / GATE):** code-reuse-r1 (relays to doc-twins), "Shared document UI for DRV and SemanticSearch (#3093)", specialist-legal-agents-r1, ontology-r1, ebilling-r1, intake-pipeline-r1, field-mapping-r1, word-add-in-r1, mcp-r1, "mcp-r2: project-pipeline and Phase 0", spa-r4.

## Candidate recipe (next BFF)
1. Ask specialist-legal-agents-r1 to re-merge master into `spike/specialist-agents-phase0`; verify tip tree = `git merge-tree --write-tree <oldtip> <master>` and `git diff <master> <tip> | git patch-id --stable` = 6a4d371e5f4a.
2. Fresh `C:/wtdepNN` detached at the tip; cherry-pick fe9df633b4 (mcp-r2 file probe; keep until the owner says remove); range-diff 1=1, patch-id 570cc08044cb.
3. Pre-build `src/client/widgets/spaarke-decisions` (`npm install --legacy-peer-deps --no-audit --no-fund` + `npm run build`) and the BFF Release build.
4. Read the master server diff since live for access. Ask the owner for the exact SHA here.
5. Deploy: issecured 0 → BEFORE → `pwsh -ExecutionPolicy Bypass -File scripts/Deploy-BffApi.ps1 -Environment dev -AppServiceName spaarke-bff-dev -ResourceGroupName rg-spaarke-dev` (background, log to scratchpad) → t0 → livecheck + afterNN → LIVE → background `sleep 1860` then gate-now, gatesdap, moNN, post3390, livecheck, wrhash → GATE → checkpoint.

## Waiting on others
- **ontology-r1:** budget inquiry rerun SKIPPED by the owner; 242/243 closed. Coming: a master PR fixing DailyBriefingCollector's flagged-projects `$select` (sprk_description → sprk_projectdescription; dev 400s) + schema test; touches our task 152 file, so review it as the access gate (same filter and scope, rename only). Rides the next candidate.
- **spa-r4:** dev SPA 690006cb04 (D-53, client-only; rollback 9340a84008).
- **doc-twins:** owns #3488 (owner yes here): per-row time limit in SemanticSearchService enrichment, caller cancel rethrows; no change to the shared Dataverse client default. Access read before merge: enrichment only on filter-passed rows, a timeout adds no row. #3477 dev check done and cleaned up (doc 65fa3f20… deleted, 3 chunks swept).
- **Theme session** (local_26cca126…): #3491 Daily Briefing start-up race (pre-existing on master: the page fetches before bootstrapAuth, not_initialized reads as a silent 401, no refetch). Fix waits on its owner; touches @spaarke/auth, so I review it (fails closed, true SSO). Its 04:10–05:20Z page/PCF batch was built from 276df22730, so dev lacks master's later UIC changes (worklist lanes, #3461 scrollbar, modal aria-hidden, r4 fixes) on those items until it rebuilds from 9689a36915+ (its owner's go). sprk_spaarkeai = master 690006cb04 WITHOUT theme (Deploy SpaarkeAi workflow overwrote its upload at 05:34Z).
- **mcp-r2:** task 019 (/api/agent removal: route census + HandoffUrlBuilder signing) still coming for access review. ADR-052 amendment PROPOSED until the owner's security sign-off.
- **intake-pipeline-r1 task 024** (GET /api/v1/external/servicerequests/{id}/runs, pre-PR): ruled 2026-12-01: option (a), a new set `ReadServiceRequestRuns` = Read sprk_servicerequest + Read sprk_processingjob (dev Workforce root role holds ProcessingJob Read at Deep; check the solution-source role carries it too). Checks sent: same requester-check method (vetoes, uniform 404), server-side run filter, output doc ids only for docs filed under this request, explicit $select test, guard row, ceiling tests. Await the PR diff.
- **intake-pipeline-r1 task 017:** diff gated PASS; next = merge SHA patch check vs 8565639919. Review note for door tasks 021/022/040/044: door switches default to ENABLED when absent (fail-open); check at their PRs.
- **word-add-in-r1 task 144:** owner decides A vs B; under A, the conditions sent (all-or-nothing mirror, lock order, contact-plane veto, R1 checks). I gate the code.

- **provisioning-r1 (ACME upgrade, owner-asked):** sent interim + full ordered checklist 2026-12-01: plain master (with #3493), NOT dev's spike/probe build; solution → scripts (-Verify) → BFF settings both slots → BFF (staging+swap) → backfill/sync-mode after. #2128 judged safe (all ACME users are guests WITH enabled systemusers; confirm no contact relies on guest sign-in). Guest flag on ACME = `-CustomerTenantIds` mode only. ebilling/intake scripts and settings: ask those sessions. Nothing on ACME without their owner's OK per step.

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
- Keep: `C:\wtdep45` (live 95a90cd362), `C:\wtdep44` (BFF rollback a2ae130777), `C:\wtpg45` (fallback PCF/page builds at 569cfe88f8), `C:\wtpg46` (live invoice pages), `C:\wtpg42` (semanticsearch page). `C:\wtpg43` and `C:\wtpg39` can go too. Can go, only via `scripts/worktree/Remove-WorktreeSafe.ps1`: `C:\wtdep42`, `C:\wtdep43`, `C:\wtfix3428` (#3435 merged), older `C:\wtdep8..41`, `C:\wtpg35..38`, `C:\wtirp*`, `C:\wt3120`, `C:\wt3317`.
- Scratchpad (session dir): `issecured.ps1`; `livecheck.ps1 -LocalDll <deploy/api-publish/Sprk.Bff.Api.dll>`; `after45.ps1` / `mo45.ps1` (sed copies of 44 with the worktree path); `gate-now.ps1 <t0>`; `gatesdap.ps1 <t0>`; `post3390.ps1`; `wrhash.ps1` via `pwsh -Command "& ./wrhash.ps1 -Names @('a','b')"` (comma args via -File fail); `wrwho.ps1` (page modifier + solution history, orderby desc top 60).
- The untracked 0-byte `tests/integration/data-mutation/ExternalAccess/DirectMessageParticipantSharesTests.cs`: leave it alone.
- Peer pipes: ebilling `cc-msg-c8f5bbc4…`, mcp-r1 `cc-msg-6ad27070…`, word-add-in `cc-msg-6723e836…`, field-mapping `cc-msg-833ddee7…`, ontology `cc-msg-c1a1d83c…`, intake `cc-msg-db5f17bc…`, mcp-r2 `cc-msg-fb73a77b…`, search `cc-msg-a716f66a…`; spa-r4 = session `local_32df59f7-3d57-49c9-9808-75fb87513600`; specialist-legal-agents-r1 by name.
