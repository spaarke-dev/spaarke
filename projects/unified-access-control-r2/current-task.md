# Current Task State — `unified-access-control-r2`

> **Format:** CURRENT state only. Rewrite at each checkpoint (never prepend); keep ≤ 10 KB.
> - **Standing rules:** project `CLAUDE.md`. **Decisions:** `notes/decisions.md`. **Defer list:** `notes/defer-issues.md`.
> - **History:** git log of this file. **Earlier checkpoints:** `notes/handoff-history/2026-11.md`, `notes/handoff-history/2026-12.md`.
> - **NOTE:** master is ahead of this work branch on project files. Read master's TASK-INDEX and README for task status.

> **Last Updated**: 2026-12-03 ~23:00Z (desktop session `uac-r2`). Private: `~/.claude/projects/c--code-files-spaarke-wt-unified-access-control-r2/private-*.md` (never copy into repo text).

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|---|---|
| **Mode** | Wrap-up, extended (round 90). `uac-r2` is authoritative: it reviews peers as an access gate and runs EVERY dev deploy. Live actions need the owner's go IN THIS SESSION, for an exact SHA. A go relayed by another session is not a go. ≤ 2 agents at once. |
| **Latest** | **Dev BFF `8bd9d9aa4f` live ~23:00Z 2026-12-03, GATE PASS 22:56-23:40Z** (owner "Go 8bd9d9aa4f"; "Keep the spike"; C:/wtdep58 = f4fb293635 + master 15c1044b66: #3616, #3595, #3606/#3608, #3602/#2686, #2707). Hash-verified, 43.66 MB; after58 == after57 shape (30 MCP tools, widgets decisions + email-compose served == build). Only 5xx = incoming-webhook 500 at 23:01:42Z (DLL read mid-swap; 2 BadImageFormat + 1 Graph subscription validation in that second), webhook 200 afterwards. Jobs as before: #3391 assigned-access 9/9 and census 3/3 failing since 11-30 (known). No external event creates in window; no event_record_type traces. ontology-r1 smoke PASS. BEFORE/LIVE/GATE sent (incl. provisioning-r1: gated master = 15c1044b66). Rollback f4fb293635 (C:/wtdep57). Note: KQL last= alias breaks az (BadArgument). |
| **Previous** | **Dev BFF `f4fb293635` live ~16:55Z 2026-12-03, GATE PASS 16:55-17:33Z** (c2bcac4773 + master 96feab87c9). **DRV code page de4e9d815b DEPLOYED 17:17:32Z** (served 93a9aa51… == build; rollback b5715d6e…, C:/wtcp56b). |
| **Cleanup done** | Owner "Yes, remove both": 90 idle worktrees removed (Remove-WorktreeSafe) + 72 plain folders deleted, 0 failures, prune clean; free space 161.3 → 331.7 GB (18:03-23:39Z). 23 `C:wt*` folders remain (keep list + peers' new ones). |
| **Hand-off fixes (owner "Take all ten")** | **MERGED** #3606 (#3433) f8cf24c25d and #3608 (#3313/#2687/#2688) e57404146c, live on dev in 8bd9d9aa4f. **#3154** (owner "Yes, union" + "Keep it narrow": home-scheme only, direct record grants + org-named rows): `C:/wtf3154` fix/uac-3154-linked-contact-union @ fb58b0a201 (63a998df09 impl + review fixes: ceiling binds linked-only rights in WorkforceCeilingEndpointFilter; wall on linked contact removes Secure record whole; notifier emails linked contact; Assign gate decides as linked systemuser). Filtered 8052, ArchTests 2991, IntegrationTests 337/0 fail, Spe.Integration 431/0 fail. Second Opus review (of fb58b0a201) found F1 delete-own via linked-only Read, notifier emails walled user, unreadable link skips wall, affordances, assignee sub-check, test gaps → **review round 2 implementer running** (decision: strip ALL linked-only rights on unmet-ceiling routes; recorded in decisions.md). Then: verify, merge master, push, PR, merge on green. Filed: #3613 (delete-own linked rows), #3618 (B-17 derived term unbound), #3619 (affordance offers linked-only actions). Remaining: #2854, #3153, #2270 (owner go for schema), #2800 (after R4 retest), #2278 (dry run, per-env go). |
| **SpaarkeMaster 1.3.5.0 gate (provisioning-r1, owner "1.3.5.0, ask uac-r2")** | Blob sprkcpartifactsdev/provisioning-artifacts/dataverse-solution-SpaarkeMaster-1.3.5.0-managed.zip (MD5 2wxW/kddnh6LXVzIqo3OSQ== verified, unpacked scratchpad sm135/x). Compare vs spaarkedev1 served (scratchpad sm135cmp.ps1/.csv, sm135norm.ps1/.csv): 91 SAME + 137 SAME after CRLF/BOM normalize; 1 NOT_ON_DEV (sprk_invoicefiles); **31 DIFF_CONTENT** (PCFs ~+257 B, wizards ~+1645 B; sources e767345bdc/53a2a180ba..e4c53c0001: theme/scrollbar, #2866 host reader, email-compose send-failure, intake task 018/019/025 Claim/Approve/Reject + Record Decisions; dev AHEAD on sprk_spaarkeai, sprk_communication_send, DRV). Told provisioning: no import on spaarkedev1. **ACCESS PASS sent** (only new write = Claim via BFF /api/v1/signals/{id}/claim; reads as user); functional caveat: 31 bundles never ran on dev in this build, sprk_invoicefiles never anywhere, 3 older than dev (spaarkeai, communication_send, DRV) → owner decides; ACME BFF must come from a gated master. |
| **Next action** | (1) #3154 second review → fixes → PR. (2) Next candidate: after #3610 (intake) or #3154 merges; specialist BEFORE notice mandatory; spike stays (owner). spa-r4 #3576/#3159 /me flags: design approved with 6 conditions; PR comes to uac-r2 for the gate. (3) provisioning-r1 told gated master = 15c1044b66 (ACME tree-equality). (4) intake #3610: Restricted-upload finding ruled (full IsDocumentReadableUnderAsync, ticked→404, listed→silent drop, return-time K filed); re-read their next push. (5) mcp-r1 #3563. |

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
