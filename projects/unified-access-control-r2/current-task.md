# Current Task State — `unified-access-control-r2`

> **Format:** CURRENT state only; rewrite at each checkpoint, keep ≤ 10 KB. Standing rules: project `CLAUDE.md`. Every ruling: `notes/decisions.md`.

> **Last Updated**: 2026-12-23 (uac-r2). **LIVE 97 edd015abb0** (started 2026-12-23T13:13:26Z; GATE PASSED, p95 124 ms, all notices sent). Rollback = 96 (677b7e8079, `C:/wtdep96`).
>
> **Environment:** az device-code sign-in, subscription 484bc857 (dev). Prepend `C:\nvm\v22.18.0` to PATH for every commit (husky). Never `--no-verify`. Scratchpad S = `C:/Users/ralph/AppData/Local/Temp/claude/s/848510169873/scratchpad`. The PC is at 100% CPU: pushes can time out, run them in the background.

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|---|---|
| **Mode** | Wrap-up, extended. uac-r2 is the access gate for peers and runs EVERY dev BFF deploy and dev BFF setting change. A live action needs the owner's go IN THIS SESSION for an exact SHA; a relayed go is not a go (design decisions may be relayed). At most 2 agents; Opus; two passes for auth. Each session merges its own PRs (owner 2026-12-23); I don't merge theirs. |
| **Owner go, given 2026-12-23 in this session** | "Yes merge #4511 and deploy build 97 and add new events column" (update permissions and build 96 were done before). #4511 MERGED dd3849aa92. |
| **NEXT ACTION** | (1) Event column step DONE and reported (created 3; then 0; verify as expected). (2) Gate of build 97 PASSED and reported. (3) Rate card role step DONE on the owner's go (changed 3, -Verify PASS). (4) Rules #4523 (408b B1): pass done, one client fix and two tests to come with the 405c merge head (local_864c1c8b); no deploy of B1 without 405n's second-Task guard. No open owner question. |
| **Owner answers 2026-12-23 in this session** | (1) "Delete should come with the permissions assigned to user": the Delete right in the roles decides; roles stay as they are; the shared grid must offer Delete only to holders (MINE to design next, with "delete an Action with its Tasks"). (2) All project sessions merge without asking when checks are green, test logs are read and my AGREE stands; a relevant failing test is fixed in the same merge, an irrelevant one deleted. Sent to all sessions. NO open owner questions. |
| **Closed** | Repository stays PUBLIC; Cancelled stays inactive; permitted users may delete; deleting an Action deletes its Tasks after a warning ("Delete both"). |

## Agents running (1 of 2; don't duplicate)
- Ebilling PR #4506 (ISS-083) at 15fdecd24c, one pass (export `pr4506`, copy `pr4506-p1`); result to local_30cf05b5.
- Not an agent: rules 405n part 1: both passes done, CHANGES sent (b673e8e57a); one fix commit comes, I read only its diff, then AGREE with full ArchTests, size and Linux hashes.

## Review queue, in order
- IP last changed by slice 1, ff27cade44: Opus pass running (export `iplcb`), result to local_81160a7a.
- On master for build 98: #4511, #4513, #4510, #4499, #4480, #4463, #4450, #4515 (27419ebfea), #4521 (no server code).
- Rules #4525 (reminder routes) at ad45e409ee: one Opus pass running (export `pr4525`), result to local_52bf83b9.
- Messaging #4501: one pass when the pushed head comes (result to local_200a8a1d). Ebilling #4506: CHANGES sent, fix diff to come. 405n part 1 AGREED 20b3557fe7, 405c merge AGREED 5fa54496b1: compare the landed heads.
- Provisioning #4519 (H9b): AGREED at 185f537e42; they merge.
1. Empty. Rules 412 routes #4473 (two passes) come when code exists.

**CI rule:** the "Full Unit Tests (Debug)" jobs are advisory and show SUCCESS with failing tests. Read each job LOG for "Failed!" before any CI claim.

## Waiting for a peer (I check only the fix diff)
- Rules: `RuleMatcher.cs` as resolved in the merge of 405i/405t with 405k.
- IP history slice 2: content AGREE at 2e8cea7b76; final head after 405c and 023114ad53 are merged in, then compare the merge, full suites, ArchTests, size.
- Rules 405n: the conflict texts already in base 9fabe1bed0 are read when the final heads of 405b part 2, 405f and 405i are merged in (compare with a clean merge).

## AGREED, waiting for their merge (owner's go in their session)
rules #4480 MERGED a1ffd8ee46 (build 98); rules 405c LANDED on the IP branch f61650477c; rules 405i/405t at aaaeea7b10; rules script id lines at 309a554240; rules 405k at d5108920de; rules 405b both parts MERGED into the IP branch (838ad402c7, code equals e8577eea95); rules 405h slice 1 MERGED on master 38f39b3e4f (LIVE on DEV 2026-12-23; solution export comes for review; start of sealing is a later request); rules 405f at a5cb698060 (complete); one merge of master on the IP branch as its own commit (11 conflicts, I read each); word-add-in 166 step 2 as #4515 at a6c9f94434 (complete; build 98, compare filing reads and times); onboarding #4507 at 30c41a42a0 (CI logs first); IP row state at 023114ad53; IP scope, zone and lease at bce6068888 (follow-up read); intake #4463 MERGED f3f8a2ed35 (build 98); IP 064c-1 4a779bcf70; IP renewal key removal 79eb74373c; IP 064h deac7d978c; rules switch e13650f4dc.

## Build 97
Holds: onboarding 4d-1 8cfee13198, 4d-2 1ac46faa10; ebilling #4460 603949dc89, #4470 ca078b4984; rules #4487 c76d5cd3de, #4490 4e04483487 (live before the IP module), #4476 b52043428c; word-add-in #4488 1411adf3a6 (compare filing route times at the gate); Ontology asked for a BEFORE notice.

## Designs agreed, builds coming
- **Rules:** 405s (two on s1 and s2, one on s3); 405k later slices; 405h (two); 405m, 405o, 405q, 405r; 405u (short shape, two); 405v (shape of the second half first); 405w (one, six conditions); 408b B1 (two); deleted-Task findings task before the switch; 414 to 416 re-plan as a separate job (short shape first; storage of result rows goes to the owner through me).
- **IP:** field-security script (one); 064c-2 to -4; 064g-2; 064f; history slice 4 (two); one-row read in `IpRenewalHistorySource`; date slices 1 (two) and 2 (one); DEF-46 to 48 short shapes.
- **Onboarding:** 4d-4 (two); 4e; 4f; task 049 script (two).
- **Others:** word-add-in task 165 guard line; intake #4439 shape, #4478; ebilling ISS-083 #4465 (one; delete of a Draft card and overlapping publishes); provisioning #4203 item 2 (one; design agreed).
- **Mine, now:** #4511 (container test wait, abc4d6492f, worktree `C:/wtflk`): all checks green, all test logs read, no failure. MERGE on the owner go (asked together with build 97), squash as usual.
- **Mine:** (a) DELETE design, after owner question 1: Core User holds Delete at Deep on the business tables; own role if chosen, Delete off Core User except personal rows and upload clean-up; the grid shows Delete only to holders; plus "delete an Action with its Tasks" (Restrict on `sprk_event_sourceaction`, one BFF delete as the person in one transaction, refused while a later Action hangs on it, no count of unseen rows; grid, Assistant tool, external route). Two passes, live step on the owner go. (b) one design for #4449 and #4471 before rules 415. (c) private note `uac-r2-envvar-role-followup.md`.

## Live steps that need the owner's go here, when ready
Rate card role (after build 97 is live); `sprk_stageid` security (after a build with 7be44e7caf); IP AppendTo grant; renewal key removal plus field security; IP batch links and audit steps; 405k table role settings; 405h seal column, grants, start; 405s reason column; reminder table `-Apply`; source Action delete behaviour; onboarding batch columns, creator probe, `sprk_communication` Create, pacing trial; read-only renewal live checks; `Rules:IpRenewals:Enabled` (all SWITCH-ON rows first); any Delete-right change.

## Deploy procedure
BEFORE notices → t0 file → background from the build worktree, node on PATH: `pwsh -NoProfile -ExecutionPolicy Bypass -File scripts/Deploy-BffApi.ps1 -Environment dev -AppServiceName spaarke-bff-dev -ResourceGroupName rg-spaarke-dev` → "Application started" after t0 in App Insights (appId 6a76b012-46d9-412f-b4ab-4905658a9559) → LIVE notices → background sleep 1700, then `projects/unified-access-control-r2/notes/gate-bff-dev.ps1 -Start <ISO>` → compare with the baseline; check by name that `Rules:IpRenewals:Enabled` is absent (it was before the deploy); compare Dataverse p95 (430 ms peak seen earlier) → GATE notices → record. Never use the `deploy-bff-api.yml` workflow for dev.

**Gate baseline noise:** SECURE-CENSUS warnings 24–48 per 30 min; start-up Redis timeout; HttpClient 15 s timeout a few times a day; Organization.svc 500 (~1); incoming-webhook 401 ~2/day; anonymous GET / and robots 401; #2197 403 by-analysis; #3005 triggerphrases fault; sprk_externalrecordaccesses 400 (~20/day); RetrievePrincipalAccess 404. A restart overlaps old and new process ~20 s.

## Notice list
**BEFORE / LIVE / GATE:** ebilling local_30cf05b5-ae55-4588-9fbb-b39b1093d5f6; contracts-r2 local_4b9e6f54-af11-4f41-854e-60f66968649b; field-mapping local_ea19e2cc-fbe1-4041-ac63-449ed8cccf6b; word-add-in local_d857e298-8a0c-4815-ae17-ca7e087eafa3; intake local_2df7a54d-6642-484c-b142-188761c4df4e; ai-consolidation local_f1dc2d00-b5fb-4521-a8b0-dc3eca6ef66f; rules-engine local_4d54f7e0-1205-4439-b10a-98168ef2752f; messaging-r4 local_200a8a1d-f1a7-42d0-8e6b-76cf53c42dca; ontology local_b4304758-3423-4111-9df5-9f6286f31743; ip-module local_81160a7a-39e8-4363-82bb-3c1491cfb17d; onboarding local_88c89de6-2882-460f-aa55-f624cc20a6fd; rules 414 local_40bb426b-9bac-41c2-a50a-b7093d6ec210. **GATE only:** provisioning local_c07833dc-a83d-4b31-af51-ec9ad3fd594f. **Task sessions:** rules 412 local_52bf83b9-7ac4-4740-9c89-e8672c8ec736; rules 409c/408b local_864c1c8b-d082-4476-ab70-226d6b6a85c0.

## Older items
ACME B consent; #4183; #4187; Console deploy for #4271; Miss sweep off until rules 700/702; `ContractAgents__EngineOperations__Enabled` needs the owner's go; the temporary DEV test role (ebilling) stays until the Procedure test is done.

## Worktrees and leave alone
`C:/wtdep97` (candidate), `C:/wtdep96` (live), `C:/wtdep95` (rollback), `C:/wtdep94`. `C:/wt405h` (event column step, removable after it). Leave: untracked 0-byte DirectMessageParticipantSharesTests.cs; stash e7cf90513a; `C:\wtD\scripts\logs\`; C:/wtrib RibbonDiff.xml; uncommitted `.claude/agent-memory/researcher/*`; peers' worktrees.
