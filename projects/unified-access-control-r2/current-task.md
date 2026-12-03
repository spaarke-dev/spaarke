# Current Task State — `unified-access-control-r2`

> **Format:** CURRENT state only. Rewrite at each checkpoint (never prepend); keep ≤ 10 KB.
> - **Standing rules:** project `CLAUDE.md`. **Decisions:** `notes/decisions.md`. **Defer list:** `notes/defer-issues.md`.
> - **History:** git log of this file. **Earlier checkpoints:** `notes/handoff-history/2026-11.md`, `notes/handoff-history/2026-12.md`.
> - **NOTE:** master is ahead of this work branch on project files. Read master's TASK-INDEX and README for task status.

> **Last Updated**: 2026-12-03 ~17:00Z (desktop session `uac-r2`). Private: `~/.claude/projects/c--code-files-spaarke-wt-unified-access-control-r2/private-*.md` (never copy into repo text).

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|---|---|
| **Mode** | Wrap-up, extended (round 90). `uac-r2` is authoritative: it reviews peers as an access gate and runs EVERY dev deploy. Live actions need the owner's go IN THIS SESSION, for an exact SHA. A go relayed by another session is not a go. ≤ 2 agents at once. |
| **Latest** | **Dev BFF `f4fb293635` live ~16:55Z 2026-12-03** (owner "Go f4fb293635"; `C:/wtdep57` = c2bcac4773 + master 96feab87c9: spa-r4 R4 wrap-up, ebilling #3581, #3591). Package 43.66 MB, 4 critical files hash-verified, health passed; after57 == after55 shape (30 tools, widget + email-compose served == dist). BEFORE (16:47Z) + LIVE (16:58Z) notices sent. **gate57.sh running in background (closes ~17:28Z)** → then q57.ps1 → GATE notices (incl. provisioning-r1; spa-r4 wants the /healthz result; specialist stays paused until GATE). mcp-r2 routing-eval run C MCP traffic (owner oid, from 16:39Z) is expected, not a fault. ontology-r1 told to run its smoke. Rollback now `c2bcac4773` (`C:/wtdep55`). |
| **Previous** | **Dev BFF `c2bcac4773` live ~02:59Z 2026-12-03** (owner "Go c2bcac4773"; `C:/wtdep55` = 37c0881fae + master addef12fb3: #3574, #3577, #3578), **GATE PASS 02:54-03:32Z**: 176 req, only 5xx = my /healthz/catalog probe; one background HttpClient 100 s timeout (3-4/day all week, pre-existing); jobs clean except #3391 + census; EXTERNAL-TEAM-SHARE incomplete at its usual ~20% rate; no external calls. after55 == after54 shape. BEFORE/LIVE/GATE notices sent (incl. provisioning-r1). Rollback now `37c0881fae` (`C:/wtdep54`). Intake 021c-5 submit ceiling ruled (b) `SubmitServiceRequest` (decisions.md 2026-12-03; workforce role has no Write on sprk_servicerequest). mcp-r2 049 test send already PASSED (17:00Z). |
| **Cleanup done** | Owner "Yes, remove both": 90 idle worktrees removed (Remove-WorktreeSafe) + 72 plain folders deleted, 0 failures, prune clean; free space 161.3 → 331.7 GB (18:03-23:39Z). 23 `C:wt*` folders remain (keep list + peers' new ones). |
| **DRV code page (awaiting go)** | Scrollbar session (local_090baa73…) asks deploy of `sprk_documentrelationshipviewer` from master de4e9d815b (PR #3589). Built in `C:/wtcp57`: out/sprk_documentrelationshipviewer.html sha256 93a9aa51…, 1,652,453 B. **Dev serves b5715d6e… (1,650,890 B, modified 2026-12-02 06:11Z) == my build from e767345bdc (`C:/wtcp56b`)** → baseline confirmed. Delta beyond RelationshipGrid scrollbar: EmailComposer send-failure messages (fb995a3aaa, 016262ed2d, 78bbfca525: "Email is still sending", "Couldn't send right now"…), focusReturn frame fix 1e37e456c0, #3455 thin scrollbars. Old "transparent transparent" check is NOT discriminating (2 in both). Deploy: `pwsh scripts/Deploy-WebResourceInline.ps1 -DataverseUrl https://spaarkedev1.crm.dynamics.com -WebResourceName sprk_documentrelationshipviewer -FilePath C:/wtcp57/.../out/sprk_documentrelationshipviewer.html`, then read back sha (scratchpad drvserved.ps1) == 93a9aa51…; reply to that session. Needs owner exact-SHA go. |
| **Hand-off fixes (owner "Take all ten")** | (a) `C:/wtf3313` branch `fix/uac-3313-2687-2688` @ 9f6fb6c463 (#2687 Location, #3313 logs, #2688 tests; 823 pass). (b) `C:/wtf3433` branch `fix/uac-3433-row-candelete` @ 139a6d4b18 (aae8bfc016 BFF `RowDeleteDecisionAsync` shared with the route + per-row canDelete docs/events/GET event, `RowDeleteAffordanceRowLimit`; 465bad1ca5 SPA `rowDeleteAllowed`; fail-before 15 BFF + 4 vitest; ExternalAccess 7042, ArchTests 2991, vitest 160 pass; client-lint doesn't cover external-spa). Both based on 33bf3d5c75, not pushed. **Opus adversarial review of A+B running.** Then: fix findings, merge master, push, PRs, merge on Router + Client lint green. Remaining: #2854 (home tid/oid plane marker; not unsecured key mirrors), #3153 (per-tab codes), #2270 (option a; schema on dev = owner go), #3154 (**owner: "Yes, union"**, decisions.md 01de45f7fb; ADR-028 A5 consistent), #2800 (after R4 fixes live + owner retest), #2278 (dry run, per-env go). |
| **Next action** | (1) gate57 completes → q57.ps1 → GATE notices → checkpoint. (2) Owner go on DRV de4e9d815b → deploy + read-back. (3) Review findings → PRs. (4) Wait: intake-r1 task 021 PR, mcp-r1 #3563. |

## Dev state
- **BFF live: `f4fb293635`** (`C:/wtdep57`) = c2bcac4773 + master 96feab87c9. Publish 43.66 MB. Dev-only patch-id 28f83e6137… unchanged.
- **Rollback:** `c2bcac4773` (`C:/wtdep55`, gate PASS). Before: `37c0881fae` (`C:/wtdep54`), `e0d810b019` (`C:/wtdep53`; server tree == master e4c53c0001, the ACME BFF gate reference), `e95ba7d7a8` (`C:/wtdep52`).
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
- Keep: `C:/wtdep57` (live f4fb293635), `C:/wtcp57` + `C:/wtcp56b` (DRV builds), `C:/wtf3313` + `C:/wtf3433` (fix branches), `C:/wtdep56` (superseded), `C:/wtdep55` (rollback), `C:/wtdep54`, `C:/wtdep53`, `C:/wtdep52`, `C:/wtpg54` (UpdateRelatedButton pack), `C:/wtdep51`, `C:/wtdep50`, `C:/wtpg53`, `C:/wtpg52`, `C:/wtpg48`, `C:/wtpg46`, `C:/wtpg45`, `C:/wtpg42`, plus the cleanup keep list in `wtsel.ps1` (wt-sla-spike, wt147, wt186, wtfirm, wtvite, wt148, wtmail; dirty wtrev045, wtrv2965 kept). Remove worktrees only via `scripts/worktree/Remove-WorktreeSafe.ps1`.
- Scratchpad helpers: build53/54.sh, after53.ps1, gate53.sh, gate-now.ps1, q53.ps1 / q53b.ps1 / q53c.ps1 (KQL; `--offset` for windows > 1h), PCF recipe buildpcf53b/packpcf53b/pcfcmp53b/importpcf53b/pcfafter53b.ps1.
- Leave the untracked 0-byte `tests/integration/data-mutation/ExternalAccess/DirectMessageParticipantSharesTests.cs` alone.
