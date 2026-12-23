# Current Task State — `unified-access-control-r2`

> **Format:** CURRENT state only; rewrite at each checkpoint, keep ≤ 10 KB. Standing rules: project `CLAUDE.md`. Every ruling: `notes/decisions.md`.

> **Last Updated**: 2026-12-23 (uac-r2). **LIVE 96 677b7e8079** (started 2026-12-23T06:20:57Z; **GATE PASS**, all notices sent). Rollback = 95 (e78fd50b83, `C:/wtdep95`).
>
> **Environment:** az device-code sign-in, subscription 484bc857 (dev). Prepend `C:\nvm\v22.18.0` to PATH for every commit (husky). Never `--no-verify`. Scratchpad S = `C:/Users/ralph/AppData/Local/Temp/claude/s/848510169873/scratchpad`. The PC is at 100% CPU: pushes can time out, run them in the background.

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|---|---|
| **Mode** | Wrap-up, extended. uac-r2 is the access gate for peers and runs EVERY dev BFF deploy and dev BFF setting change. A live action needs the owner's go IN THIS SESSION for an exact SHA; a relayed go is not a go (design decisions may be relayed). At most 2 agents; Opus; two passes for auth. Don't merge other sessions' PRs. |
| **Owner go, given 2026-12-23** | "1. yes update permissions 2. yes deploy build 96 when ready". Both DONE. |
| **NEXT ACTION** | Build 97 candidate `edd015abb0c1fac77d3c6f6c417f3f0976f97261` (`C:/wtdep97`, local branch deploy/build97 = 677b7e8079 + master b52043428c; one conflict in FeatureRolePrivilegeGuardTests, both entries kept). Builds clean, ArchTests 3,721/0. Full unit suite in six parts runs in the background (`S/b97-run.sh`, results `S/b97-<part>.log`): four done, 15,885/0; api-seam and rest open. Then: rerun load time-outs alone, push the branch, ask the owner for the go with this exact SHA, BEFORE notices, deploy. It carries contracts-r2 work that is not on master, so master CI does not cover it. If #4480 merges first, it waits for build 98. |
| **Owner questions OPEN (repeat both in every closing message)** | (1) Who may delete records: its own role given to chosen people (recommended) / everyone with Core User, as today. (2) May all project sessions merge without asking (master #4498): yes, once #4500 is merged, and failed unit tests block a merge (recommended) / yes, right away / no, keep asking. Until answered: don't merge master into this branch for it, don't pass it on. |
| **Closed** | Repository stays PUBLIC; Cancelled stays inactive; permitted users may delete; deleting an Action deletes its Tasks after a warning ("Delete both"). |

## Agents running (2 of 2; don't duplicate)
- Onboarding 4d-3 #4507, pass 1 of 2 (6eec8fe881, copy `r4507-p1`). Result to local_88c89de6; then pass 2.
- Word-add-in 166 step 2, pass 1 of 2 (e35269b9a9, copy `r166b-p1`). Result to local_d857e298 (hold their head still); then pass 2 (behaviour, tests).

## Review queue, in order
1. Rules 405b part 2: two passes, only on the NEW head on the corrected part 1 (ignore f6fcbe6037). Also `IpRenewalRowReader.cs` as read-only in IP's two column guards; the no-zone date rule.
2. IP unknown scope + office zone + lease renewal, head f5f37046ba (from c7362e2698; `rzone-lease.diff` from d40cc98243): one pass, waits for full suites and size on that head.
3. Rules 412 routes #4473 (two), after a rebase on #4480: writes on a snooze row conditional on its row version; the route reactivates an ended snooze.

**CI rule:** the "Full Unit Tests (Debug)" jobs are advisory and show SUCCESS with failing tests. Read each job LOG for "Failed!" before any CI claim.

## Waiting for a peer (I check only the fix diff)
- Rules 405k (f179d53b73): fix round read, ten points met; one small commit to come (native completion under a decided row; open Tasks of a closed right or scope OFF), then AGREE.
- Rules 405i + 405t (c487939c0b): 405t AGREE, 405i CHANGES (one finding), list sent; one new head.
- IP history slice 2 (92e7dceba8): both passes done (pass 1 two findings, pass 2 AGREE), full list sent; one new head, fix diff only, then full suites and size.
- Rules 405h slice 1 (050baccce7): CHANGES, three small fixes (repair procedure, names in the output, one test); one new head.
- Rules 405b part 1 (b5a10e2ea5): CHANGES sent, new head coming.
- Rules 405n: rulings given; two passes on the pushed head.
- IP: full unit run on the four merges (4894fb7cd5, pushed on their branch, not on master).

## AGREED, waiting for their merge (owner's go in their session)
rules #4480 at 2f1a8b8e0b once its job logs are clean; rules 405c at 1b31a70dc1 plus claim holder 4a5ded5736; rules 405f at a5cb698060 (its full ArchTests and size open); one merge of master on the IP branch as its own commit (11 conflicts, I read each); IP row state at 023114ad53; intake #4463 at 5d6fabbd80; IP 064c-1 4a779bcf70; IP renewal key removal 79eb74373c; IP 064h deac7d978c; rules switch e13650f4dc.

## Build 97
Holds: onboarding 4d-1 8cfee13198, 4d-2 1ac46faa10; ebilling #4460 603949dc89, #4470 ca078b4984; rules #4487 c76d5cd3de, #4490 4e04483487 (live before the IP module), #4476 b52043428c; word-add-in #4488 1411adf3a6 (compare filing route times at the gate); Ontology asked for a BEFORE notice.

## Designs agreed, builds coming
- **Rules:** 405s (two on s1 and s2, one on s3); 405k later slices; 405h (two); 405m, 405o, 405q, 405r; 405u (short shape, two); 405v (shape of the second half first); 405w (one, six conditions); 408b B1 (two); deleted-Task findings task before the switch; 414 to 416 re-plan as a separate job (short shape first; storage of result rows goes to the owner through me).
- **IP:** field-security script (one); 064c-2 to -4; 064g-2; 064f; history slice 4 (two); one-row read in `IpRenewalHistorySource`; date slices 1 (two) and 2 (one); DEF-46 to 48 short shapes.
- **Onboarding:** 4d-4 (two); 4e; 4f; task 049 script (two).
- **Others:** word-add-in task 165 guard line; intake #4439 shape, #4478; ebilling ISS-083 #4465 (one; delete of a Draft card and overlapping publishes); provisioning #4203 item 2 (one; design agreed).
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
`C:/wtdep97` (candidate), `C:/wtdep96` (live), `C:/wtdep95` (rollback), `C:/wtdep94`. Removable with Remove-WorktreeSafe: `C:/wtam`, `C:/wtdep90` to `C:/wtdep93`. Leave: untracked 0-byte DirectMessageParticipantSharesTests.cs; stash e7cf90513a; `C:\wtD\scripts\logs\`; C:/wtrib RibbonDiff.xml; uncommitted `.claude/agent-memory/researcher/*`; peers' worktrees.
