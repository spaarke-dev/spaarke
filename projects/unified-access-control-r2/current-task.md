# Current Task State — `unified-access-control-r2`

> **Format:** CURRENT state only; rewrite at each checkpoint, keep ≤ 10 KB. Standing rules: project `CLAUDE.md`. Every ruling: `notes/decisions.md`.

> **Last Updated**: 2026-12-25 (uac-r2). **LIVE on dev: build 101 = 421a7378f5** (rollback build 100). Deploys and rollback are with the Release coordinator.
>
> **Environment:** az device-code sign-in, subscription 484bc857 (dev). Prepend `C:\nvm\v22.18.0` to PATH for every commit (husky). Never `--no-verify`. Scratchpad S = `C:/Users/ralph/AppData/Local/Temp/claude/s/848510169873/scratchpad`. PC busy: pushes can time out.

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|---|---|
| **Mode** | Wrap-up. uac-r2 is the access gate for peers: read, answer AGREE or findings at a full SHA, record in `decisions.md`. **DEPLOYS: only the Release coordinator (local_3e41986c-c4c9-45e5-8384-395a824ad1c3).** Any other live action needs the owner's go IN THIS SESSION for an exact SHA; a relayed go is not a go (design decisions may be relayed). At most 2 agents; Opus; two passes for auth. Each session merges its own PRs with my AGREE and clean checks. |
| **Owner questions** | OPEN HERE (asked 2026-12-25): may I add Read on `sprk_iprenewal` and `sprk_ipwizardrun` to the role "Secure Record Owner" on DEV (yes / not now). Elsewhere: IP asks for the go to master; field-mapping asks the #4343 question; rules asks about a later renewal with a payment (I recommend: keep), NO_EXAM_REQUEST and the 14 days; System alerts design #4688 has six questions; messaging asks to delete its test Message. |
| **NEXT ACTION** | Onboarding PR 4695 (session local_88c89de6-2882-460f-aa55-f624cc20a6fd): NOT agreed at b48e7331c2; both Opus passes done, six fixes and six limits sent (private notes folder, `uac-r2-pr4695-passes-2026-12-25.md`). Wait for the new head, then read only the difference b48e7331c2..new head (five CI checks, scan fix, six fixes); before AGREE: complete run 0 failures incl. provisioning tests and a packing run, `Onboarding script tests` green, provisioning's word on bicep and package version. IP branch to master agreed 6944111455; waiting for the owner's yes in IP's session and clean PR checks. OWNER ASKED HERE: `Set-SecureRecordOwnerRolePrivileges.ps1 -Apply` on DEV (file of 6944111455, adds exactly Read on `sprk_iprenewal`, `sprk_ipwizardrun`); IP's probe is done (2026-12-26T01:48:42Z), so only the owner's yes is missing; then `-Verify`. IP's PR 4702 gets a new head (small fix in `IpOfficeNumberExtractor`): read the difference to 6944111455. #4343 design agreed; field-mapping asks the owner, then code (two passes). PR 4698 merged 5e51fd3d6f. Rules 405ah agreed with six points (shared notes, `405ah-uac-r2-answer-2026-12-25.md`); waiting for IP's word on 1, 3, 4, 5. Also waiting: hand close pass 2a, 405d slice 4 joined. |

## Awaited
1. **Rules** (local_4d54f7e0): 405ag LANDED 3f39bbd17d; two-text change + missing test case to come (I read it); 405aj; solution source for the five 405h slice 6 columns (I read it), then its live step on DEV (owner's go here, with the `-WhatIf` list); 405ad (two passes). **Lapse design draft 3: AGREE with conditions**; my answer is `lapse-design-draft-3-uac-r2-answer-2026-12-25.md` in the shared notes folder, IP's five conditions plus my six additions are REQUIRED for slice B. One read per slice, one Opus pass on A to D joined, one on the whole.
2. **IP** (local_81160a7a): merge of master LANDED 333f91f8f4; rules 405ag goes onto that tip. NEXT: hand close pass 2a (S1-S7+S9, without 405ad; my read, their Opus review found two F1 and two F2, being fixed), later 2b. **Branch to master** (owner asked in IP's session): possible before 405d is complete if reinstatement is closed by a constant in code (`decisions.md`); that diff and the exact head come to me. Contract change for lapse slice A before code. The merge of master after #4689 will conflict in `FieldMappingPushFamily.cs` and the push loop: comes to me (their rule for a right and #4671's for every other table must both hold).
3. **Field mapping** (local_ea19e2cc): PR #4689 merged 46dc6b0a68; PR #4692 (#4673) AGREE d36199aff6, merges on clean CI.
4. **Rules 414** (local_40bb426b): PR #4690 (task 508) AGREE bde49e23df, merges on clean CI. I read 511; its REQUIRED points are in `decisions.md`. 414c to f later (two passes for c, e, f).
5. **System alerts list** (#4688, design by local_734d80f5): AGREE for access with conditions, answered to rules. Nothing starts before the owner's answers; I read the code of step 1. Role and assignment: owner's go per environment.
6. **Messaging** (local_200a8a1d): live check of #4646 on build 101 PASSED; they delete the test row after the owner's yes and tell me. #4678 later.
7. **Onboarding** (local_88c89de6): 049 AGREE ba08adff0c, 021 AGREE 4c406b482c, 047 AGREE 09470d4a0c. Next: 042 (second pass, with the 047 role), 031, 034, 037, 062, 063. Live steps (049 after 042 and 031 are live; 047 what-if and deploy): owner's go here.
8. **Provisioning** (local_c07833dc): #4559 merged 9ddd50685e; ACME run order and BFF SHA (must contain #4566 and #4646).
9. **Release coordinator** (local_3e41986c): next dev build SHA; new since build 101: #4675, #4643, #4559, #4684, later #4689 and #4690.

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
