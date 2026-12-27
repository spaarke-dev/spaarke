# Current Task State — `unified-access-control-r2`

> **Format:** CURRENT state only; rewrite at each checkpoint, keep ≤ 10 KB. Standing rules: project `CLAUDE.md`. Every ruling: `notes/decisions.md`.

> **Last Updated**: 2026-12-27 (uac-r2). **LIVE on dev: build 2b996221531eb760c26e99e8739e8c75801cedcb** (IP module; sealing started 2026-12-27T01:58:50Z; NO rollback to 102 or older). Deploys are with the Release coordinator.
>
> **Environment:** az device-code sign-in, subscription 484bc857 (dev). Prepend `C:\nvm\v22.18.0` to PATH for every commit (husky). Never `--no-verify`. Scratchpad S = `C:/Users/ralph/AppData/Local/Temp/claude/s/848510169873/scratchpad`. PC busy: pushes can time out.

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|---|---|
| **Mode** | Wrap-up. uac-r2 is the access gate for peers: read, answer AGREE or findings at a full SHA, record in `decisions.md`. **DEPLOYS: only the Release coordinator (local_3e41986c-c4c9-45e5-8384-395a824ad1c3).** Any other live action needs the owner's go IN THIS SESSION for an exact SHA; a relayed go is not a go (design decisions may be relayed). At most 2 agents; Opus; two passes for auth. Each session merges its own PRs with my AGREE and clean checks. |
| **Owner questions** | OPEN since 2026-12-27: lock access permission and secure flag on IP rights and families on DEV now, or not now? LATER, own questions: right status lock, slice 5a form step (web resource is live), onboarding's batch columns. |
| **NEXT ACTION** | (1) ON THE OWNER'S YES: from S/lck (export of 2b99622153, `dry.ps1` shows the parameters) `Set-AccessMarkerFieldSecurity.ps1 -BffOmitsMarkersFromCallerCreates -Apply`, then `Set-SecureFlagFieldSecurity.ps1 -ClientNoLongerWritesFlag -Apply`, one after the other, each then `-Verify` = 0. `Set-IpFieldSecurity -Target IpRightStatus` waits for the Ontology writer's IP profile on DEV (IP prepares). (1b) PR 4748 (mine, C:/wt/uacsend): Opus review, green CI, merge, remove worktree. (1c) PR 4746 (intake): Opus pass at dcf41d27d3 running; then a second pass, the new one-commit head, AGREE or findings. (2) rules 405ad 1-5b: landed as b1483f4290 (IP branch); next 5c with its own head, second Opus pass on the whole before any switch. (3) System alerts (local_734d80f5): rights on `sprk_systemalert` AGREED with conditions; expect merged SHA and dry-run list, then ask the owner. (4) Agreed designs, code expected: IP PCT slices 1-4 (two passes), 064c-4, DEF-61 design; onboarding 035 BFF answer (own PR), then fallback team; rules 500b slice 2b, 408b-2, 405ad 5c. (5) Pass 2b on b1483f4290 DONE, findings in N/pass-2b-uac-r2-findings-2026-12-27.md; expect one joint head from IP + rules: read the fix diff + the parts not read. (6) Provisioning: exact BFF SHA and ACME results. |

## Next dev build (first with the IP module), order
The Release coordinator holds it. Before: the look clean, the IP step verified. At the gate it sends the SHA: I read it and ask the owner for the start of sealing. Quiet time from its BEFORE to its END notice: no rules release import, no close of an engine Task, no IP change that raises (the owner and test users can do these in the app: say so in the question; DEV's synthetic portfolio is on). After the deploy: `-Verify` (part 1 PASS), count `sprk_events` with `sprk_source eq 5` created since the deploy (a row without a seal: stop, tell rules), then `Deploy-RulesEventSchema.ps1 -RecordSealStart -EnvironmentUrl https://spaarkedev1.crm.dynamics.com` from the deployed SHA (no dry run exists), again (ALREADY RECORDED), `-Verify` parts 1 and 2 PASS; report to the coordinator and rules. IP column field security only after the END notice.

## Awaited
1. **Onboarding** (local_88c89de6): PR 4695 agreed 6692b9cbc1. The bulk load refuses IP tables until a rule exists. Then live steps on DEV (merged SHA, dry-run list, members: owner's go here). Later 042 (second pass, with 047's role), 031, 034, 037, 062, 063.
2. **IP** (local_81160a7a): pass 2b on the joined head; PR 4711 agreed 33c176ba79; 405ah agreed (`405ah-uac-r2-answer-2-` and `-3-2026-12-26.md`, shared notes), L1 to L3 confirmed, D, C1, C2 may start; the slice routine close + reopening comes to me before the chain; contract change for lapse slice A before code.
3. **Rules** (local_4d54f7e0): joined slices landed on the IP branch d0725e05f9; 405aj; solution source for the five 405h slice 6 columns, then its live step (owner's go, `-WhatIf` list); 405ad (two passes); 405ah slices; lapse slices A to H.
4. **Rules 408b** (local_864c1c8b): PR 4712 agreed 48acf2a16c on clean checks; 501 = PR 4716 agreed 6f5a82cd5f on clean checks; 500b code (design agreed, two passes, three conditions of 2026-12-26 in decisions.md; payload column secured first, owner's go); 408b-2: new count of Action types without the save button goes to the owner through rules.
5. **Rules 414** (local_40bb426b): PR 4707 agreed 57c41cdb5c; 511; 414c to f (two passes for c, e, f).
6. **Field mapping** (local_ea19e2cc): PR 4715, see NEXT ACTION.
7. **CI** (local_2bd1e4d1): PR 4709 merged 960e389442.
8. **System alerts** (#4688): code of step 1 after the owner's answers. **Messaging** (local_200a8a1d): live look with test users; #4678 later. **Provisioning** (local_c07833dc): ACME run order and BFF SHA; SpaarkeMaster 1.6.0.0 (nobody gets an IP role at a customer on it alone).

**Rules for reading:** a clean master merge keeps an AGREE, a conflict comes back. IP branch carry-over: the landed head may differ only under `projects/spaarke-ip-module-r1/`, except `notes/ip-fact-contract-v1.md`. CI: read the unit-test verdict in Router; "no verdict" is not a pass. PRs on the IP branch have no full CI: complete local runs.

## AGREED earlier, waiting in their sessions
Rules script id lines 309a554240; IP closing role 56d708c310 (live after DEF-40); IP 064c-1 4a779bcf70; renewal key removal 79eb74373c; IP 064h deac7d978c; rules switch e13650f4dc.

## Designs agreed, builds coming
- **Rules:** 405s (two on s1 and s2, one on s3); 405k later slices; 405m, 405o, 405q, 405r; 405u (short shape, two); 405v (shape of the second half first); 405w (one, six conditions); deleted-Task findings task before the switch; 414 to 416 re-plan as a separate job (short shape first; storage of result rows goes to the owner through me).
- **IP:** `sprk_localfields` shape; 064c-2 to -4; 064g-2; 064f; history slice 4 (two); one-row read in `IpRenewalHistorySource`; date slices 1 (two) and 2 (one); DEF-46 to 48 short shapes.
- **Onboarding:** 4d-4 (two); 4e; 4f.
- **Others:** word-add-in 165 guard line, 169 design ANSWERED (two passes if built); intake #4439 shape, #4478; ebilling ISS-083 #4465 (one; delete of a Draft card and overlapping publishes); provisioning #4203 item 2 (one; design agreed).
- **Mine:** #4530 (log Dataverse's error on a refused share write); (a) DELETE design, draft in `notes/delete-offered-to-holders-design.md`, request form proven on dev, next the check as an ordinary user, then the helper: the grid shows Delete only to holders; plus "delete an Action with its Tasks" (Restrict on `sprk_event_sourceaction`, one BFF delete as the person in one transaction, refused while a later Action hangs on it, no count of unseen rows; grid, Assistant tool, external route). Two passes, live step on the owner go. (b) one design for #4449 and #4471 before rules 415. (c) private note `uac-r2-envvar-role-followup.md`.

## Live steps that need the owner's go here, when ready
`sprk_stageid` security (after a build with 7be44e7caf); IP AppendTo grant; renewal key removal plus field security; IP batch links and audit steps; 405k table role settings; 405s reason column; reminder table `-Apply`; source Action delete behaviour; onboarding batch columns, creator probe, `sprk_communication` Create, pacing trial; read-only renewal live checks; `Rules:IpRenewals:Enabled` (all SWITCH-ON rows first); any Delete-right change.
Also: the 14 unfiled Messages on DEV (after the fix is live); IP field security per target after the IP branch is live.

## Deploys
Handed over to the release coordinator (`docs/procedures/release-coordination.md`). Gate query: `notes/gate-bff-dev.ps1 -Start <ISO>`. Baseline at 97: p95 124 ms; filing change 19-22 s, 238 calls; email save 16.5 s, 64 calls; 245 settings.

**Gate baseline noise:** SECURE-CENSUS warnings 24–48 per 30 min; start-up Redis timeout; HttpClient 15 s timeout a few times a day; Organization.svc 500 (~1); incoming-webhook 401 ~2/day; anonymous GET / and robots 401; #2197 403 by-analysis; #3005 triggerphrases fault; sprk_externalrecordaccesses 400 (~20/day); RetrievePrincipalAccess 404. A restart overlaps old and new process ~20 s.

## Notice list
**BEFORE / LIVE / GATE:** ebilling local_30cf05b5-ae55-4588-9fbb-b39b1093d5f6; contracts-r2 local_4b9e6f54-af11-4f41-854e-60f66968649b; field-mapping local_ea19e2cc-fbe1-4041-ac63-449ed8cccf6b; word-add-in local_d857e298-8a0c-4815-ae17-ca7e087eafa3; intake local_2df7a54d-6642-484c-b142-188761c4df4e; ai-consolidation local_f1dc2d00-b5fb-4521-a8b0-dc3eca6ef66f; rules-engine local_4d54f7e0-1205-4439-b10a-98168ef2752f; messaging-r4 local_200a8a1d-f1a7-42d0-8e6b-76cf53c42dca; ontology local_b4304758-3423-4111-9df5-9f6286f31743; ip-module local_81160a7a-39e8-4363-82bb-3c1491cfb17d; onboarding local_88c89de6-2882-460f-aa55-f624cc20a6fd; rules 414 local_40bb426b-9bac-41c2-a50a-b7093d6ec210. **GATE only:** provisioning local_c07833dc-a83d-4b31-af51-ec9ad3fd594f. **Task sessions:** rules 412 local_52bf83b9-7ac4-4740-9c89-e8672c8ec736; rules 409c/408b local_864c1c8b-d082-4476-ab70-226d6b6a85c0.

## Older items
ACME B consent; #4183; #4187; Console deploy for #4271; Miss sweep off until rules 700/702; `ContractAgents__EngineOperations__Enabled` needs the owner's go; the temporary DEV test role stays until the rate check on the new Procedures page (after build 98 and the page); removal on the owner's go.

## Worktrees and leave alone
`C:/wtum` half removed, left for the owner. `C:/wtdep97`, `C:/wtdep96`, `C:/wtdep95`, `C:/wtdep94`. `C:/wt405h`, `C:/wtflk`: removable with the safe script. Older wtdep50-77 hold commits only on this PC: ask before removing. Leave: untracked 0-byte DirectMessageParticipantSharesTests.cs; stash e7cf90513a; `C:\wtD\scripts\logs\`; C:/wtrib RibbonDiff.xml; uncommitted `.claude/agent-memory/researcher/*`; peers' worktrees.
