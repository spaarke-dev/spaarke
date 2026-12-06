# Current Task State — `unified-access-control-r2`

> **Format:** CURRENT state only. Rewrite at each checkpoint (never prepend); keep ≤ 10 KB.
> - **Standing rules:** project `CLAUDE.md`. **Decisions:** `notes/decisions.md`. **Defer list:** `notes/defer-issues.md`.
> - **History:** git log of this file. **Earlier checkpoints:** `notes/handoff-history/2026-11.md`, `notes/handoff-history/2026-12.md` (last archived 2026-12-05 ~18:30Z).
> - **NOTE:** master is ahead of this work branch on project files. Read master's TASK-INDEX and README for task status.

> **Last Updated**: 2026-12-06 ~00:05Z (desktop session `uac-r2`). Private: `~/.claude/projects/c--code-files-spaarke-wt-unified-access-control-r2/private-*.md` (never copy into repo text).

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|---|---|
| **Mode** | Wrap-up, extended. `uac-r2` is authoritative: access gate for peers + runs EVERY dev deploy. Live actions need the owner's go IN THIS SESSION for an exact SHA (a relayed go is not a go). ≤ 2 agents at once. |
| **Live** | Dev BFF `4890f7f3fb` (C:/wtdep63), deployed 22:01:39Z on owner "Go 4890f7f3fb", GATE PASS 22:45Z. Rollback 82100e5dfb (C:/wtdep62). |
| **#3730 (owner "Yes, fix #3730")** | C:/wt3730 branch fix/uac-access-batch-3730 (from 869a170ab1), 4 commits up to 3ac229e93e, NOT pushed. Two Opus adversarial passes: no F. Pass-1 K fixed (9730bcf484: slot naming another doc = fault; test gap). Pass-2 K fixed (ee93ca4c3e: stale batch miss not cached (MaxBatchMissAgeToCache 1 s); non-GUID slot for GUID ask = fault; remarks; auth-azure-resources.md troubleshooting; search documentIds pre-check test through the real batch). 3ac229e93e: the stale-miss test's positive half is conditional on measured timing. Suites: BFF integration 337 pass, SPE integration 431 pass, ArchTests 3011 pass; full unit RUNNING (bg) → scratchpad `suites3730.log`. NEXT: size delta vs fresh master build, CVE check, /conflict-check, PR (body: out-of-scope notes: OBO success log at Information ~:259, AiAuthorizationFilter record path unbatched, AiAuthorizationService swallows cancellation; K2 "every id decided+logged" is documented), merge on green. |
| **#3731 (owner "Yes take #3731")** | C:/wt3731 branch fix/uac-playbook-start-3731 (from 325c8c8908), 5 commits up to 0dce9ff765, NOT pushed. O4 done (per-request playbook memo + concurrent N:N; diagnostics to Debug). O5 not done (premise wrong). O6 left (different questions/clients). 2 Opus passes: no F; K fixes committed. Filed #3742. NEXT: full 4 suites AFTER #3730's run ends (machine starves), size delta, PR (body: O5/O6 outcomes), merge on green. |
| **191i (owner "Yes, start 191i")** | Step 1 DONE (C:/wt3721 branch docs/uac-191i-dev-migration, 38d9cfd9ac, not pushed; private-191i-inventory.md). NEXT: step 2 needs owner go. Each later live step its own go. |
| **#3732 (owner chose (a), ~23:10Z)** | C:/wt3732 branch fix/uac-external-flag-cache-3732 (from master 4a4da843f9), commits 5a8f27e4f2 (cache only true, ITenantCache tenant key) + 4b20846119 (review pass 1 K: per-request memo, required deps, tests), NOT pushed. Pass 1: no F. Pass 2 RUNNING (Opus). Filed #3760 (other two resolver caches, ADR-009). NEXT: pass-2 fixes, full suites, size delta, PR. |
| **Access ribbon icons (owner "Go 389364da16", 2026-12-06 ~00:00Z)** | Master checkout C:/wtrib (detached 389364da16; #3749 merged). DONE: sprk_AccessLock.svg created (134a0301-08f1-f111-a5ed-00224829aef9, type 11) + published + added to SpaarkeMaster (read-back: in solution, content match). First -Apply refused at param check (no write): needs `-SolutionName SpaarkeAccessRibbons -BffBaseUrl https://spaarke-bff-dev.azurewebsites.net -ApiScope api://<BFF app id>/.default` (id: docs/architecture/auth-azure-resources.md). NEXT: re-run -Apply from C:/wtrib with those, then -Verify, then message theme-r3 (local_26cca126) "-Verify done" → owner Regenerate in theme-r3's session. |
| **Owner decisions pending** | 191i step 2 go. |

## Gates in flight (peers)
- **Candidate 63 gate (22:45Z) PASS**: 0 5xx, 0 exceptions, 0 new failure codes, external 19/19 OK, intake door off, jobs as before (#3391 assigned-access and the census fail every run since before the deploy: known). NOT exercised in window: search (#3702), D-57 module requests (SPA went live near the end). Asked doc-twins and spa-r4 to tell me when exercised → query `searchReq`/`moduleReq`/`newCodes` from `q63.ps1` (t0 2026-12-05T22:01:39Z).
- **spa-r4 D-57**: BFF in 63; SPA LIVE at 1d1f0c481e (tag external-spa-dev-1d1f0c481e, run 47574678057); SPA rollback tag external-spa-dev-rollback-f610f1e252.
- **mcp-r2**: #3712 + #3717 in 63; they run their 3 checks (search timing needs the owner signed in to Copilot).
- **word-add-in-r1 task 154**: Option A; exact master parity for the direct column (first DocumentAssociationMap-mapped record, primary first; event/contact primary → nothing direct); K1 uses the same function; tests for event + contact primaries. K3 (refile checks only destinations) = follow-up #3750 (same as DocumentRefileCore). Fix round 2 running in C:\wt154; gate their PR. **Deploy order: `sprk_documentfilingunfinishedon` column must exist on dev BEFORE a BFF with 154** (reminded them to put the schema step in the PR body).
- **intake-pipeline-r1**: door stays off; enabling = owner app-setting change (BEFORE → their write + UTC → my gate).
- **theme-r3 ribbon order**: field-mapping-r1 Add-icon import (#3736 merged) → theme-r3 icon pass (owner go there) → MY steps (owner go HERE, #3749 merged first) → one Regenerate → theme-r3 re-export.
- **provisioning-r1**: sent 63 SHA after GATE PASS; later gate SpaarkeMaster 1.3.6.0 (#3729).

## Dev state
- **BFF live: `4890f7f3fb`** (`C:/wtdep63`) = 82100e5dfb + master 582fa06fa7. Publish 43.81 MB. Dev-only patch-id 28f83e6137. Master after 582fa06fa7 up to 4dd3153167 = ribbon scripts/tests only.
- **Rollback:** `82100e5dfb` (`C:/wtdep62`). Before: `2c7a4879e3` (`C:/wtdep61`), `e0d810b019` (`C:/wtdep53`; the ACME BFF gate reference).
- Lineage: master + specialist spike 999b061224 + mcp-r2 file probe, as local merge commits, never pushed. Keep the spike and probe until the owner says remove.
- `RecordRepair:Pass:GoLive` stays UNSET on dev. `/healthz/catalog` 503 is the long-standing baseline.
- Client: 13 PCFs from 53a2a180ba + 5 Communication PCFs from 3ccfc43ae2; web resources from e767345bdc; UpdateRelatedButton 1.0.2; SemanticSearch PCF 1.1.96 + `sprk_documentuploadwizard`; invoice pages 9689a36915. **SPA: 1d1f0c481e** (spa-r4, 2026-12-05). Do NOT deploy SemanticSearch v1.1.95 (#3482).
- **ACME:** production slot runs gated 3e619c5ed0. provisioning-r1 owns the next ACME step.
- **Deploy notice list (BEFORE / LIVE / GATE)** (session ids): code-reuse-r1 local_5b209673, doc-twins "Shared document UI…(#3093)" local_31d5d378, specialist-legal-agents-r1 local_a9bd8869, mcp-r2 local_d05d2f6b, mcp-r1 local_1bb4529b, ontology-r1 local_72ca5a70, field-mapping-r1 local_b58f031d, word-add-in-r1 local_62e28201, spa-r4 local_32df59f7, intake-pipeline-r1 local_9e0e5cb3, ebilling-r1 local_04b9d03a, consolidation-r1 local_eb6b8a72. GATE also to provisioning-r1 local_5ce4ec98.

## Candidate recipe (next BFF)
1. Fresh `C:/wtdepNN` detached at the live build; `git -c core.hooksPath=/dev/null merge --no-ff <master SHA>`. Conflicts with the spike/probe: union (master entries, then spike).
2. Verify: `git diff <live> <cand> -- src/server src/client/widgets | git patch-id --stable` == master range's; `git diff <master> <cand>` patch-id == previous dev-only patch-id.
3. Build: scratchpad `buildNN.sh` (5 widgets incl. email-compose, Release build, unit-test build, MCP-filter tests, external/event tests, ArchTests).
4. Owner exact-SHA go → BEFORE → `pwsh -ExecutionPolicy Bypass -File scripts/Deploy-BffApi.ps1 -Environment dev -AppServiceName spaarke-bff-dev -ResourceGroupName rg-spaarke-dev` (background, from the candidate worktree; t0-NN.txt, deployNN.log) → afterNN.ps1 → LIVE → gateNN.sh → qNN.ps1 (update `$t0`) → GATE → checkpoint. App Insights id: the `$id =` line in q63.ps1.

## My next fix round (wrap-up rule)
- **PR #3749** access ribbon icons (C:/wticon, 3df8a0b152, pushed): merge on green (merge-tree check); live apply in theme-r3's slot on owner go: Deploy-WebResourceInline sprk_AccessLock.svg + AddSolutionComponent(61, SpaarkeMaster) + read back, then Set-AccessRibbon -Apply/-Verify FROM MASTER, one Regenerate.
- **#3747** document primary rank (direct sprk_invoice ranks with related links). Fix = rank 1; count affected dev rows first; re-own pass needs owner go.
- **Run ribbon/secure-child verifiers from a MASTER checkout** (this worktree's copies are stale).
- #3444 part 1; #3264 D-43; #3265 D-44 + #3315 D-47; secure-child `record_owner_parent_unresolved` should not fail the run.

## Waiting on the owner
- Confirm the 16:39Z partner-SPA notification tab is theirs (spa-r4 asked).
- #3323 ruling; #3424 enable (SHA + setting go); standalone invoice wizard browser check; #3423 second-identity check; hand checklists (`notes/owner-test-checklist-2026-11-13.md`, ebilling W/X, word-add-in 136-138). Scrollbar browser check not done.
- Known issues on dev: #3391, #2549, #2142/#2776/#2850. Quality alerts #1821, #1906, #2866: mention only.

## Scratch
- Keep: `C:/wtdep63` (live), `C:/wtdep62` (rollback), `C:/wtdep61`, `C:/wtdep53`, `C:/wt3730`, `C:/wt3731`, `C:/wt3721`, `C:/wticon`, plus the earlier keep list (`C:/wtdep57`, `C:/wtcp57`, `C:/wtcp56b`, `C:/wtf3313`, `C:/wtf3433`, `C:/wtdep50–56`, `C:/wtpg42–54`, and `wtsel.ps1`'s list). Remove worktrees only via `scripts/worktree/Remove-WorktreeSafe.ps1`.
- Leave the untracked 0-byte `tests/integration/data-mutation/ExternalAccess/DirectMessageParticipantSharesTests.cs` alone.
