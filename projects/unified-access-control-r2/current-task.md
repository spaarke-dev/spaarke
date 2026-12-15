# Current Task State — `unified-access-control-r2`

> **Format:** CURRENT state only; rewrite at each checkpoint, keep ≤ 10 KB. Standing rules: project `CLAUDE.md`. Every ruling: `notes/decisions.md`.

> **Last Updated**: 2026-12-15 ~17:10Z (uac-r2). **LIVE 89 884d3aa147** (a merge on work/specialist-legal-agents-contracts-r2: 88 7ec14b022b + master 098dd79cd6 = #4307, #4327, #4320/#3880, #4328/156), started 16:51:09Z, /healthz 200. **GATE PASS** (gate89.log; sent to 12). Rollback = 88 (C:/wtdep88). BEFORE and LIVE sent to 11; GATE goes to 12 (adds provisioning).
>
> **Environment:** az device-code sign-in, subscription 484bc857 (dev). Prepend `C:\nvm\v22.18.0` to PATH for every commit (husky). Never `--no-verify`.

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|---|---|
| **Mode** | Wrap-up, extended. uac-r2 is the access gate for peers and runs EVERY dev BFF deploy. A live action needs the owner's go IN THIS SESSION for an exact SHA; a relayed go is not a go. Agents never change app settings or Key Vault. At most 2 agents; Opus; two passes for auth. Don't merge other sessions' PRs. |
| **NEXT ACTION** | #4311 fixes are being implemented in C:\wt4311 (pass-1 findings F2-1, F2-2 with the carry ruling, F4-1, F3). Then a scoped check, pass 2 and the PR. #4335 pass 2 running. Flag messageAttachments=true set 17:48:31Z (owner go); 10-minute check PASS. Queue order: #4333, then IP b3b. |
| **Owner questions (open)** | None from uac-r2. |

## In flight (agents: max 2)
- **#4311** (own build, owner go "Yes my build it"): branch `fix/4311-communication-own-narrowing` at 501e6e0ed8, pushed, NO PR yet. Worktree C:\wt4311. Pieces A/B/C + #4331 folded + PATCH writer-only. DEV column `sprk_communication.sprk_accessinheritance` ADDED (secured, owner go, Verify PASS). Pass 1 (Opus) RUNNING on export r4311. Then pass 2, then open the PR (Placement Justification, CVE, conflict-check). After merge and deploy: re-run `Set-AccessInheritanceSchema.ps1 -Verify` (read probe).
- **#4314** (messaging-r4) head 47905edf61 (owner option 1: pair recheck before enrichment): full Opus pass RUNNING on export r4314d. After it: AGREE or CHANGES to messaging-r4.

## Queued reviews (start when a slot frees)
1. **PR #4335** (field-mapping, #4315) head 797c6147ad: pass 1 CHANGES → fixes checked OK (scoped). **Pass 2 (full)** next.
2. **IP b3b** (ip-module, C:\wt\ip037 local, ip-r1/task-037b3b) head **dd01bc8f9a**, range 737ca2a7c8..dd01bc8f9a: rulings 2 and 3 are in. Pass 1 after #4333 (export with git -C C:\wt\ip037 archive).
3. **Rules 606a** (rules-engine, work/spaarke-rules-engine-r1-t606): pass 1 AGREE, pass 2 CHANGES (F3 unapplied-release test; F4 catch-all; optional gate-before-validation). Waiting for a fix head → scoped check → AGREE.
4. **Rules R3 / 411c / #4333 timeline** (rules-engine): owner approved R3; building. Two passes each when ready. DEV schema needs the owner's go in rules-engine's session.
5. **Rules #4333 timeline** dc724204c3 (work/spaarke-rules-engine-r1-t4333): two passes; next in the queue.
6. **#4309** (intake): two passes when ready.

## Build 90 candidate (not built yet)
- 89 (884d3aa147) + master at or after 010ff3754e: #4341 (ai-consolidation; check after the deploy: a chat turn logs no FR-10 InvalidOperationException and no GetDocumentAsync FormatException), #4314 fdddc903f8. Also #4306 02cf5ef66a (ebilling) with the web resource sprk_procedurespage (src/solutions/ProceduresPage, npm run build → dist/sprk_procedurespage.html; Deploy-WebResourceInline → hash read-back → AddSolutionComponent SpaarkeMaster type 61 → publish), and #4312/#4336 (field-mapping). Add #4311, #4335 and #4333 if merged first. Pending setting: ContractAgents__EngineOperations__Enabled=true (contracts-r2), only on the owner's go here once intake says the engine is ready; the deploy script never resets it. The deploy needs the owner's go in this session for the exact SHA.

## Recently closed today (details in decisions.md)
- #4320 (#3880) merged 396ea25d18; option 659490007 verified on DEV. #4328 (156) merged 098dd79cd6. IP 037b3a AGREE (merged into the IP branch). Rules 510: no access surface, straight to PR.
- Intake: asked to re-check RQST-0026 as Test User 1 on 89; result not yet received.

## Gate baseline noise
SECURE-CENSUS warnings 24–48 per 30 min; start-up Redis timeout; Organization.svc 500 (~1); incoming-webhook 401 ~2/day; anonymous GET / and robots 401. A restart overlaps old and new process ~20 s: attribute by cloud_RoleInstance.

## Deploy procedure
worktree add --detach → Release build API + unit tests → `dotnet test --no-build` trx → ArchTests built and run separately → BEFORE (11) → remove publish, t0 to scratchpad tNN.txt → background `pwsh -NoProfile -ExecutionPolicy Bypass -File scripts/Deploy-BffApi.ps1 -Environment dev -AppServiceName spaarke-bff-dev -ResourceGroupName rg-spaarke-dev` → "Application started" after t0 in App Insights (appId 6a76b012-46d9-412f-b4ab-4905658a9559) → LIVE (11) → background sleep 1700 + gate → compare → GATE (12) → record.

## Notice list
- **BEFORE / LIVE / GATE:** ebilling local_30cf05b5-ae55-4588-9fbb-b39b1093d5f6, contracts-r2 local_4b9e6f54-af11-4f41-854e-60f66968649b, mcp-r2 local_78d748ef-bf3a-4c12-8666-8435eaf67108, field-mapping local_ea19e2cc-fbe1-4041-ac63-449ed8cccf6b, word-add-in local_d857e298-8a0c-4815-ae17-ca7e087eafa3, intake local_2df7a54d-6642-484c-b142-188761c4df4e, ai-consolidation local_f1dc2d00-b5fb-4521-a8b0-dc3eca6ef66f, rules-engine local_4d54f7e0-1205-4439-b10a-98168ef2752f, messaging-r4 local_200a8a1d-f1a7-42d0-8e6b-76cf53c42dca, bff-performance local_64365049-ca0c-41ec-804a-61cfb9d97842, ontology local_b4304758-3423-4111-9df5-9f6286f31743. **GATE only:** provisioning local_c07833dc-a83d-4b31-af51-ec9ad3fd594f. Others: ip-module local_81160a7a-39e8-4363-82bb-3c1491cfb17d.

## Older owner items (unchanged)
ACME B consent; dev pairing column (#4183); delete 5 orphan dev work assignments (#4187); Console deploy for #4271; ebilling #4306 accepted, merge on the owner's go.

## Worktrees
C:/wtdep89 (live), C:/wtdep88 (rollback), C:/wt4311 (#4311). C:/wtdep83–87 and older, C:/wtrole84 can go via Remove-WorktreeSafe.

## Leave alone
untracked 0-byte DirectMessageParticipantSharesTests.cs; stash e7cf90513a; `C:\wtD\scripts\logs\`; C:/wtrib RibbonDiff.xml; `.claude/agent-memory/researcher/*` uncommitted; peers' worktrees C:\wt\ip037, C:\wt\ip061, C:\wt156, C:\wt3880, C:\wt4331.
