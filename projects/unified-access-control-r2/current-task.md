# Current Task State — `unified-access-control-r2`

> **Format:** CURRENT state only; rewrite at each checkpoint, keep ≤ 10 KB. Standing rules: project `CLAUDE.md`. Every ruling: `notes/decisions.md`. Private details: `~/.claude/projects/c--code-files-spaarke-wt-unified-access-control-r2/private-*.md`.

> **Last Updated**: 2026-12-11 ~17:58Z (uac-r2; candidate 78 LIVE, full gate pending).

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|---|---|
| **Mode** | Wrap-up, extended. uac-r2 is the access gate for peers and runs EVERY dev BFF deploy. A live action needs the owner's go IN THIS SESSION for an exact SHA; a relayed go is not a go. Agents never change app settings or Key Vault (names only). At most 2 agents; Opus for authorization work (two passes for auth). Don't merge other sessions' PRs. |
| **Live** | Dev BFF **a8eaba0ae6 (candidate 78 = plain master; owner's choice drops the specialist spike tools and mcp-r2's spike_return_file)**, started 2026-12-11 **17:51:15Z**, .NET 10.0.16, 44.7 MB, hashes OK. Early gate clean. Rollback 95f9c76302 (C:/wtdep77). |
| **NEXT ACTION** | Background task **b9rx0o3zd** sleeps ~28 min, then runs `gate-now.ps1 2026-12-11T17:51:15Z` + `gate74-extra.ps1` (scratchpad). Read the result. If clean (no 5xx or exceptions from this build; only the known noise), send **GATE PASS** notices to the list below, record it in decisions.md, and wrap_up. After GATE: specialist removes its spike worktree and checks /mcp/legal-operations; messaging-r4 starts 023. |
| **Candidate 79 (not built)** | = master incl. **#4124 5e3bd8dfea** (consolidation 063f) + **#4137** (rules K3 fix, accepted; awaiting the owner's merge go in rules' session) + #4112 (word-add-in 161, accepted, not merged). Ask the owner for the build go once #4137 merges. |

## Gates in flight (all rulings in decisions.md)
- **Rules:**
  - 422 accept endpoint: pass 1 ACCEPT. Fix owed (an INTACT held-change row; not registered before UpdateFieldHandler; wording), then **pass 2** on the whole change.
  - 408b lock (stored sprk_source 1/5; freeze the regarding and type columns; a census guard): two passes when it arrives.
  - 413a-2 RecordTableRules diff to come.
  - 421.
- **IP:**
  - 051, 060, 060b, 046 accepted.
  - 046 live order (Verify, then ApplyRoles with the owner's go in IP's session, then the census) and its evidence come to me. Open: the subtree-refusal addition.
  - 037a accepted (refused codes must not reveal hidden duplicates).
  - 037b: run-binding plus engine-verify (intentId) rulings; b1/b2 come to me with two passes.
  - #4128 (team BU), #4129 (family Restricted floor, a prerequisite of 031).
- **Consolidation:** 063g (binding (a)–(c) + one subject source) comes to me; #4125 (log label) filed.
- **Onboarding** 015 step 3b and its producer; **intake** 042; **word-add-in** 162 (#4105); **#4103** DEV count.
- **Provisioning:** zero-write evidence for S31 after an L2 deploy.

## Mine, filed
#4107 (ForSystem caller pin before a second caller); #4105; #4103; #2652; #4083.

## Notice list
- **BEFORE / LIVE / GATE:** specialist-legal-agents a9bd8869, mcp-r2 d05d2f6b, field-mapping b58f031d, word-add-in 62e28201, intake-r1 9e0e5cb3, ebilling 04b9d03a, consolidation eb6b8a72, doc-twins 31d5d378, rules-engine d24ab78c, messaging-r4 8e5ba0a4. (bff-performance's session no longer exists; dropped.)
- **GATE only:** provisioning-r1 5ce4ec98.
- **Others:** IP module 0fe0494b, data-onboarding 84944a6a, theme-r3 26cca126.
- **Known gate noise:** the SECURE-CENSUS principals b8da… and bc067eb1; sprk_externalrecordaccesses 400.

## Worktrees
C:/wtdep78p = live (keep); C:/wtdep77 = rollback (keep); C:/wtdep76 can go after 78's gate (owner go to delete).

## Leave alone
- the untracked 0-byte DirectMessageParticipantSharesTests.cs;
- stash e7cf90513a;
- `C:\wtD\scripts\logs\`;
- C:/wtrib's RibbonDiff.xml;
- `.claude/agent-memory/researcher/*` uncommitted.
