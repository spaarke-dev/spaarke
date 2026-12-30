# Current Task State — `unified-access-control-r2`

> **Format:** CURRENT state only; rewrite at each checkpoint, keep ≤ 10 KB. Standing rules: project `CLAUDE.md`. Every ruling: `notes/decisions.md`.

> **Last Updated**: 2026-12-29. **LIVE on dev: build 111 = a8c6a2a4927c437d3b1103babf5d5d74808765b4 since 2026-12-29T22:54Z**; Console from 58a80c01f2 (way back: server only, 110 = 314d0cb4033b2c3bdbbc6a0a051af965693a23b7, with my agreement; sealing started 2026-12-27T01:58:50Z; NO rollback to 102 or older). Deploys are with the Release coordinator.
>
> **Environment:** az device-code sign-in, subscription 484bc857 (dev). Prepend `C:\nvm\v22.18.0` to PATH for every commit (husky). Never `--no-verify`. Scratchpad S = `C:/Users/ralph/AppData/Local/Temp/claude/s/848510169873/scratchpad`.

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|---|---|
| **Mode** | Wrap-up. uac-r2 is the access gate for peers: read, answer AGREE or findings at a full SHA, record in `decisions.md`. **DEPLOYS: only the Release coordinator (local_3e41986c-c4c9-45e5-8384-395a824ad1c3).** Any other live action needs the owner's go IN THIS SESSION for an exact SHA; a relayed go is not a go (design decisions may be relayed). At most 2 agents; Opus; two passes for auth. Each session merges its own PRs with my AGREE and clean checks. |
| **Owner questions** | None open. |
| **Due from peers** | messaging: PR 4927 new head (two fixes asked at 794979d0b1); PR 4928 (AGREED 96956b5115) landed SHA; word-add-in: PR 4924 (AGREED 95fcea1267) landed SHA, then #4868 |
| **Dev steps of "Yes, all three"** | Owner 2026-12-28, dev only: ALL DONE and verified. Open: ebilling's marked publish test on 108 or 109 as Test User 1 (owner signs in), then PR 4841 (AGREED 1dc539da5a) merges. |
| **NEXT ACTION** | PR 4919 AGREED e21829aea8, landed SHA due; IP D1 answered; consolidation-r1: cleanup job fix (N/uac-r2-session-files-cleanup-2026-12-29.md), head due. LANDED after build 111, verified: 4902 (mine), 4890, 4888, 4895, 4900, 4889, 4897, 4901, 4906, 4896, 4907, 4908, 4909, 4910, 4911, 4912, 4914, 4915, 4918. FIRST dev build with 4888: IP's row 119 count 0 before the deploy; then the two IP locks (dry run, ask the owner here). 408b-2: v2 and later Tasks answered; its preview part waits for IP's fix of the renewal facts (N/uac-r2-renewal-facts-for-a-person-2026-12-29.md). IP slices to come, full SHA each: renewal facts; second script PR; first -MaskCheck on dev; restamper writes on the row version (two passes); renewal rows follow the family; family change A1 (building); job switch (N/uac-r2-ip-family-and-loop-answer-2026-12-29.md). Build 111's way back: N/uac-r2-4636-review-2026-12-29.md. MINE next: re-file step and put-back (N/uac-r2-unknown-outcome-followup.md, incl. the log line from 4907); then raw error texts in OntologyWriterUnit.ps1, Set-SecureFlag/ThreadFlag/RegardingPairFieldSecurity.ps1 (small PR). #4636: dev checks on 111 by consolidation-r1 (two more looks for 4901). 4897: browser checks on dev incl. a refused wrong account. **AGREED, landed SHA to come:** PR 4841 (1dc539da5a, after ebilling's marked publish test); PR 4818, PR 4820 (8897f93174). **Expected to me, full SHA each:** intake: status tool call without Read (Test User 1, RQST-0027); rules: 405ap S3 whole and S4, shape of the fix for a person's change (N/uac-r2-405ap-answer-2026-12-28.md), 064c-4 shared function (InstructionWalk), 405ap planner slice = planner 8 ("below 8"); IP base-date slice with h to m (N/ip-base-date-columns-lock-2026-12-28.md); rules 511 persist step (N/uac-r2-511-answer-2026-12-28.md; after 063c, 063d and intake's prerequisite); system alerts: 023c code (shape agreed 7e03e20ef7); onboarding 034 slices 9 (design answered), 10, 037, 4f (same note, n); word-add-in slice 2, PRs for #4858 and #4868 (designs agreed, N/uac-r2-word-add-in-4858-4868-2026-12-29.md); #4774 condition 9 before any paid run (owner); IP seeded filing type test; provisioning's BFF SHA. **IP:** job type 10 exists on dev; three locks set; before the first IP role verify again, both roles together. Before `TakesClosedByMistake`: I read the parts no pass covered (S/p2b). **Mine later:** private follow-ups in N (uac-r2-*-followup*), issue 4814. |

## Awaited
1. **Onboarding** (local_88c89de6): 034 design AGREED; slice 8 answered (N/uac-r2-onboarding-034-slice8-2026-12-29.md), 8c landed a1dd845f91; 033, 037, 042 (second pass, with 047's role), 062, 063; live steps on DEV need the owner's go here.
2. **IP** (local_81160a7a): design of the list of unfinished raises before code; slice "routine close + reopening" to me first; contract change for lapse slice A before code; DEF-61 design; PCT slice 3: both owner lines AGREED 43a9db36e3, rest of the slice open (10-minute rule with a test).
3. **Rules** (local_4d54f7e0): task 600 review screen: AGREE 41b6025b69; neutral text of rows 107-133; 405aj; solution source for the five 405h slice 6 columns, then its live step (`-WhatIf` list, owner's go); 405ah slices; lapse slices A to H.
4. **Rules 408b** (local_864c1c8b): 511; 408b-2, 417; USPTO pollers PR (N/uac-r2-uspto-protected-rights-2026-12-29.md).
5. **Rules 414** (local_40bb426b): 4737 merge check; 414c to f (two passes for c, e, f).
6. **Word add-in** (local_d857e298): slice 0 and 1 merged; slice 2 with the unconfirmed-email rule: SHA after its Opus pass.
7. **System alerts** (local_734d80f5): 023b landed; 023c building (N). **Messaging** (local_200a8a1d): live look; #4678 later. **Provisioning** (local_c07833dc): ACME run order and BFF SHA (nobody gets an IP role at a customer on SpaarkeMaster 1.6.0.0 alone).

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

**Gate baseline noise:** SECURE-CENSUS warnings 24–48 per 30 min; start-up Redis timeout; HttpClient 15 s timeout a few times a day; Organization.svc 500 (~1); incoming-webhook 401 ~2/day; anonymous GET / and robots 401; #2197 403 by-analysis; #3005 triggerphrases fault; sprk_externalrecordaccesses 400 (~20/day); RetrievePrincipalAccess 404. A restart overlaps old and new process ~20 s.

## Notice list
**BEFORE / LIVE / GATE:** ebilling local_30cf05b5-ae55-4588-9fbb-b39b1093d5f6; contracts-r2 local_4b9e6f54-af11-4f41-854e-60f66968649b; field-mapping local_ea19e2cc-fbe1-4041-ac63-449ed8cccf6b; word-add-in local_d857e298-8a0c-4815-ae17-ca7e087eafa3; intake local_2df7a54d-6642-484c-b142-188761c4df4e; ai-consolidation local_f1dc2d00-b5fb-4521-a8b0-dc3eca6ef66f; rules-engine local_4d54f7e0-1205-4439-b10a-98168ef2752f; messaging-r4 local_200a8a1d-f1a7-42d0-8e6b-76cf53c42dca; ontology local_b4304758-3423-4111-9df5-9f6286f31743; ip-module local_81160a7a-39e8-4363-82bb-3c1491cfb17d; onboarding local_88c89de6-2882-460f-aa55-f624cc20a6fd; rules 414 local_40bb426b-9bac-41c2-a50a-b7093d6ec210. **GATE only:** provisioning local_c07833dc-a83d-4b31-af51-ec9ad3fd594f. **Task sessions:** rules 412 local_52bf83b9-7ac4-4740-9c89-e8672c8ec736; rules 409c/408b local_864c1c8b-d082-4476-ab70-226d6b6a85c0.

## Older items
ACME B consent; #4183; #4187; Console deploy for #4271; Miss sweep off until rules 700/702; the temporary DEV test role stays until the rate check on the new Procedures page (after build 98 and the page); removal on the owner's go.

## Worktrees and leave alone
`C:/wtum` half removed, left for the owner. `C:/wtdep94` to `97`. `C:/wt405h`, `C:/wtflk`: removable with the safe script. wtdep50-77: ask before removing. Leave: untracked 0-byte DirectMessageParticipantSharesTests.cs; stash e7cf90513a; `C:\wtD\scripts\logs\`; C:/wtrib RibbonDiff.xml; uncommitted `.claude/agent-memory/researcher/*`; peers' worktrees.
