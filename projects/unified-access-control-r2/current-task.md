# Current Task State — `unified-access-control-r2`

> **Format:** CURRENT state only; rewrite at each checkpoint, keep ≤ 10 KB. Standing rules: project `CLAUDE.md`. Every ruling: `notes/decisions.md`. Private details: `~/.claude/projects/c--code-files-spaarke-wt-unified-access-control-r2/private-*.md`.

> **Last Updated**: 2026-12-11 ~09:30Z (uac-r2; candidate 78 BUILT, unit tests running; owner question open on plain master vs live+master).

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|---|---|
| **Mode** | Wrap-up, extended. uac-r2 is the access gate for peers and runs EVERY dev BFF deploy. A live action needs the owner's go IN THIS SESSION for an exact SHA; a relayed go is not a go. Agents never change app settings or Key Vault (names only). At most 2 agents; Opus for authorization work (two passes for auth). Don't merge other sessions' PRs. |
| **Live** | Dev BFF **a8eaba0ae6 (candidate 78, plain master)**, started 2026-12-11 17:51:15Z, .NET 10.0.16. **Full gate owed at ~18:21Z** (`gate-now.ps1 2026-12-11T17:51:15Z` + `gate74-extra.ps1`), then GATE notices (specialist removes the spike worktree after GATE; messaging-r4 starts 023). Rollback 95f9c76302 (C:/wtdep77). |
| **Candidate 78 (VERIFIED)** | PLAIN MASTER **a8eaba0ae6** in C:/wtdep78p (owner choice; drops the specialist spike tools and the mcp-r2 file probe). Release build 0/0; ArchTests 3409/3409; unit tests clean after a starvation re-run (1363/0). Known limit: the rules held-change K3 (unreachable on DEV; #4137 fixes it in 79). **Awaiting the owner deploy go for a8eaba0ae6.** After LIVE+GATE, tell specialist (they check /mcp/legal-operations has no spike_*), messaging-r4 (023), rules-engine, intake, ebilling, word-add-in. Candidate 79 = 78 + #4124 + #4137 (+ #4112 if merged). |
| **OPEN OWNER QUESTION** | specialist-legal-agents (owner's "finish 031 first" in their session) asks for plain master without the spike. Live-only commits are the 5 specialist spike commits plus mcp-r2 849ad73a4c `spike_return_file` (it serves accelerator-r1's #3257 gap-1 test; no result recorded; mcp-r2 says never cherry-pick it to master; removal is the owner's call). Asked: "Build 78 from plain master a8eaba0ae6 (dropping the spikes and the file probe) or keep live+master?" If plain master: a new worktree at a8eaba0ae6, build plus ArchTests (FR-12 should clear) plus unit tests; then ask the deploy go. After LIVE plus GATE, tell specialist (they check that /mcp/legal-operations has no spike_*, then remove their worktree) and messaging-r4 (task 023 waits for 022 live). |
| **Deploy flow** | BEFORE notices → `rm -rf src/server/api/Sprk.Bff.Api/publish` → t0 → `pwsh -ExecutionPolicy Bypass -File scripts/Deploy-BffApi.ps1 -Environment dev -AppServiceName spaarke-bff-dev -ResourceGroupName rg-spaarke-dev` (background, log to scratchpad deploy78.log) → check "All 4 critical files match" plus health → App Insights "Application started" after t0 → `gate-now.ps1 <start>` plus `gate74-extra.ps1 <start>` → LIVE/GATE notices. |

## What 78 carries beyond 77
#4098 (dead sprk_scope reads), #4096 (consolidation 062), #3987 (WAI-155; EmailDocumentFilingAlignment__WritesEnabled stays OFF), #3971 (rules-engine; post-merge gated 2026-12-11, accepted), #4102 and #4108 (provisioning, L2-side), #4117 (063a/b core, nothing resolves it), #4100 (messaging 022 a8eaba0ae6). NOT yet merged: #4112 (word-add-in 161, accepted) → the next candidate.

## Gates in flight
- **IP 051** (0d8949a4a0..c691c84ae7): access ACCEPTED by the Opus review; fixes owed before merge: F2 (duplicate class or item → 409), K2 (the backfill skips the citation), K4 (designnumbernorm writer-only), K5 (a secure-right test). NEXT: scoped re-check of their fix commit.
- **IP 037:** 037a (Decision Record kind) then 037b (commit plus background job) come to me; conditions in decisions.md (closed write set, including a creating-Action event with no assignee or access columns; #4107 first or a fixed-body writer).
- **Consolidation 063c onward** (after intake's Phase 1): systemuser full-scope check = CallerRecordAccessProbe Read + SecureShareNoAccessGuard + the NotificationRecipientAccess external rule.
- **Rules:** 421 diff; 422 accept endpoint (K1); 405/413 carry K2–K4. **Onboarding:** 015 step 3b RecordColumnSets PR; the Migration producer plus IP registration wiring; D1/D3 staged passes (two passes).
- **Word-add-in 162 (#4105)** after 161; **#4103** DEV count plus repair choice.
- **Provisioning:** zero-write DEV evidence for S31 after an L2 dev deploy.

## Mine, filed
- #4107: system-principal creates skip some caller-path refusals (only EngineEventCreator today); must land before any second ForSystem() caller (IP 037b may need it).
- #4105 (owner chose (a), with (c) as the fallback), #4103, #2652, #4083.

## Notice list
- **BEFORE / LIVE / GATE:** specialist-legal-agents a9bd8869, mcp-r2 d05d2f6b, field-mapping b58f031d, word-add-in 62e28201, intake-r1 9e0e5cb3, ebilling 04b9d03a, consolidation eb6b8a72, bff-performance e7d45967, doc-twins 31d5d378, rules-engine d24ab78c, **messaging-r4 8e5ba0a4 (for 78)**.
- **GATE only:** provisioning-r1 5ce4ec98.
- **Others:** IP module 0fe0494b, data-onboarding 84944a6a, theme-r3 26cca126.
- **Known gate noise:** the SECURE-CENSUS principals b8da… and bc067eb1 (accepted); sprk_externalrecordaccesses 400.

## Leave alone
- the untracked 0-byte DirectMessageParticipantSharesTests.cs;
- stash e7cf90513a;
- `C:\wtD\scripts\logs\`;
- C:/wtrib's RibbonDiff.xml;
- `.claude/agent-memory/researcher/*` uncommitted.
