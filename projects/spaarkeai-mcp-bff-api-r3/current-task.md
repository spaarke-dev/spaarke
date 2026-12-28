# Current Task State

> **Last Updated**: 2026-12-24
> **Protocol**: [Context Recovery](../../docs/procedures/context-recovery.md)
> **Format**: CURRENT state only. Each checkpoint REWRITES this file. Target <= 10 KB.

---

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|-------|-------|
| **Task** | Three fixes in ONE new PR (owner, 2026-12-24: "Yes, fix them"): #4621 Chat loop, #4622 new-record lookup, #4623 same-name files. Branch `task/mcp-r3-live-check-fixes` from master. Live checks for 019/039/049 continue after it is on DEV. |
| **Step** | Code and tests done; two adversarial reviews done and every finding fixed (one known limit: a Graph 5xx after the file was stored can leave a second stored copy). Before the merge of master 03ee285b00: server groups MCP records / documents / MCP / creation+ownership / communication 12,156 passed, client 651 + 108 passed. Still to do on the merged tree: ArchTests, publish size, CVE list. |
| **Next Action** | (1) ArchTests (take turns), publish size against fresh master, CVE list; push. Commit hook needs prettier: put `/c/code_files/spaarke/node_modules/.bin` on PATH for the commit; never skip the hook. (2) Open the PR, bind it, send the diff to mcp-r2 and uac-r2; uac-r2 agrees on the exact head; tell the release coordinator BEFORE merging (shared client code republishes the Console; BFF first). (3) After the DEV deploy retest Chat, new-record lookup, same-name files. (4) Checks left: refusals (6 files, 12 MB, .zip), light theme, keyboard, ambiguous title, Assigned To change, Console update; large files (message the coordinator first); routing eval with the owner. (5) #4624, 080 docs, 090 wrap-up. |

## How to run the live checks
- The owner signed in (24 December) in the built-in browser. Console: `https://spaarkedev1.crm.dynamics.com/main.aspx?pagetype=webresource&webresourceName=sprk_spaarkeai` (inside the app; the bare web resource has no Xrm). Copilot: `https://copilot.cloud.microsoft/chat`, tab "tab-2"; Chat / Cowork switch is under the message box.
- Test data: root `CLAUDE.md` section 6, "Test data on dev needs no approval" (own records, clearly marked, DEV only). Name everything `MCP R3 TEST ...`. Never choose "Always allow" in Copilot.
- The upload tool cannot reach inside the app's inner frame: set the file with a DataTransfer on the wizard's `input[type=file]` whose accept has `.xlsx`.
- Logs: PowerShell, `az monitor app-insights query --app 6a76b012-46d9-412f-b4ab-4905658a9559`, single-quoted KQL literals.

## Results so far (2026-12-24)
| Check | Result |
|---|---|
| Console matter, pre-fill from a DOCX | PASS. MAT-000126 (`dca62b2d-8edc-42b9-a23d-5864e7d3b683`), pre-fill 3.8 s, file saved and summarised. Practice Area stayed empty: DEV has no "Litigation" practice area. |
| Console project, linked and pre-filled | PASS. PRJ-000051 (`eba133db-bc3a-4aae-adee-4ff13447404c`), pre-fill 3.4 s, N:N link 204, filed under MAT-000126 (`sprk_regardingrecordid`, `sprk_accessinheritance`), file saved. About 15 s from Finish to done. |
| Copilot Chat, show matter | PASS (card right, dark theme). Routing: "Show matter MAT-000126 in Spaarke" picked `spaarke_find_records` once and `spaarke_show_record` once. |
| Copilot Chat, create | **FAIL, 3 of 3.** After "Allow once" the server answers ok and the form shows for a few seconds; then Copilot asks to run `spaarke_create_record` again with a NEW idempotencyKey and hides the form. Cancel leaves an empty reply; a reload shows an empty reply. No record is created, one unused draft is left per try. |
| Cowork, create from text | PASS. MAT-000127 (`8138ace8-4fc1-408a-9d65-a7bd99f8b0fb`), created once, creator = the owner, commit 1.8 s. Copilot says "press Create"; the button says "Finish". |
| Cowork, update | PASS by id: card shows old and new, unticked change turns Save off, "Saved." and the row changed. |
| Cowork, concurrent change | PASS. "The record changed; ask again.", Save off, the newer text kept. |
| Cowork, assigned attorney | PASS. Copilot declines and offers Assigned To; no tool call. |
| Cowork, project from a file | Record PASS: PRJ-000052 (`13b9bf86-4b0d-439c-9209-b672f88405e0`); the whole file arrived (36,856 bytes), pre-fill 4.4 s. File NOT saved: same name already used on PRJ-000051 (#4623). The AI title replaced the requested one (#4624). |
| Cowork, update from a file | PASS on MAT-000127: file question unanswered keeps Save off; description and file saved (document `72bd9de7-dc67-4607-b906-61d17b88614e`), unticked title left alone. Found by number about 24 minutes after the create. |
| Copilot Chat, update | **FAIL**, same loop as create. |
| New record by number or title | **FAIL.** `record.not_found` 1.5 and 3 minutes after the create: `RecordToolSupport.ResolveAsync` looks only in the search index; an id is read directly and works. |

**Chat loop, corrected (see the comment on #4621):** mcp-r2 saw run_playbook ask, run once and not loop on 2026-12-10, so permission + window alone does not explain it. The older reasoning follows.

**Chat loop, first reasoning:** `spaarke_run_playbook` (write + window) and `spaarke_create_task` (write, no window) ran in Chat with NO permission request and did not loop (the account probably has them on "Always allow"; not confirmed). The loop was seen only after "Allow once" on a tool that opens a window. Best explanation: Copilot Chat replays the turn after "Allow once" when the tool opens a window. Not proven: the direct test is "Always allow" on one of our two tools (owner's account setting). Marking the two tools read-only, as `spaarke_compose_email` is, would remove the request: a looser control, owner decides.

**One unexplained save:** 2026-12-24T16:36:34Z, `spaarke_save_record_changes` on MAT-000127 (description). Checked: (a) the owner thought completing a decision may have done it; it does not fit, because the write came through the record card's own save tool, no server code for decisions writes a matter description, and no decision call is logged between 16:20Z and 16:45Z; (b) this session's only click in that window was Approve at 16:36:25Z, then waits; (c) in the code only the Save button's onClick sends it; one repeat did not save. The audit shows the owner's account, which this session's browser also uses, so it cannot tell who pressed. Still unexplained: watch for it in the next checks.

Other test records: task `91d3d155-58b8-41eb-89e4-1c6116bee677` on MAT-000126, one Document Summary run `44ebdb07-...`.
Issues filed: #4621 Chat loop, #4622 new-record lookup, #4623 same file name, #4624 usability.
Cowork file attach: use the FIRST `input[type=file]` (`upload-file-button`), before opening the + menu; the labelled one leaves "Remove attachments to send".
Browser: set the viewport to 1280x900 first; at the pane's own size clicks inside the window do not land.

## Other findings to file
- The matter lookup in the wizard searches and shows the matter NUMBER only (`Quick Find Active Matters`, `Matter Lookup View` on DEV): a view setting, not our code.
- The bare Console page cannot get a BFF token on a first visit (silent sign-in times out, pop-up blocked); inside the app it works.

## Open owner questions
- Keep DEV's cache (Redis) size for the large-file test? Issue #4586; recommendation: keep.

## Coordination
- Release coordinator `local_3e41986c-c4c9-45e5-8384-395a824ad1c3`: tell it before the large file set, before merging anything that touches `src/solutions/SpaarkeAi` or `src/client/shared`, and send it the test result, good or bad. No heavy load (owner's NDA test).
- mcp-r2 `local_78d748ef-bf3a-4c12-8666-8435eaf67108`: owns `Api/Mcp/**` until its 090; wants the real 30 MB commit time; #4242 before any environment beyond DEV.
- uac-r2 `local_94feedd9-4df1-43b0-b64b-8f530ca3626a`: reviews caller-path changes. Keep commit and PR wording neutral. ai-consolidation-r1 `local_f1dc2d00-b5fb-4521-a8b0-dc3eca6ef66f`: Services/Workspace and Services/Records/Jobs.
- One local ArchTests run at a time on this PC (system monitor).

## After the checks
- Large set (30 MB in 5 files, 30 s limit), 20-page pre-fill timing, #4242 memory, widget polling stop at 55 s, routing eval with the owner.
- Client fixes: #4588 with #4272 (before customers use this).
- 080 docs (main session, touches `.claude/`; include 043's reason codes), then 090 wrap-up (`/test-diet`; project CLAUDE.md section 2 names the old single `Mcp.Records.cs` ledger).
- Open issues: #4242, #4250, #4251, #4258, #4270, #4272, #4273, #4274, #4275, #4586, #4588. gh `project` scope for Board #2.

## Gotchas
- PR 4566 is merged: new code goes on a new branch from fresh `origin/master`. This branch has master merged in as of 2026-12-24 and carries project notes only.
- Widgets that compile UIC sources must build in a clean checkout with only the widget's own npm install.

---

- **Project**: spaarkeai-mcp-bff-api-r3 - `CLAUDE.md` - `tasks/TASK-INDEX.md`
