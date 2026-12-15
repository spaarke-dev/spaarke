# Current Task State — `unified-access-control-r2`

> **Format:** CURRENT state only; rewrite at each checkpoint, keep ≤ 10 KB. Standing rules: project `CLAUDE.md`. Every ruling: `notes/decisions.md`.

> **Last Updated**: 2026-12-14 (uac-r2). **LIVE 88 7ec14b022b, GATE PASS** (started 2026-12-15 02:43:44Z; 87 + master 61575f2b77: #4304 411 follow-up with the sweep OFF, #4303; rollback 87 394e825df6 in C:/wtdep87). Accepted and waiting for owner merges: #4306 (ebilling 196), #4307 (intake analysis SR anchor). Open: #4309 F1 context-mappings route (its own PR, two passes) (contracts-r2 + master b6bd13d110: #4277, #4282 407b, #4283 407c, #4286, #4288 604), owner go "Yes, deploy 85" for that exact SHA in this session. t0 in scratchpad t85.txt; deploy log scratchpad deploy85.log (background job). Live before: **84 d9ca29afae, GATE PASS** (started 2026-12-14 04:13:16Z). Rollback for 85 = 84 (C:/wtdep84). Gate query: `notes/gate-bff-dev.ps1 -Start <ISO>`.
>
> **Environment:** az device-code sign-in `--tenant a221a95e-…`, subscription 484bc857 (dev). Prepend `C:\nvm\v22.18.0` to PATH for every commit (husky). Never `--no-verify`. pac signed in. Never change Entra consent.

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|---|---|
| **Mode** | Wrap-up, extended. uac-r2 is the access gate for peers and runs EVERY dev BFF deploy. A live action needs the owner's go IN THIS SESSION for an exact SHA; a relayed go is not a go. Agents never change app settings or Key Vault. At most 2 agents; Opus; two passes for auth. Don't merge other sessions' PRs. |
| **NEXT ACTION** | Candidate 86 when contracts-r2 merges master (#4293 537e6849ae, #4295 84cef7bb92): build, test, ask the owner. Pending reviews: 411a/b/d (one pass), 156 code, 196 B1+ISS-074, #3880 code, IP b3a/b3b. Also: after the first real 407b engine draft, check createdby = BFF SDK WhoAmI (K3). |
| **Candidate 86 queue** | #4293 (test-only #4294 fix, accepted 90b0cbb59f, merge on owner go in rules-engine); 411-pre (accepted 5bff4c24c3; merge + DEV schema apply on owner go in rules-engine). |

## Build 85 test results
Release build 0 errors; ArchTests 3563/3563; unit 67,385 passed, 7 failed = ProvisionProject flake + 6 NoticeGroupSeamTests (#4294: test DI misses RecordCreationService; production registers it at OfficeModule.cs:76). Owner chose to deploy anyway.

## Reviews in flight / waiting
- word-add-in 156: plan ruled (D2/D5/D6 + 4 gate requirements; owner D1 confirm OK if same Write-on-C check); code → two passes.
- ebilling 196: design OK with conditions; B1 BFF diff → scoped check.
- rules-engine: proposing to owner that the api-seam CI shard become blocking (#4285 and #4294 slipped through it).
- Accepted today: 407b, 407c (+ owner changes, #4283), #4286, 604 (#4288), 411-pre, IP 037b2c, #4281 K, #4277.

## Open owner questions (older)
ACME B consent; dev pairing column (#4183); delete 5 orphan dev work assignments (#4187); Console deploy for #4271 (consolidation asks the owner).

## Issues this session
#4269, #4276 (dev role depth drift), #4281 (K), #4285 (fixed), #4294 (fix #4293).

## Notice list
- **BEFORE / LIVE / GATE:** ebilling local_30cf05b5-ae55-4588-9fbb-b39b1093d5f6, specialist-legal-agents local_4b9e6f54-af11-4f41-854e-60f66968649b, mcp-r2 local_78d748ef-bf3a-4c12-8666-8435eaf67108, field-mapping local_ea19e2cc-fbe1-4041-ac63-449ed8cccf6b, word-add-in local_d857e298-8a0c-4815-ae17-ca7e087eafa3, intake-pipeline local_2df7a54d-6642-484c-b142-188761c4df4e, ai-consolidation local_f1dc2d00-b5fb-4521-a8b0-dc3eca6ef66f, rules-engine local_4d54f7e0-1205-4439-b10a-98168ef2752f, messaging-r4 local_200a8a1d-f1a7-42d0-8e6b-76cf53c42dca, bff-performance local_64365049-ca0c-41ec-804a-61cfb9d97842, ontology local_b4304758-3423-4111-9df5-9f6286f31743. **GATE only:** provisioning local_c07833dc-a83d-4b31-af51-ec9ad3fd594f.
- **Baseline gate noise (8-day):** SECURE-CENSUS ~2400/day; start-up Redis/Polly timeout; Organization.svc timeout + 500; socket errors 2-19/day; occasional ID-LINK-RECON cancel; externalrecordaccesses 400 (#4183).

## Worktrees
C:/wtdep85 (deploying), C:/wtdep84 (rollback), C:/wtdep83, C:/wtrole84 — older ones can go via Remove-WorktreeSafe.

## Leave alone
untracked 0-byte DirectMessageParticipantSharesTests.cs; stash e7cf90513a; `C:\wtD\scripts\logs\`; C:/wtrib RibbonDiff.xml; `.claude/agent-memory/researcher/*` uncommitted; C:\wt\ip037, C:\wt\ip061, C:\wt156 (peers').
