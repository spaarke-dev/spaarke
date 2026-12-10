# Current Task State — `unified-access-control-r2`

> **Format:** CURRENT state only; rewrite at each checkpoint, keep ≤ 10 KB. Standing rules: project `CLAUDE.md`. Every ruling: `notes/decisions.md`. Private details: `~/.claude/projects/c--code-files-spaarke-wt-unified-access-control-r2/private-*.md`.

> **Last Updated**: 2026-12-10 ~05:40Z (uac-r2; candidate 74 LIVE; #4025 done on dev and ACME; #4037 open).

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|---|---|
| **Mode** | Wrap-up, extended. uac-r2 is the access gate for peers and runs EVERY dev BFF deploy. A live action needs the owner's go IN THIS SESSION for an exact SHA; a relayed go is not a go. Agents never change app settings or Key Vault (names only). At most 2 agents; Opus for authorization work. |
| **Live** | Dev BFF **7fc6201c40 (candidate 74 = 73 + master a575733be4)**, started 2026-12-10 04:27:03Z, GATE PASS. Rollback 98b63bd83c (C:/wtdep73). Live carries the specialist spike and rules-engine 1cf9e2560e (not on master): every candidate = live + master. |
| **#4025** | DONE: merged 18cfb1ac3c; applied on ACME 03:28Z and dev 04:40Z (verify PASS on both). |
| **#4037** | OPEN (C:/wtmsync, fix/membership-sync-ip-tables): the membership sync JIT pass lists only container-owning securable tables (fixes the failed=2 heartbeat since 12-08). Two Opus passes clean. #3979 CLOSED as superseded (owner). NEXT: CI green (check the Tier 2 annotations), then ask the owner for the merge go. |
| **Candidate 75 (next)** | live 7fc6201c40 + master (incl. #4037 if merged, intake #4038 accepted, #4028 already in) + rules ad658bb682 (only after both passes and the fixes). Needs the owner's build go, then the deploy go. |

## Gates in flight
- **Rules ad658bb682 (Official release root owner):** pass 1 (BFF resolver) running; pass 2 (script, role, guards, live DEV state, H7b checklist) running. The DEV team and role already exist (owner go in their session; verified inert and correct). Import held until passes + candidate.
- **IP 023 slices A+B** (C:/wt/ip023b, ip-r1/task-023b): both passes done. One combined fix round after slice C commits. Pass 2: F4 create site, F3 IL call-site scan, K1 Commit column check, K2 -Rollback. Pass 1: F3 writer-internal update and method groups, F3 vacuous createdbyperson, K1 own 500 code. Then re-check the fix diff. The writer grant is APPLIED on DEV (6 privileges, verify PASS). K4 proof = one real close after deploy.
- **IP 032:** F1 fix accepted; gate-reach fix (TryResolve before every create) pending from their builder; F3 fixed 4fb6ef9071; #4039 filed. 032c accepted; owner ruled email = same as matters.
- **Provisioning H7b:** a product content team step comes for review after #3973 and the rules passes.
- **Filed today:** #4036 (secure-matter project create leaves a stray secure project).
- **Consolidation:** owns the RoutingConsumerTypeHealthCheck boot error.
- **Untriaged:** TodoGenerationService missing-attribute exception daily at 02:00.

## Owner questions open
- #4037 merge (after CI). #3973 merge. Deleting the empty folders C:/wtrv036, C:/wtrv036c, C:/wtrv030b, C:/wtrv3980b, C:/wtrv402 and C:/wtrev-ip32c (locked by a build server); C:/wtdep70-72 can go.

## Notice list
- **BEFORE / LIVE / GATE:** specialist-legal-agents a9bd8869, mcp-r2 d05d2f6b, field-mapping b58f031d, word-add-in 62e28201, intake-r1 9e0e5cb3, ebilling 04b9d03a, consolidation eb6b8a72, bff-performance e7d45967, doc-twins 31d5d378, #3933 316c4206, rules-engine d24ab78c.
- **GATE only:** provisioning-r1 5ce4ec98.
- **Others:** IP module 0fe0494b, data-onboarding 84944a6a, theme-r3 26cca126.
- **Gate:** scratchpad `gate-now.ps1 <start>` + `gate74-extra.ps1 <start>` (sev3, 401, dependency failures, AAD, post-send/RAG). Find the start first ("Application started").

## Leave alone
- the untracked 0-byte DirectMessageParticipantSharesTests.cs;
- stash e7cf90513a;
- `C:\wtD\scripts\logs\`;
- C:/wtrib's RibbonDiff.xml.
