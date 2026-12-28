# Current Task State

> **Last Updated**: 2026-12-25
> **Protocol**: [Context Recovery](../../docs/procedures/context-recovery.md)
> **Format**: CURRENT state only. Each checkpoint REWRITES this file. Target <= 10 KB.

---

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|-------|-------|
| **Task** | 080 docs, started early (owner, 2026-12-25: sign-in "Later. If you have other work that you can do then proceed"). MINIMAL rigor, main session. Branch `task/mcp-r3-docs` from master. Also waiting: the DEV retest of PR #4632 (BFF build 101 live 2026-12-25T15:16:57Z with it; Console live 2026-12-25T16:16:29Z from 6c616a3f30). |
| **Step** | 080 docs written and checked against the code (tools, codes, limits, links); on branch `task/mcp-r3-docs`, draft PR. Waiting for the retest before it is made ready. |
| **Next Action** | (1) When the owner has signed in to the built-in browser (Copilot page open, tab "seed"): retest Chat create/update (tool calls per "Allow once", #4621), a new record by number and title with latency (#4622), same-named files (#4623); a create wizard and an email attachment in the Console (reload it twice first). Send the result to the release coordinator; tell it before a large-file test. Both Copilot and the Console asked for a sign-in when checked 2026-12-25. (2) Correct the user guide if Chat behaves differently (its Chat/Cowork table, "Allow once", new records found right away), then make the docs PR ready and merge it when all checks are green. 080 is not done before 049. (3) Then the checks left below, 049, 090. Commit hook needs prettier: put `/c/code_files/spaarke/node_modules/.bin` on PATH. |

## Facts for 080, read from code 2026-12-25
- Model-visible: `spaarke_show_record` (read-only, visibility model+app, card URI), `spaarke_create_record` (create URI) and `spaarke_update_record` (card URI) (write, not destructive, idempotent, no explicit visibility = model+app). App-only: `get_record_card`, `get_record_draft`, `search_record_lookup` (read-only); `commit_record_create`, `save_record_changes` (write, idempotent). All closed-world.
- Limits: 5 files, 10 MB each, 30 MB total; .pdf .docx .xlsx .eml; draft 4 h; request 48 MiB; result 64 KiB; description shown up to 24,000 bytes; 5 candidates; lookup 20 rows, 5 checks, 10 s; text 2,000 characters; commit and save deadline 4 min.
- Never editable: Number, Assigned To External, Assigned Attorney 1/2, Assigned Paralegal 1/2, Assigned Law Firm 1/2. Editable: Title, Description, Type, Practice Area, Assigned To.
- Commit is once per draft, not per key. The form is locked during AI pre-fill (55 s poll). An AI value wins over a typed hint. Files are changed by telling Copilot, not in the window.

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
