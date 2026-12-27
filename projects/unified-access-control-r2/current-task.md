# Current Task State — `unified-access-control-r2`

> **Format:** CURRENT state only; rewrite at each checkpoint, keep ≤ 10 KB. Standing rules: project `CLAUDE.md`. Every ruling: `notes/decisions.md`.

> **Last Updated**: 2026-12-27 (uac-r2). **LIVE on dev: build 105 = bc95e5efb4224da8047ab79532bf6a1ee340ebe9 since 2026-12-27T12:28Z** (way back: 104 = 2671a192d2; sealing started 2026-12-27T01:58:50Z; NO rollback to 102 or older). Deploys are with the Release coordinator.
>
> **Environment:** az device-code sign-in, subscription 484bc857 (dev). Prepend `C:\nvm\v22.18.0` to PATH for every commit (husky). Never `--no-verify`. Scratchpad S = `C:/Users/ralph/AppData/Local/Temp/claude/s/848510169873/scratchpad`.

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|---|---|
| **Mode** | Wrap-up. uac-r2 is the access gate for peers: read, answer AGREE or findings at a full SHA, record in `decisions.md`. **DEPLOYS: only the Release coordinator (local_3e41986c-c4c9-45e5-8384-395a824ad1c3).** Any other live action needs the owner's go IN THIS SESSION for an exact SHA; a relayed go is not a go (design decisions may be relayed). At most 2 agents; Opus; two passes for auth. Each session merges its own PRs with my AGREE and clean checks. |
| **Owner questions** | OPEN since 2026-12-27: set the three IP column locks on DEV (access permission; secure flag; stage, lifecycle, closed reason with the profile): yes to all three, only the first two, or not now? LATER: slice 5a form step (web resource is live), onboarding's batch columns. |
| **NEXT ACTION** | (1) ON THE OWNER'S YES (all three, or only the first two), from S/lck, one after the other, each then `-Verify`: `Set-AccessMarkerFieldSecurity.ps1 -BffOmitsMarkersFromCallerCreates -Apply`; `Set-SecureFlagFieldSecurity.ps1 -ClientNoLongerWritesFlag -Apply`; `prof.ps1 Apply` (stop if the fixed id doesn't read back); `dryip.ps1` clean, then `dryip.ps1 BffStageChangeWritesAsApp Apply`, then `dryip.ps1 Verify` (0 or 3). Result to IP. (1b) Intake (door off): 4746, 4757, 4759 MERGED; 4761 (door off) AGREE 07c9a0cd6b, peer merges; open before switch-on: g, h, i, l, rung measurement, owner's go. #4758 open. (1c) Build 105 live, watch passed (inbound mail not seen); dev is free. The three locks wait only for the owner's yes; tell the coordinator before starting. (2) Joint head f9bca00d6e67a902401a9effa5161a40b8262414 (rules 405ad 5c, 5d and IP's hand-close part): LANDED on the IP branch, head c1fb607028, run clean. Next: planner merge with master (number 6), resolution to me. Before `TakesClosedByMistake`: I read the parts neither pass covered (IpRenewalActions.tsx, useIpRenewalAction.ts, form script, ribbon, DocketTimelineWidgetView.tsx, ClosureModels, UndoService, rest of EngineEventCreator, DecisionRecordWriter close and correction bodies; material S/p2b). (3) System alerts (local_734d80f5): rights on `sprk_systemalert` AGREED with conditions; expect merged SHA and dry-run list, then ask the owner. (4) Agreed designs, code expected: IP PCT slices 1-4 (two passes), 064c-4, DEF-61 design; onboarding 035 BFF answer (own PR), then fallback team; rules 408b-2. (4b) Rules 500b MERGED 8a1fcac69b (setting OFF); follow-up PR 4762 MERGED 7a6af4d7d6; default reviewer PR 4764 AGREE 1e4e3121af, peer merges. 405an: content read at d376c08786, no blocking point; AGREE on the joined head; OWNER: a deleted Action can be re-entered; design answered (N/re-enter-deleted-action-proposal-2026-12-27.md): AGREED by all, IP writes its part. (5) Pass 2b findings: N/pass-2b-uac-r2-findings-2026-12-27.md. (6) Provisioning: exact BFF SHA and ACME results. |

## Awaited
1. **Onboarding** (local_88c89de6): 035 PR 4750 MERGED; role change PR 4763 AGREE 383443d05b, then dry-run list, owner go; 034 shape for matched rows; 033, 034, 037, 042 (second pass, with 047's role), 062, 063; live steps on DEV (merged SHA, dry-run list, members: owner's go here). The bulk load refuses IP tables until a rule exists.
2. **IP** (local_81160a7a): joint head with rules for the pass 2b fixes; design of the list of unfinished raises before code; slice "routine close + reopening" to me first; contract change for lapse slice A before code; DEF-61 design; PCT slice 3: both owner lines AGREED 43a9db36e3, rest of the slice open (10-minute rule with a test).
3. **Rules** (local_4d54f7e0): 405an: three points RULED (N/405an-review-fixes-2026-12-27.md), next its fixes: full SHA, fix-diff check, complete runs; planner merge number 6; neutral text of rows 107-127; 405aj; solution source for the five 405h slice 6 columns, then its live step (`-WhatIf` list, owner's go); 405ah slices; lapse slices A to H. First engine row on DEV must carry a seal.
4. **Rules 408b** (local_864c1c8b): 500b (see 4b; No Access on family flags = IP 031 is a switch-on condition); 408b-2.
5. **Rules 414** (local_40bb426b): 4737 merge check; 511; 414c to f (two passes for c, e, f).
6. **Word add-in** (local_d857e298): filed emails in the record container: owner chose to build; design AGREED with A-E; slice 0, then 1 and 2 (two passes each).
7. **System alerts** (#4688): merged SHA and dry-run lists. **Messaging** (local_200a8a1d): live look; #4678 later. **Provisioning** (local_c07833dc): ACME run order and BFF SHA (nobody gets an IP role at a customer on SpaarkeMaster 1.6.0.0 alone).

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
IP AppendTo grant; renewal key removal plus field security; IP batch links and audit steps; 405k table role settings; 405s reason column; reminder table `-Apply`; source Action delete behaviour; onboarding batch columns, creator probe, `sprk_communication` Create, pacing trial; read-only renewal live checks; `Rules:IpRenewals:Enabled` (all SWITCH-ON rows first); any Delete-right change.
Also: the 14 unfiled Messages on DEV (after the fix is live); the other IP field-security targets.

## Deploys
Handed over to the release coordinator (`docs/procedures/release-coordination.md`). Gate query: `notes/gate-bff-dev.ps1 -Start <ISO>`. Baseline at 97: p95 124 ms; filing change 19-22 s, 238 calls; email save 16.5 s, 64 calls; 245 settings.

**Gate baseline noise:** SECURE-CENSUS warnings 24–48 per 30 min; start-up Redis timeout; HttpClient 15 s timeout a few times a day; Organization.svc 500 (~1); incoming-webhook 401 ~2/day; anonymous GET / and robots 401; #2197 403 by-analysis; #3005 triggerphrases fault; sprk_externalrecordaccesses 400 (~20/day); RetrievePrincipalAccess 404. A restart overlaps old and new process ~20 s.

## Notice list
**BEFORE / LIVE / GATE:** ebilling local_30cf05b5-ae55-4588-9fbb-b39b1093d5f6; contracts-r2 local_4b9e6f54-af11-4f41-854e-60f66968649b; field-mapping local_ea19e2cc-fbe1-4041-ac63-449ed8cccf6b; word-add-in local_d857e298-8a0c-4815-ae17-ca7e087eafa3; intake local_2df7a54d-6642-484c-b142-188761c4df4e; ai-consolidation local_f1dc2d00-b5fb-4521-a8b0-dc3eca6ef66f; rules-engine local_4d54f7e0-1205-4439-b10a-98168ef2752f; messaging-r4 local_200a8a1d-f1a7-42d0-8e6b-76cf53c42dca; ontology local_b4304758-3423-4111-9df5-9f6286f31743; ip-module local_81160a7a-39e8-4363-82bb-3c1491cfb17d; onboarding local_88c89de6-2882-460f-aa55-f624cc20a6fd; rules 414 local_40bb426b-9bac-41c2-a50a-b7093d6ec210. **GATE only:** provisioning local_c07833dc-a83d-4b31-af51-ec9ad3fd594f. **Task sessions:** rules 412 local_52bf83b9-7ac4-4740-9c89-e8672c8ec736; rules 409c/408b local_864c1c8b-d082-4476-ab70-226d6b6a85c0.

## Older items
ACME B consent; #4183; #4187; Console deploy for #4271; Miss sweep off until rules 700/702; `ContractAgents__EngineOperations__Enabled` needs the owner's go; the temporary DEV test role stays until the rate check on the new Procedures page (after build 98 and the page); removal on the owner's go.

## Worktrees and leave alone
`C:/wtum` half removed, left for the owner. `C:/wtdep97`, `C:/wtdep96`, `C:/wtdep95`, `C:/wtdep94`. `C:/wt405h`, `C:/wtflk`: removable with the safe script. Older wtdep50-77 hold commits only on this PC: ask before removing. Leave: untracked 0-byte DirectMessageParticipantSharesTests.cs; stash e7cf90513a; `C:\wtD\scripts\logs\`; C:/wtrib RibbonDiff.xml; uncommitted `.claude/agent-memory/researcher/*`; peers' worktrees.
