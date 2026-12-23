# Current Task State — `unified-access-control-r2`

> **Format:** CURRENT state only; rewrite at each checkpoint, keep ≤ 10 KB. Standing rules: project `CLAUDE.md`. Every ruling: `notes/decisions.md`.

> **Last Updated**: 2026-12-22 night (uac-r2). **LIVE 95 e78fd50b83** (started 2026-12-22T15:40:53Z; GATE PASS). Rollback = 94 (68a98ce725). Nothing on DEV has changed since.
>
> **Environment:** az device-code sign-in, subscription 484bc857 (dev). Prepend `C:\nvm\v22.18.0` to PATH for every commit (husky). Never `--no-verify`. Scratchpad: `C:/Users/ralph/AppData/Local/Temp/claude/s/848510169873/scratchpad`.

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|---|---|
| **Mode** | Wrap-up, extended. uac-r2 is the access gate for peers and runs EVERY dev BFF deploy and dev BFF setting change. A live action needs the owner's go IN THIS SESSION for an exact SHA; a relayed go is not a go (design decisions may be relayed). At most 2 agents; Opus; two passes for auth. Don't merge other sessions' PRs. |
| **Owner questions (open; repeat all three in every closing message)** | (1) Run the owner-team script `-Apply` on DEV, then deploy build 96 at 677b7e8079? (2) What a user does with an event made by mistake: cancel but keep active (recommended) / cancel and inactive as today / ask an administrator. (3) Make the GitHub repository private? (recommended yes; first check what depends on it being public.) |
| **NEXT ACTION** | Wait for the two running agents and for peer heads (tables below). On the owner's go for (1): from `C:/wtdep96` run `scripts/Set-CustomerOwnerTeams.ps1 -EnvironmentUrl https://spaarkedev1.crm.dynamics.com -CustomerBusinessUnitName "Spaarke Business Unit 1" -Apply`, then `-Verify`; only if that is clean, deploy (procedure below). |
| **Uncommitted, not mine to touch** | See "Leave alone". |

## Agents running (2 of 2)
- Rules 405c with IP PeriodStanding, pass 2 (tests, planner): RUNNING beside pass 1. Send both together.

## Review queue, in order
1. **Rules 405b part 1**: both passes done, CHANGES sent (combined list). Next: check only the diff from b5a10e2ea5. Then **405b part 2** on that new head: two passes (not at f6fcbe6037).
2. **Rules 405c with IP PeriodStanding**, 37fcbddfa0 (contains IP 52ed27911a; export `r405cc`, `r405c-rules.diff`, `r405c-ip.diff`): two passes on this one head; start with DoNotRenewExecutionTests.RealStanding.cs.
3. **Rules 412 #4480**, 2a12e73c7d, base 6cca022eba (export `r4480`, `r4480.diff`): two passes (job logs read, clean). Look at the notice-group guard, the not-yet-live table list, the resolver merge.
4. **ebilling #4470**, d61a28b55f (export `r4470`): one pass, incl. H11c, the workflow line, and Write on the Procedure when adding a version.
5. **Rules 405k**, 37fcbddfa0..c4406fc40d (`r405k.diff`, export still to make): one pass after 405c. Look at: a passed due Task leaving the period to its grace Task; contradicts_payment; a mismatched seal; the two lower instruction levels in the fingerprint. Also check the 405k fixtures of #4487 against c4406fc40d.
6. **IP W3 expected row state**, 37fcbddfa0..11370648dc on `ip-r1/renewal-row-state` (`rrowstate.diff`, export still to make): read by me, no objection; one pass after 405c, beside 405k. Look at a create that committed but lost its answer on the final delivery, and the handler read failure. Result to local_81160a7a.
7. **Rules 405i**, 37fcbddfa0..4ac972c75b (`r405i.diff`): source read, no objection; one pass after 405c, same agent as 405k. Not urgent.
8. **Rules 405f** (0d43e5b195..54c519af22, `r405f.diff`): one pass after 405k and 405i. **Second reader PR #4490: AGREE at 7893315c85** (read by me; its job logs are clean). **#4487: AGREE at 7f1789af87.** Merge #4487 then #4490 on the owner go in their session; build 97 needs both. 
9. **IP renewal history slice 2**, c9e480adf9..ef5f016c61 (`rhist2.diff`, branch ip-r1/renewal-history, holds row state and slice 1): TWO passes, after 405c and the row state pass. Look at W3 order, W5 judging only its own row, the one Or query. Result to local_81160a7a.
- Rules 405c with IP PeriodStanding, 37fcbddfa0, pass 1 (production code): RUNNING. Hold for pass 2; both to local_4d54f7e0, IP part also to local_81160a7a.
- **CI WARNING:** the "Full Unit Tests (Debug)" jobs are ADVISORY: they show SUCCESS even when tests fail (seen on #4460). Read each job LOG for "Failed!" before any CI claim. Logs read and clean: #4463, #4480, #4443, #4437; only #4460 fails.

## Waiting for a peer (I check only the fix diff)
- Onboarding 4d-2 #4486 MERGED 1ac46faa10 (build 97).
- **ebilling #4460: AGREE at 95efdac473** once its server test job logs show no "Failed!" (they send a line); merge on the owner go in their session; build 97.
- **IP DEF-40 (c): AGREE at 2a809ac574** once its full unit run, ArchTests and size are in. Securing `sprk_stageid` only after a build with it runs on dev, on the owner go here. DEF-48 (read time-outs) before the first customer.
- **Word-add-in 166 step 1:** AGREE at 3b43d6dbfd; PR, then merge on the owner go in their session (build 97; compare the filing route times at that gate). Step 2 (two passes) and the task 165 guard line to come.
- **IP:** full suites for 6c132b846e; size delta for 52ed27911a.

## AGREED, waiting for their merge (owner's go in their session)
intake #4463 at 5d6fabbd80 (PR text edited first; send the SHA); rules #4476 at 19008bed15; IP history slice 1 at 6c132b846e; IP base-date check 50fc70db1b; IP import batch links 347c180f01; IP 064c-1 at 4a779bcf70; IP renewal key removal 79eb74373c; IP 064h deac7d978c; rules switch e13650f4dc. Onboarding 4d-1 is MERGED (8cfee13198, build 97).

## Designs agreed, builds coming
- **Rules:** 405s (two passes on s1 and s2, one on s3); 405k (one for slices 1, 3, 4; two for 5, 6, 6a, 7); 405h (two); 405m, 405n, 405o, 405q, 405r; 408b B1 (two); 412 routes PR #4473 (two). #4479 (four checks on the state code) must be live before "Cancelled" becomes active; tell rules-engine-r1 the owner's decision on question 2.
- **IP:** field-security script (one); 064c-2 to -4; 064g-2; 064f; history slices 2 (two) and 4 (two); date slices 1 (two) and 2 (one); DEF-46 and DEF-47 short shapes.
- **Onboarding:** 4d-2 (one pass, with the "rules incomplete" gate); 4d-3, 4d-4 (two each); 4e owner derivation; 4f; task 049 script (two).
- **Others:** intake #4439 shape, #4478; ebilling #4465 PR (one).
- **Mine:** one design for #4449 and #4471 (bulk rows and the External-team pass), before rules task 415, after onboarding's DEV trial numbers. If question 2 = keep active: search the rest of the BFF, client, views and jobs for state-code checks first. After question 2: write the exact Delete role change (inventory in decisions.md). DECIDED: only administrators delete records; records are generally not set inactive.

## Build 96 candidate: READY
677b7e8079 (`C:/wtdep96`, branch deploy/build96 = live 95 + master 16f9b560a2): #4420, #4424, #4427, #4434, #4438, #4429, #4462, #4443, #4437. Builds clean; ArchTests 3,685/0; unit 69,758 pass, 3 load time-outs that pass alone. Owner-team script dry run clean: one unit needs its declared Read list completed (three tables, a team with no members). Rate card rights checked read-only: fine. DEV is free (rules 414 load finished 20:45 UTC). At the gate, check by name that `Rules:IpRenewals:Enabled` is absent or off, and compare Dataverse p95 with normal (a 430 ms peak was seen after the load).

## Live steps that need the owner's go here, when ready
Owner-team script; build 96; rate card role; IP AppendTo grant on closed reasons; renewal key removal plus field security (`-Verify` proves Read on stage, lifecycle and closed reason for the application, IP User and IP Administrator); IP batch links and audit steps; 405k table role settings; 405h seal column, grants, start variable; 405s reason column; onboarding batch columns, creator probe, `sprk_communication` Create and the pacing trial; `Rules:IpRenewals:Enabled`; any Delete-right change.

## Deploy procedure
BEFORE notices → t0 to a scratchpad file → background, from `C:/wtdep96`, node on PATH: `pwsh -NoProfile -ExecutionPolicy Bypass -File scripts/Deploy-BffApi.ps1 -Environment dev -AppServiceName spaarke-bff-dev -ResourceGroupName rg-spaarke-dev` → "Application started" after t0 in App Insights (appId 6a76b012-46d9-412f-b4ab-4905658a9559) → LIVE notices → background sleep 1700, then `projects/unified-access-control-r2/notes/gate-bff-dev.ps1 -Start <ISO>` → compare with the baseline → GATE notices → record.

**Gate baseline noise:** SECURE-CENSUS warnings 24–48 per 30 min; start-up Redis timeout; Organization.svc 500 (~1); incoming-webhook 401 ~2/day; anonymous GET / and robots 401; #2197 403 by-analysis; #3005 triggerphrases fault; sprk_externalrecordaccesses 400 (~20/day); RetrievePrincipalAccess 404. A restart overlaps old and new process ~20 s.

## Notice list
**BEFORE / LIVE / GATE:** ebilling local_30cf05b5-ae55-4588-9fbb-b39b1093d5f6; contracts-r2 local_4b9e6f54-af11-4f41-854e-60f66968649b; field-mapping local_ea19e2cc-fbe1-4041-ac63-449ed8cccf6b; `word-add-in-r1` by name; intake local_2df7a54d-6642-484c-b142-188761c4df4e; ai-consolidation local_f1dc2d00-b5fb-4521-a8b0-dc3eca6ef66f; rules-engine local_4d54f7e0-1205-4439-b10a-98168ef2752f; messaging-r4 local_200a8a1d-f1a7-42d0-8e6b-76cf53c42dca; ontology local_b4304758-3423-4111-9df5-9f6286f31743; ip-module local_81160a7a-39e8-4363-82bb-3c1491cfb17d; onboarding local_88c89de6-2882-460f-aa55-f624cc20a6fd. **GATE only:** provisioning local_c07833dc-a83d-4b31-af51-ec9ad3fd594f. **Task sessions:** rules 412 local_52bf83b9-7ac4-4740-9c89-e8672c8ec736; rules 414 local_40bb426b-9bac-41c2-a50a-b7093d6ec210; rules 409c/408b local_864c1c8b-d082-4476-ab70-226d6b6a85c0.

## Older items
ACME B consent; #4183; #4187; Console deploy for #4271; Miss sweep off until rules 700/702; `ContractAgents__EngineOperations__Enabled` needs the owner's go; the temporary DEV test role (ebilling) stays until the Procedure test is done. IP module merge conditions and the full renewal switch-on list: decisions.md and the shared notes folder.

## Worktrees
`C:/wtdep95` (live), `C:/wtdep94` (rollback), `C:/wtdep96` (candidate). Removable with Remove-WorktreeSafe: `C:/wtam`, `C:/wtdep90` to `C:/wtdep93`. Scratchpad exports `r064c1*`, `r4d1*`, `r4463*`, `rowid*` can go.

## Leave alone
Untracked 0-byte DirectMessageParticipantSharesTests.cs; stash e7cf90513a; `C:\wtD\scripts\logs\`; C:/wtrib RibbonDiff.xml; uncommitted `.claude/agent-memory/researcher/*`; peers' worktrees.
