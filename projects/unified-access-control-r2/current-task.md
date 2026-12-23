# Current Task State — `unified-access-control-r2`

> **Format:** CURRENT state only; rewrite at each checkpoint, keep ≤ 10 KB. Standing rules: project `CLAUDE.md`. Every ruling: `notes/decisions.md`.

> **Last Updated**: 2026-12-22 night (uac-r2). **LIVE 95 e78fd50b83** (started 2026-12-22T15:40:53Z; GATE PASS). Rollback = 94 (68a98ce725). Nothing on DEV has changed since.
>
> **Environment:** az device-code sign-in, subscription 484bc857 (dev). Prepend `C:\nvm\v22.18.0` to PATH for every commit (husky). Never `--no-verify`. Scratchpad: `C:/Users/ralph/AppData/Local/Temp/claude/s/848510169873/scratchpad`.

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|---|---|
| **Mode** | Wrap-up, extended. uac-r2 is the access gate for peers and runs EVERY dev BFF deploy and dev BFF setting change. A live action needs the owner's go IN THIS SESSION for an exact SHA; a relayed go is not a go (design decisions may be relayed). At most 2 agents; Opus; two passes for auth. Don't merge other sessions' PRs. |
| **Owner questions (open; repeat in every closing message)** | (1) Run the owner-team script `-Apply` on DEV, then deploy build 96 at 677b7e8079? Yes, both (recommended) / permission update only / not yet. (2) Who gets the Delete permission: its own role, given to chosen people (recommended) / everyone with Core User, as today. CLOSED 2026-12-22: the repository stays PUBLIC (GitHub Actions cost for a private one); Cancelled stays as it is (inactive); records CAN be deleted by users who hold the permission. |
| **NEXT ACTION** | Wait for the two running agents and for peer heads (tables below). On the owner's go for (1): from `C:/wtdep96` run `scripts/Set-CustomerOwnerTeams.ps1 -EnvironmentUrl https://spaarkedev1.crm.dynamics.com -CustomerBusinessUnitName "Spaarke Business Unit 1" -Apply`, then `-Verify`; only if that is clean, deploy (procedure below). |
| **Uncommitted, not mine to touch** | See "Leave alone". |

## Agents running (2 of 2; don't duplicate)
- IP renewal history slice 2, pass 1 of 2: RUNNING (copy `rhist2-p1`). Result to local_81160a7a; pass 2 (behaviour and tests) next.

- Rules 405i with 405t, one pass: RUNNING (copy `r405t-p1`). Result to local_4d54f7e0.

When a slot is free: next queue item below.

## Review queue, in order
1. Rules 412 #4480: agreed, see below.
2. ebilling #4470: pass done, see below.
3. Rules 405k: pass done, see below.
4. IP W3 row state: **AGREE at c7362e2698**; two small fixes before the merge (texts of `ip_renewal.changed`, cancellation test), I check the diff.
5. **Rules 405f** (0d43e5b195..54c519af22, `r405f.diff`): one pass after 405k and 405i.
6. **IP renewal history slice 2** (c9e480adf9..92e7dceba8, `rhist2.diff`, export `rhist2`): two passes, after the row state. W3 order; W5 judging only its own row (nothing from an unreadable row); the one Or query. Full suites and size to come. Known: `sprk_periodscovered` stays in the W5 read, a pinning test follows.
7. **Rules 405b part 2**: two passes, only on the NEW head on top of the corrected part 1 (ignore f6fcbe6037). Also: `IpRenewalRowReader.cs` as read-only in IP's two column guards; the no-zone date rule (decisions.md).
8. Rules 405i + 405t: running, see above.
9. **Rules 405h slice 1** (schema script, no C#; branch work/spaarke-rules-engine-r1-t405h, 55111128bc..050baccce7): one pass. Read by me, no objection; look at the single request without retry and the eight start conditions.
Items 3 to 6 sit on 405c: if 405c changes, only the fix diff moves with them.

**CI rule:** the "Full Unit Tests (Debug)" jobs are advisory and show SUCCESS with failing tests. Read each job LOG for "Failed!" before any CI claim.

## Waiting for a peer (I check only the fix diff)
- **Rules 405k** (c4406fc40d): pass done, CHANGES (10 items: states read as fine that are not). New head on the corrected 405c: check the diff.
- **Rules 405c with IP PeriodStanding** (37fcbddfa0): both passes done, CHANGES (tests, a guard, two texts; production right); one new head coming, check only the diff. Branches on top merge it in.
- **Rules 405b part 1** (b5a10e2ea5): both passes done, combined list of 13 and three rulings sent; one new head coming.
- **Rules 412 #4480: AGREE at 79a44be03a** once its job logs are clean and the publish size is stated; owner go in their session. Reminder table `-Apply`: owner go here. #4473 (two passes) after a rebase on it.
- **ebilling #4470 MERGED** ca078b4984 (= approved head, logs clean). Rate card role step after build 97 is live, on the owner go here.
- **IP DEF-40 (c): AGREE at 2a809ac574, all conditions met**; merge on the owner go in the IP session. Securing `sprk_stageid` only after a build with it runs on dev, on the owner go here.
- **IP test fix b87c2d4af2**: AGREE; to be merged into the 405c fix head.
- **Word-add-in 166:** step 1 merged (below; compare the filing route times at the build 97 gate; untested hand-ons #4485). Step 2 (two passes) and the task 165 guard line to come.
- **MERGED for build 97:** onboarding 4d-1 8cfee13198 and 4d-2 1ac46faa10 (#4486); ebilling #4460 603949dc89; rules readers #4487 c76d5cd3de and #4490 4e04483487 (live before the IP module); word-add-in 166 step 1 #4488 1411adf3a6; ebilling #4470 ca078b4984. Build 97 = deploy/build96 + master from ca078b4984: read the master job logs first, cut it when a review slot is free, full suites.

## AGREED, waiting for their merge (owner's go in their session)
intake #4463 at 5d6fabbd80 (PR text edited first; send the SHA); rules #4476 at 4a02acc016 (documents only); IP history slice 1 at 6c132b846e; IP base-date check 50fc70db1b; IP import batch links 347c180f01; IP 064c-1 at 4a779bcf70; IP renewal key removal 79eb74373c; IP 064h deac7d978c; rules switch e13650f4dc.

## Designs agreed, builds coming
- **Rules:** 405s (two passes on s1 and s2, one on s3); 405k (one for slices 1, 3, 4; two for 5, 6, 6a, 7); 405h (two); 405m, 405n, 405o, 405q, 405r; 405u confirm a held renewal (short shape first, then two, after 405n); 405v calendar check in the validator plus held dates (shape of the second half first; after 405t); 405w office time zones (one, after 405n; six conditions in decisions.md); 408b B1 (two); 412 routes PR #4473 (two). Claim-holder commit after the 405c check; deleted-Task findings task before the switch; source Action delete behaviour (owner asked in rules session, live step here). #4479 is no longer needed for Cancelled (it stays inactive).
- **IP:** field-security script (one); 064c-2 to -4; 064g-2; 064f; history slice 4 (two); a one-row read in `IpRenewalHistorySource` (small diff, after the slice 2 passes); unknown scope d40cc98243 + office zone bf6c226611 (stacked, ip-r1/renewal-office-zone; `rzone.diff`): one pass together after history slice 2, waits for full suites and size on bf6c226611; date slices 1 (two) and 2 (one); DEF-46 and DEF-47 short shapes.
- **Onboarding:** 4d-3, 4d-4 (two each); 4e owner derivation; 4f; task 049 script (two).
- **Others:** intake #4439 shape, #4478; ebilling #4465 PR (one).
- **Mine:** check whether one Spaarke administration role needs its environment-variable rights (private note `uac-r2-envvar-role-followup.md`); one design for #4449 and #4471 (bulk rows and the External-team pass), before rules task 415, after onboarding's DEV trial numbers. DELETE design (after question 2): Core User holds Delete at Deep on 63 tables incl. matter, project, event, to-do, document. If its own role: new role with Delete on the business tables, Delete off Core User except personal rows (pins, own to-dos) and upload clean-up; the grid shows Delete only to people who hold it; confirmation names what goes with the record; repo change, guard test, two passes, live step on the owner go. Inventory in decisions.md.

## Build 96 candidate: READY
677b7e8079 (`C:/wtdep96`, branch deploy/build96 = live 95 + master 16f9b560a2): #4420, #4424, #4427, #4434, #4438, #4429, #4462, #4443, #4437. Builds clean; ArchTests 3,685/0; unit 69,758 pass, 3 load time-outs that pass alone. Owner-team script dry run clean: one unit needs its declared Read list completed (three tables, a team with no members). Rate card rights checked read-only: fine. DEV is free (rules 414 load finished 20:45 UTC). At the gate, check by name that `Rules:IpRenewals:Enabled` is absent or off, and compare Dataverse p95 with normal (a 430 ms peak was seen after the load).

## Live steps that need the owner's go here, when ready
Owner-team script; build 96; rate card role; IP AppendTo grant on closed reasons; renewal key removal plus field security (`-Verify` proves Read on stage, lifecycle and closed reason for the application, IP User and IP Administrator); IP batch links and audit steps; 405k table role settings; 405h seal column, grants, start variable; 405s reason column; onboarding batch columns, creator probe, `sprk_communication` Create and the pacing trial; `Rules:IpRenewals:Enabled` (all SWITCH-ON rows in decisions.md first); the read-only renewal live checks IP asks for after slice 2 merges; any Delete-right change.

## Deploy procedure
BEFORE notices → t0 to a scratchpad file → background, from `C:/wtdep96`, node on PATH: `pwsh -NoProfile -ExecutionPolicy Bypass -File scripts/Deploy-BffApi.ps1 -Environment dev -AppServiceName spaarke-bff-dev -ResourceGroupName rg-spaarke-dev` → "Application started" after t0 in App Insights (appId 6a76b012-46d9-412f-b4ab-4905658a9559) → LIVE notices → background sleep 1700, then `projects/unified-access-control-r2/notes/gate-bff-dev.ps1 -Start <ISO>` → compare with the baseline → GATE notices → record.

**Gate baseline noise:** SECURE-CENSUS warnings 24–48 per 30 min; start-up Redis timeout; Organization.svc 500 (~1); incoming-webhook 401 ~2/day; anonymous GET / and robots 401; #2197 403 by-analysis; #3005 triggerphrases fault; sprk_externalrecordaccesses 400 (~20/day); RetrievePrincipalAccess 404. A restart overlaps old and new process ~20 s.

## Notice list
**BEFORE / LIVE / GATE:** ebilling local_30cf05b5-ae55-4588-9fbb-b39b1093d5f6; contracts-r2 local_4b9e6f54-af11-4f41-854e-60f66968649b; field-mapping local_ea19e2cc-fbe1-4041-ac63-449ed8cccf6b; `word-add-in-r1` by name; intake local_2df7a54d-6642-484c-b142-188761c4df4e; ai-consolidation local_f1dc2d00-b5fb-4521-a8b0-dc3eca6ef66f; rules-engine local_4d54f7e0-1205-4439-b10a-98168ef2752f; messaging-r4 local_200a8a1d-f1a7-42d0-8e6b-76cf53c42dca; ontology local_b4304758-3423-4111-9df5-9f6286f31743; ip-module local_81160a7a-39e8-4363-82bb-3c1491cfb17d; onboarding local_88c89de6-2882-460f-aa55-f624cc20a6fd. **GATE only:** provisioning local_c07833dc-a83d-4b31-af51-ec9ad3fd594f. **Task sessions:** rules 412 local_52bf83b9-7ac4-4740-9c89-e8672c8ec736; rules 414 local_40bb426b-9bac-41c2-a50a-b7093d6ec210; rules 409c/408b local_864c1c8b-d082-4476-ab70-226d6b6a85c0.

## Older items
ACME B consent; #4183; #4187; Console deploy for #4271; Miss sweep off until rules 700/702; `ContractAgents__EngineOperations__Enabled` needs the owner's go; the temporary DEV test role (ebilling) stays until the Procedure test is done. IP module merge conditions and the full renewal switch-on list: decisions.md and the shared notes folder.

## Worktrees
`C:/wtdep95` (live), `C:/wtdep94` (rollback), `C:/wtdep96` (candidate). Removable with Remove-WorktreeSafe: `C:/wtam`, `C:/wtdep90` to `C:/wtdep93`. Scratchpad exports `r064c1*`, `r4d1*`, `r4463*`, `rowid*`, `r166*`, `rdef40c*`, `r4460*`, `r4d2*`, `r4487*`, `r405b-p*` can go once nothing refers to them.

## Leave alone
Untracked 0-byte DirectMessageParticipantSharesTests.cs; stash e7cf90513a; `C:\wtD\scripts\logs\`; C:/wtrib RibbonDiff.xml; uncommitted `.claude/agent-memory/researcher/*`; peers' worktrees.
