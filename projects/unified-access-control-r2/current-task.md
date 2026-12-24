# Current Task State — `unified-access-control-r2`

> **Format:** CURRENT state only; rewrite at each checkpoint, keep ≤ 10 KB. Standing rules: project `CLAUDE.md`. Every ruling: `notes/decisions.md`.

> **Last Updated**: 2026-12-24 (uac-r2). **LIVE 100 437893234b** (started 2026-12-24T05:28:30Z; watch passed). The Console follows. Rollback is with the coordinator.
>
> **Environment:** az device-code sign-in, subscription 484bc857 (dev). Prepend `C:\nvm\v22.18.0` to PATH for every commit (husky). Never `--no-verify`. Scratchpad S = `C:/Users/ralph/AppData/Local/Temp/claude/s/848510169873/scratchpad`. PC busy: pushes can time out.

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|---|---|
| **Mode** | Wrap-up. uac-r2 is the access gate for peers. **DEPLOYS: only the Release coordinator (local_3e41986c-c4c9-45e5-8384-395a824ad1c3) since 2026-12-23; send requesters there.** Any other live action needs the owner's go IN THIS SESSION for an exact SHA; a relayed go is not a go (design decisions may be relayed). At most 2 agents; Opus; two passes for auth. Each session merges its own PRs (owner 2026-12-23); |
| **Owner, 2026-12-23, this session** | Goes used: build 97, #4511, event column; "1. Yes add the permissions 2. Yes those pr merges should be pushed" (rate card role DONE, changed 3, -Verify PASS; #4500 and #4518 MERGED by the autonomy session). Standing: the Delete right in the roles decides; project sessions merge without asking when checks are green and my AGREE stands.  |
| **NEXT ACTION** | **405n part 2: NOT YET** at 2da9c22619; six fixes sent to rules (N/405n-part2-uac-r2-answer-2026-12-24.md). Next there: one scoped check of the fixes. **No open owner question.** Renewal table steps and the creator column lock DONE on DEV, verified. #4612, #4614 on master. #4619 AGREED 9dce62a414 (+1 test). C-fix shape of 405n ruled (decisions.md). NEXT, mine: private note `uac-r2-unfiled-message-owner-followup.md` (design, two passes). Field-security locks wait for the IP branch on master and live. Owner 2026-12-24: role on one DEV account stays (No, do not ask again); rule simulation column lock DONE. Slice 5a form step: ask when rules sends the master SHA. Onboarding 4d-4 design AGREED (PR 1 one pass, PR 2 two, PR 3 one). **Heads to come:** onboarding 4e-2 AGREE a4ed5e3b2d; IP R1a LANDED 1371b6ef22; R1b LANDED 8180d658d1; filter LANDED 8e1189726a; R2 LANDED 6596aa3184; IP family values, replaces the marks (one Opus pass plus mine), DEF-31, renewal corrections v2.3 (two per part), rules 405n part 2 (two), 405d design note, 414f note difference (#4585); #4228 before the next SpaarkeMaster release; #4559 on hold, compare at the final head. **Merge commits to compare:** none open. **Build 100:** the coordinator (local_3e41986c) sends the watch result (#4530 codes, email timing). Ebilling sends the browser checks of #4570. **ACME:** checks accepted; next the SpaarkeMaster release PR (one pass). Mine: the Delete helper's check as an ordinary user; #4530; private note `uac-r2-unknown-outcome-followup.md`. |
| **Closed** | Repository stays PUBLIC; Cancelled stays inactive; permitted users may delete; deleting an Action deletes its Tasks after a warning ("Delete both"). |

## Agents running (0 of 2)
- None. mcp-r3 #4566 (local_9eb81da0-c2c0-47c5-875c-c97aeb3c234f): CHANGES sent at 2ae95ce0c3; the new head comes, I check only its diff.

## Review queue, in order
- Rules #4535 (414a) MERGED b98af7b13f; 414b = #4555: AGREED c1db2b1570, they merge on clean CI (local_40bb426b).
- Messaging #4501 = PR #4549 MERGED 095fe54491; build 98 list.
- IP renewal landing LANDED 34f916883f. Last changed by: the DEV column step needs the owner's go and the full dry run first (local_81160a7a).
- Rules #4525 (reminder routes): AGREED 528f621c4e; they merge when CI is clean (local_52bf83b9), then on the build 98 list.
- Rules #4523 (408b B1) LANDED on the IP branch; its deploy condition is met. A build with this branch still needs IP's live steps and a master merge I read.
- Ebilling #4506: AGREED 2ebfab18fc; they merge when CI is clean (local_30cf05b5), then on the build 98 list; Procedures page after build 98 on the owner's go.
- Intake #4534: MERGED 28fa3ef6a6. Both pages are live on dev; the BFF part comes with build 98.
- Rules 405n part 1 LANDED 56b00c6822. 405h s2-4 LANDED 35ed3f5edb. Next: 405n part 2 (two).

## Merge heads AGREED, to land on the IP branch in this order
LANDED: 405c, 408b B1, and 405k, 405i/405t, 405f (09f5948f53). Renewal landing 34f916883f landed; 405n part 1 56b00c6822. Carry-over: the landed head may differ only under `projects/spaarke-ip-module-r1/`, except `notes/ip-fact-contract-v1.md`.

**Build 98 = master only, after #4397 is merged** (AGREED d94284fa5d; waits for clean CI and the owner go in their session). **On master for build 98:** #4511, #4513, #4510, #4499, #4480, #4463, #4450, #4515 (27419ebfea), #4507 (3ed811071d), #4517 (4d712c2711, docs), #4540 (7b0c8f9add), #4535 (b98af7b13f); #4521 has no server code. Provisioning #4519 MERGED 4f5ee86141.

**CI rule:** since #4518 (e36ae2fda5) read the unit-test verdict in Router; "no verdict" is not a pass. For older CI runs read each "Full Unit Tests" job LOG for "Failed!". PRs on the IP branch have no CI.

## Waiting for a peer (I check only the fix diff)
- IP history slice 2: content AGREE at 2e8cea7b76; final head after 405c and 023114ad53 are merged in, then compare the merge, full suites, ArchTests, size.

## AGREED, waiting for their merge (owner's go in their session)
rules script id lines 309a554240; one merge of master on the IP branch as its own commit (11 conflicts, I read each); IP closing role LANDED on the IP branch 56d708c310 (live after DEF-40); IP row state 023114ad53; IP scope, zone and lease bce6068888 (follow-up read); IP 064c-1 4a779bcf70; IP renewal key removal 79eb74373c; IP 064h deac7d978c; rules switch e13650f4dc.

## Designs agreed, builds coming
- **Rules:** 405s (two on s1 and s2, one on s3); 405k later slices; 405m, 405o, 405q, 405r; 405u (short shape, two); 405v (shape of the second half first); 405w (one, six conditions); deleted-Task findings task before the switch; 414 to 416 re-plan as a separate job (short shape first; storage of result rows goes to the owner through me).
- **IP:** `sprk_localfields` shape; 064c-2 to -4; 064g-2; 064f; history slice 4 (two); one-row read in `IpRenewalHistorySource`; date slices 1 (two) and 2 (one); DEF-46 to 48 short shapes.
- **Onboarding:** 4d-4 (two); 4e; 4f; task 049 script (two).
- **Others:** word-add-in 165 guard line, 169 design ANSWERED (two passes if built); intake #4439 shape, #4478; ebilling ISS-083 #4465 (one; delete of a Draft card and overlapping publishes); provisioning #4203 item 2 (one; design agreed).
- **Mine:** #4530 (log Dataverse's error on a refused share write); (a) DELETE design, draft in `notes/delete-offered-to-holders-design.md`, request form proven on dev, next the check as an ordinary user, then the helper: the grid shows Delete only to holders; plus "delete an Action with its Tasks" (Restrict on `sprk_event_sourceaction`, one BFF delete as the person in one transaction, refused while a later Action hangs on it, no count of unseen rows; grid, Assistant tool, external route). Two passes, live step on the owner go. (b) one design for #4449 and #4471 before rules 415. (c) private note `uac-r2-envvar-role-followup.md`.

## Live steps that need the owner's go here, when ready
IP last-changed-by column and audit setting (dry run first); `sprk_stageid` security (after a build with 7be44e7caf); IP AppendTo grant; renewal key removal plus field security; IP batch links and audit steps; 405k table role settings; 405h start of sealing; 405s reason column; reminder table `-Apply`; source Action delete behaviour; onboarding batch columns, creator probe, `sprk_communication` Create, pacing trial; read-only renewal live checks; `Rules:IpRenewals:Enabled` (all SWITCH-ON rows first); any Delete-right change.

## Deploys
Handed over to the release coordinator (`docs/procedures/release-coordination.md`). Gate query: `notes/gate-bff-dev.ps1 -Start <ISO>`. Baseline at 97: p95 124 ms; filing change 19-22 s, 238 calls; email save 16.5 s, 64 calls; 245 settings.

**Gate baseline noise:** SECURE-CENSUS warnings 24–48 per 30 min; start-up Redis timeout; HttpClient 15 s timeout a few times a day; Organization.svc 500 (~1); incoming-webhook 401 ~2/day; anonymous GET / and robots 401; #2197 403 by-analysis; #3005 triggerphrases fault; sprk_externalrecordaccesses 400 (~20/day); RetrievePrincipalAccess 404. A restart overlaps old and new process ~20 s.

## Notice list
**BEFORE / LIVE / GATE:** ebilling local_30cf05b5-ae55-4588-9fbb-b39b1093d5f6; contracts-r2 local_4b9e6f54-af11-4f41-854e-60f66968649b; field-mapping local_ea19e2cc-fbe1-4041-ac63-449ed8cccf6b; word-add-in local_d857e298-8a0c-4815-ae17-ca7e087eafa3; intake local_2df7a54d-6642-484c-b142-188761c4df4e; ai-consolidation local_f1dc2d00-b5fb-4521-a8b0-dc3eca6ef66f; rules-engine local_4d54f7e0-1205-4439-b10a-98168ef2752f; messaging-r4 local_200a8a1d-f1a7-42d0-8e6b-76cf53c42dca; ontology local_b4304758-3423-4111-9df5-9f6286f31743; ip-module local_81160a7a-39e8-4363-82bb-3c1491cfb17d; onboarding local_88c89de6-2882-460f-aa55-f624cc20a6fd; rules 414 local_40bb426b-9bac-41c2-a50a-b7093d6ec210. **GATE only:** provisioning local_c07833dc-a83d-4b31-af51-ec9ad3fd594f. **Task sessions:** rules 412 local_52bf83b9-7ac4-4740-9c89-e8672c8ec736; rules 409c/408b local_864c1c8b-d082-4476-ab70-226d6b6a85c0.

## Older items
ACME B consent; #4183; #4187; Console deploy for #4271; Miss sweep off until rules 700/702; `ContractAgents__EngineOperations__Enabled` needs the owner's go; the temporary DEV test role stays until the rate check on the new Procedures page (after build 98 and the page); removal on the owner's go.

## Worktrees and leave alone
`C:/wtdep97` (live), `C:/wtdep96` (rollback), `C:/wtdep95`, `C:/wtdep94`. `C:/wt405h`, `C:/wtflk`: removable with the safe script. Older wtdep50-77 hold commits only on this PC: ask before removing. Leave: untracked 0-byte DirectMessageParticipantSharesTests.cs; stash e7cf90513a; `C:\wtD\scripts\logs\`; C:/wtrib RibbonDiff.xml; uncommitted `.claude/agent-memory/researcher/*`; peers' worktrees.
