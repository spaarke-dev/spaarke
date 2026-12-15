# Current Task State — `spaarkeai-word-add-in-r1`

> **Last Updated**: 2026-12-15 (by context-handoff). CURRENT state only, rewritten each checkpoint. Standing directives: project `CLAUDE.md`. History: git log and `notes/handoff-history/2026-12.md` (do not load on recovery).

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|-------|-------|
| **Task** | Two lanes: task 156 (#144 part 3, re-filing an email document re-files its Communication) and #3880 (chat/message attachments filed like their Resolved message, no POML yet) |
| **Step** | 156: part 156b (PUT delegation + shared C re-file completion step) agent running in `C:\wt156`. #3880: built in `C:\wt3880`; agent finishing the backfill-listing item |
| **Status** | in-progress (owner: "proceed with next items" 2026-12-13; "We build it now" for #3880 2026-12-14) |
| **Next Action** | Wait for the 156b and #3880 agent reports. Then: #3880 → my review (code-review + adr-check), write POML 163 for #3880 + TASK-INDEX row, push, PR, uac-r2 two Opus passes, owner merge go; add option 659490007 on dev before its dev deploy (owner go given). 156 → part 156c (chat tool, UpdateRecordActionCore/ActionSeam with the named-principal rights source, DataverseUpdateHandler refuses), then 156d (push tests, ArchTest guard, gates, publish delta), then review, PR, uac-r2 two passes |

### Critical context
- Every decision for both lanes is in the task notes on the task branches: `C:\wt156\projects\spaarkeai-word-add-in-r1\notes\156-notes.md` and `C:\wt3880\projects\spaarkeai-word-add-in-r1\notes\3880-notes.md`. Read them before briefing any agent.
- One build agent per worktree at a time; use absolute paths in briefs (a relative path once created a stray file in this worktree).
- In this worktree, leave the two `.claude/agent-memory/researcher/*` files alone.

## Lane 156 (`C:\wt156`, branch `task/wai-156-email-doc-refile-delegates`, not pushed)
- Commits: plan notes; 923d2ed826 (156a gate `EmailDocumentWriteGate`), 19dd274974 (156a Write-on-C extracted as `CommunicationWriteRule` + `IRecordRightsSource`/`CallerTokenRightsSource`), dba946574f (access floor test pinned to D7).
- Owner: D1 also confirm C; D3 no-person writers refuse; D4 delete `DataverseUpdateHandler` separately (not in 156).
- uac-r2: plan accepted (D2/D5/D6, G1–G4), Q1–Q4 accepted with conditions, G2 restated as D7. Two Opus passes on the code when 156a–c are ready.
- Filed #4311 (communications have no own narrowing; owner decision via uac-r2).
- Remaining: 156b (running), 156c, 156d, publish-size delta, code-review + adr-check, PR (must say the chat `update_record` link-column gap is pre-existing and closed by 156).

## Lane #3880 (`C:\wt3880`, branch `task/wai-3880-message-attachment-filing`, not pushed)
- Commits: b42dfcb784 (schema option 659490007 in SpaarkeMaster), ef6766ee1a (classifier `HasFollowers`), b60773984f (shared `CoreAncestorResolver` fix: own-Restricted equal to parent no longer recorded as inherited; also fixes outbound .eml), b5b8c4d05b (materializer via `AtCreate`, Direct messages not filed, missing mirror refuses), 02cae4bbd7 (tests). Gates: build 0/0, 12,624 passed, ArchTests 3,481/3,481, leak IDENTICAL 28/28, publish +5.6 KB.
- Owner: schema value approved (solution + dev add before deploy); Direct/private messages not filed.
- uac-r2: plan accepted U1–U5; told about the shared U1 fix and U4.
- Filed #4313 (Office JIT writer grants follow the container, not the filing record).
- Running: backfill listing widened to Email + Message (our own 158 test updated deliberately).
- messaging-r4 waits on #3880 live on dev; tell them when live, incl. "a Resolved message's attachment appears on its record's documents" for their task 030.

## Waiting on the owner (manual, when convenient)
- Live checks of 162/162b in Word on dev (secure copy save + View Only refusal; hidden matter name in the briefing/viewer); live DEV `permanentDelete` check (needs go).

## Open items (owner's pick, later)
- #3879 follow-up (DI-062) ReconciledEmailFiling via CreateFiling; task 157 (Outlook Change/Clear dialog, after 156); tasks 125, 128, 135, 090 wrap-up.
- Known limits filed: #4202, #4205. Deploys pending owner: PCFs CommunicationConnections 1.8.0, RegardingResolver 1.6.12; code pages; dev backfill; ACME 1.3.8.0. WritesEnabled stays OFF.

## Dev BFF
- Dev baseline is build 88 (7ec14b022b), GATE PASS. Our 162/162b are on dev since build 82.
- Procedure: BEFORE → check range; LIVE + GATE → signed-in probe only with the owner's go (base `https://spaarke-bff-dev.azurewebsites.net`, token `api://1e40baad-e065-4aea-a8d4-4b7ab273458c`).
