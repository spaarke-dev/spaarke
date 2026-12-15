# Current Task State — `unified-access-control-r2`

> **Format:** CURRENT state only; rewrite at each checkpoint, keep ≤ 10 KB. Standing rules: project `CLAUDE.md`. Every ruling: `notes/decisions.md`.

> **Last Updated**: 2026-12-15 (uac-r2). **LIVE 88 7ec14b022b, GATE PASS** (started 2026-12-15 02:43:44Z; 87 + master 61575f2b77: #4304 411 follow-up, sweep OFF; #4303). Rollback = 87 394e825df6 (C:/wtdep87). Gate query: `notes/gate-bff-dev.ps1 -Start <ISO>`. Rules release 2027.Q1-full-draft2 applied on DEV 03:14:28Z (owner go, rules-engine).
>
> **Environment:** az device-code sign-in, subscription 484bc857 (dev). Prepend `C:\nvm\v22.18.0` to PATH for every commit (husky). Never `--no-verify`.

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|---|---|
| **Mode** | Wrap-up, extended. uac-r2 is the access gate for peers and runs EVERY dev BFF deploy. A live action needs the owner's go IN THIS SESSION for an exact SHA; a relayed go is not a go. Agents never change app settings or Key Vault. At most 2 agents; Opus; two passes for auth. Don't merge other sessions' PRs. |
| **NEXT ACTION** | Wait for contracts-r2's candidate 89 head (88 + master with #4307 7eeccfa541, maybe #4306). Then: ancestry check, fresh worktree C:\wtdep89, Release build, unit (trx) + ArchTests separately, re-run the ProvisionProject flake alone (#4252), ask the owner "Deploy build 89 (<sha>) to dev?". After 89 LIVE, intake re-checks RQST-0026 as Test User 1. |
| **Owner question (open)** | Communications set stricter by hand (round 87) lose it on a re-file to a looser parent: only sprk_document records its own narrowing (D7). Fix = add sprk_communication to InheritedAccessPermission.RecordTables plus writers and a backfill (core/schema). Word-add-in is filing the issue; ask the owner whether to build it. |

## Deploy procedure
worktree add --detach → Release build API + unit tests → `dotnet test --no-build` trx → ArchTests built and run separately → BEFORE notices (11) → remove publish, t0 to scratchpad tNN.txt → background `pwsh -NoProfile -ExecutionPolicy Bypass -File scripts/Deploy-BffApi.ps1 -Environment dev -AppServiceName spaarke-bff-dev -ResourceGroupName rg-spaarke-dev` → "Application started" after t0 in App Insights (appId 6a76b012-…) → LIVE notices → background `Start-Sleep 1700` + gate → compare with the 8-day baseline → GATE notices (12) → record.

## Accepted, waiting for owner merges / next steps
- ebilling #4306 (196 Procedures page, B1, ISS-074, flags) ACCEPTED at d20d20ba3b; merge on the owner's go with CI green incl. full ArchTests. K1 tracked in #4300.
- rules 411c (watch emit) to come as c-1/c-2; condition: K3-trusted row, ActionRegarding from the run, no notice.
- intake #4309 (F1: chat context-mappings route has no effective read rule): its own PR, two Opus passes, the owner decides when. #4308 (dataverse.* tools skip SR-internal), #4310 (send-time mapping, K).
- word-add-in 156: G2 restated to option (a) (D7); code → two Opus passes. #3880: condition 2 settled by the owner (Direct not filed); 1/3/4/5 resent; code → two passes; schema add 659490007 approved by the owner.
- IP 037b3a: link stamps the run's requester; column add on the owner's go there; head → two passes. IP b3b → two passes.
- ebilling 196 design rulings, 407b K3 (first real engine draft: createdby = BFF WhoAmI), 407c pre-configuration runbook before any notice group.

## Older owner questions
ACME B consent; dev pairing column (#4183); delete 5 orphan dev work assignments (#4187); Console deploy for #4271.

## Notice list
- **BEFORE / LIVE / GATE:** ebilling local_30cf05b5-ae55-4588-9fbb-b39b1093d5f6, specialist-legal-agents (contracts-r2) local_4b9e6f54-af11-4f41-854e-60f66968649b, mcp-r2 local_78d748ef-bf3a-4c12-8666-8435eaf67108, field-mapping local_ea19e2cc-fbe1-4041-ac63-449ed8cccf6b, word-add-in local_d857e298-8a0c-4815-ae17-ca7e087eafa3, intake-pipeline local_2df7a54d-6642-484c-b142-188761c4df4e, ai-consolidation local_f1dc2d00-b5fb-4521-a8b0-dc3eca6ef66f, rules-engine local_4d54f7e0-1205-4439-b10a-98168ef2752f, messaging-r4 local_200a8a1d-f1a7-42d0-8e6b-76cf53c42dca, bff-performance local_64365049-ca0c-41ec-804a-61cfb9d97842, ontology local_b4304758-3423-4111-9df5-9f6286f31743. **GATE only:** provisioning local_c07833dc-a83d-4b31-af51-ec9ad3fd594f. Others: ip-module local_81160a7a-39e8-4363-82bb-3c1491cfb17d.
- **Baseline gate noise:** SECURE-CENSUS warnings 24–48 per 30 min; start-up Redis timeout; Organization.svc 500 (~1); incoming-webhook 401 ~2/day; anonymous GET / and robots 401.

## Worktrees
C:/wtdep88 (live), C:/wtdep87 (rollback); C:/wtdep83–86 and older, C:/wtrole84 can go via Remove-WorktreeSafe.

## Leave alone
untracked 0-byte DirectMessageParticipantSharesTests.cs; stash e7cf90513a; `C:\wtD\scripts\logs\`; C:/wtrib RibbonDiff.xml; `.claude/agent-memory/researcher/*` uncommitted; C:\wt\ip037, C:\wt\ip061, C:\wt156, C:\wt3880 (peers').
