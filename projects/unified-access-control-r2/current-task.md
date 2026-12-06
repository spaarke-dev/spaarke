# Current Task State — `unified-access-control-r2`

> **Format:** CURRENT state only. Rewrite at each checkpoint (never prepend); keep ≤ 10 KB.
> - **Standing rules:** project `CLAUDE.md`. **Decisions:** `notes/decisions.md`. **Defer list:** `notes/defer-issues.md`.
> - **History:** git log of this file. **Earlier checkpoints:** `notes/handoff-history/2026-11.md`, `notes/handoff-history/2026-12.md` (last archived 2026-12-05 ~18:30Z).
> - **NOTE:** master is ahead of this work branch on project files. Read master's TASK-INDEX and README for task status.

> **Last Updated**: 2026-12-06 ~01:05Z (desktop session `uac-r2`). Private: `~/.claude/projects/c--code-files-spaarke-wt-unified-access-control-r2/private-*.md` (never copy into repo text).

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|---|---|
| **Mode** | Wrap-up, extended. `uac-r2` is authoritative: access gate for peers + runs EVERY dev deploy. Live actions need the owner's go IN THIS SESSION for an exact SHA (a relayed go is not a go). ≤ 2 agents at once. |
| **Live** | Dev BFF `4890f7f3fb` (C:/wtdep63), deployed 22:01:39Z on owner "Go 4890f7f3fb", GATE PASS 22:45Z. Rollback 82100e5dfb (C:/wtdep62). |
| **#3730** | **PR #3771 open** (branch fix/uac-access-batch-3730, head 3ac229e93e), CI running. Suites: BFF integration 337, SPE integration 431, ArchTests 3011 pass; full unit had 30 host-based failures under load (50 min run), all 30 (96 cases) pass in isolation (scratchpad `rerun3730.log`). CVE none. Size vs master f816144132: 139.23 → 139.15 MB (publish folder). merge-tree clean. NEXT: on green (Router AND Client lint) re-run `git merge-tree`, confirm MERGE-CLEAN printed, squash-merge. |
| **#3731** | C:/wt3731 branch fix/uac-playbook-start-3731, 5 commits up to 0dce9ff765, NOT pushed. Full 4 suites RUNNING (bg) → scratchpad `suites3731.log`. NEXT: size delta (reuse C:/wtsz master f816144132 baseline 139.23 MB), CVE, merge-tree, PR (body: O4 done, O5 premise wrong, O6 left; filed #3742), merge on green. |
| **#3732 (owner chose (a))** | C:/wt3732 branch fix/uac-external-flag-cache-3732 (from master 4a4da843f9): 5a8f27e4f2 + 4b20846119 + **b94457c4fd** (review pass 2 F1: per-request memo REMOVED; only `true` cached in ITenantCache; new same-context flag-flip regression test fails-before/passes-after). NOT pushed. Two Opus passes done; F1 fixed; no third pass (fix is a pure removal back to the pass-1 shape). Filed #3760. NEXT (after #3731 suites): full 4 suites, size delta, CVE, PR, merge on green; then tell mcp-r2 (local_d05d2f6b). |
| **191i** | Step 1 + **step 2 DONE** (owner "yes proceed", 2026-12-06): unit External Collaborators `cc8d322f-0bf1-f111-a5ed-002248359bb2` + role `c40baa44-0bf1-f111-a5ed-3833c5eb8024` created on dev; -Verify PASS ×2; no user/team/share/profile touched. Evidence: C:/wt3721 (docs/uac-191i-dev-migration) 38d9cfd9ac + a228ee9f7c, NOT pushed. NEXT: **step 3 needs owner go** (reader column profiles for the new unit's default team; never Stored File; -Verify). Each later write step its own go. Step order in tasks/*191i* POML (prescriptive). |
| **Access ribbon icons** | DONE (owner "Go 389364da16"). Icon web resource live + in SpaarkeMaster; Set-AccessRibbon -Apply via SpaarkeAccessRibbons; -Verify PASS at 00:11:51Z after cache flaps. Told theme-r3 (local_26cca126) → owner Regenerate in theme-r3's session. NEXT: when theme-r3 says Regenerate done, re-run -Verify ×3 from C:/wtrib (master 389364da16): `pwsh -File infrastructure/dataverse/ribbon/AccessRibbons/Set-AccessRibbon.ps1 -EnvironmentUrl https://spaarkedev1.crm.dynamics.com -SecureTransitionDeployed -Verify -BeforeList C:\Users\RalphSchroeder\AppData\Local\Temp\access-ribbon-20261205-190249\before.json` |
| **Owner decisions pending** | 191i step 3 go. |

## Gates in flight (peers)
- **Candidate 63**: GATE PASS 22:45Z. #3702 search now exercised (owner, 00:24Z): 4 × 200, each "4/4 results", 0 ACCESS_CHECK_UNAVAILABLE/PARTIAL_RESULTS, 0 exceptions → told doc-twins. D-57 module requests still not exercised (spa-r4 to tell me → `moduleReq` in `q63.ps1`).
- **Intake Console door**: GATE PASS (00:03:15–00:33:33Z; the 00:03:39Z 401 was intake-pipeline-r1's own anonymous probe). NEXT: intake-pipeline-r1 (local_9e0e5cb3-a0cf-483b-a2be-4dc192253bb1) sends the owner's E2E-6 submit UTC (+ row id) → check its requests and the owner/access results on the created row.
- **Secure census** fails every run on the same two users since candidate 58 (scratchpad `q58.log`): known, not new.
- **mcp-r2**: #3712 + #3717 in 63; re-time #3716/#3714 after the next candidate (64) is LIVE.
- **word-add-in-r1 task 154**: gate their PR. **`sprk_documentfilingunfinishedon` column must exist on dev BEFORE a BFF with 154.** K3 = #3750.
- **theme-r3 ribbon order**: my steps done → one Regenerate (owner, theme-r3 session) → my -Verify ×3 → theme-r3 re-export.
- **provisioning-r1**: SpaarkeMaster 1.3.6.0 access PASS given.

## Dev state
- **BFF live: `4890f7f3fb`** (`C:/wtdep63`) = 82100e5dfb + master 582fa06fa7. Publish 43.81 MB (deploy zip). Dev-only patch-id 28f83e6137.
- **Rollback:** `82100e5dfb` (`C:/wtdep62`). Before: `2c7a4879e3` (`C:/wtdep61`), `e0d810b019` (`C:/wtdep53`; the ACME BFF gate reference).
- Lineage: master + specialist spike 999b061224 + mcp-r2 file probe, as local merge commits, never pushed. Keep the spike and probe until the owner says remove.
- `RecordRepair:Pass:GoLive` stays UNSET on dev. `/healthz/catalog` 503 is the long-standing baseline.
- Client: 13 PCFs from 53a2a180ba + 5 Communication PCFs from 3ccfc43ae2; web resources from e767345bdc + `sprk_AccessLock.svg` (389364da16); UpdateRelatedButton 1.0.2; SemanticSearch PCF 1.1.96 + `sprk_documentuploadwizard`; invoice pages 9689a36915. **SPA: 1d1f0c481e**. Do NOT deploy SemanticSearch v1.1.95 (#3482).
- **ACME:** production slot runs gated 3e619c5ed0. provisioning-r1 owns the next ACME step.
- **Deploy notice list (BEFORE / LIVE / GATE)** (session ids): code-reuse-r1 local_5b209673, doc-twins local_31d5d378, specialist-legal-agents-r1 local_a9bd8869, mcp-r2 local_d05d2f6b, mcp-r1 local_1bb4529b, ontology-r1 local_72ca5a70, field-mapping-r1 local_b58f031d, word-add-in-r1 local_62e28201, spa-r4 local_32df59f7, intake-pipeline-r1 local_9e0e5cb3, ebilling-r1 local_04b9d03a, consolidation-r1 local_eb6b8a72. GATE also to provisioning-r1 local_5ce4ec98.

## Candidate recipe (next BFF = 64: #3730 + #3731 + #3732 after they merge)
1. Fresh `C:/wtdepNN` detached at the live build; `git -c core.hooksPath=/dev/null merge --no-ff <master SHA>`. Conflicts with the spike/probe: union (master entries, then spike).
2. Verify: `git diff <live> <cand> -- src/server src/client/widgets | git patch-id --stable` == master range's; `git diff <master> <cand>` patch-id == previous dev-only patch-id.
3. Build: scratchpad `buildNN.sh` (5 widgets incl. email-compose, Release build, unit-test build, MCP-filter tests, external/event tests, ArchTests).
4. Owner exact-SHA go → BEFORE → `pwsh -ExecutionPolicy Bypass -File scripts/Deploy-BffApi.ps1 -Environment dev -AppServiceName spaarke-bff-dev -ResourceGroupName rg-spaarke-dev` (background, from the candidate worktree; t0-NN.txt, deployNN.log) → afterNN.ps1 → LIVE → gateNN.sh → qNN.ps1 (update `$t0`) → GATE → checkpoint. App Insights id: the `$id =` line in q63.ps1.

## My next fix round (wrap-up rule)
- **#3747** document primary rank (direct sprk_invoice ranks with related links). Fix = rank 1; count affected dev rows first; re-own pass needs owner go.
- **Run ribbon/secure-child verifiers from a MASTER checkout** (this worktree's copies are stale).
- #3444 part 1; #3264 D-43; #3265 D-44 + #3315 D-47; secure-child `record_owner_parent_unresolved` should not fail the run.

## Waiting on the owner
- 191i step 3 go. Confirm the 16:39Z partner-SPA notification tab is theirs (spa-r4 asked).
- #3323 ruling; #3424 enable (SHA + setting go); standalone invoice wizard browser check; #3423 second-identity check; hand checklists (`notes/owner-test-checklist-2026-11-13.md`, ebilling W/X, word-add-in 136-138). Scrollbar browser check not done.
- Known issues on dev: #3391, #2549, #2142/#2776/#2850. Quality alerts #1821, #1906, #2866: mention only.

## Scratch
- Keep: `C:/wtdep63` (live), `C:/wtdep62` (rollback), `C:/wtdep61`, `C:/wtdep53`, `C:/wt3730`, `C:/wt3731`, `C:/wt3732`, `C:/wt3721`, `C:/wticon`, `C:/wtrib` (master 389364da16, ribbon + 191i scripts), `C:/wtsz` (master f816144132, size baseline), plus the earlier keep list (`C:/wtdep57`, `C:/wtcp57`, `C:/wtcp56b`, `C:/wtf3313`, `C:/wtf3433`, `C:/wtdep50–56`, `C:/wtpg42–54`, and `wtsel.ps1`'s list). Remove worktrees only via `scripts/worktree/Remove-WorktreeSafe.ps1`.
- Leave the untracked 0-byte `tests/integration/data-mutation/ExternalAccess/DirectMessageParticipantSharesTests.cs` alone.
