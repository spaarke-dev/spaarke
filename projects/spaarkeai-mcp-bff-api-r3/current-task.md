# Current Task State

> **Last Updated**: 2026-12-28
> **Protocol**: [Context Recovery](../../docs/procedures/context-recovery.md)
> **Format**: CURRENT state only. Each checkpoint REWRITES this file. Target <= 10 KB.

---

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|-------|-------|
| **Task** | Two things in flight. (a) The create-dialog fixes (#4272, #4588; owner, 2026-12-27: "Fix both first", before the ACME update): merged as 1f2051ea53 (PR #4797), NOT live on DEV yet. (b) 080 docs: PR #4676, branch `task/mcp-r3-docs`. |
| **Step** | (a) Waiting for the release coordinator: pages in the Console round after the external portal; the Copilot create form with BFF build 107. (b) Master merged in, CAPABILITY-INDEX rows renumbered 74-79, user guide checked against the retest. |
| **Next Action** | (1) Merge PR #4676 when every check is green. (2) When the coordinator says the pages are live, retest the five dialogs with own marked test records: a typed name survives Back then Next (Console, Create Matter, Create Project, Summarize Files' Create Project step); record and file survive Back in Create Work Assignment; after build 107 the Copilot create form too. Then tell the owner and provisioning-r1 (information only, no go for ACME). (3) The checks left below, 049, 090. 080 is not `[done]` before 049. Commit hook needs prettier: put `/c/code_files/spaarke/node_modules/.bin` on PATH. |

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

## Results so far
2026-12-24, all PASS: Console matter and project with pre-fill (3.4-3.8 s), link and filing; show matter in Chat; Cowork create, update, concurrent change ("The record changed; ask again."), assigned attorney declined, project from a file, update from a file.
2026-12-27 retest of PR #4632 (BFF build 101), all PASS; #4621, #4622, #4623 closed: Chat create and update with one "Allow once" and one server call; a new record by title (about 1 minute old) and by number; same-named files in Cowork create, Console Create Matter and Cowork update (stored as "... 1/2/3.docx").
Server times: create_record 1.7-2.5 s; update_record 7.2 s; commit 3.5 s (no file), 9.5 s (37 KB); save 0.9 s; show 2.8 s; find_records 4.1 s.
Not tested live: an email attachment with a repeated name (tests only). Observation, not filed: an update with a file pre-ticks the changes the AI proposes (could go under #4624).
Unexplained: 2026-12-24T16:36:34Z one `spaarke_save_record_changes` on MAT-000127; only the Save button sends it. Not seen again.
Test records on DEV (this session's own): MAT-000126 to MAT-000129, PRJ-000051 to PRJ-000053, their documents, task `91d3d155-58b8-41eb-89e4-1c6116bee677`, two Document Summary runs.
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
- Refusals (6 files, 12 MB, .zip), light theme, keyboard, ambiguous title, Assigned To change, Console update.
- Tell the communication owner: `AttachmentDocumentAssociationRung` also matches `sprk_documentname`, capped at 25 unordered rows (promised to mcp-r2).
- 080 docs (main session, touches `.claude/`; include 043's reason codes), then 090 wrap-up (`/test-diet`; project CLAUDE.md section 2 names the old single `Mcp.Records.cs` ledger).
- Open issues: #4242, #4250, #4251, #4258, #4270, #4273, #4274, #4275, #4586, #4624, #4633. gh `project` scope for Board #2.

## Gotchas
- PR 4566 is merged: new code goes on a new branch from fresh `origin/master`. This branch has master merged in as of 2026-12-24 and carries project notes only.
- Widgets that compile UIC sources must build in a clean checkout with only the widget's own npm install.

---

- **Project**: spaarkeai-mcp-bff-api-r3 - `CLAUDE.md` - `tasks/TASK-INDEX.md`
