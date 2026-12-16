# Current Task State — `unified-access-control-r2`

> **Format:** CURRENT state only; rewrite at each checkpoint, keep ≤ 10 KB. Standing rules: project `CLAUDE.md`. Every ruling: `notes/decisions.md`.

> **Last Updated**: 2026-12-15 late (uac-r2). **LIVE 89 884d3aa147** (GATE PASS). Flag PublicConfig__FeatureFlags__messageAttachments=true set (owner go). Rollback = 88 (C:/wtdep88).
>
> **Environment:** az device-code sign-in, subscription 484bc857 (dev). Prepend `C:\nvm\v22.18.0` to PATH for every commit (husky). Never `--no-verify`.

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|---|---|
| **Mode** | Wrap-up, extended. uac-r2 is the access gate for peers and runs EVERY dev BFF deploy and dev BFF setting change. A live action needs the owner's go IN THIS SESSION for an exact SHA; a relayed go is not a go. At most 2 agents; Opus; two passes for auth. Don't merge other sessions' PRs. |
| **Owner question (open)** | "Deploy build 90 (573d0f6953) and the two ebilling pages to dev?" — buttons "Yes, deploy 90" / "Not yet". |
| **NEXT ACTION** | (1) Send 411c-2 pass-1 findings to rules-engine (pipe uds:\\.\pipe\LOCAL\cc-msg-9d0db3fb2da0841bde650c8f70da7785): F4 runbook/H-1 — add `Rules:MissSweep:RecordTaskMissed` default false (or runbook precondition); E-3 F1 is owner's (backlog one-try; also ReleaseUnavailable on final delivery and create-ok/submit-fail dropped); E-1 K (holder K3-checked; optional suffix-fallback); E-2 → keep W1 filter, record K (proposed fix insufficient; reopens page budget); K-1 residual, pre-S2 Tasks w/o engineright, due-date edit race, MissWorld.AddTask doc nit. Record in decisions.md. (2) On owner "Yes, deploy 90": run the deploy procedure below on C:\wtdep90 at 573d0f6953 + the two web resources. |

## Build 90 (cut, NOT deployed)
- 573d0f6953 = 884d3aa147 (89) + master bbf2671ca0; pushed as `deploy/dev-build-90`. Worktree C:\wtdep90 (built Release, tests done).
- Unit 68,564 passed / 1 failed (#4252 ProvisionProject flake, passes alone). ArchTests 3,619/0.
- Contains: #4311 (#4347) + #4359, #4335, #4349, #4354, #4356, #4357, #4358, 606a/606b, #4345 timeline, #4314, #4341, #4355, #4306/#4336/#4312.
- Web resources built in C:\wtdep90\src\solutions\{ProceduresPage,RuleReview}\dist: sprk_procedurespage.html (1,320,551 B, SHA-256 B54C5C33…), sprk_rulereviewpage.html (1,336,255 B, F794204A…). Deploy each: Deploy-WebResourceInline → read back hash → AddSolutionComponent SpaarkeMaster type 61 + read membership → publish. Then tell ebilling.
- After LIVE: tell intake (re-check chat context as Test User 1), mcp-r2 (search, build no + SHA), ai-consolidation (chat turn: no FR-10 InvalidOperationException, no GetDocumentAsync FormatException), ebilling (pages), word-add-in. After the reconcile job runs: `Set-AccessInheritanceSchema.ps1 -Verify` (read). Each non-DEV env needs `-Apply` before this BFF.

## Build 91 queue
R3 S3+S4 (411c-1, AGREE at c8d1e3834d; merge on owner go in rules-engine's session), #4366 (201b, AGREE at 2f311c0d57), 411c-2 when agreed.

## In flight (reviews)
- 411c-2 (work/spaarke-rules-engine-r1-t411c2, 24b1465dfe): pass 1 DONE → CHANGES (send, see NEXT ACTION). Then pass 2. Sweep stays OFF on DEV (enabling = setting change on owner go here).
- IP 062 (future): use rules-engine's engine-owned entry point; ruling A as acting user; b4 rulings carry over; two passes.
- #4343 (DI-068) design with field-mapping: ping them when reviews settle.
- ContractAgents__EngineOperations__Enabled=true (contracts-r2): only on owner go here, once intake says the engine is ready.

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
