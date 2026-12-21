# Current Task State — `unified-access-control-r2`

> **Format:** CURRENT state only; rewrite at each checkpoint, keep ≤ 10 KB. Standing rules: project `CLAUDE.md`. Every ruling: `notes/decisions.md`.

> **Last Updated**: 2026-12-19 (uac-r2). **LIVE 93 a985d19539** (GATE PASS 2026-12-19). Rollback = 92 (80ad7015c0).
>
> **Environment:** az device-code sign-in, subscription 484bc857 (dev). Prepend `C:\nvm\v22.18.0` to PATH for every commit (husky). Never `--no-verify`.

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|---|---|
| **Mode** | Wrap-up, extended. uac-r2 is the access gate for peers and runs EVERY dev BFF deploy and dev BFF setting change. A live action needs the owner's go IN THIS SESSION for an exact SHA; a relayed go is not a go (design decisions may be relayed). At most 2 agents; Opus; two passes for auth. Don't merge other sessions' PRs. |
| **Owner question (open)** | None now; build 94 go once #4411 and #4412 have merged. |
| **NEXT ACTION** | Verify the #4411 and #4412 merges when reported (files equal 4f135a7fc3 / 5af96730dc). Then offer build 94 (#4407, #4411, #4412). Review IP DEF-40 and 064a when sent. |

## Live: build 93
a985d19539 = build 92 (80ad7015c0) + master 5dd58d40bc (rules #4401, #4403, #4404; clean merge). Release build 0/0; ArchTests 3,642/3,642; unit tests 69,190/0. Deploy t0 14:49:43Z; "Application started" 2026-12-19T15:01:13Z. GATE PASS (no 5xx, no exceptions; baseline census 48, anonymous 401s, 2 x 400 on externalrecordaccesses, 2 x 404 RetrievePrincipalAccess on an unknown id). Worktree C:\wtdep93. Rollback 92 (C:\wtdep92).

## Queued for build 94
- #4407 (rules reserved pass key) f40b78a1f6, merged and verified.
- #4411 (onboarding 4b protected-field shared rule) AGREE, final head 4f135a7fc3; awaiting their owner's merge. Verify the merged files after.
- #4412 (field-mapping #4409, access-model sources incl. systemuser; Repair) AGREE, final head 5af96730dc; awaiting their owner's merge. Verify after. The second of #4411/#4412 to merge updates SharedSetCopyPinTests (externalobjectidkey).
Miss sweep OFF until rules-engine 700/702 (owner 2026-12-18). Build 94 only on the owner's go here, for an exact SHA.

## Reviews (state 2026-12-20; details in notes/decisions.md)
- **IP module merge conditions (open):** DEF-40 (native-write lockdown: (c) stage/key-field write-as-app first, then field security, then Create removal; two passes); 064 slices (064a standing path ruled option (b), two passes when sent; 064d two passes; 064f lapse sweep design AGREE, two passes when built); live applies with the IP owner's go; role-XML export of sprk_iprenewal privileges; column + seed before the BFF; full module review. CLOSED: dateless slice (merged into the module branch df1195de29), Right actions (d7d54937cb) and the wizard date field (27efba41d5).
- **Rules:** BaseDateChanged signal and lapse-related engine work come as designs first. Miss sweep waits 700/702.
- **Onboarding:** 4e must route derived keys through row 2 (K1) before any derivation is registered; the BulkRecordWriter PR must add the bulk-writer census ArchTest and escape Column in logs (K3).
- **contracts-r2 030/011:** AGREE 7b8aa47543. **ACME:** closed.
- **Worktrees removable** via Remove-WorktreeSafe: C:/wtam, C:/wtdep90, C:/wtdep91 (rollback is now 92).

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
