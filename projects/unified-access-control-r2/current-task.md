# Current Task State — `unified-access-control-r2`

> **Format:** CURRENT state only. Rewrite at each checkpoint (never prepend); keep ≤ 10 KB.
> - **Standing rules:** project `CLAUDE.md`. **Decisions:** `notes/decisions.md`. **Defer list:** `notes/defer-issues.md`.
> - **History:** git log of this file. **Earlier checkpoints:** `notes/handoff-history/2026-11.md`, `notes/handoff-history/2026-12.md`.
> - **NOTE:** master is ahead of this work branch on project files. Read master's TASK-INDEX and README for task status.

> **Last Updated**: 2026-12-02 ~02:25Z (desktop session `uac-r2`). Private: `~/.claude/projects/c--code-files-spaarke-wt-unified-access-control-r2/private-*.md` (never copy into repo text).

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|---|---|
| **Mode** | Wrap-up, extended (round 90). `uac-r2` is authoritative: it reviews peers as an access gate and runs EVERY dev deploy. Live actions need the owner's go IN THIS SESSION; a deploy needs the owner's go here for an exact build. A go relayed by another session is not a go. ≤ 2 agents at once. |
| **Active work** | **(a) Dev BFF 32928f2e2d GATE PASS (05:57-06:34Z):** 45 req, only 5xx = own catalog smoke, 4 BadImageFormat = #2549 burst, 0 external, DLL match, secure-child OK, #3391 known; GATE sent. External SPA run 46823370053 SUCCESS (06:23Z). **Intake seeding DONE on dev (owner "Yes seed now", ~10:05Z):** Action row agreement-edit-replan created + mirror-patched; Seed-PlaybookConsumers 43 upserted / 0 failed; -DiffOnly after = only the 4 known MISSING IN MIRROR (assistant-suggest, chat-summarize|reanalyze, create-project, create-todo = #1325/#1987); catalog 503 unchanged. intake-pipeline-r1 live check PASS (rows active, one binding each); catalog drift log lists no intake type. ontology-r1 needs nothing beyond 32928f2e2d. Owner here: "Intake pipeline is looking for a deploy. You are approved to deploy when available". `C:/wtdep51` = live 2fe93e583f + master 1d22ef7b7d (#3518, #3525 Communication host readers, #3527 docs); tree == merge-tree e2ded7e6; spike+probe b4b5848a unchanged; BFF-package diff == master range 3e619c5ed0..1d22ef7b7d (patch-id c670db6d); decisions widget changed (#3518 claim UI), other 3 identical; DLL 811C5E7A… match; smoke usual (healthz 200, catalog 503, preview 403, bogus 404, spike 404, 28 MCP tools, decisions widget E568CE9A = dist). BEFORE + LIVE sent (field-mapping-r1, spa-r4 not running). **(b) Client batch e767345bdc (owner "Go e767345bdc"):** 29 web resources uploaded + published, served == build. External SPA run 46823370053 dispatched (branch external-spa-dev-e767345bdc). **13 PCFs IMPORTED 11:14-11:20Z** from master 53a2a180ba (#3531 merge; owner go here "The 53a2a180ba is approved to deploy"): built in `C:/wtpg52` (23/23 PASS), Import-SolutionScoped each (exit 0), served bundle sha256 == build for all 13, versions read back +1. Client batch COMPLETE. Scrollbar session told. |
| **Next action** | 1) (done) gate51, seeding + intake live check, external-spa. Intake E2E NDA run + engine CI-image redeploy are owner gos in intake-r1, not here. 4) (done) PCF bump #3531 imported. 5) mcp-r2 727c73301d (#3496) PASS; rides a later candidate with owner go. mcp-r2 task 040: 6c8251f9a7 (shared Send auth) PASS, 74ccffdf7a+c49b1025bd (#3231 lock) PASS; Tool diff e615a197cc reviewed: REQUIRED app-token fix (idtyp optional) done in 0c20e1dfa0 via CallerIdentity.IsApplication = PASS; retry/duplicate-send fixes 0c20e1dfa0..78bbfca525 (pending entry before send, ClassifyFailure, REST reread) = PASS. #3534/#3535 fixes (818b934946, 2fbda38b51 @ 95917b3d6d) PASS. mcp-r2 next: Phase 3 PR to master -> merge SHA -> I build 049 dev candidate (live 32928f2e2d + master) -> owner exact-SHA go here. ACME upgrade run e054b844 (provisioning-r1) in progress: expect DLL d2d020d2..., healthz result pending. master past ACME gate (#3517 7c91ceff12). |

## Dev state
- **BFF live: `32928f2e2d`** (`C:/wtdep51`, gate running). **Rollback: `2fe93e583f`** in `C:/wtdep50` (gate PASS 02:19-02:54Z). Before: 641fa7e5b2 (`C:/wtdep49`). Earlier: a49c4c75aa (`C:/wtdep48`, gate PASS, #3513), 849ad73a4c (`C:/wtdep47`, gate PASS, #3259).
- Lineage: master 07f33964d4 (#3259) + specialist spike 999b061224 + mcp-r2 probe → +0478529063 (#3513) → +e767345bdc (theme #3516, decisions/briefing widgets) → +3e619c5ed0 (#3523). Candidates are local merge commits, never pushed. Keep the spike and probe until the owner says remove.
- `RecordRepair:Pass:GoLive` stays UNSET on dev.
- SemanticSearch PCF 1.1.96 + `sprk_documentuploadwizard` served (theme session); invoice pages from 9689a36915 (`C:/wtpg46`); `sprk_semanticsearch` from 227a632987 (`C:/wtpg42`); SPA 690006cb04.
- **Deploy notice list (BEFORE / LIVE / GATE), by name:** code-reuse-r1 (relays to doc-twins), "Shared document UI for DRV and SemanticSearch (#3093)", specialist-legal-agents-r1, "mcp-r2: project-pipeline and Phase 0", mcp-r1, ontology-r1, field-mapping-r1, word-add-in-r1, spa-r4, intake-pipeline-r1. ebilling-r1 not running. GATE also to provisioning-r1.

## Candidate recipe (next BFF)
1. Fresh `C:/wtdepNN` (next: wtdep51) detached at the live candidate; `git -c core.hooksPath=/dev/null merge --no-ff` the master SHA.
2. Verify: HEAD tree == `git merge-tree --write-tree <live> <master>`; `git diff <master> HEAD | git patch-id --stable` == b4b5848a273b (spike+probe); BFF-package diff vs live = only the reviewed PRs (patch-id compare).
3. Build all 4 widgets (`npm install --legacy-peer-deps --no-audit --no-fund` + `npm run build`), compare index.html hashes; BFF Release build.
4. Ask the owner for the go. Deploy: issecured 0 → BEFORE → `pwsh -ExecutionPolicy Bypass -File scripts/Deploy-BffApi.ps1 -Environment dev -AppServiceName spaarke-bff-dev -ResourceGroupName rg-spaarke-dev` (background; scratchpad deployNN.log, t0-NN.txt) → livecheck + afterNN → LIVE → background sleep 1860 then gate-now, gatesdap, moNN, post3390, livecheck, wrhash → GATE → checkpoint.

## Reviews (access gate)
- **#3518 intake 024/025/015b:** CLEARED, latest 29998ec16e (canClaim hint re-read at f4692b4ea2; later client-only). Owner merges. #3519 filed (Truncated ids). Re-read any later src/ push.
- **#3523 mcp-r1:** PASS at 44369cabc3; merged as 3e619c5ed0; now on dev (2fe93e583f). mcp-r1 will offer a "BeginScope identifiers only" guard test.
- **#3513:** live since a49c4c75aa; paging check PASS (61 rows = 61 distinct). totalResults = page row count by design.
- **mcp-r2 #3259:** cleared and live. `C:/wtrv-r2` can go.

## Waiting on others
- **provisioning-r1 (ACME):** publishes the BFF artifact from master HEAD only (OIDC trusts refs/heads/master). Waits for my SHA after the 2fe93e583f GATE. ACME app settings need no writes. ACME on SpaarkeMaster 1.3.4.0; schema steps done (#3512 tracks 4 columns not in source). Nothing live on ACME without its owner's OK; guest flag `-CustomerTenantIds` mode only.
- **Scrollbar #3461 client batch:** theme #3516 merged (e767345bdc) → build ONE client batch from master (PCFs: Communication*, RelatedDocumentCount, SemanticSearchControl, TrackingFieldTrio; code pages: AllDocuments, ApExport, DocumentUploadWizard, FindSimilar, InvoiceReview, LegalWorkspace, RuleReview, SmartTodo, SpaarkeAi, SpeAdminApp, WorkspaceLayoutWizard, communicationconversationpage; external-spa; Office add-ins; MatterHeader 1.0.24, RecordHeader 1.1.15, sprk_dailyupdate #3491; theme session confirmed base e767345bdc) → put to owner after the BFF gate → owner exact go. Do NOT deploy SemanticSearch v1.1.95 (#3482).
- **#3518 merged as 72de61b36f (02:59Z): patch check PASS** (tree e5def101 == merge-tree 3e619c5ed0 x 82f6e0d8ec). Not on dev. Its dev deploy needs owner go AND, AFTER the BFF deploy (never before: a row without its constant = 503 drift), owner OKs for: `scripts/ebilling/Ensure-ActionRow.ps1 -ActionCode agreement-edit-replan` (-DryRun first), then `scripts/dataverse/Seed-PlaybookConsumers.ps1 -DiffOnly` (STOP if drift on rows other than agreement-edit-replan/-plan) -> -DryRun -> run; check -DiffOnly exit 0 + /healthz/catalog Healthy. Tell ontology-r1 the SHA on deploy.
- **ACME:** provisioning-r1 holds; told the gate covers a publish pinned with `-f sha=3e619c5ed03d9702105ab9872281bbfdd0f7a1d5` (#3524 sha input, merged 05398a235e), on its owner's OK. **PUBLISHED** 05:26Z: buildId 2026.12.02-110, SOURCE_SHA 3e619c5ed0, DLL sha256 d2d020d2… (zip e57dcc22…). **LIVE ~13:00Z (provisioning-r1 report):** ACME production slot runs 3e619c5ed0 — Sprk.Bff.Api.dll sha256 d2d020d2d88c… (== the gated publish), ProductVersion 1.0.0+3e619c5ed0; staging slot holds previous 879a0a1eac; both slots /healthz 200. Provisioning run e054b844 stopped at H13 on a Cost Management 429 (ISS-048, theirs); every other step done. Nothing past 3e619c5ed0 on ACME. Closed for the gate record.
- intake task 017: merge SHA patch check vs 8565639919. Door tasks 021/022/040/044: door switch default fail-open, check at their PRs.
- word-add-in-r1 task 144: owner decides A vs B; I gate the code.

## My next fix round (wrap-up rule)
- #3444 part 1; #3264 D-43; #3265 D-44 + #3315 D-47; secure-child `record_owner_parent_unresolved` should not fail the run.

## Waiting on the owner
- #3323 ruling; #3424 enable (SHA + setting go); standalone invoice wizard browser check; #3423 second-identity check; hand checklists (`notes/owner-test-checklist-2026-11-13.md`, ebilling W/X, word-add-in 136-138).
- Known issues on dev: #3391 (assigned-access recon, 5 records), #2549 (logger BadImageFormat burst after startup). Quality alerts #1821, #1906, #2866: mention only.

## Scratch
- Keep: `C:/wtdep50` (live), `C:/wtdep49` (rollback), `C:/wtdep48`, `C:/wtpg48` (HEAD widget builds), `C:/wtpg46`, `C:/wtpg45`, `C:/wtpg42`. Can go, only via `scripts/worktree/Remove-WorktreeSafe.ps1`: `C:/wtdep47` and older, `C:/wtrv-r2`, `C:/wtfix3428`, `C:/wtpg43`, `C:/wtpg39`, `C:/wtpg35..38`, `C:/wtirp*`, `C:/wt3120`, `C:/wt3317`.
- Scratchpad helpers: issecured.ps1, livecheck.ps1, afterNN.ps1, moNN.ps1, gate-now.ps1, gatesdap.ps1, post3390.ps1, wrhash.ps1, q48.ps1 (KQL template), paging3513.ps1.
- Leave the untracked 0-byte `tests/integration/data-mutation/ExternalAccess/DirectMessageParticipantSharesTests.cs` alone.

## Client batch (theme #3516 + scrollbar #3461), build from master e767345bdc, owner go pending
- Units (scrollbar session list 2026-12-02 ~02:30Z; theme session confirmed FINAL ~02:35Z, no correction): web resources sprk_ThemeMenu.js, sprk_subgrid_commands, sprk_todo_hide_tabnav; 14 wizard code pages + sprk_wizard_commands; code pages DailyBriefing, CalendarSidePane, EventDetailSidePane, 4 DataGrid consumers, SmartTodo, SpeAdminApp, Reporting, SpaarkeAi (dev currently has no theme there after the 05:34Z Master Deploy); pages emailpage, communicationreconciliation, communicationconversationpage, NavigatorPane, notepad, rulereviewpage, semanticsearch, documentrelationshipviewer, apexport, playbookbuilder; 16 PCF solutions (Communication* x7, DocumentRelationshipViewer, MatterHeader 1.0.24, RecordHeader 1.1.15, RegardingResolver, RelatedDocumentCount, ScopeConfigEditor, SpeDocumentViewer, TrackingFieldTrio, VisualHost); sprk_dailyupdate (#3491); plus AllDocuments, FindSimilarCodePage, LegalWorkspace, WorkspaceLayoutWizard, external-spa, Office add-ins (SWA).
- Exclude: SemanticSearchControl 1.1.96, sprk_documentuploadwizard, invoice pages (already have both from 9689a36915).
- Theme-r3 holds (projects/spaarke-mda-darkmode-theme-r3/notes/rebuild-list.md) still apply: office-addins needs env vars (ask add-in owner); external-spa via its SWA route (deploy-external-spa); UpdateRelatedButton has no pack.ps1; sprk_invoicefiles, sprk_recordprocedures, 3 EventCommands dialogs do NOT exist on dev (upload would CREATE them) -> skip.
- Tell the owner: any master build also ships other projects' shared-lib changes (e.g. MCP email-composer handlers in UIC). Office add-ins: build from e767345bdc, or ask the add-in owner before using a later commit.
- After deploy: send the scrollbar session the SHA and unit list.
