# Current Task State — `unified-access-control-r2`

> **Format:** CURRENT state only; rewrite at each checkpoint, keep ≤ 10 KB. Standing rules: project `CLAUDE.md`. Every ruling: `notes/decisions.md`.

> **Last Updated**: 2026-12-19 (uac-r2). **LIVE 93 a985d19539** (GATE PASS 2026-12-19). Rollback = 92 (80ad7015c0).
>
> **Environment:** az device-code sign-in, subscription 484bc857 (dev). Prepend `C:\nvm\v22.18.0` to PATH for every commit (husky). Never `--no-verify`.

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|---|---|
| **Mode** | Wrap-up, extended. uac-r2 is the access gate for peers and runs EVERY dev BFF deploy and dev BFF setting change. A live action needs the owner's go IN THIS SESSION for an exact SHA; a relayed go is not a go (design decisions may be relayed). At most 2 agents; Opus; two passes for auth. Don't merge other sessions' PRs. |
| **Owner question (open)** | None. |
| **NEXT ACTION** | Wait on: IP Right actions slice, DEF-40, IP 064a (two passes), the IP module PR (full review). Build 93 on the owner go. |

## Live: build 93
a985d19539 = build 92 (80ad7015c0) + master 5dd58d40bc (rules #4401, #4403, #4404; clean merge). Release build 0/0; ArchTests 3,642/3,642; unit tests 69,190/0. Deploy t0 14:49:43Z; "Application started" 2026-12-19T15:01:13Z. GATE PASS (no 5xx, no exceptions; baseline census 48, anonymous 401s, 2 x 400 on externalrecordaccesses, 2 x 404 RetrievePrincipalAccess on an unknown id). Worktree C:\wtdep93. Rollback 92 (C:\wtdep92).

## Queued for build 94
#4407 (rules reserved pass key, AGREE 4741b713dc) once merged. Miss sweep OFF until rules-engine tasks 700/702 (owner 2026-12-18).

## Reviews (state 2026-12-19; details in notes/decisions.md)
- **Miss sweep:** OFF until rules-engine tasks 700/702 (owner 2026-12-18). Dev has 0 engine Tasks and DK-SETTINGS is not seeded.
- **IP module merge conditions:** #4392 first (done); column + seed before the BFF; 063 AGREE d11caede64; #4398 (a)+(b) AGREE 733c050289 (live applies need the IP owner go: step 0, Repair, Lock); role-XML export of the sprk_iprenewal privileges; dateless slice (below); full module review.
- **IP dateless active-create:** AGREE through 7410083c2b (incl. the base-date Action sync); merges into the module branch. Item 1 (wizard date) + the Right actions UI slice + DEF-40 (native-write lockdown) are module merge conditions. Explain ArchTest 3,811 vs 3,815 before the module PR.
- **IP 064 shape:** AGREE with rulings U1-U8 (ff51425f42). 064a and 064d get two passes when they come.
- **Rules:** H-4, #4382 run lease and the small fixes are all AGREE and merged. K-26 gates the future CloseTask handler.
- **contracts-r2 030/011:** AGREE 7b8aa47543.
- **ACME:** 1.4.0.1 closed; access-marker re-lock done (-Verify PASS).
- **Worktrees removable** via Remove-WorktreeSafe: C:/wtam, C:/wtdep90.

## Gate baseline noise
SECURE-CENSUS warnings 24–48 per 30 min; start-up Redis timeout; Organization.svc 500 (~1); incoming-webhook 401 ~2/day; anonymous GET / and robots 401; #2197 403 by-analysis; #3005 triggerphrases fault; sprk_externalrecordaccesses 400 (~20/day); RetrievePrincipalAccess 404. A restart overlaps old/new process ~20 s.

## Deploy procedure
BEFORE notices (11) → remove publish, t0 to scratchpad t90.txt → background `pwsh -NoProfile -ExecutionPolicy Bypass -File scripts/Deploy-BffApi.ps1 -Environment dev -AppServiceName spaarke-bff-dev -ResourceGroupName rg-spaarke-dev` (from C:\wtdep90, node on PATH) → "Application started" after t0 in App Insights (appId 6a76b012-46d9-412f-b4ab-4905658a9559) → LIVE (11) → background sleep 1700 + `projects/unified-access-control-r2/notes/gate-bff-dev.ps1 -Start <ISO>` → compare baseline → GATE (12) → record.

## Notice list
- **BEFORE / LIVE / GATE:** ebilling local_30cf05b5-ae55-4588-9fbb-b39b1093d5f6, contracts-r2 local_4b9e6f54-af11-4f41-854e-60f66968649b, mcp-r2 local_78d748ef-bf3a-4c12-8666-8435eaf67108 (pipe uds:\\.\pipe\LOCAL\cc-msg-496538c083b82f3e39377069f267f6db), field-mapping local_ea19e2cc-fbe1-4041-ac63-449ed8cccf6b, word-add-in local_d857e298-8a0c-4815-ae17-ca7e087eafa3 (pipe uds:\\.\pipe\LOCAL\cc-msg-894ae1725b2ea4b24ba2a82eb406db26), intake local_2df7a54d-6642-484c-b142-188761c4df4e, ai-consolidation local_f1dc2d00-b5fb-4521-a8b0-dc3eca6ef66f, rules-engine local_4d54f7e0-1205-4439-b10a-98168ef2752f (pipe uds:\\.\pipe\LOCAL\cc-msg-9d0db3fb2da0841bde650c8f70da7785), messaging-r4 local_200a8a1d-f1a7-42d0-8e6b-76cf53c42dca, bff-performance local_64365049-ca0c-41ec-804a-61cfb9d97842, ontology local_b4304758-3423-4111-9df5-9f6286f31743. **GATE only:** provisioning local_c07833dc-a83d-4b31-af51-ec9ad3fd594f. Others: ip-module local_81160a7a-39e8-4363-82bb-3c1491cfb17d.

## Older owner items (unchanged)
ACME B consent; dev pairing column (#4183); delete 5 orphan dev work assignments (#4187); Console deploy for #4271.

## Worktrees
C:/wtdep90 (candidate), C:/wtdep89 (live), C:/wtdep88 (rollback), C:/wt4311 and C:/wt4311b (both merged; removable via Remove-WorktreeSafe). C:/wtdep83–87, C:/wtrole84 removable.

## Leave alone
untracked 0-byte DirectMessageParticipantSharesTests.cs; stash e7cf90513a; `C:\wtD\scripts\logs\`; C:/wtrib RibbonDiff.xml; `.claude/agent-memory/researcher/*` uncommitted; peers' worktrees C:\wt\ip037, C:\wt\ip061, C:\wt156, C:\wt3880, C:\wt4331.
