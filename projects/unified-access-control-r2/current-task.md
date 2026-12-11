# Current Task State — `unified-access-control-r2`

> **Format:** CURRENT state only; rewrite at each checkpoint, keep ≤ 10 KB. Standing rules: project `CLAUDE.md`. Every ruling: `notes/decisions.md`. Private details: `~/.claude/projects/c--code-files-spaarke-wt-unified-access-control-r2/private-*.md`.

> **Last Updated**: 2026-12-11 ~03:20Z (uac-r2; candidate 77 LIVE + GATE PASS).

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|---|---|
| **Mode** | Wrap-up, extended. uac-r2 is the access gate for peers and runs EVERY dev BFF deploy. A live action needs the owner's go IN THIS SESSION for an exact SHA; a relayed go is not a go. Agents never change app settings or Key Vault (names only). At most 2 agents; Opus for authorization work (two passes for auth). Don't merge other sessions' PRs. |
| **Live** | Dev BFF **95f9c76302 (candidate 77 = e9d1161deb + master baff617c56)**, started 2026-12-10 23:38:37Z, GATE PASS, runtime .NET 10.0.16. Rollback e9d1161deb (C:/wtdep76). Intake set `IntakePipeline__StatusEmails__Enabled=true` (owner go in intake's session) → restart 02:59:48Z, gate clean. |
| **Next candidate (78)** | live 95f9c76302 + master. Accepted and on master: #4098 55069363ab, #4096 d3f395d3cb, #3987 3055440839 (EmailDocumentFilingAlignment__WritesEnabled stays OFF). Review any other BFF PR that lands first (`git log --first-parent baff617c56..origin/master -- src/server`). Ask the owner for the build go. Notify intake, ebilling and word-add-in with the SHA and live time. |

## Gates in flight
- **#4100 (messaging-r4 task 022, native Message sender):** two passes done, no widening. F2: a non-routed unfiled Message plus its new Direct thread are app-owned, so nobody can read them. Messaging asks the owner whether "owner = sender", then (a) the sender owns both or (b) a 409. NEXT: scoped re-check of the fix diff.
- **Word-add-in task 161 (ISS-048), C:\wt161:** P (store securely from C's secure container) accepted. F-A is in. Round 2: (1) the attachments-add branch gets a secure-owner check in 161; (2) the D3 path requires the caller's Read on C. NEXT: scoped re-check of the diff and the review's two test gaps.
- **Rules task 421 (role-based engine Task assignment, external contacts allowed):** conditions set; the implementation diff comes to me. Open: whether the portal event list filters by assignee.
- **IP:** 042 accepted; the 051 assignment probe is owed; 023 K4 proof after it reaches a candidate; #4060 blocks the 031 walls.
- **Intake 042 enqueue diff** and **consolidation 063/064** (on-behalf-of producers; binding conditions in their POMLs) come to me.

## Mine, filed
- #4105: an Office editable copy of a secure document is stored outside its secure container (significant). Owner picks (a) identify the canonical before the upload (recommended, with (c) as fallback), (b) move after the upload, or (c) delete and refuse. Needs a DEV count.
- #4103: Office .eml rows with a secure owner in a non-secure drive (pre-ISS-048). Needs a DEV count and the repair choice; adds to those rows are now refused (161).
- #4107: system-principal creates skip some caller-path column refusals (not on a real path: only EngineEventCreator with an allow-list); needs the refusals plus a ForSystem caller pin before a second caller.
- #2652 (DI-025, deferred hygiene); #4083 (DI-065, pair-only to-do keeps its owner; known limit).

## Owner questions open
- Which fix for #4105 (asked 2026-12-11).
- Deleting the empty folders C:/wtrv036, C:/wtrv036c, C:/wtrv030b, C:/wtrv3980b, C:/wtrv402, C:/wtrev-ip32c, C:/wtrev-4019, C:/wtrev-4100a; C:/wtdep70-75 can go (keep 76 as rollback, 77 live).

## Notice list
- **BEFORE / LIVE / GATE:** specialist-legal-agents a9bd8869, mcp-r2 d05d2f6b, field-mapping b58f031d, word-add-in 62e28201, intake-r1 9e0e5cb3, ebilling 04b9d03a, consolidation eb6b8a72, bff-performance e7d45967, doc-twins 31d5d378, rules-engine d24ab78c.
- **GATE only:** provisioning-r1 5ce4ec98.
- **Others:** IP module 0fe0494b, data-onboarding 84944a6a, theme-r3 26cca126, messaging-r4 8e5ba0a4.
- **Gate:** scratchpad `gate-now.ps1 <start>` + `gate74-extra.ps1 <start>`; attribute restart-window errors by process (CLAUDE.md §6).
- **Known gate noise:** the SECURE-CENSUS principals b8da… (the demo account) and bc067eb1 (accepted dev artifact); sprk_externalrecordaccesses 400. The sprk_scope warnings end with #4098 (78).

## Leave alone
- the untracked 0-byte DirectMessageParticipantSharesTests.cs;
- stash e7cf90513a;
- `C:\wtD\scripts\logs\`;
- C:/wtrib's RibbonDiff.xml;
- `.claude/agent-memory/researcher/*` uncommitted.
