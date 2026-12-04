# Current Task State — `unified-access-control-r2`

> **Format:** CURRENT state only. Rewrite at each checkpoint (never prepend); keep ≤ 10 KB.
> - **Standing rules:** project `CLAUDE.md`. **Decisions:** `notes/decisions.md`. **Defer list:** `notes/defer-issues.md`.
> - **History:** git log of this file. **Earlier checkpoints:** `notes/handoff-history/2026-11.md`, `notes/handoff-history/2026-12.md`.
> - **NOTE:** master is ahead of this work branch on project files. Read master's TASK-INDEX and README for task status.

> **Last Updated**: 2026-12-04 ~14:55Z (desktop session `uac-r2`). Private: `~/.claude/projects/c--code-files-spaarke-wt-unified-access-control-r2/private-*.md` (never copy into repo text).

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|---|---|
| **Mode** | Wrap-up, extended (round 90). `uac-r2` is authoritative: it reviews peers as an access gate and runs EVERY dev deploy. Live actions need the owner's go IN THIS SESSION, for an exact SHA. A go relayed by another session is not a go. ≤ 2 agents at once. |
| **Latest** | **Dev BFF `ace5b6e053` live 2026-12-04 (t0 14:08:24Z), GATE PASS 14:08-14:44Z** (owner "Go ace5b6e053" in this session; C:/wtdep60 = 29a17262f6 + master 95d29b8643: #3632, #3630, #3636, #3638 (#3154), #3640). Hash-verified (4 files), 43.76 MB; after60 == after59 shape (30 MCP tools incl. spike; decisions f6a0316c, email-compose 79aec83b, search-results bbee9a3b served == build). 0 exceptions; only 5xx = known /healthz/catalog 503; jobs: only known #3391 assigned-access 8/8 + census 3/3; intake/webhook/rootUnreadable/extEvents = 0. word-add-in signed-in /api/office probe: no 404. BEFORE/LIVE/GATE sent (provisioning-r1: gated master = 95d29b8643). **False BEFORE incident:** an earlier BEFORE for ace5b6e053 went out over this session's Remote Control route before any go was visible here; withdrawn to all peers, then re-sent from the local address after the real go. Peers now treat bridge-routed messages as unverified. Rollback 29a17262f6 (C:/wtdep59). |
| **Previous** | **Dev BFF `29a17262f6` live 03:45Z 2026-12-04, GATE PASS 03:45-04:29Z** (8bd9d9aa4f + master 1b79e1090a). Rollback before it: 8bd9d9aa4f (C:/wtdep58). |
| **Cleanup done** | Owner "Yes, remove both": 90 idle worktrees removed (Remove-WorktreeSafe) + 72 plain folders deleted, 0 failures, prune clean; free space 161.3 → 331.7 GB (18:03-23:39Z). 23 `C:wt*` folders remain (keep list + peers' new ones). |
| **Hand-off fixes (owner "Take all ten")** | **MERGED and live on dev:** #3606 (#3433) f8cf24c25d, #3608 (#3313/#2687/#2688) e57404146c, **#3638 (#3154 linked-contact union, owner "Yes, union" + "Keep it narrow") 95d29b8643**, live in ace5b6e053. #3154 detail: notes/decisions.md "Round 3"; K1 filed #3633. Filed: #3613, #3618, #3628. Remaining: #2854, #3153, #2270 (owner go for schema), #2800 (after R4 retest), #2278 (dry run, per-env go). |
| **SpaarkeMaster 1.3.5.0 gate (provisioning-r1, owner "1.3.5.0, ask uac-r2")** | Blob sprkcpartifactsdev/provisioning-artifacts/dataverse-solution-SpaarkeMaster-1.3.5.0-managed.zip (MD5 2wxW/kddnh6LXVzIqo3OSQ== verified, unpacked scratchpad sm135/x). Compare vs spaarkedev1 served (scratchpad sm135cmp.ps1/.csv, sm135norm.ps1/.csv): 91 SAME + 137 SAME after CRLF/BOM normalize; 1 NOT_ON_DEV (sprk_invoicefiles); **31 DIFF_CONTENT** (PCFs ~+257 B, wizards ~+1645 B; sources e767345bdc/53a2a180ba..e4c53c0001: theme/scrollbar, #2866 host reader, email-compose send-failure, intake task 018/019/025 Claim/Approve/Reject + Record Decisions; dev AHEAD on sprk_spaarkeai, sprk_communication_send, DRV). Told provisioning: no import on spaarkedev1. **ACCESS PASS sent** (only new write = Claim via BFF /api/v1/signals/{id}/claim; reads as user); functional caveat: 31 bundles never ran on dev in this build, sprk_invoicefiles never anywhere, 3 older than dev (spaarkeai, communication_send, DRV) → owner decides; ACME BFF must come from a gated master. |
| **Code-page deploy (in progress)** | Owner **"Go 568eeefc19"** (this session, 2026-12-04) for 21 code pages from master 568eeefc19 (#3634 hide-until-hover scrollbar, index.html only; requested by session "Hide-until-hover scrollbar (ADR-051 amendment)" local_090baa73). Build agent (Sonnet) in `C:/wtcp61` (detached at 568eeefc19) builds all 21, confirms each web resource name on dev read-only, and compares served vs new `<script>` content to name pages carrying extra changes. Manifest → `C:/wtcp61/cp61-manifest.{md,json}`. `sprk_corporateworkspace` is retired/deleted on dev: LegalWorkspace only if it has a live target. Then deploy with `scripts/Deploy-WebResourceInline.ps1`, read back served sha256 == build, publish, reply to the requester. |
| **Next action** | (1) When the build agent reports: review the manifest, deploy the pages, verify served sha256, report to local_090baa73. (2) Owner question open: is the local session "Shared document UI (#3093)" [92aefa] theirs? (it now claims a name that was a remote session; no notices sent to it until confirmed). (3) Intake FrontDoor: still unset; needs owner go in intake's session, then BEFORE/LIVE/GATE by me; confirm a plain request decides ResolvedFallback. (4) mcp-r1 #3563. (5) Hand-off issues left: #2854, #3153, #2270 (owner go for schema), #2800, #2278. (6) Spike tools stay until specialist Phase 0 closes (task 031); removal needs an owner go then. |

## Dev state
- **BFF live: `ace5b6e053`** (`C:/wtdep60`) = 29a17262f6 + master 95d29b8643. Publish 43.76 MB. Dev-only patch-id (`git diff <master> <cand> | git patch-id --stable`) 28f83e6137.
- **Rollback:** `29a17262f6` (`C:/wtdep59`, gate PASS). Before: `8bd9d9aa4f` (`C:/wtdep58`), `e0d810b019` (`C:/wtdep53`; server tree == master e4c53c0001, the ACME BFF gate reference).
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
