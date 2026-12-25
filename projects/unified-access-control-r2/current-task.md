# Current Task State — `unified-access-control-r2`

> **Format:** CURRENT state only; rewrite at each checkpoint, keep ≤ 10 KB. Standing rules: project `CLAUDE.md`. Every ruling: `notes/decisions.md`.

> **Last Updated**: 2026-12-25 (uac-r2). **LIVE on dev: build 100 = 437893234b.** Deploys and rollback are with the Release coordinator.
>
> **Environment:** az device-code sign-in, subscription 484bc857 (dev). Prepend `C:\nvm\v22.18.0` to PATH for every commit (husky). Never `--no-verify`. Scratchpad S = `C:/Users/ralph/AppData/Local/Temp/claude/s/848510169873/scratchpad`. PC busy: pushes can time out.

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|---|---|
| **Mode** | Wrap-up. uac-r2 is the access gate for peers: read, answer AGREE or findings at a full SHA, record in `decisions.md`. **DEPLOYS: only the Release coordinator (local_3e41986c-c4c9-45e5-8384-395a824ad1c3).** Any other live action needs the owner's go IN THIS SESSION for an exact SHA; a relayed go is not a go (design decisions may be relayed). At most 2 agents; Opus; two passes for auth. Each session merges its own PRs with my AGREE and clean checks. |
| **Owner questions** | ONE OPEN (2026-12-25): may ordinary users delete the contacts their whole unit shares (keep, or administrators only)? The answer, verbatim, goes to onboarding (local_88c89de6, task 021). The rules session asks the owner its own (lapse, reinstatement Task, Tasks with notes or documents on them). |
| **NEXT ACTION** | Wait for messages; the first two below are the next to arrive. No agent runs. Nothing of mine is uncommitted. |

## Awaited, in this order
1. **Rules 405d slices 1+2** LANDED bb53c7bdcb on IP's branch, first pass closed. Next there: slices 3-9 (item 5), second pass on the whole of 405d.
2. **IP's merge of master: LANDED 3be5bbe089** on IP's branch (local_81160a7a). AGREE d27d0f134d (#4663, #4666) if their full run is clean. DEF-40 goes on the branch, diff to me. **Hand close S1-S4 at 1ffbbed870: pass 1 running** (export S/ipclose, diff S/ipclose.diff, Opus agent); verdict to IP when it reports. Asked IP: how is a statement settled whose record is no longer trusted?
3. IP #4661: done with that merge (f7bc2a53ee).
4. IP Part 1 + E (hand close of a renewal period): head after S4 (pass 1), then S1-S8 (pass 2).
5. Rules: one changed design for 405d slices 3-9 + 405ah (draft 3, after the owner's answers; key list of a recreated period row); 405ag build (shape agreed, one pass). Slice 3 and the daily check list open held items at or below the limit.
6. Messaging: #4655 MERGED dd914fa083. After the next dev build that contains #4646 (8d62006b57): one marked test Message to Test User 1; I check owner and shares read-only.
7. Release coordinator: SHA of the next dev build (AGREE or OBJECT). Provisioning: #4559 final head; ACME run order and BFF SHA.

8. Onboarding task 042 (start route, second pass on the 047 role with it; 047 AGREE 09470d4a0c). DEV what-if and deploy of the job need the owner's go here.

9. Rules 405h slice 6 #4664: MERGED 69b9923a8a. Next the solution source (I read it), then the live step on DEV (owner's go here, with the `-WhatIf` list).

10. Onboarding 049 (local_88c89de6): first pass answered at 03713b3e8e, four points; next comes their fix diff with the independent review and complete run: read only the fixes. Live step on DEV: owner's go here.

11. Rules 405ag: nine points answered (decisions.md, last line); one pass on slices 1-4 when built. 405aj (daily check) and 405ad's open points answered too. 

**Done lately:** onboarding PR 3 AGREE final 19ac6a2d5e; rows 68+53 LANDED 68d8fc8786; IP's 405d part LANDED 4ad32d7b33; 405h slice 5 server LANDED 3f357200ca; #4646, #4648, #4649, #4653 MERGED.

**Rules for reading:** a clean master merge keeps an AGREE, a conflict comes back. IP branch carry-over: the landed head may differ only under `projects/spaarke-ip-module-r1/`, except `notes/ip-fact-contract-v1.md`. CI: read the unit-test verdict in Router; "no verdict" is not a pass. PRs on the IP branch have no full CI: complete local runs.

## AGREED earlier, waiting in their sessions
Rules script id lines 309a554240; IP closing role 56d708c310 (live after DEF-40); IP 064c-1 4a779bcf70; renewal key removal 79eb74373c; IP 064h deac7d978c; rules switch e13650f4dc.

## Designs agreed, builds coming
- **Rules:** 405s (two on s1 and s2, one on s3); 405k later slices; 405m, 405o, 405q, 405r; 405u (short shape, two); 405v (shape of the second half first); 405w (one, six conditions); deleted-Task findings task before the switch; 414 to 416 re-plan as a separate job (short shape first; storage of result rows goes to the owner through me).
- **IP:** `sprk_localfields` shape; 064c-2 to -4; 064g-2; 064f; history slice 4 (two); one-row read in `IpRenewalHistorySource`; date slices 1 (two) and 2 (one); DEF-46 to 48 short shapes.
- **Onboarding:** 4d-4 (two); 4e; 4f; task 049 script (two).
- **Others:** word-add-in 165 guard line, 169 design ANSWERED (two passes if built); intake #4439 shape, #4478; ebilling ISS-083 #4465 (one; delete of a Draft card and overlapping publishes); provisioning #4203 item 2 (one; design agreed).
- **Mine:** #4530 (log Dataverse's error on a refused share write); (a) DELETE design, draft in `notes/delete-offered-to-holders-design.md`, request form proven on dev, next the check as an ordinary user, then the helper: the grid shows Delete only to holders; plus "delete an Action with its Tasks" (Restrict on `sprk_event_sourceaction`, one BFF delete as the person in one transaction, refused while a later Action hangs on it, no count of unseen rows; grid, Assistant tool, external route). Two passes, live step on the owner go. (b) one design for #4449 and #4471 before rules 415. (c) private note `uac-r2-envvar-role-followup.md`.

## Live steps that need the owner's go here, when ready
IP last-changed-by column and audit setting (dry run first); `sprk_stageid` security (after a build with 7be44e7caf); IP AppendTo grant; renewal key removal plus field security; IP batch links and audit steps; 405k table role settings; 405h start of sealing; 405s reason column; reminder table `-Apply`; source Action delete behaviour; onboarding batch columns, creator probe, `sprk_communication` Create, pacing trial; read-only renewal live checks; `Rules:IpRenewals:Enabled` (all SWITCH-ON rows first); any Delete-right change.
Also: the 14 unfiled Messages on DEV (after the fix is live); IP field security per target after the IP branch is live; form registration of 405h slice 5a after master.

## Deploys
Handed over to the release coordinator (`docs/procedures/release-coordination.md`). Gate query: `notes/gate-bff-dev.ps1 -Start <ISO>`. Baseline at 97: p95 124 ms; filing change 19-22 s, 238 calls; email save 16.5 s, 64 calls; 245 settings.

**Gate baseline noise:** SECURE-CENSUS warnings 24–48 per 30 min; start-up Redis timeout; HttpClient 15 s timeout a few times a day; Organization.svc 500 (~1); incoming-webhook 401 ~2/day; anonymous GET / and robots 401; #2197 403 by-analysis; #3005 triggerphrases fault; sprk_externalrecordaccesses 400 (~20/day); RetrievePrincipalAccess 404. A restart overlaps old and new process ~20 s.

## Notice list
**BEFORE / LIVE / GATE:** ebilling local_30cf05b5-ae55-4588-9fbb-b39b1093d5f6; contracts-r2 local_4b9e6f54-af11-4f41-854e-60f66968649b; field-mapping local_ea19e2cc-fbe1-4041-ac63-449ed8cccf6b; word-add-in local_d857e298-8a0c-4815-ae17-ca7e087eafa3; intake local_2df7a54d-6642-484c-b142-188761c4df4e; ai-consolidation local_f1dc2d00-b5fb-4521-a8b0-dc3eca6ef66f; rules-engine local_4d54f7e0-1205-4439-b10a-98168ef2752f; messaging-r4 local_200a8a1d-f1a7-42d0-8e6b-76cf53c42dca; ontology local_b4304758-3423-4111-9df5-9f6286f31743; ip-module local_81160a7a-39e8-4363-82bb-3c1491cfb17d; onboarding local_88c89de6-2882-460f-aa55-f624cc20a6fd; rules 414 local_40bb426b-9bac-41c2-a50a-b7093d6ec210. **GATE only:** provisioning local_c07833dc-a83d-4b31-af51-ec9ad3fd594f. **Task sessions:** rules 412 local_52bf83b9-7ac4-4740-9c89-e8672c8ec736; rules 409c/408b local_864c1c8b-d082-4476-ab70-226d6b6a85c0.

## Older items
ACME B consent; #4183; #4187; Console deploy for #4271; Miss sweep off until rules 700/702; `ContractAgents__EngineOperations__Enabled` needs the owner's go; the temporary DEV test role stays until the rate check on the new Procedures page (after build 98 and the page); removal on the owner's go.

## Worktrees and leave alone
`C:/wtum` half removed, left for the owner. `C:/wtdep97`, `C:/wtdep96`, `C:/wtdep95`, `C:/wtdep94`. `C:/wt405h`, `C:/wtflk`: removable with the safe script. Older wtdep50-77 hold commits only on this PC: ask before removing. Leave: untracked 0-byte DirectMessageParticipantSharesTests.cs; stash e7cf90513a; `C:\wtD\scripts\logs\`; C:/wtrib RibbonDiff.xml; uncommitted `.claude/agent-memory/researcher/*`; peers' worktrees.
