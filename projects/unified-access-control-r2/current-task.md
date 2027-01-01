# Current Task State — `unified-access-control-r2`

> **Format:** CURRENT state only; rewrite at each checkpoint, keep ≤ 10 KB. Standing rules: project `CLAUDE.md`. Every ruling: `notes/decisions.md`.

> **Last Updated**: 2027-01-01. **LIVE on dev: build 129 = e59661bb021f42ef71412115314dcfb95586e3ea, Console 70daef9d3969, since 2027-01-01T18:50Z.** Way back: server 128 = 5dd8bd0ff8, Console eb98113b42f1 and four saved pages together; then server 127 = 072bb1ce06, Console a2956b212e53 and page 13a17bcf54cf together (decisions.md); then server 126 = 891811a6ce WITH Console 4d27aac7bf49, 3 counts first (decisions.md); then server 125 = 4c684a49f8 alone (tell consolidation-r1); then 124 = cfea77076e alone; then 123 = 74fdbe80a6 alone; then 122 = 5b3e41f0cd; then 121 = b9906fcb8a, then page 4597199b0e6e (Console 4d27aac7bf49 stays); then server 120 = 4bd8b74469, then Console ecece69571ee; then server 119 = c3f30e53a5 alone, locks stay; then saved row RECALL-SESSION-FILE, then 118 = 8620de2d16; then 117 = 1e85f4a259 (server alone); then 116 = e81be54b7c with Console and both saved pages; then 115 = 0a3b89d1bf with its Console (6d2c0372f2) and page, open FAMILY requests must be 0; then 114 = cd08965c20 with Console 18556e093d33; then server to 113 = 2e60f20634 AND Console to 79d4084b32 (Compose text saved first; to me when a match confirmation or renewal row exists); then server alone to 112 = 5c23b8f816; 112 is the oldest (IP column locks). Sealing started 2026-12-27T01:58:50Z. Deploys: Release coordinator.
>
> **Environment:** az device-code sign-in, subscription 484bc857 (dev). Prepend `C:\nvm\v22.18.0` to PATH for every commit (husky). Never `--no-verify`. Scratchpad S = `C:/Users/ralph/AppData/Local/Temp/claude/s/848510169873/scratchpad`.

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|---|---|
| **Mode** | Wrap-up. uac-r2 is the access gate for peers: read, answer AGREE or findings at a full SHA, record in `decisions.md`. **DEPLOYS: only the Release coordinator (local_3e41986c-c4c9-45e5-8384-395a824ad1c3).** Any other live action needs the owner's go IN THIS SESSION for an exact SHA; a relayed go is not a go (design decisions may be relayed). At most 2 agents; Opus; two passes for auth. Each session merges its own PRs with my AGREE and clean checks. |
| **Owner questions** | Answered 2027-01-01 ~15:55Z in the coordinator's session: "3. Yes to both uac-r2 questions" = email tasks always ask; PR 5156 may merge (told messaging). Also yes: consolidation-r1 uploads, onboarding keeps the dev columns and merges 5173. NEXT, one at a time: email limits (N/uac-r2-email-limits-2027-01-01.md); matter health off until needed (N/uac-r2-matter-summary-2027-01-01.md, end). |
| **Due from peers** | Landed SHAs: 5180 (47b393ea08), 5182 (1822248bab), 5183 (d811382bdd), 5173, 5174 (AGREE 4432654003), 5179 (AGREE 70cb64a2d7), 063g (f84dd3ae9b), 063h (c51345e82b), picture fix (ddae047aab), 5118, sign-in library 2.3.0 (7afb25934a). consolidation-r1: save to matter, page-sent text, #5143, session files, central sentence, wizard fix, prompt runs. mcp-r2 (local_78d748ef): matter summary AGREE 2a133bb3d9; card key, playbook limit. onboarding 045; live role line: dry run, then ask here. rules: row 181, S2c-2, rows 160, 174, 180; 414 c3b shape. rre-408b: 408b-2 -Verify, 511. IP: DEF-66 full SHA. intake: shape of 5123. |
| **NEXT ACTION** | **Building: Needs Review list, worktree C:/code_files/spaarke-wt-uac-needs-review, branch fix/needs-review-waiting-tasks: 00e9ea9ab5 local; review done; ASKED the owner: Read (Deep) on sprk_emailreviewlog for Spaarke Core User; then PR, merge, row on dev.** Dev test card of mcp-r2 agreed at cfab51c5db (after IP's look, then back to 129). 129: look of PR 5187 PASSED 19:32Z (records TEST-UAC-5187 stay). IP's look is next. Agreed, landing due: 5199, 5201, drafted email, active tab, message columns. Awaited: chat writes PR. Card test on dev ~21:15Z. Owner said YES (2027-01-01): show emails with a waiting task in the Needs Review list on dev (grid configuration + count, one source). Later questions, one at a time: email sending limits; remove a temporary dev access; matter health card off; rule's "Review assessed communication" task. Landed today, beside build 129: 5174, 5195 (live; control 1.6.17 + script 1.5.1 = 5201, landed dadced29a6, before any SpaarkeMaster package), 5196, 5190, 5191. Agreed, SHA due: 5199 (c081c12f21), 5118 (1a78ef8f33), 5198 (71e66cf727; waits for the owner's answer on texts). Shapes agreed, full SHA due: links in answers, email helper + second PR, reviewStatus of the agreement review (private notes), onboarding 044. **Own next:** level of a task made from an email at the confirm (private note); 2b (N/uac-r2-ip-right-family-lock-answer-2027-01-01.md; tell rules-engine-r1 before it is in a dev build and before the lock question); owner step in ReparentAsync (N/uac-r2-unknown-outcome-followup.md, two passes); family copy after a move (private); #5057. IP's look on 128 waits for the owner's sign-in. Renewal check table: -WhatIf to me first. ACME: nobody calls its scm address. Stop-first is the normal way on dev. |

## Awaited
1. **Onboarding** (local_88c89de6): 033, 037, 042 (second pass, with 047's role), 062, 063; live steps on DEV need the owner's go here.
2. **IP** (local_81160a7a): design of the list of unfinished raises before code; slice "routine close + reopening" to me first; contract change for lapse slice A before code; DEF-61 design; PCT slice 3: both owner lines AGREED 43a9db36e3, rest of the slice open (10-minute rule with a test).
3. **Rules** (local_4d54f7e0): neutral text of rows 107-133; 405aj; solution source for the five 405h slice 6 columns, then its live step (`-WhatIf` list, owner's go); 405ah slices; lapse slices A to H.
4. **Rules 408b**: 511; 408b-2, 417.
5. **Rules 414** (local_40bb426b): 4737 merge check; 414c to f (two passes for c, e, f).
6. **Word add-in** (local_d857e298): slice 2 with the unconfirmed-email rule: SHA after its Opus pass.
7. **Provisioning** (local_c07833dc): ACME run order and BFF SHA (nobody gets an IP role at a customer on SpaarkeMaster 1.6.0.0 alone).

**Rules for reading:** a clean master merge keeps an AGREE, a conflict comes back. IP branch carry-over: the landed head may differ only under `projects/spaarke-ip-module-r1/`, except `notes/ip-fact-contract-v1.md`. CI: read the unit-test verdict in Router; "no verdict" is not a pass. PRs on the IP branch have no full CI: complete local runs.

## AGREED earlier, waiting in their sessions
Rules 600 41b6025b69, 309a554240, e13650f4dc; IP 56d708c310 (live after DEF-40), 4a779bcf70, 79eb74373c, deac7d978c.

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

**Gate baseline noise:** list in this file at commit c2604f1cdb.

## Notice list
**BEFORE / LIVE / GATE:** ebilling local_30cf05b5-ae55-4588-9fbb-b39b1093d5f6; contracts-r2 local_4b9e6f54-af11-4f41-854e-60f66968649b; field-mapping local_ea19e2cc-fbe1-4041-ac63-449ed8cccf6b; word-add-in local_d857e298-8a0c-4815-ae17-ca7e087eafa3; intake local_2df7a54d-6642-484c-b142-188761c4df4e; ai-consolidation local_f1dc2d00-b5fb-4521-a8b0-dc3eca6ef66f; rules-engine local_4d54f7e0-1205-4439-b10a-98168ef2752f; messaging-r4 local_200a8a1d-f1a7-42d0-8e6b-76cf53c42dca; ontology local_b4304758-3423-4111-9df5-9f6286f31743; ip-module local_81160a7a-39e8-4363-82bb-3c1491cfb17d; onboarding local_88c89de6-2882-460f-aa55-f624cc20a6fd; rules 414 local_40bb426b-9bac-41c2-a50a-b7093d6ec210. **GATE only:** provisioning local_c07833dc-a83d-4b31-af51-ec9ad3fd594f. **Task sessions:** rules 412 local_52bf83b9-7ac4-4740-9c89-e8672c8ec736; rules 409c/408b local_864c1c8b-d082-4476-ab70-226d6b6a85c0.

## Older items
ACME B consent; #4183; #4187; Miss sweep off until rules 700/702; temporary DEV test role: removal on the owner's go.

## Worktrees and leave alone
`C:/wt405h`, `C:/wtflk`: removable with the safe script. wtdep50-77: ask before removing. Leave: untracked 0-byte DirectMessageParticipantSharesTests.cs; stash e7cf90513a; `C:\wtD\scripts\logs\`; C:/wtrib RibbonDiff.xml; uncommitted `.claude/agent-memory/researcher/*`; peers' worktrees.
