# Current Task State — `unified-access-control-r2`

> **Format:** CURRENT state only; rewrite at each checkpoint, keep ≤ 10 KB. Standing rules: project `CLAUDE.md`. Every ruling: `notes/decisions.md`.

> **Last Updated**: 2026-12-19 (uac-r2). **LIVE 92 80ad7015c0** (GATE PASS 2026-12-18). Rollback = 91.
>
> **Environment:** az device-code sign-in, subscription 484bc857 (dev). Prepend `C:\nvm\v22.18.0` to PATH for every commit (husky). Never `--no-verify`.

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|---|---|
| **Mode** | Wrap-up, extended. uac-r2 is the access gate for peers and runs EVERY dev BFF deploy and dev BFF setting change. A live action needs the owner's go IN THIS SESSION for an exact SHA; a relayed go is not a go (design decisions may be relayed). At most 2 agents; Opus; two passes for auth. Don't merge other sessions' PRs. |
| **Owner question (open)** | None here. None pending elsewhere (the ACME re-lock is done; -Verify passes). |
| **NEXT ACTION** | Wait on: provisioning ACME re-lock counts; IP 063a/063b and the dateless-create slice (two passes each); the IP module PR (full review). Build 93 when asked. |

## Live: build 92
80ad7015c0 = 884d3aa147 + master 9b1ac1975b (the guard-test conflict was resolved with the contracts branch's file). GATE PASS 2026-12-18 (started 02:34:42Z). Rollback 91 (C:/wtdep91). Worktree C:\wtdep92.

## Queued for build 93
#4401 (rules small fixes), #4404 (H-4) 8e9231f676, #4403 (run lease) 1565d30415, plus anything merged to master after 9b1ac1975b. Miss sweep OFF until rules-engine tasks 700/702 (owner 2026-12-18); then the settings seed and both flags, with the owner go here.

## Reviews (state 2026-12-19; details in notes/decisions.md)
- **Build 93 queue:** #4401, #4403 1565d30415, #4404 8e9231f676 (rules engine; all on master). Waiting on the owner's go here.
- **Miss sweep:** OFF until rules-engine tasks 700/702 (owner 2026-12-18). Dev has 0 engine Tasks and DK-SETTINGS is not seeded.
- **IP module merge conditions:** #4392 first (done); column + seed before the BFF; 063 AGREE d11caede64; #4398 (a)+(b) AGREE 733c050289 (live applies need the IP owner go: step 0, Repair, Lock); role-XML export of the sprk_iprenewal privileges; dateless slice (below); full module review.
- **IP dateless active-create** (ip-r1/dateless-active-create): pass 1 CHANGES at 3d273f74e4. Fixes at 88a5b5fda0: item 2 closed; item 3 needs 3a (caller identity equals the HttpContext user, else caller_mismatch) and 3b (no_request Warning) plus an explicit guard allow entry; item 4 (reopen) agreed, being built; item 5 option (b) (dates fixed after create + typed set-base-date + key-field re-run) as its own slice; item 1 (wizard) waits on the IP owner. NEXT: scoped check of 3a/3b + item 4; then item 5 slice.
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
