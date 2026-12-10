# Current Task State — `unified-access-control-r2`

> **Format:** CURRENT state only; rewrite at each checkpoint, keep ≤ 10 KB. Standing rules: project `CLAUDE.md`. Every ruling: `notes/decisions.md`. Private details: `~/.claude/projects/c--code-files-spaarke-wt-unified-access-control-r2/private-*.md`.

> **Last Updated**: 2026-12-10 ~12:30Z (uac-r2; candidate 75 LIVE + GATE PASS; #4052 waiting on CI; IP 035 two passes sent).

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|---|---|
| **Mode** | Wrap-up, extended. uac-r2 is the access gate for peers and runs EVERY dev BFF deploy. A live action needs the owner's go IN THIS SESSION for an exact SHA; a relayed go is not a go. Agents never change app settings or Key Vault (names only). At most 2 agents; Opus for authorization work. Don't merge other sessions' PRs. |
| **Live** | Dev BFF **a1af4ab364 (candidate 75 = 74 + master b1d87f0342 + rules fdb17f31a3)**, started 2026-12-10 11:13:14Z, GATE PASS. Rollback 7fc6201c40 (C:/wtdep74). Live carries the specialist spike and rules-engine commits not on master: every candidate = live + master (+ accepted peer branches). |
| **#4052** (mine, test-only) | `fix/org-membership-test-control-timeout` in worktree C:/wtflk; updated from master (7b6c128a27). The owner said "Yes merge" once master is green and checks pass. Master was fixed by #4050 (2acfb2fa73: guard fix + Bcl.Cryptography pin). A background `gh pr checks --watch` (one wait) is running. NEXT: if green (read the Tier 2 annotations), `gh pr merge 4052 --merge`, then remove C:/wtflk via Remove-WorktreeSafe. |
| **Next candidate (76)** | live a1af4ab364 + master. Master now has #4019 (consolidation, NOT yet access-looked: post-upload index retry and catch-up job, similar documents as caller, party names on the files and records index), #4050, #3665/#3213 docs. Plus #4040 (#4044 fix accepted) if merged. Needs the access look at #4019, then the owner's build and deploy gos. |

## Gates in flight
- **IP 035** (`ip-r1/task-035`, C:/wt/ip035, 49da173069..3dbad3fc57): both passes sent. F1 = the edit-marks-local hook refuses every right and party edit; F3 = tests through the real route; plus small Ks. Await one fix range, then re-check that diff. `sprk_localfields` not on DEV yet (owner go in their session).
- **IP 023b:** ACCEPTED (round 3 df88bba4df); merging into the IP work branch. K4 proof (one real non-routine close on DEV) is owed once it's in a dev candidate.
- **IP #4043 onboarding import:** rulings given (option A; migration identity grant conditions; ownership via onboarding's admin route; second-pass Write narrowed). The extraction PR and role script come to me.
- **Rules:** Official release imported on DEV 11:18Z, ownership verified (product content team, 0 members). The smoke test is a separate owner OK in their session.
- **#3987 (word-add-in):** a scoped re-check is coming for re-save filing fix 479a42fcbd once pushed.
- **#4040 (bff-performance):** the #4044 fix is accepted; goes into a candidate after merge.
- **#4010 (messaging-r4):** merge resolution clean; owner merge go is theirs.
- **ebilling:** dev columns verified; task 205 (#4045) writes the count; the edge check applies at its candidate.
- **Provisioning H7b product content team:** review against my 8-point checklist when the diff comes.
- **Untriaged:** TodoGenerationService missing-attribute exception daily at 02:00.

## Owner questions open
- #3973 merge (provisioning P2).
- Deleting the empty folders C:/wtrv036, C:/wtrv036c, C:/wtrv030b, C:/wtrv3980b, C:/wtrv402 and C:/wtrev-ip32c; C:/wtdep70-73 can go.
- The `Rules__Facts__SyntheticPortfolio__*` app settings (owner sets them).

## Notice list
- **BEFORE / LIVE / GATE:** specialist-legal-agents a9bd8869, mcp-r2 d05d2f6b, field-mapping b58f031d, word-add-in 62e28201, intake-r1 9e0e5cb3, ebilling 04b9d03a, consolidation eb6b8a72, bff-performance e7d45967, doc-twins 31d5d378, #3933 316c4206, rules-engine d24ab78c.
- **GATE only:** provisioning-r1 5ce4ec98.
- **Others:** IP module 0fe0494b, data-onboarding 84944a6a, theme-r3 26cca126, messaging-r4 8e5ba0a4.
- **Gate:** scratchpad `gate-now.ps1 <start>` + `gate74-extra.ps1 <start>`.
- **Known gate noise:** the SECURE-CENSUS demo-account reach (accepted, every 15 min); sprk_externalrecordaccesses 400 (~15 per 12h); the catalog-drift boot error (consolidation #4047 fixes it).

## Leave alone
- the untracked 0-byte DirectMessageParticipantSharesTests.cs;
- stash e7cf90513a;
- `C:\wtD\scripts\logs\`;
- C:/wtrib's RibbonDiff.xml;
- `.claude/agent-memory/researcher/*` uncommitted.
