# Current Task State — `unified-access-control-r2`

> **Format:** CURRENT state only; rewrite at each checkpoint, keep ≤ 10 KB. Standing rules: project `CLAUDE.md`. Every ruling: `notes/decisions.md`.

> **Last Updated**: 2027-01-01. **LIVE on dev: build 127 = 072bb1ce0676451d2655c51d7616a59259cbfa1e, Console a2956b212e53, since 2026-12-31T23:31Z.** Way back: server 126 = 891811a6ce768c2922b7530a85c95991ccc2c42f WITH Console 4d27aac7bf49, 3 counts first (decisions.md); then server 125 = 4c684a49f893cc7116a040f2ad21e91d481561bf alone (tell consolidation-r1); then 124 = cfea77076ea200f59c174c96c9a9cccbb3e0aefe alone; then 123 = 74fdbe80a65c3051b88825fb4e48b74a5523050f alone; then 122 = 5b3e41f0cd; then 121 = b9906fcb8a, then page 4597199b0e6e (Console 4d27aac7bf49 stays); then server 120 = 4bd8b74469, then Console ecece69571ee; then server 119 = c3f30e53a5 alone, locks stay; then saved row RECALL-SESSION-FILE, then 118 = 8620de2d16; then 117 = 1e85f4a259 (server alone); then 116 = e81be54b7c with Console and both saved pages; then 115 = 0a3b89d1bf with its Console (6d2c0372f2) and page, open FAMILY requests must be 0; then 114 = cd08965c20 with Console 18556e093d33; then server to 113 = 2e60f2063431f627d3dd05cd7014639db5a12f47 AND Console to 79d4084b32 (Compose text saved first; to me when a match confirmation or renewal row exists); then server alone to 112 = 5c23b8f816a6f68bf5a329bcf06571a756d86d80; 112 is the oldest: 111 is closed, the IP column locks need 112. Sealing started 2026-12-27T01:58:50Z. Deploys: Release coordinator.
>
> **Environment:** az device-code sign-in, subscription 484bc857 (dev). Prepend `C:\nvm\v22.18.0` to PATH for every commit (husky). Never `--no-verify`. Scratchpad S = `C:/Users/ralph/AppData/Local/Temp/claude/s/848510169873/scratchpad`.

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|---|---|
| **Mode** | Wrap-up. uac-r2 is the access gate for peers: read, answer AGREE or findings at a full SHA, record in `decisions.md`. **DEPLOYS: only the Release coordinator (local_3e41986c-c4c9-45e5-8384-395a824ad1c3).** Any other live action needs the owner's go IN THIS SESSION for an exact SHA; a relayed go is not a go (design decisions may be relayed). At most 2 agents; Opus; two passes for auth. Each session merges its own PRs with my AGREE and clean checks. |
| **Owner questions** | **OPEN, asked here 2027-01-01:** should every task the AI finds in a received email wait for a yes ("Yes, always ask" / "Keep as it is", I recommend yes)? Answer goes to consolidation-r1, which touches nothing there before. THEN, one at a time: email limits (N/uac-r2-email-limits-2027-01-01.md); matter health off until needed (N/uac-r2-matter-summary-2027-01-01.md, end); **ALSO OPEN:** PR 5156, remove the playbook "Send Email" step (yes goes to messaging-r4, verbatim). |
| **Due from peers** | Landed SHAs: 5156 (AGREE, owner yes first), 5160 (AGREE), 5118, sign-in library 2.3.0 (7afb25934a). consolidation-r1: save to matter A and B, page-sent text PR 1 and 2, #5143, session files, central prompt sentence PR 1 and 2, wizard fix (N/uac-r2-wizard-people-prefill-2027-01-01.md), prompt runs. mcp-r2 (local_78d748ef): matter summary AGREE 2a133bb3d9 (owner yes there, landed SHA due); card key, playbook limit. onboarding 045; 046 (design agreed, N/uac-r2-onboarding-046-design-answer-2027-01-01.md; schema already on dev, onboarding asks keep/remove; live role line: ask here). rules: 405o S2b (N/uac-r2-405o-S2a-answer-2027-01-01.md), rows 160, 164, renewal Task close. rre-408b: 408b-2 -Verify. intake: shape of 5123. 063h code. |
| **NEXT ACTION** | Answer what arrives, own guide PR 5162 open at 2ccec7cc07 (C:/wt/guidefls): merge when green, then remove the worktree. Full SHAs to come: 063g, 046, 511 registration, 405as, shared level walk (intake). Renewal check table on dev: -WhatIf to me first. Private notes in N, all 2027-01-01: uac-r2-mcp-card-key, uac-r2-matter-summary, uac-r2-task-from-email-level, uac-r2-email-limits; also supplied-text-rule-shape-2026-12-31, uac-r2-sent-text-answer-2026-12-31, 5139-shape, uac-r2-511-answer-2026-12-28, uac-r2-row-164-close-finisher-2026-12-30, uac-r2-405m-M2-answer-2026-12-31, uac-r2-pr5134-baseline-pass-2026-12-31. IP's look on 125 still open. PR 5118 merges after the SpaarkeMaster release, dry-run list to me. 414 c2c SHA. Stop-first is the normal way on dev. ACME: nobody calls its scm address, no deploy there. 405l live steps: each its own owner's go. **Own next:** level of a task made from an email (private; read-only count on dev, then shape); owner step in ReparentAsync (N/uac-r2-unknown-outcome-followup.md; two Opus passes); family copy after a move (private); #5057. |

## Awaited
1. **Onboarding** (local_88c89de6): 033, 037, 042 (second pass, with 047's role), 062, 063; live steps on DEV need the owner's go here.
2. **IP** (local_81160a7a): design of the list of unfinished raises before code; slice "routine close + reopening" to me first; contract change for lapse slice A before code; DEF-61 design; PCT slice 3: both owner lines AGREED 43a9db36e3, rest of the slice open (10-minute rule with a test).
3. **Rules** (local_4d54f7e0): task 600 review screen: AGREE 41b6025b69; neutral text of rows 107-133; 405aj; solution source for the five 405h slice 6 columns, then its live step (`-WhatIf` list, owner's go); 405ah slices; lapse slices A to H.
4. **Rules 408b**: 511; 408b-2, 417.
5. **Rules 414** (local_40bb426b): 4737 merge check; 414c to f (two passes for c, e, f).
6. **Word add-in** (local_d857e298): slice 2 with the unconfirmed-email rule: SHA after its Opus pass.
7. **Provisioning** (local_c07833dc): ACME run order and BFF SHA (nobody gets an IP role at a customer on SpaarkeMaster 1.6.0.0 alone).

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
Handed over to the release coordinator (`docs/procedures/release-coordination.md`). Gate query: `notes/gate-bff-dev.ps1 -Start <ISO>`.

**Gate baseline noise:** SECURE-CENSUS warnings 24–48 per 30 min; start-up Redis timeout; Organization.svc 500 (~1); webhook 401 ~2/day; anonymous GET / 401; #2197 403 by-analysis; #3005 triggerphrases fault; sprk_externalrecordaccesses 400 (~20/day); RetrievePrincipalAccess 404. A restart overlaps old and new process ~20 s.

## Notice list
**BEFORE / LIVE / GATE:** ebilling local_30cf05b5-ae55-4588-9fbb-b39b1093d5f6; contracts-r2 local_4b9e6f54-af11-4f41-854e-60f66968649b; field-mapping local_ea19e2cc-fbe1-4041-ac63-449ed8cccf6b; word-add-in local_d857e298-8a0c-4815-ae17-ca7e087eafa3; intake local_2df7a54d-6642-484c-b142-188761c4df4e; ai-consolidation local_f1dc2d00-b5fb-4521-a8b0-dc3eca6ef66f; rules-engine local_4d54f7e0-1205-4439-b10a-98168ef2752f; messaging-r4 local_200a8a1d-f1a7-42d0-8e6b-76cf53c42dca; ontology local_b4304758-3423-4111-9df5-9f6286f31743; ip-module local_81160a7a-39e8-4363-82bb-3c1491cfb17d; onboarding local_88c89de6-2882-460f-aa55-f624cc20a6fd; rules 414 local_40bb426b-9bac-41c2-a50a-b7093d6ec210. **GATE only:** provisioning local_c07833dc-a83d-4b31-af51-ec9ad3fd594f. **Task sessions:** rules 412 local_52bf83b9-7ac4-4740-9c89-e8672c8ec736; rules 409c/408b local_864c1c8b-d082-4476-ab70-226d6b6a85c0.

## Older items
ACME B consent; #4183; #4187; Miss sweep off until rules 700/702; the temporary DEV test role stays until the rate check on the new Procedures page; removal on the owner's go.

## Worktrees and leave alone
`C:/wt405h`, `C:/wtflk`: removable with the safe script. wtdep50-77: ask before removing. Leave: untracked 0-byte DirectMessageParticipantSharesTests.cs; stash e7cf90513a; `C:\wtD\scripts\logs\`; C:/wtrib RibbonDiff.xml; uncommitted `.claude/agent-memory/researcher/*`; peers' worktrees.
