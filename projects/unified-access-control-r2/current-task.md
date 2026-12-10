# Current Task State — `unified-access-control-r2`

> **Format:** CURRENT state only; rewrite at each checkpoint, keep ≤ 10 KB. Standing rules: project `CLAUDE.md`. Every ruling: `notes/decisions.md`. Private details: `~/.claude/projects/c--code-files-spaarke-wt-unified-access-control-r2/private-*.md`.

> **Last Updated**: 2026-12-10 ~17:15Z (uac-r2; candidate 76 LIVE + GATE PASS; candidate 77 content reviewed except #4086).

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|---|---|
| **Mode** | Wrap-up, extended. uac-r2 is the access gate for peers and runs EVERY dev BFF deploy. A live action needs the owner's go IN THIS SESSION for an exact SHA; a relayed go is not a go. Agents never change app settings or Key Vault (names only). At most 2 agents; Opus for authorization work (two passes for auth). Don't merge other sessions' PRs. |
| **Live** | Dev BFF **e9d1161deb (candidate 76 = a1af4ab364 + master b8038a79ca)**, started 2026-12-10 15:23:42Z, GATE PASS. Rollback a1af4ab364 (C:/wtdep75). Live carries the specialist spike and rules-engine commits not on master: every candidate = live + master (+ accepted peer branches). |
| **Next candidate (77)** | live e9d1161deb + master baff617c56 (#4086 merged; all reviewed; asking owner for build go). Reviewed and accepted on master: #4040 (bff-perf), #4069 (runtime log line: quote "Runtime: .NET …" in LIVE, both ≥ 10.0.16), #4010 (messaging), #4054 (ebilling job), #4074 (consolidation 030/061), #4079 (field-mapping DI-017), #4041, #4068. #4086 accepted (dc655f2dbd), rides 77 once merged. Also accepted: intake #4085 7c22e9bd81 + #4087 9239acd431 (notify intake with SHA + live time). #3987 accepted, may merge. Owner: wait for #4086 to merge, then ask for the build go. BEFORE notice: queued post-send attachment jobs get refused once with a bell (task 022). Notify ebilling (LIVE). |

## Gates in flight
- **#4086 (consolidation 031, playbook run reads), head a8dc369:** pass 1 clean (Ks: timing oracle, outer-bound 500, first-document subject, admin not tenant-partitioned). Pass 2: **F4** the ledger basis CallerScopedOnly no longer fits (admin and document readers read by a chosen runId) → my ruling: use a HandlerDecision credit citing DecideReadAsync and update the guard pin (`RouteAuthorizationGuardTests.cs:6960`); MCP ledger text (`Mcp.Playbooks.cs:28`) should name matter, project, assignment and invoice readers. **F1 (existing):** DEV role "Spaarke Internal Contact User (Workforce)" (9deaac9c, Global) still holds Read on sprk_playbookrun, playbooknoderun, AIChatMessage, AIChatSummary; it's not in the solution; no holders. Fix: extend `scripts/Remove-AppOnlyAiTableEndUserPrivileges.ps1` and -Verify to cover it (owner go to apply on DEV). NEXT: send both to consolidation; re-check the fix diff.
- **IP:** 035 accepted (merging after tests), 050 accepted (K3 typo fix), the 051 assignment probe is owed, 023 K4 proof after it reaches a candidate. #4060 blocks 031 walls.
- **#3987 (word-add-in):** 155h + follow-ups accepted; a test-only re-check after the #4041 conversion.
- **Rules:** 45fbd26f28 (engine Task assignee) accepted. Per-customer role-based assignment design comes to me.
- **Intake 042:** the enqueue diff for the invoice job comes to me.
- **Messaging task 022** (native Message sender) comes to me.
- **Mine, filed:** #2652 (DI-025, hygiene, deferred); #4083 (DI-065, pair-only to-do move keeps owner; known limit).

## Owner questions open
- (none for #3973: merged 0d7242556a 2026-12-10, no BFF files)
- Deleting the empty folders C:/wtrv036, C:/wtrv036c, C:/wtrv030b, C:/wtrv3980b, C:/wtrv402, C:/wtrev-ip32c, C:/wtrev-4019; C:/wtdep70-74 can go.

## Notice list
- **BEFORE / LIVE / GATE:** specialist-legal-agents a9bd8869, mcp-r2 d05d2f6b, field-mapping b58f031d, word-add-in 62e28201, intake-r1 9e0e5cb3, ebilling 04b9d03a, consolidation eb6b8a72, bff-performance e7d45967, doc-twins 31d5d378, rules-engine d24ab78c.
- **GATE only:** provisioning-r1 5ce4ec98.
- **Others:** IP module 0fe0494b, data-onboarding 84944a6a, theme-r3 26cca126, messaging-r4 8e5ba0a4.
- **Gate:** scratchpad `gate-now.ps1 <start>` + `gate74-extra.ps1 <start>`; attribute restart-window errors by process (CLAUDE.md §6).
- **Known gate noise:** the SECURE-CENSUS demo-account reach (accepted, every 15 min); sprk_externalrecordaccesses 400 (~15 per 12h); sprk_scope MetadataCache exceptions (dead read, consolidation/owner).

## Leave alone
- the untracked 0-byte DirectMessageParticipantSharesTests.cs;
- stash e7cf90513a;
- `C:\wtD\scripts\logs\`;
- C:/wtrib's RibbonDiff.xml;
- `.claude/agent-memory/researcher/*` uncommitted.
