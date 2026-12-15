# Current Task State — `unified-access-control-r2`

> **Format:** CURRENT state only; rewrite at each checkpoint, keep ≤ 10 KB. Standing rules: project `CLAUDE.md`. Every ruling: `notes/decisions.md`.

> **Last Updated**: 2026-12-15 evening (uac-r2). **LIVE 89 884d3aa147** (a merge on work/specialist-legal-agents-contracts-r2: 88 + master 098dd79cd6), GATE PASS. Flag PublicConfig__FeatureFlags__messageAttachments=true set 17:48:31Z (owner go), 10-minute check PASS. Rollback = 88 (C:/wtdep88).
>
> **Environment:** az device-code sign-in, subscription 484bc857 (dev). Prepend `C:\nvm\v22.18.0` to PATH for every commit (husky). Never `--no-verify`.

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|---|---|
| **Mode** | Wrap-up, extended. uac-r2 is the access gate for peers and runs EVERY dev BFF deploy and dev BFF setting change. A live action needs the owner's go IN THIS SESSION for an exact SHA; a relayed go is not a go. At most 2 agents; Opus; two passes for auth. Don't merge other sessions' PRs. |
| **NEXT ACTION** | IP b3b 9d166c0f42: scoped check done OK → send AGREE to ip-module (local_81160a7a-39e8-4363-82bb-3c1491cfb17d) and record. Then wait on: #4349 pass 1, R3 S2 fixes, #4347 auto-merge. |
| **Owner questions (open)** | None. |

## In flight
- **PR #4347 (#4311, own)**: auto-merge (squash) enabled on the owner's "Yes, merge when green", pinned to 6b67c65fba. When merged: follow-up PR adding a communication case of the #4315 rule (merged as #4335); then build 90. After 90 is live and the job has run: `Set-AccessInheritanceSchema.ps1 -Verify` (read). Each non-DEV environment needs `-Apply` before getting this BFF.
- **PR #4349 (intake #4309)**: pass 1 agent RUNNING on d951399347 (export r4349). Then pass 2.
- **Rules R3 S2** (work/spaarke-rules-engine-r1-t411c, c1669fb0e1): pass 1 CHANGES sent (F2 recalc mismatch refusal; F2 CreateJob caller pin; F4 notes; K-1..K-3 in PR). Wait for fix head → pass 2 (full).
- **IP b3b**: two full passes done; pass-2 fixes at 9d166c0f42 checked OK.

## Queued / waiting
- Rules 606b (stage filter on admin rules list): scoped check when sent.
- Word-add-in task 157 (incl. ADR-024 planner rule 5, agreed with conditions a–e): two passes when ready.
- #4343 (DI-068) design with field-mapping: ping them when reviews settle.
- ContractAgents__EngineOperations__Enabled=true (contracts-r2): only on the owner's go here, once intake says the engine is ready.

## Build 90 candidate (not built yet)
89 (884d3aa147) + current master: #4341 (check after: a chat turn logs no FR-10 InvalidOperationException and no GetDocumentAsync FormatException → tell ai-consolidation the build number + SHA), #4314 fdddc903f8, #4306 02cf5ef66a (+ web resource sprk_procedurespage: build src/solutions/ProceduresPage → dist/sprk_procedurespage.html; Deploy-WebResourceInline → hash read-back → AddSolutionComponent SpaarkeMaster type 61 → publish; then tell ebilling), #4312, #4336, #4335 09b837427c, #4339 606a, #4345 timeline, #4334, #4337, and #4347 once merged. Build in a fresh C:\wtdep90 (merge master into 89's commit), Release build, unit trx + ArchTests separately, then ask the owner "Deploy build 90 (<sha>) to dev?" (include the web resource).

## Gate baseline noise
SECURE-CENSUS warnings 24–48 per 30 min; start-up Redis timeout; Organization.svc 500 (~1); incoming-webhook 401 ~2/day; anonymous GET / and robots 401; #2197 403 by-analysis; #3005 triggerphrases fault. A restart overlaps old/new process ~20 s.

## Deploy procedure
worktree add --detach → Release build API + unit tests → `dotnet test --no-build` trx → ArchTests built and run separately → BEFORE (11) → remove publish, t0 to scratchpad tNN.txt → background `pwsh -NoProfile -ExecutionPolicy Bypass -File scripts/Deploy-BffApi.ps1 -Environment dev -AppServiceName spaarke-bff-dev -ResourceGroupName rg-spaarke-dev` → "Application started" after t0 in App Insights (appId 6a76b012-46d9-412f-b4ab-4905658a9559) → LIVE (11) → background sleep 1700 + `notes/gate-bff-dev.ps1 -Start <ISO>` → compare → GATE (12) → record.

## Notice list
- **BEFORE / LIVE / GATE:** ebilling local_30cf05b5-ae55-4588-9fbb-b39b1093d5f6, contracts-r2 local_4b9e6f54-af11-4f41-854e-60f66968649b, mcp-r2 local_78d748ef-bf3a-4c12-8666-8435eaf67108, field-mapping local_ea19e2cc-fbe1-4041-ac63-449ed8cccf6b, word-add-in local_d857e298-8a0c-4815-ae17-ca7e087eafa3, intake local_2df7a54d-6642-484c-b142-188761c4df4e, ai-consolidation local_f1dc2d00-b5fb-4521-a8b0-dc3eca6ef66f, rules-engine local_4d54f7e0-1205-4439-b10a-98168ef2752f (pipe uds:\\.\pipe\LOCAL\cc-msg-9d0db3fb2da0841bde650c8f70da7785), messaging-r4 local_200a8a1d-f1a7-42d0-8e6b-76cf53c42dca, bff-performance local_64365049-ca0c-41ec-804a-61cfb9d97842, ontology local_b4304758-3423-4111-9df5-9f6286f31743. **GATE only:** provisioning local_c07833dc-a83d-4b31-af51-ec9ad3fd594f. Others: ip-module local_81160a7a-39e8-4363-82bb-3c1491cfb17d.

## Older owner items (unchanged)
ACME B consent; dev pairing column (#4183); delete 5 orphan dev work assignments (#4187); Console deploy for #4271.

## Worktrees
C:/wtdep89 (live), C:/wtdep88 (rollback), C:/wt4311 (#4311). C:/wtdep83–87 and older, C:/wtrole84 can go via Remove-WorktreeSafe.

## Leave alone
untracked 0-byte DirectMessageParticipantSharesTests.cs; stash e7cf90513a; `C:\wtD\scripts\logs\`; C:/wtrib RibbonDiff.xml; `.claude/agent-memory/researcher/*` uncommitted; peers' worktrees C:\wt\ip037, C:\wt\ip061, C:\wt156, C:\wt3880, C:\wt4331.
