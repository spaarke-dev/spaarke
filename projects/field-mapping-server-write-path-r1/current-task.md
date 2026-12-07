# Current Task — field-mapping-server-write-path-r1

> **Last updated**: 2026-12-07 ~17:30Z (checkpoint at 86% context). Desktop session `field-mapping-r1`. The owner uses Remote Control: end each turn with the question and its choices in plain text, and don't use AskUserQuestion.
> **Completion plan and open items: [notes/status-report-2026-12-06.md](notes/status-report-2026-12-06.md)** (Tracks A/B/C; updated 2026-12-07).
> Previous version (task 067/068, 029, 035, the walk-through start): `notes/handoff-history/current-task-2026-12-07-pre-trackA.md`.
> State only here; decisions in `notes/decisions.md`, standing rules in the project `CLAUDE.md`.

## Quick Recovery

| Field | Value |
|---|---|
| **Session / worktree** | `field-mapping-r1`, `C:\code_files\spaarke-wt-field-mapping-server-write-path-r1`, on `work/field-mapping-server-write-path-r1`. Pushed; nothing uncommitted. |
| **Active task** | **Track A, nearly done** (owner go "Yes, start Track A", 2026-12-07). All results: `notes/track-a-results.md`. Done and pass: 076c (1a–1d), 036 (2a, 2c–2g), 053 (3a–3f, live repair check 06:20–06:36Z, go-live `2026-12-07T06:13:58.7743309+00:00`), 021 (4a–4d: MAT-000117, 118, 119, 120; 4a+4c run through the wizard's own BFF call because the wizard on dev shows no attorney/paralegal/law firm field). Earlier Track A rows and 053's 5 rows are deleted. **021 test rows still on dev** (delete only on the owner's OK): MAT-000117 `d28ab691-…`, MAT-000118 `c7605664-…` (PROJ-12345.01 is now filed under it and owned by team "Spaarke"), MAT-000119 `1c526de2-…`, MAT-000120 `10f0849a-…` (owner's real-looking name "Brightwater and Acme Mutual NDA", 2 documents + a sent notification email and its .eml). **Owner findings from 021 (2026-12-07 ~17:20Z), open:** (1) the wizard's "Send Notification Email" step does not list the new matter's documents or offer to attach them (feature gap, not this project's files yet: decide owner/issue); (2) matter create is 9 s, owner goal < 5 s. Breakdown in track-a-results "Matter create latency": PostCreate 6.4 s, of which one inline maker `GrantAccess` = 3.76 s; pre-create 2.2 s with repeated metadata/privilege reads (88 Dataverse calls); 2 Service Bus senders built per request. **Next:** propose to the owner a latency task (skip the inline maker grant when the caller can already read the new row through the owning team; cache the per-request metadata/privilege reads; reuse Service Bus senders), and file the email-attachments gap; then update POML 053/021 + TASK-INDEX from the results, the 061 census, 062, 090. **#3862 (DI-061):** merged as 8ffab01acc; word-add-in-r1 owns #3866. Re-time the family read on dev once a uac-r2 candidate carries it. **#3879 (DI-062):** waits on word-add-in-r1 task 158 helper. |
| **Track B (done 2026-12-06/07)** | All merged: #3795 DI-038 (4fad3de935), #3799 DI-060 (6f3aa9d1c7), #3802 task 061 guards (e3041fde1f), #3803 DI-024 (883097ea92), #3804 DI-058 (96b370e6e3). defer-issues, TASK-INDEX and the status report are updated (7770565f65), and the issues are closed. Task 061 stays 🔲 until the census is re-run after 036. DI-025 moves to the next release unless 090 picks it up. |
| **081 follow-up (done)** | Owner: "After Refresh on all". #3820 merged as 1b1a336c01: form New in `MainTab.ModernClient` at 18 on the 8 redirected tables. Imported on dev (owner go "Yes, import it") through the two ribbon-only solutions SpaarkeAccessRibbons and SpaarkeSecureChildRibbons, not SpaarkeMaster: 22:04–22:09Z, PublishXml for the 8 tables only. Then the owner's Regenerate at 02:58Z. -Verify PASS on 23 tables at 03:11Z. Bars read at 03:17Z: New is right after Refresh on all 8 forms; Matter and Project match the owner's order. Notes: `notes/task-081-notes.md`, `notes/command-bar-walkthrough-2026-12-06.md` (f3d69b87d9). Apply helper: `C:\tmp\fm081c\Apply-081c.ps1`; rollback zips: `C:\tmp\fm081c\live\*.pre.zip`. |
| **Command-bar ownership** | Agreed with theme r3 (decisions.md 2026-12-06). Theme r3 owns layout questions and walk-throughs, and I forward any bar answer the owner gives here. This project is the only writer of `sprk.NativeCreate.*` and Push Updates. An import of a NativeCreate change still needs the owner's go in THIS session. Theme r3's SpaarkeMaster re-export will commit the RibbonDiffs; it will send the commit, and I check that our nodes are in ModernClient at 18. |
| **MCP-R2-049-TEST** | Resolved: it was a stale cache. Open: theme r3 says Access is missing on that record, while my 03:22Z read found Access in its overflow. I sent theme r3 that fact (Access is uac-r2's to check: enabled state, not presence). |
| **Worktrees** | Removed: C:/wt038, wt081, wt081b, wt081c, agent-a6098db… (di060), agent-ab6fa3a9… (061). Still locked by agent pid 49912: agent-a3848847699d81d73 (di024), agent-acd0483119c4708c2 (di058); remove in 090 via `scripts/worktree/Remove-WorktreeSafe.ps1` once unlocked. Older merged fm agent worktrees (023, 052c/d/f/g, 056b-*, 028, 051, 063 …) are also left for 090. |
| **Dev state** | Dev BFF is run by uac-r2: candidate 64 (4ade5f9186) live at 05:23Z; candidate 65 (b841ac0897) deploying, then go-live set by uac-r2 (owner go in its session). testuser1 is internal again (uac-r2 AFTER ~03:45Z); its token comes from the az profile `AZURE_CONFIG_DIR=C:/tmp/az-uac-child`. BFF App Insights app id `6a76b012-46d9-412f-b4ab-4905658a9559`; App Service rg `rg-spaarke-dev`. |

## Open owner questions

1. May I add the command-bar ownership agreement to this project's `CLAUDE.md` (§4 Coordination)? Asked 2026-12-06, no answer yet.
(B1 and the test-row deletion are answered; see Active task.)

## Next action

Wait for uac-r2's go-live message (value + /healthz time) and the #3862 implementer's report; act on each as written in Active task. The theme r3 session (`local_26cca126-…`) is opening its PR with an ADR-006 amendment; not ours.

## Known limits carried

- **022:** K2, K3, and K4 (DI-024, now fixed by #3803). **022b:** K1–K6 in `notes/task-022b-notes.md`. **054:** 054a L3, L6–L10; 054b K1–K5; 054c L11–L16; #2728; #2722.
- **045e K8:** push never writes a pair, against the `PushMayWrite` / FR-23 comments. This is wording only; fix it the next time the file is touched.

## Coordination

- Peers: `uac-r2` (`local_54acf7b0-9732-48a1-aa4c-2d840ded57e5`), theme r3 (`local_26cca126-a44e-4abb-801a-1344e3d46968`), ebilling-r1, mcp-r1, spa-r4, provisioning-r1, ontology-r1, word-add-in-r1, intake-pipeline-r1.
- Access defects go to uac-r2 by message only; its access files are not ours to edit (list in POML 056 and the project `CLAUDE.md`).
- Every ribbon import on dev: BEFORE and AFTER messages to theme r3 and uac-r2, one import at a time, an export fresh from dev, and `Test-RibbonExportCurrent`. Prefer the ribbon-only solutions over SpaarkeMaster, because SpaarkeMaster carries web resources. After a long import, publish with a fresh token.
- Office-scope server test legs hit their 20-minute cap (#1474, #1718, #2767). They are not required checks; read the log summary before calling a leg red.
