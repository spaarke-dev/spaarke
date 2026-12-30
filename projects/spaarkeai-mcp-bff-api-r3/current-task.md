# Current Task State

> **Last Updated**: 2026-12-29
> **Protocol**: [Context Recovery](../../docs/procedures/context-recovery.md)
> **Format**: CURRENT state only. Each checkpoint REWRITES this file. Target <= 10 KB.

---

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|-------|-------|
| **Task** | Close-out: 039, 090 (049, 080, 019 DONE). Build 113 (`2e60f20634`) is LIVE on DEV since 2026-12-30 08:33:34Z (coordinator: no load on dev, reading is fine). Build 112 (`5c23b8f816`) from 05:09:20Z. Build 111 (`a8c6a2a492`, PR #4885) went live on DEV 2026-12-29 22:54Z. |
| **Step** | Routing run 2 PASSED 2026-12-29: update 8/8, create 8/8, show 7/8, controls 0/12 (`notes/routing-eval-final.md`). Branch `task/mcp-r3-closeout-3` from fresh master, notes only. |
| **Next Action** | (1) Memory test DONE 2026-12-30 (4 at once, 3,057 MB peak sample; step 2 not run; numbers in `notes/deploy-dev-049.md` and #4242). Owner decision open: concurrency limit on large MCP bodies. Then write up and close 039 (criteria in its POML; `deploy-dev-039.md` and `routing-eval-1.md` stand-ins are `deploy-dev-019.md`/`deploy-dev-049.md`/`routing-eval-final.md`). New issue #4961 (polling stops after a 429). (2) 090, then one PR for this branch. |
| **Build 110 checks 2026-12-29** | Wording after Save PASS. 30 MB create PASS on files (29.6 s hang-up, 5 of 5, one Finish, PRJ-000059). Copilot opened the decisions list twice unasked, once only (#4883). |
| **Live results 2026-12-28 23:00 local** | 30 MB set (30,931,570 bytes, 5 files): draft open < 10 s, pre-fill 20.5 s, commit 33.3 s (about 5.5 s per file, one after another) against the host's ~30 s: NFR-01 MISSED; PRJ-000058 created with 4 of 5 files, second Finish replayed (no second project, warning shown). Pre-fill, 20 pages: 11.2 / 10.9 / 12.4 s, plus at most 2.4 s polling: goal 15 s MET. /healthz max 0.62 s. Usability: the progress line stays on "Filling the form" until Next is pressed. |
| **High contrast 2026-12-28** | Checked on the built widgets in headless Edge with forced colours emulated (not in Copilot itself): create form (both steps) and confirm card readable, every control outlined, every tab stop has a visible focus mark, Next reached and pressed by keyboard. One gap: in the step list the current step differs from a later one only by bold text. |
| **Owner decision 2026-12-29** | A create with about 30 MB of files may take longer than 30 s (NFR-01): ACCEPTED, `notes/decisions.md`. The owner knows of two unsent Outlook drafts from run 1; run 2 made up to two more (same records). |

DEV retest of PR #4797 (#4272) PASSED everywhere, results sent. Test records: MAT-000130, PRJ-000054, PRJ-000055, PRJ-000057.
The PR also carries the retest notes from `task/mcp-r3-retest-notes`. Commit hook needs prettier: put `/c/code_files/spaarke/node_modules/.bin` on PATH.
Cowork file upload in the browser: use the input with id `upload-file-button`; the other one blocks Send.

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
2026-12-28 21:50-22:02Z, BFF build 108, Cowork unless noted, all PASS:
- Refusals, no draft opened: 6 files ("At most 5 files can be attached to one draft; 6 were sent."), .zip (`record.file_type_not_allowed`), 12 MB (`record.files_too_large`).
- Same title (PRJ-000053 and PRJ-000054, both "MCP R3 TEST retest B 1227"): no card, Copilot asked which one, then showed the chosen card.
- Assigned To on PRJ-000054 set to contact Test User 1, saved from the card by keyboard, read back from Dataverse. Unticking the only change disables Save.
- Console chat renamed PRJ-000054: saved directly with Undo (by design).
- Light mode (emulated in the tab): card and create form. Keyboard: create form filled and finished, PRJ-000056 `481960a6-9129-4e52-b7cb-ec2abfef1896`; Tab order right, focus visible.
- Filed: #4849 (Console replies with sources show raw markdown), #4850 (Copilot says unsaved after Save), #4851 (focus stays on the footer button after Next).
2026-12-24, all PASS: Console matter and project with pre-fill (3.4-3.8 s), link and filing; show matter in Chat; Cowork create, update, concurrent change ("The record changed; ask again."), assigned attorney declined, project from a file, update from a file.
2026-12-27 retest of PR #4632 (BFF build 101), all PASS; #4621, #4622, #4623 closed: Chat create and update with one "Allow once" and one server call; a new record by title (about 1 minute old) and by number; same-named files in Cowork create, Console Create Matter and Cowork update (stored as "... 1/2/3.docx").
Server times: create_record 1.7-2.5 s; update_record 7.2 s; commit 3.5 s (no file), 9.5 s (37 KB); save 0.9 s; show 2.8 s; find_records 4.1 s.
Not tested live: an email attachment with a repeated name (tests only). Observation, not filed: an update with a file pre-ticks the changes the AI proposes (could go under #4624).
Unexplained: 2026-12-24T16:36:34Z one `spaarke_save_record_changes` on MAT-000127; only the Save button sends it. Not seen again.
Test records on DEV (this session's own): MAT-000126 to MAT-000129, PRJ-000051 to PRJ-000053, their documents, task `91d3d155-58b8-41eb-89e4-1c6116bee677`, two Document Summary runs. Also PRJ-000054 to PRJ-000060, MAT-000130, tasks `382613ab-7ba1-44c0-b1f4-7e675b6bb4da` `988c3cf6-b775-4e6e-be5d-67f640c2aa7b`, `c892fbbc-95c2-4784-b295-6512533b0ecd`, `a2d3852e-9ce4-4b12-b0d4-163ec8a13dae`.
Cowork file attach: use the FIRST `input[type=file]` (`upload-file-button`), before opening the + menu; the labelled one leaves "Remove attachments to send".
Browser: set the viewport to 1280x900 first; at the pane's own size clicks inside the window do not land. After a page load the Copilot sidebar is open: Chat (485,491), Cowork (545,491), box (740,443). Waits on text do not work there; use fixed waits.

## Other findings to file
- The matter lookup in the wizard searches and shows the matter NUMBER only (`Quick Find Active Matters`, `Matter Lookup View` on DEV): a view setting, not our code.
- The bare Console page cannot get a BFF token on a first visit (silent sign-in times out, pop-up blocked); inside the app it works.

## Open owner questions
- #4242: add a concurrency limit for large creates before any environment beyond DEV? Recommendation: yes. (asked 2026-12-30)
- Keep DEV's cache (Redis) size for the large-file test? Issue #4586; recommendation: keep.

## Coordination
- Release coordinator `local_3e41986c-c4c9-45e5-8384-395a824ad1c3`: tell it before the large file set, before merging anything that touches `src/solutions/SpaarkeAi` or `src/client/shared`, and send it the test result, good or bad. No heavy load (owner's NDA test).
- mcp-r2 `local_78d748ef-bf3a-4c12-8666-8435eaf67108`: owns `Api/Mcp/**` until its 090; wants the real 30 MB commit time; #4242 before any environment beyond DEV.
- uac-r2 `local_94feedd9-4df1-43b0-b64b-8f530ca3626a`: reviews caller-path changes. Keep commit and PR wording neutral. ai-consolidation-r1 `local_f1dc2d00-b5fb-4521-a8b0-dc3eca6ef66f`: Services/Workspace and Services/Records/Jobs.
- One local ArchTests run at a time on this PC (system monitor).

## After the checks
- Latency under load for mcp-r2: create_record 2.9-3.7 s and pre-fill 36.5-39.3 s with four 30 MB creates at once (commit under load not measured). Not sent yet.
- Tell the communication owner: `AttachmentDocumentAssociationRung` also matches `sprk_documentname`, capped at 25 unordered rows (promised to mcp-r2).
- 090 wrap-up (`/test-diet`; project CLAUDE.md section 2 names the old single `Mcp.Records.cs` ledger).
- Open issues: #4242, #4250, #4251, #4258, #4270, #4273, #4274, #4275, #4586, #4624, #4633. gh `project` scope for Board #2.

## Gotchas
- After a tool description change Copilot can use its saved copy for one turn: open one throwaway chat before testing.
- `origin/work/spaarkeai-mcp-bff-api-r3` holds 15 project-notes commits not on master: bring them over in 090.
- PR 4566 is merged: new code goes on a new branch from fresh `origin/master`. This branch has master merged in as of 2026-12-24 and carries project notes only.
- Widgets that compile UIC sources must build in a clean checkout with only the widget's own npm install.

---

- **Project**: spaarkeai-mcp-bff-api-r3 - `CLAUDE.md` - `tasks/TASK-INDEX.md`
