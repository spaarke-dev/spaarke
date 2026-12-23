# Current Task State — `unified-access-control-r2`

> **Format:** CURRENT state only; rewrite at each checkpoint, keep ≤ 10 KB. Standing rules: project `CLAUDE.md`. Every ruling: `notes/decisions.md`.

> **Last Updated**: 2026-12-23 (uac-r2). **LIVE 97 edd015abb0** (started 2026-12-23T13:13:26Z; GATE PASSED, p95 124 ms, all notices sent). Rollback = 96 (677b7e8079, `C:/wtdep96`).
>
> **Environment:** az device-code sign-in, subscription 484bc857 (dev). Prepend `C:\nvm\v22.18.0` to PATH for every commit (husky). Never `--no-verify`. Scratchpad S = `C:/Users/ralph/AppData/Local/Temp/claude/s/848510169873/scratchpad`. The PC is at 100% CPU: pushes can time out, run them in the background.

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|---|---|
| **Mode** | Wrap-up, extended. uac-r2 is the access gate for peers and runs EVERY dev BFF deploy and dev BFF setting change. A live action needs the owner's go IN THIS SESSION for an exact SHA; a relayed go is not a go (design decisions may be relayed). At most 2 agents; Opus; two passes for auth. Each session merges its own PRs (owner 2026-12-23); |
| **Owner, 2026-12-23, this session** | Goes used: build 97, #4511, event column; "1. Yes add the permissions 2. Yes those pr merges should be pushed" (rate card role DONE, changed 3, -Verify PASS; #4500 and #4518 MERGED by the autonomy session). Standing: the Delete right in the roles decides; project sessions merge without asking when checks are green and my AGREE stands. **No open owner question.** |
| **NEXT ACTION** | Wait for the #4501 pass, check its findings, send one result to messaging (I read the server diff too, nothing found by reading); then the review queue. Mine meanwhile: the Delete helper's check as an ordinary user, #4530. Build 98 needs a new owner go for an exact SHA. |
| **Closed** | Repository stays PUBLIC; Cancelled stays inactive; permitted users may delete; deleting an Action deletes its Tasks after a warning ("Delete both"). |

## Agents running (2 of 2; don't duplicate)
- Messaging #4501 at 01ef302b72: one Opus pass (export `pr4501`, copy `pr4501-p1`); result to local_200a8a1d.
- Rules #4535 (414a) at ec9c35c483: one Opus pass (`pr4535`, `pr4535-p1`); result to local_40bb426b.

## Review queue, in order
- IP last changed by, slice 1: AGREED 938fbb05d3; compare its landing merge; DEV step needs the owner's go and the full dry run first (local_81160a7a). Next from IP: the renewal landing head.
- Rules #4525 (reminder routes): AGREED 528f621c4e; they merge when CI is clean (local_52bf83b9), then on the build 98 list.
- Rules #4523 (408b B1): AGREED ed61ce8528, waits for the owner's yes there (local_864c1c8b). DEPLOY CONDITION: no BFF build carries B1 without 405n part 1 landed (its switch-off test exists) plus the same case through the real close route.
- Ebilling #4506: AGREED 2ebfab18fc; they merge when CI is clean (local_30cf05b5), then on the build 98 list; Procedures page after build 98 on the owner's go.
- Intake #4478 is PR #4534: WAIT for their final head, then two passes (local_2df7a54d). They also fix the red "Dependencies audit" on every PR (Scriban.Signed, tests only; branch fix/scriban-ghsa-7jvp): don't start another.
- Rules: 405n part 1 AGREED 4a787d0e35, its merge head after 405f (PlannerNumber 2); then part 2 (two).

## Merge heads AGREED, to land on the IP branch in this order
405c LANDED f61650477c; 405k 57fb0ffe1e; 405i/405t ffd88405dc; 405f 820c620fc5; joint head 4740e7a55a. All subject to ArchTests, size and clean full suites (one run on 4740e7a55a is enough if they land together). Carry-over: the landed head may differ only under `projects/spaarke-ip-module-r1/`, except `notes/ip-fact-contract-v1.md`.

**Build 98 = master plus contracts-r2's branch** (#4397, AGREED 5a3cf7733d; dev has carried it since 89; from master alone once it is merged). **On master for build 98:** #4511, #4513, #4510, #4499, #4480, #4463, #4450, #4515 (27419ebfea), #4507 (3ed811071d), #4517 (4d712c2711, docs); #4521 has no server code. Provisioning #4519 MERGED 4f5ee86141.

**CI rule:** since #4518 (e36ae2fda5) read the unit-test verdict in Router; "no verdict" is not a pass. For older CI runs read each "Full Unit Tests" job LOG for "Failed!". PRs on the IP branch have no CI.

## Waiting for a peer (I check only the fix diff)
- IP history slice 2: content AGREE at 2e8cea7b76; final head after 405c and 023114ad53 are merged in, then compare the merge, full suites, ArchTests, size.
- Rules 405n: the conflict texts already in base 9fabe1bed0 are read when the final heads of 405b part 2, 405f and 405i are merged in (compare with a clean merge).

## AGREED, waiting for their merge (owner's go in their session)
rules script id lines 309a554240; one merge of master on the IP branch as its own commit (11 conflicts, I read each); IP closing role LANDED on the IP branch 56d708c310 (live after DEF-40); IP row state 023114ad53; IP scope, zone and lease bce6068888 (follow-up read); IP 064c-1 4a779bcf70; IP renewal key removal 79eb74373c; IP 064h deac7d978c; rules switch e13650f4dc.

## Designs agreed, builds coming
- **Rules:** 405s (two on s1 and s2, one on s3); 405k later slices; 405h (two); 405m, 405o, 405q, 405r; 405u (short shape, two); 405v (shape of the second half first); 405w (one, six conditions); deleted-Task findings task before the switch; 414 to 416 re-plan as a separate job (short shape first; storage of result rows goes to the owner through me).
- **IP:** field-security script (one); 064c-2 to -4; 064g-2; 064f; history slice 4 (two); one-row read in `IpRenewalHistorySource`; date slices 1 (two) and 2 (one); DEF-46 to 48 short shapes.
- **Onboarding:** 4d-4 (two); 4e; 4f; task 049 script (two).
- **Others:** word-add-in task 165 guard line; intake #4439 shape, #4478; ebilling ISS-083 #4465 (one; delete of a Draft card and overlapping publishes); provisioning #4203 item 2 (one; design agreed).
- **Mine:** #4530 (log Dataverse's error on a refused share write); (a) DELETE design, draft in `notes/delete-offered-to-holders-design.md`, request form proven on dev, next the check as an ordinary user, then the helper; earlier outline: Core User holds Delete at Deep on the business tables; own role if chosen, Delete off Core User except personal rows and upload clean-up; the grid shows Delete only to holders; plus "delete an Action with its Tasks" (Restrict on `sprk_event_sourceaction`, one BFF delete as the person in one transaction, refused while a later Action hangs on it, no count of unseen rows; grid, Assistant tool, external route). Two passes, live step on the owner go. (b) one design for #4449 and #4471 before rules 415. (c) private note `uac-r2-envvar-role-followup.md`.

## Live steps that need the owner's go here, when ready
IP last-changed-by column and audit setting (dry run first); `sprk_stageid` security (after a build with 7be44e7caf); IP AppendTo grant; renewal key removal plus field security; IP batch links and audit steps; 405k table role settings; 405h start of sealing; 405s reason column; reminder table `-Apply`; source Action delete behaviour; onboarding batch columns, creator probe, `sprk_communication` Create, pacing trial; read-only renewal live checks; `Rules:IpRenewals:Enabled` (all SWITCH-ON rows first); any Delete-right change.

## Deploy procedure
BEFORE notices → t0 file → background from the build worktree, node on PATH: `pwsh -NoProfile -ExecutionPolicy Bypass -File scripts/Deploy-BffApi.ps1 -Environment dev -AppServiceName spaarke-bff-dev -ResourceGroupName rg-spaarke-dev` → "Application started" after t0 in App Insights (appId 6a76b012-46d9-412f-b4ab-4905658a9559) → LIVE notices → background sleep 1700, then `projects/unified-access-control-r2/notes/gate-bff-dev.ps1 -Start <ISO>` → compare with the baseline (p95 124 ms at 97; filing change 19-22 s, 238 calls; email save 16.5 s, 64 calls); check by name that `Rules:IpRenewals:Enabled` is absent (it was before the deploy); compare Dataverse p95 (430 ms peak seen earlier) → GATE notices → record. Never use the `deploy-bff-api.yml` workflow for dev.

**Gate baseline noise:** SECURE-CENSUS warnings 24–48 per 30 min; start-up Redis timeout; HttpClient 15 s timeout a few times a day; Organization.svc 500 (~1); incoming-webhook 401 ~2/day; anonymous GET / and robots 401; #2197 403 by-analysis; #3005 triggerphrases fault; sprk_externalrecordaccesses 400 (~20/day); RetrievePrincipalAccess 404. A restart overlaps old and new process ~20 s.

## Notice list
**BEFORE / LIVE / GATE:** ebilling local_30cf05b5-ae55-4588-9fbb-b39b1093d5f6; contracts-r2 local_4b9e6f54-af11-4f41-854e-60f66968649b; field-mapping local_ea19e2cc-fbe1-4041-ac63-449ed8cccf6b; word-add-in local_d857e298-8a0c-4815-ae17-ca7e087eafa3; intake local_2df7a54d-6642-484c-b142-188761c4df4e; ai-consolidation local_f1dc2d00-b5fb-4521-a8b0-dc3eca6ef66f; rules-engine local_4d54f7e0-1205-4439-b10a-98168ef2752f; messaging-r4 local_200a8a1d-f1a7-42d0-8e6b-76cf53c42dca; ontology local_b4304758-3423-4111-9df5-9f6286f31743; ip-module local_81160a7a-39e8-4363-82bb-3c1491cfb17d; onboarding local_88c89de6-2882-460f-aa55-f624cc20a6fd; rules 414 local_40bb426b-9bac-41c2-a50a-b7093d6ec210. **GATE only:** provisioning local_c07833dc-a83d-4b31-af51-ec9ad3fd594f. **Task sessions:** rules 412 local_52bf83b9-7ac4-4740-9c89-e8672c8ec736; rules 409c/408b local_864c1c8b-d082-4476-ab70-226d6b6a85c0.

## Older items
ACME B consent; #4183; #4187; Console deploy for #4271; Miss sweep off until rules 700/702; `ContractAgents__EngineOperations__Enabled` needs the owner's go; the temporary DEV test role stays until the rate check on the new Procedures page (after build 98 and the page); removal on the owner's go.

## Worktrees and leave alone
`C:/wtdep97` (live), `C:/wtdep96` (rollback), `C:/wtdep95`, `C:/wtdep94`. `C:/wt405h`, `C:/wtflk`: removable with the safe script. Older wtdep50-77 hold commits only on this PC: ask before removing. Leave: untracked 0-byte DirectMessageParticipantSharesTests.cs; stash e7cf90513a; `C:\wtD\scripts\logs\`; C:/wtrib RibbonDiff.xml; uncommitted `.claude/agent-memory/researcher/*`; peers' worktrees.
