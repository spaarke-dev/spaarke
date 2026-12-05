# Current Task State — `unified-access-control-r2`

> **Format:** CURRENT state only. Rewrite at each checkpoint (never prepend); keep ≤ 10 KB.
> - **Standing rules:** project `CLAUDE.md`. **Decisions:** `notes/decisions.md`. **Defer list:** `notes/defer-issues.md`.
> - **History:** git log of this file. **Earlier checkpoints:** `notes/handoff-history/2026-11.md`, `notes/handoff-history/2026-12.md` (last archived 2026-12-05 ~18:30Z).
> - **NOTE:** master is ahead of this work branch on project files. Read master's TASK-INDEX and README for task status.

> **Last Updated**: 2026-12-05 ~21:20Z (desktop session `uac-r2`). Private: `~/.claude/projects/c--code-files-spaarke-wt-unified-access-control-r2/private-*.md` (never copy into repo text).

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|---|---|
| **Mode** | Wrap-up, extended. `uac-r2` is authoritative: access gate for peers + runs EVERY dev deploy. Live actions need the owner's go IN THIS SESSION for an exact SHA (a relayed go is not a go). ≤ 2 agents at once. |
| **Live** | Dev BFF `82100e5dfb` (C:/wtdep62), GATE PASS 2026-12-04. Rollback 2c7a4879e3 (C:/wtdep61). |
| **#3730 (owner "Yes, fix #3730")** | Committed 85d7aecc19 on fix/uac-access-batch-3730 (C:/wt3730), NOT pushed. "Hang" = machine-wide thread-pool starvation (master same, 1h14m suite); real regression found+fixed (no-batch default null → per-id). O1+O2 done, O3 skipped (layering). #3702 constraints hold (trim path untouched). Unit 59,508 pass / 2 timing-only fails (pass alone); ArchTests 3011. Out-of-scope notes: OBO success log at Information (~:259), AiAuthorizationFilter record path unbatched, AiAuthorizationService swallows cancellation. NEXT: adversarial pass 1 RUNNING, then pass 2, integration suites, size delta, PR. |
| **#3731 (owner "Yes take #3731")** | C:/wt3731 branch fix/uac-playbook-start-3731 (from 325c8c8908), 5 commits up to 0dce9ff765, NOT pushed. O4 done (per-request playbook memo PlaybookUseReads + concurrent N:N; diagnostics to Debug). O5 not done (premise wrong: two different metadata queries). O6 left (different questions/clients; no cross-layer answer memo). 2 Opus passes: no F; K fixes committed (two-playbook test, not-found test, guard PlaybookUseMemoCallerGuardTests, filter 404/403 via memo). Filed #3742 (N:N failure → empty list). NEXT: full 4 suites AFTER #3730's run ends (machine starves), size delta, PR, merge on green; PR body: O5/O6 outcomes. |
| **191i (owner "Yes, start 191i")** | Step 1 DONE (C:/wt3721 branch docs/uac-191i-dev-migration, 38d9cfd9ac, not pushed; private-191i-inventory.md). NEXT: step 2 needs owner go (Set-ExternalCollaboratorRole.ps1 dry run → -Apply/-Verify). Each later live step its own go. |
| **Owner decisions pending** | #3732 externality cache (a cache-true-only / b 60 s / c accept 10 min). 191i step 2 go. Candidate-63 deploy go (exact SHA). |

## Gates in flight (peers)
- **spa-r4 #3743 (D-57 request documents in module)**: GATE PASS at ab1607c109 (F4 column leak fixed: request-only rows allow-list; K truncated). Merge on green after their merge-tree; they send merge SHA; BFF deploy via me on owner go. Pre-existing DocumentLibrary Delete→403 → they file under #3433.
- **word-add-in-r1 task 154**: owner chose **Option A** (primary → direct lookup, others → related; supersedes S13; decisions.md). My 5 conditions + marker hide (shared narrowing read, document half only, fail closed) in their POML. Gate their PR. **Deploy order: `sprk_documentfilingunfinishedon` column (+ field-security script) must exist on dev BEFORE a BFF with 154 deploys** (else the narrowing read faults → all communication-linked docs hidden from externals). Owner go for the column is theirs to ask.
- **intake-pipeline-r1 task 022 (PR #3671)**: access PASS (owner via resolver incl. flagged-external rule; census Waived right; ConsoleReturn = 021b shape; refactors parity). Door stays off; enabling = app setting → owner.
- **theme-r3**: second ribbon pass imported (11 tables). Next: field-mapping-r1 imports #3704 (own go) → owner Regenerate → theme-r3 runs our 3 -Verify ×3 + Set-CreatePrivilegeRibbon -BeforeList → results to me. Intended: PlaybookLibrary Command present, Button absent (Matter/Project/Event).
- **Candidate 63 = `4890f7f3fb`** (C:/wtdep63, detached; live 82100e5dfb + master 582fa06fa7 incl. #3743, #3702, intake 022). Patch-ids: master range == live→cand (b6b07ba7591f); dev-only 28f83e6137 unchanged. build63.sh running (bg). Owner said "build and deploy now" (#3730/#3731 not imminent) — still confirm exact SHA before deploy. Intake: later separate go for IntakePipeline__Doors__Console=true (BEFORE → their write+UTC → my gate).
- **provisioning-r1**: send candidate-63 SHA after GATE PASS; later gate SpaarkeMaster 1.3.6.0 (#3729).
- word-add-in-r1 159/160 running; 154 PR to come.

## Dev state
- **BFF live: `82100e5dfb`** (`C:/wtdep62`) = 2c7a4879e3 + master 93627bc134. Publish 43.76 MB. Dev-only patch-id (`git diff <master> <cand> | git patch-id --stable`) 28f83e6137.
- **Rollback:** `2c7a4879e3` (`C:/wtdep61`, gate PASS). Before: `ace5b6e053` (`C:/wtdep60`), `e0d810b019` (`C:/wtdep53`; the ACME BFF gate reference).
- Lineage: master + specialist spike 999b061224 + mcp-r2 file probe, as local merge commits, never pushed. Keep the spike and probe until the owner says remove.
- `RecordRepair:Pass:GoLive` stays UNSET on dev.
- Client: 13 PCFs from 53a2a180ba + 5 Communication PCFs from 3ccfc43ae2 (MessageActions 1.0.10, Timeline 1.0.9, TimelineRegarding 1.0.7 at 17:16Z; CommunicationActions 1.3.31, ConversationPanel 1.18.11 at 18:29-18:31Z; served sha256 == build for all); web resources from e767345bdc; UpdateRelatedButton 1.0.2 (23:11Z, ffb92ce24d); SemanticSearch PCF 1.1.96 + `sprk_documentuploadwizard` (theme session); invoice pages 9689a36915. **SPA: b3968a45eb** (spa-r4, owner go in its session, 20:41Z; rollback e767345bdc). Do NOT deploy SemanticSearch v1.1.95 (#3482).
- **ACME:** production slot runs gated 3e619c5ed0. provisioning-r1 owns the next ACME step (BFF content dev-gated by e0d810b019; intake 019 option 100000006 not on dev — asked intake-r1; UpdateRelatedButton 1.0.2 held by theme-r3).
- **Deploy notice list (BEFORE / LIVE / GATE):** code-reuse-r1 (local again as [5fb2f2], 2026-12-04 21:50Z), "Shared document UI for DRV and SemanticSearch (#3093)" [92aefa], specialist-legal-agents-r1, mcp-r2 [f01e10], mcp-r1 [693ac8], ontology-r1, field-mapping-r1, word-add-in-r1, spa-r4, intake-pipeline-r1, ebilling-r1 [11fb01], spaarke-ai-platform-consolidation-r1 (replaces copilot-platform-coordination, 2026-12-04). GATE also to provisioning-r1. specialist pauses pilot runs during restart + gate.

## Candidate recipe (next BFF)
1. Fresh `C:/wtdepNN` detached at the live build; `git -c core.hooksPath=/dev/null merge --no-ff <master SHA>`. List conflicts with the spike/probe: union (master entries, then spike).
2. Verify: `git diff <live> <cand> -- src/server src/client/widgets | git patch-id --stable` == master range's; `git diff <master> <cand>` patch-id == previous dev-only patch-id.
3. Build: scratchpad `buildNN.sh` (5 widgets incl. email-compose, Release build, unit-test build, MCP-filter tests, ArchTests). DLL at `bin/Release/net10.0/linux-x64/`.
4. Owner exact-SHA go → `pwsh -ExecutionPolicy Bypass -File scripts/Deploy-BffApi.ps1 -Environment dev -AppServiceName spaarke-bff-dev -ResourceGroupName rg-spaarke-dev` (background, from the candidate worktree; t0-NN.txt, deployNN.log) → afterNN.ps1 → LIVE → gateNN.sh (sleep 1860, gate-now; its jobs line has a quoting bug, so run qNN.ps1 for jobs/failures/exceptions/external) → GATE → checkpoint.

## My next fix round (wrap-up rule)
- **Access flyout icon — PR #3749** (C:/wticon, branch fix/uac-access-ribbon-icons, 3df8a0b152, pushed): flyout → `Share` (renders, per theme-r3), Make Secure → `$webresource:sprk_AccessLock.svg` (new src/client/assets/icons/sprk_AccessLock.svg). SpaarkeMaster RibbonDiffs left to theme-r3's re-export. RIBBON ORDER (theme-r3 2026-12-05): field-mapping-r1 Add-icon import → theme-r3 icon pass (owner go there) → MY steps (I run them; theme-r3 never applies my scripts; owner go HERE; #3749 merged first) → one Regenerate → theme-r3 re-export. NEXT: merge on green (merge-tree check); tell theme-r3 to batch; live apply on owner go in theme-r3's slot: Deploy-WebResourceInline sprk_AccessLock.svg + AddSolutionComponent(61, SpaarkeMaster) + read back, then Set-AccessRibbon -Apply/-Verify FROM MASTER, one Regenerate.
- **#3747** document primary rank: direct sprk_invoice ranks with related links (SecureChildLineage.DocumentPrimaryRank). Fix = rank 1; first count affected dev rows; re-own pass needs owner go.
- **Run ribbon/secure-child verifiers from a MASTER checkout** (this worktree's copies are stale; theme-r3 false FAIL 2026-12-05; master's Deploy-SecureChildNewCommands -Verify passed on dev).
- #3444 part 1; #3264 D-43; #3265 D-44 + #3315 D-47; secure-child `record_owner_parent_unresolved` should not fail the run.

## Waiting on the owner
- Confirm the 16:39Z partner-SPA notification tab is theirs (spa-r4 asked).
- #3323 ruling; #3424 enable (SHA + setting go); standalone invoice wizard browser check; #3423 second-identity check; hand checklists (`notes/owner-test-checklist-2026-11-13.md`, ebilling W/X, word-add-in 136-138). Scrollbar browser check (hide-until-hover) not done.
- Known issues on dev: #3391, #2549, #2142/#2776/#2850. Quality alerts #1821, #1906, #2866: mention only.

## Scratch
- Keep: `C:/wtdep57` (live f4fb293635), `C:/wtcp57` + `C:/wtcp56b` (DRV builds), `C:/wtf3313` + `C:/wtf3433` (fix branches), `C:/wtdep56` (superseded), `C:/wtdep55` (rollback), `C:/wtdep54`, `C:/wtdep53`, `C:/wtdep52`, `C:/wtpg54` (UpdateRelatedButton pack), `C:/wtdep51`, `C:/wtdep50`, `C:/wtpg53`, `C:/wtpg52`, `C:/wtpg48`, `C:/wtpg46`, `C:/wtpg45`, `C:/wtpg42`, plus the cleanup keep list in `wtsel.ps1` (wt-sla-spike, wt147, wt186, wtfirm, wtvite, wt148, wtmail; dirty wtrev045, wtrv2965 kept). Remove worktrees only via `scripts/worktree/Remove-WorktreeSafe.ps1`.
- Scratchpad helpers: build53/54.sh, after53.ps1, gate53.sh, gate-now.ps1, q53.ps1 / q53b.ps1 / q53c.ps1 (KQL; `--offset` for windows > 1h), PCF recipe buildpcf53b/packpcf53b/pcfcmp53b/importpcf53b/pcfafter53b.ps1.
- Leave the untracked 0-byte `tests/integration/data-mutation/ExternalAccess/DirectMessageParticipantSharesTests.cs` alone.
