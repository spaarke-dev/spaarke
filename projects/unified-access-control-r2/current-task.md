# Current Task State — `unified-access-control-r2`

> **Format:** CURRENT state only; rewrite at each checkpoint, keep ≤ 10 KB. Standing rules: project `CLAUDE.md`. Every ruling: `notes/decisions.md`.

> **Last Updated**: 2026-12-30. **LIVE on dev: build 114 = cd08965c20ef690e28a22b07ab30aaaf20402f0c since 2026-12-30T14:05:14Z**, Console same SHA 14:07:56Z. Way back only with my agreement: server to 113 = 2e60f2063431f627d3dd05cd7014639db5a12f47 AND Console to 79d4084b32 (Compose text saved first; to me first when a match confirmation or renewal row exists); then server alone to 112 = 5c23b8f816a6f68bf5a329bcf06571a756d86d80; below that, server to 111 = a8c6a2a4927c437d3b1103babf5d5d74808765b4 AND Console to 58a80c01f2 with SmartTodo, EventDetailSidePane and IP's three pages; nothing older than 111. Sealing started 2026-12-27T01:58:50Z. Deploys are with the Release coordinator.
>
> **Environment:** az device-code sign-in, subscription 484bc857 (dev). Prepend `C:\nvm\v22.18.0` to PATH for every commit (husky). Never `--no-verify`. Scratchpad S = `C:/Users/ralph/AppData/Local/Temp/claude/s/848510169873/scratchpad`.

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|---|---|
| **Mode** | Wrap-up. uac-r2 is the access gate for peers: read, answer AGREE or findings at a full SHA, record in `decisions.md`. **DEPLOYS: only the Release coordinator (local_3e41986c-c4c9-45e5-8384-395a824ad1c3).** Any other live action needs the owner's go IN THIS SESSION for an exact SHA; a relayed go is not a go (design decisions may be relayed). At most 2 agents; Opus; two passes for auth. Each session merges its own PRs with my AGREE and clean checks. |
| **Owner questions** | None open here. Both IP locks on dev: answered 2026-12-30 "After the patent test". "Tool loaded." is no answer. |
| **Due from peers** | Dev look to come: PR 4970 (landed 5de494e39f, tree verified) after the next Console deploy. Reviews to come: spa-r4 archived-email slice (one; spa-r4 asks the owner first); IP: DEF-68 (one), A1 (two), first-filing slice, test after 038b; rules-engine: row 160, row 164, renewal Task close slice (one pass); rre-408b: 408b-2 whole (two passes), reason column -Verify; rules 414: 414c c1 move (list answered 2026-12-30, N/uac-r2-414c-move-2026-12-30.md) |
| **Dev steps of "Yes, all three"** | Owner 2026-12-28, dev only: ALL DONE and verified. ebilling's marked publish test on 108 or 109 as Test User 1 (owner signs in): PASSED 2026-12-30; PR 4841 landed 5c23b8f816. Next: marked actions showing the person after the first build with it. |
| **NEXT ACTION** | **LOCKS on dev: owner said "After the patent test": order: build 115 (AGREED 0a3b89d1bf on green full run 52791029111; live time to come; way back 114 + Console 18556e093d33), IP 038b (diff, dry run, ASK owner), IP test, locks, then set both (scripts from master 3e1fbeae9e).** Onboarding 042 plan answered (N\uac-r2-onboarding-042-plan-2026-12-30.md), slice SHAs follow. #4300+#984 job lock: ebilling builds, SHA follows. MINE: docs PR 5005 (16f122418f, worktree C:/wt/uac-i24): merge when green, remove the worktree. code-reuse sign-in library 2.3.0: one fix asked, SHA follows. IP PR 5003 (family slice A1) 8b376b5061: verdict after its ArchTests and size. IP status script PR (one pass) to come. Status rulings: N\uac-r2-4995-status-values-2026-12-30.md. AGREE, landed SHA to come: consolidation PR 5001 f08aa68c29 (063d next), 4995 4857ffa038. PR 4997 landed 0a3b89d1bf. No own work half done, no agents, no uncommitted files of mine. (2) On an owner yes for the locks: tell the coordinator first; repeat S/ftteam2.py (no team may hold a role with rights on filing types) and fresh dry runs, fresh az token (30 min or more left), then from S/ipl4990/scripts `Set-IpFieldSecurity.ps1` -Apply IpRightBaseDates, -Verify, -Apply IpRightTypeAndParent, -Verify (one accepted finding, N/ip-type-and-parent-lock-2026-12-29.md); output private; then tell IP and the coordinator (a build without PR 4888 needs -Revert first). (3) Otherwise answer peers. Own next items: the owner step in ReparentAsync (condition before the first IP role outside dev; N/uac-r2-unknown-outcome-followup.md, with the client-retry rule of 2026-12-30); the small .msg recipients fix (N/uac-r2-portal-filing-reference-4963-2026-12-30.md). |

## Awaited
1. **Onboarding** (local_88c89de6): 034 design AGREED; slice 8 answered (N/uac-r2-onboarding-034-slice8-2026-12-29.md), 8c landed a1dd845f91; 033, 037, 042 (second pass, with 047's role), 062, 063; live steps on DEV need the owner's go here.
2. **IP** (local_81160a7a): design of the list of unfinished raises before code; slice "routine close + reopening" to me first; contract change for lapse slice A before code; DEF-61 design; PCT slice 3: both owner lines AGREED 43a9db36e3, rest of the slice open (10-minute rule with a test).
3. **Rules** (local_4d54f7e0): task 600 review screen: AGREE 41b6025b69; neutral text of rows 107-133; 405aj; solution source for the five 405h slice 6 columns, then its live step (`-WhatIf` list, owner's go); 405ah slices; lapse slices A to H.
4. **Rules 408b** (local_864c1c8b): 511; 408b-2, 417.
5. **Rules 414** (local_40bb426b): 4737 merge check; 414c to f (two passes for c, e, f).
6. **Word add-in** (local_d857e298): slice 0 and 1 merged; slice 2 with the unconfirmed-email rule: SHA after its Opus pass.
7. **System alerts** (local_734d80f5): 023c = PR 4929 AGREED. **Messaging** (local_200a8a1d): live look; #4678 later. **Provisioning** (local_c07833dc): ACME run order and BFF SHA (nobody gets an IP role at a customer on SpaarkeMaster 1.6.0.0 alone).

**Rules for reading:** a clean master merge keeps an AGREE, a conflict comes back. IP branch carry-over: the landed head may differ only under `projects/spaarke-ip-module-r1/`, except `notes/ip-fact-contract-v1.md`. CI: read the unit-test verdict in Router; "no verdict" is not a pass. PRs on the IP branch have no full CI: complete local runs.

## AGREED earlier, waiting in their sessions
Rules script id lines 309a554240; IP closing role 56d708c310 (live after DEF-40); IP 064c-1 4a779bcf70; renewal key removal 79eb74373c; IP 064h deac7d978c; rules switch e13650f4dc.

## Designs agreed, builds coming
- **Rules:** 405s (two on s1 and s2, one on s3); 405k later slices; 405m, 405o, 405q, 405r; 405u (short shape, two); 405v (shape of the second half first); 405w (one, six conditions); deleted-Task findings task before the switch; 414 to 416 re-plan as a separate job (short shape first; storage of result rows goes to the owner through me).
- **IP:** `sprk_localfields` shape; 064c-2 to -4; 064g-2; 064f; history slice 4 (two); one-row read in `IpRenewalHistorySource`; date slices 1 (two) and 2 (one); DEF-46 to 48 short shapes.
- **Onboarding:** 4d-4 (two); 4e; 4f.
- **Others:** word-add-in 165 guard line, 169 design ANSWERED (two passes if built); intake #4439 shape, #4478; ebilling ISS-083 #4465 (one; delete of a Draft card and overlapping publishes); provisioning #4203 item 2 (one; design agreed).
- **Mine:** #4530 (log Dataverse's error on a refused share write); (a) DELETE design, draft in `notes/delete-offered-to-holders-design.md`, request form proven on dev, next the check as an ordinary user, then the helper: the grid shows Delete only to holders; plus "delete an Action with its Tasks" (Restrict on `sprk_event_sourceaction`, one BFF delete as the person in one transaction, refused while a later Action hangs on it, no count of unseen rows; grid, Assistant tool, external route). Two passes, live step on the owner go. (b) one design for #4449 and #4471 before rules 415. (c) N/uac-r2-envvar-role-followup.md.

## Live steps that need the owner's go here, when ready
IP AppendTo grant; renewal key removal plus field security; IP batch links and audit steps; 405k table role settings; 405s reason column; reminder table `-Apply`; source Action delete behaviour; onboarding batch columns, creator probe, `sprk_communication` Create, pacing trial; read-only renewal live checks; `Rules:IpRenewals:Enabled` (all SWITCH-ON rows first); any Delete-right change.
Also: the 14 unfiled Messages on DEV (after the fix is live); the other IP field-security targets.

## Deploys
Handed over to the release coordinator (`docs/procedures/release-coordination.md`). Gate query: `notes/gate-bff-dev.ps1 -Start <ISO>`. Baseline at 97: p95 124 ms.

**Gate baseline noise:** SECURE-CENSUS warnings 24–48 per 30 min; start-up Redis timeout; Organization.svc 500 (~1); incoming-webhook 401 ~2/day; anonymous GET / and robots 401; #2197 403 by-analysis; #3005 triggerphrases fault; sprk_externalrecordaccesses 400 (~20/day); RetrievePrincipalAccess 404. A restart overlaps old and new process ~20 s.

## Notice list
**BEFORE / LIVE / GATE:** ebilling local_30cf05b5-ae55-4588-9fbb-b39b1093d5f6; contracts-r2 local_4b9e6f54-af11-4f41-854e-60f66968649b; field-mapping local_ea19e2cc-fbe1-4041-ac63-449ed8cccf6b; word-add-in local_d857e298-8a0c-4815-ae17-ca7e087eafa3; intake local_2df7a54d-6642-484c-b142-188761c4df4e; ai-consolidation local_f1dc2d00-b5fb-4521-a8b0-dc3eca6ef66f; rules-engine local_4d54f7e0-1205-4439-b10a-98168ef2752f; messaging-r4 local_200a8a1d-f1a7-42d0-8e6b-76cf53c42dca; ontology local_b4304758-3423-4111-9df5-9f6286f31743; ip-module local_81160a7a-39e8-4363-82bb-3c1491cfb17d; onboarding local_88c89de6-2882-460f-aa55-f624cc20a6fd; rules 414 local_40bb426b-9bac-41c2-a50a-b7093d6ec210. **GATE only:** provisioning local_c07833dc-a83d-4b31-af51-ec9ad3fd594f. **Task sessions:** rules 412 local_52bf83b9-7ac4-4740-9c89-e8672c8ec736; rules 409c/408b local_864c1c8b-d082-4476-ab70-226d6b6a85c0.

## Older items
ACME B consent; #4183; #4187; Console deploy for #4271; Miss sweep off until rules 700/702; the temporary DEV test role stays until the rate check on the new Procedures page; removal on the owner's go.

## Worktrees and leave alone
`C:/wtum` half removed, left for the owner. `C:/wtdep94` to `97`. `C:/wt405h`, `C:/wtflk`: removable with the safe script. wtdep50-77: ask before removing. Leave: untracked 0-byte DirectMessageParticipantSharesTests.cs; stash e7cf90513a; `C:\wtD\scripts\logs\`; C:/wtrib RibbonDiff.xml; uncommitted `.claude/agent-memory/researcher/*`; peers' worktrees.
