# Current Task State — `unified-access-control-r2`

> **Format:** CURRENT state only. Rewrite at each checkpoint (never prepend); keep ≤ 10 KB.
> - **Standing rules:** project `CLAUDE.md`. **Decisions:** `notes/decisions.md`. **Defer list:** `notes/defer-issues.md`.
> - **History:** git log of this file. **Earlier checkpoints:** `notes/handoff-history/2026-11.md`, `notes/handoff-history/2026-12.md`.
> - **NOTE:** master is ahead of this work branch on project files. Read master's TASK-INDEX and README for task status.

> **Last Updated**: 2026-12-01 ~22:50Z (desktop session `uac-r2`). Private: `~/.claude/projects/c--code-files-spaarke-wt-unified-access-control-r2/private-*.md` (never copy into repo text).

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|---|---|
| **Mode** | Wrap-up, extended (round 90). `uac-r2` is authoritative: it reviews peers as an access gate and runs EVERY dev deploy. Live actions need the owner's go IN THIS SESSION; a deploy needs the owner to name the exact SHA here. A go relayed by another session is not a go. ≤ 2 agents at once. |
| **Active work** | **Dev BFF f796f0f763 GATE PASS.** Owner go here: "Go f796f0f763; confirm". t0 13:21:55Z, LIVE 13:28Z, gate to 14:01Z. 123 req, 0 5xx, 0 external, DLL 7607B49D…9A53 match, secure-child jobs OK. 8 4xx = anonymous platform probes. 1 transient Redis scheduler-lease renewal at 13:46Z; next runs succeeded. GATE notices sent to all 11 + provisioning-r1. ontology confirmed #3490 on dev; doc-twins confirmed #3488 (5 searches, no hang; slow-at-limit-50 filed #3500). |
| **Next action** | **Dev BFF a49c4c75aa GATE PASS** (owner go here "Go a49c4c75aa"). Live = a49c4c75aa, a local merge commit in `C:/wtdep48` = 849ad73a4c (master 07f33964d4 #3259 + specialist spike 999b061224 + probe) + master 0478529063 (#3513). t0 00:01:57Z, gate to 00:42Z: 72 req, only 5xx = own catalog smoke, 0 external, DLL A01935A0…7C7B match, 28 MCP tools, secure-child jobs OK. 3 BadImageFormatException at 00:08Z = known #2549 logger burst after startup (comment added); 1 cancelled Dataverse socket call; assigned-access recon = known #3391. #3513 paging check PASS (61 rows = 61 distinct; totalResults per page is by design, SemanticSearchAuthorizationFilter ~1416). GATE sent to all 10 running sessions. Rollback = 849ad73a4c in `C:/wtdep47`. **ACME:** master HEAD e767345bdc has no src/server change since 0478529063, BUT the theme merge #3516 changes 2 embedded widgets (decisions, briefing differ by index.html hash at HEAD, built in `C:/wtpg48`; playbook-run and search-results identical). provisioning-r1 told: don't publish yet. **Candidate 641fa7e5b2 BUILT** (owner "Build candidate"): `C:/wtdep49` = a49c4c75aa + master e767345bdc (theme #3516). Tree == merge-tree, spike+probe patch-id b4b5848a… unchanged, no src/server change vs live. All 4 widgets = master HEAD builds (decisions 5767e35b…, briefing d426fe12… differ from live; playbook-run, search-results = live). Tests 35/81/48/48, BFF 0 err. Master feee0512f9 adds only office-addins (#3522). **641fa7e5b2 GATE PASS = LIVE ON DEV** (owner go "Go 641fa7e5b2"; t0 01:19:30Z–01:51Z; 33 req, 0 5xx, 0 exceptions, DLL CA12F9E7…C968; decisions widget 5767E35B…; GATE sent to all 10 + provisioning-r1; rollback a49c4c75aa in `C:/wtdep48`). **ACME still held:** master HEAD 3e619c5ed0 adds #3523 (4 BFF files, access read PASS, not on dev); #3514/#3522 outside the BFF package. **Owner (here): "Yes build and deploy; and let provisioning-r1"** → candidate 2fe93e583f in `C:/wtdep50` = 641fa7e5b2 + master 3e619c5ed0; tree == merge-tree; spike+probe patch-id b4b5848a… unchanged; BFF-package diff vs live = #3523 only, patch-id ff28eb37… == reviewed PR head. Building (build50.log) → deploy (deploy50/t0-50/after50/mo50/gate50) → GATE → provisioning-r1 gets 3e619c5ed0 (if master has no newer BFF-package change). (old: rollback a49c4c75aa in `C:/wtdep48`). **Reviews:** #3518 access gate cleared (re-read canClaim fix, latest f4692b4ea2, owner merges; #3519 filed). #3523 (mcp-r1) access read PASS at 44369cabc3. Theme #3516 MERGED → client batch (scrollbar list incl. MatterHeader 1.0.24, RecordHeader 1.1.15) → exact-SHA go. |

## Dev state
- **BFF (CURRENT): `f796f0f763`** from `C:/wtdep46` = spike 284ebedc6b (= fbe263eda5 + master 2e81b4f844; merge-tree = tip tree 9876d6e5…, patch-id 6a4d371e5f4a) + mcp-r2 probe (range-diff 1=1, patch-id 570cc08044cb). issecured 0. 42.62 MB, 4 critical files hash-match. Smoke = usual (catalog 503, spike 404, preview-url unknown id 403, bogus 404, MCP 10 tools, decisions widget sha 8A2D8B4E… = dist).
  - **BFF rollback:** `95a90cd362` in `C:/wtdep45` (gate pass 10:54Z).
  - Server diff since 95a90cd362 = only #3490 and #3493 (both access-reviewed, patch checks PASS). #3458 ebilling and 690006cb04 SPA have no server change.
  - Settings present (names only): `RecordRuleSetRetireSweep__Apply`, `ServiceBus__IntakeEngineCompletionQueueName`, `IntakePipeline__Engine__StagingBlobEndpoint`. `RecordRepair:Pass:GoLive` stays UNSET.
- **SemanticSearch PCF 1.1.96 + `sprk_documentuploadwizard`** (theme session, 10:16–10:17Z; still served, gate wrhash): bundle 1,208,376 B sha 816b674b…0272; wizard 1,620,925 B sha 14252452…d737. **Do NOT redeploy either from master until master carries 1.1.96 (theme branch merge).** Fallback builds in `C:/wtpg45`.
- **Pages:** `sprk_semanticsearch` from 227a632987 (`C:/wtpg42`). Invoice pages LIVE 10:33Z from 9689a36915 (`C:/wtpg46`): sprk_invoicereviewpage d52608ad…f035; sprk_createinvoicewizard 1d08b9b0…be30. Rollback 858fb247… / 9b7d82b2…. Theme session builds these from 9689a36915+ only.
- **SPA:** 690006cb04 (spa-r4 D-53).
- **Deploy notice list (BEFORE / LIVE / GATE):** code-reuse-r1 (relays to doc-twins), "Shared document UI for DRV and SemanticSearch (#3093)" (= doc-twins, also direct), specialist-legal-agents-r1, ontology-r1, ebilling-r1, intake-pipeline-r1, field-mapping-r1, word-add-in-r1, mcp-r1, "mcp-r2: project-pipeline and Phase 0", spa-r4. GATE also to provisioning-r1 (ACME pins plain master).

## Candidate recipe (next BFF)
1. Ask specialist-legal-agents-r1 to re-merge master into `spike/specialist-agents-phase0` (tip 284ebedc6b); verify tip tree = `git merge-tree --write-tree <oldtip> <master>` and `git diff <master> <tip> | git patch-id --stable` = 6a4d371e5f4a.
2. Fresh `C:/wtdepNN` (next: wtdep47) detached at the tip; cherry-pick fe9df633b4 (keep until the owner says remove); range-diff 1=1, patch-id 570cc08044cb.
3. Pre-build `src/client/widgets/spaarke-decisions` (`npm install --legacy-peer-deps --no-audit --no-fund` + `npm run build`) and the BFF Release build.
4. Read the master server diff since live (2e81b4f844..new) for access. Ask the owner for the exact SHA here.
5. Deploy: issecured 0 → BEFORE → `pwsh -ExecutionPolicy Bypass -File scripts/Deploy-BffApi.ps1 -Environment dev -AppServiceName spaarke-bff-dev -ResourceGroupName rg-spaarke-dev` (background, log to scratchpad) → t0 → livecheck + afterNN → LIVE → background `sleep 1860` then gate-now, gatesdap, moNN, post3390, livecheck, wrhash → GATE → checkpoint.

## Waiting on others
- **mcp-r2 (#3259): access gate CLEARED 2026-12-01.**
  - Opus reviews of merge b68b97edba: the search port and the rest of the server diff.
  - Fix re-check PASS:
    - 3adb76c48e: MCP scope=all offset>0 refused; StubTrim withheld/throw facts; REST cancel-during-parent-check fact.
    - 239ad5a20b: CopilotAudience merge removed, with refusal tests.
  - The matter-summary finding was closed by the owner's ruling here (record access = summary access; notes/decisions.md).
  - ADR-052 row 1b now states the owner rule (279e11efc6).
  - Next: patch check of the master merge SHA vs the reviewed head (edd2b48356 or later).
  - Known limit: ListDocumentsTool lists by matter.
  - Filed: #3496 (withheld trim reads as "no results"; mcp-r2 owns it), #3497, #3510, #3511 (master test failures, not r2's).
  - `C:/wtrv-r2` can go after the merge.
- **Scrollbar #3461 (owner ruling here "After theme merges"):** the remaining client surfaces are rebuilt in ONE batch from master after the theme branch merges. The theme session will send the merge SHA. A relayed go from the scrollbar session was declined (not a go here).
  - PCFs: Communication*, RelatedDocumentCount, SemanticSearchControl, TrackingFieldTrio.
  - Code pages: AllDocuments, ApExport, DocumentUploadWizard, FindSimilar, InvoiceReview, LegalWorkspace, RuleReview, SmartTodo, SpaarkeAi, SpeAdminApp, WorkspaceLayoutWizard, communicationconversationpage.
  - Also external-spa and the Office add-ins.
  - SemanticSearch, the upload wizard and the invoice pages already have it via 9689a36915. Do NOT deploy v1.1.95 (#3482).
- **Theme #3506 (fixes #3491):** auth review PASS (8720888f59, re-check 9867123cea). It merges on its owner's go; it sends the served sha after deploy.
- **intake-pipeline-r1 task 024** (on project branch 296ee787ec; not on master; all its tasks 019/025/018/020/024/015 wait for its owner's master go):
  - Routes: internal GET /api/intake/requests/{requestId}/runs (IntakeRunStatusAuthorizationFilter, caller's own Read on the request via CallerRecordAccessProbe; uniform 404 INTAKE_REQUEST_NOT_FOUND; fails closed) and external GET /api/v1/external/servicerequests/{id}/runs (ExternalIntakeRunStatusAuthorizationFilter → GetRecordRightsDecisionAsync; uniform 404).
  - AccessTableReaderScanTests lists sprk_processingjob as not-access. Acceptable only if verified in the diff: no run by own id; parent check before any run query.
  - Await the PR diff. Earlier checks still apply.
- **intake task 017:** diff gated PASS; next = merge SHA patch check vs 8565639919. Door tasks 021/022/040/044: door switches default ENABLED when absent (fail-open); check at their PRs.
- **word-add-in-r1 task 144:** owner decides A vs B; I gate the code.
- **provisioning-r1 (ACME):** publish-bff-artifact.yml builds master HEAD only (OIDC trusts refs/heads/master), so 2e81b4f844 can't be published. Agreed 23:00Z: ACME waits for a dev candidate containing db2d87e156; uac-r2 sends its master base SHA + a src/ diff check vs HEAD after GATE PASS. ACME app settings need no writes (provisioning-r1 checked). ACME is on SpaarkeMaster 1.3.4.0. Steps done before the BFF:
  - Set-DirectRecipientSchema → Set-PrivateContextSchema → Set-ThreadFlagFieldSecurity.
  - Each step dry → owner OK → -Apply → -Verify, with `SpaarkeMaster` passed explicitly.
  - The master BFF tolerates the missing columns (IsMissingColumnFault / presence checks).
  - AccessMarker stays open, as on dev; p8 needs the owner's go.
  - #3512 filed: those 4 columns are not in the SpaarkeMaster source.
  - Guest flag on ACME = `-CustomerTenantIds` mode only. Nothing live on ACME without its owner's OK.

## My next fix round (wrap-up rule: impacts uac-r2 or a significant real-path bug)
- #3444 part 1: RI outbox targets the team ownerid; resolve a person; named skip; test.
- #3264 D-43; #3265 D-44 + #3315 D-47.
- A secure-child `record_owner_parent_unresolved` should not fail the run.

## Waiting on the owner
- **#3323:** D-3181 scope for the other AppendTo-only name copies; ruling needed before any fix.
- #3424 enable: needs an exact-SHA go plus a setting go here.
- Browser check of the standalone invoice wizard; live second-identity check of #3423.
- Dev hand checks: `notes/owner-test-checklist-2026-11-13.md`; ebilling W/X checklist; word-add-in 136-138.
- Quality alerts #1821, #1906, #2060, #2067: mention only.
- (Done 2026-12-01: ADR-052 rows 1a/1b confirmed here; recorded in `notes/decisions.md`.)

## Scratch
- Keep: `C:\wtdep46` (live f796f0f763), `C:\wtdep45` (BFF rollback 95a90cd362), `C:\wtpg45` (fallback PCF/page builds), `C:\wtpg46` (live invoice pages), `C:\wtpg42` (semanticsearch page), `C:\wtrv-r2` (r2 review; remove after #3259 merges). Can go, only via `scripts/worktree/Remove-WorktreeSafe.ps1`: `C:\wtdep44`, `C:\wtdep42`, `C:\wtdep43`, `C:\wtfix3428`, `C:\wtpg43`, `C:\wtpg39`, older `C:\wtdep8..41`, `C:\wtpg35..38`, `C:\wtirp*`, `C:\wt3120`, `C:\wt3317`.
- Scratchpad (session dir): `issecured.ps1`; `livecheck.ps1 -LocalDll <deploy/api-publish/Sprk.Bff.Api.dll>`; `after46.ps1` / `mo46.ps1`; `gate-now.ps1 <t0>`; `gatesdap.ps1 <t0>`; `post3390.ps1`; `q46.ps1` (ad-hoc KQL template); `wrhash.ps1` via `pwsh -Command "& ./wrhash.ps1 -Names @('a','b')"`; `wrwho.ps1`.
- The untracked 0-byte `tests/integration/data-mutation/ExternalAccess/DirectMessageParticipantSharesTests.cs`: leave it alone.
- Peer pipes (current): mcp-r2 `cc-msg-28e4faf1…`, provisioning-r1 `cc-msg-e4247400…`, intake `cc-msg-a6d26190…`, doc-twins/#3093 `cc-msg-4aea81f0…`, specialist `cc-msg-489e4354…`, ontology `cc-msg-ef461532…`; others by name (ListAgents).
