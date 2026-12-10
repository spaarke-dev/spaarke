# Current Task State

> **Auto-updated by task-execute and context-handoff skills**
> **Last Updated**: 2026-12-09 (checkpoint: waves 1–3 merged, 004 running)
> **Protocol**: [Context Recovery](../../docs/procedures/context-recovery.md)
> **Format**: CURRENT state only. Each checkpoint REWRITES this file. Target ≤ 10 KB.

---

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|-------|-------|
| **Task** | Coordinator session. Each task runs as an agent in its own worktree branch (`worktree-agent-*` under `C:\code_files\spaarke\.claude\worktrees\`), reset to `work/bff-performance-r1` first; the coordinator cherry-picks its commits onto `work/bff-performance-r1`. Agent cap = 4. |
| **Step** | All code tasks done (002–005, 010–012, 020–021, 030–034) and on the branch; each reviewed, fix rounds merged; uac-r2 OK for 011, 032, 033, 010. Issues filed: #3977, #3986, #3994. |
| **Status** | in-progress (timebox started 2026-12-08) |
| **Next Action** | 2026-12-10 ~05:50Z: 041 DONE (notes/results-2026-12.md; Finish 10.5 s / 17.8 s). Owner said "Yes, extend P4" → task 035 (panel polls via useRegardingPoll). 035: agent commit 1fb9532cf3; adversarial review found F1 (paused=modalOpen locks the panel when the modal is asked for before the first read) → coordinator fix paused=modalOpen && result!==null + regression test (fail-before proven), panel jest 36/36, build:prod OK (bundle 719,994 B, out/ not yet copied to Solution/). Review table in notes/task-035-notes.md. DONE: fix 48936d1df5 pushed to PR #4040. ALSO: uac-r2 filed #4044 (archive pin: no exception text in 502 detail; bind pin to drive item id; unit tests) → task 022 POML b3e40879fd, DONE 6edc0baee4 + review fix 99b045ccb0 pushed to #4040; ISS-004 (other exception-text sites) added to #3903. uac-r2 ACCEPTED 022 (2026-12-10; next DEV candidate after #4040 merges). WAITING: PR #4040 CI (read Tier 2 annotations). OWNER QUESTION OPEN: deploy panel 1.18.14 after #4040 merges (recommended) or now from branch. PANEL DEPLOY needs explicit owner OK because dev has panel 1.18.11 and 1.18.14 also ships already-merged #3096 (shared shell frame/resolvers) + 12-05 shared-lib rebuild: copy out/controls/CommunicationConversationPanel/* to Solution/Controls/sprk_Spaarke.Controls.CommunicationConversationPanel/, pack.ps1 from Solution/, Import-SolutionScoped.ps1, verify solution version 1.18.14 + importjob 100; then live check on MAT-000125 (5 s → 30 s after 3 unchanged; none hidden; none while modal open; immediate on close). 090: delete MAT-000122..125; NFR-03 7-day re-read a week after panel deploy. |

## Task status (see tasks/TASK-INDEX.md)

- ✅ 002, 003, 005, 010, 011, 012, 020, 021, 030, 031, 032, 033, 034 — all reviewed (one adversarial pass each), fix rounds merged; uac-r2 OK for 011, 032, 033, 010.
- ✅ 004 done.
- ✅ 001 done (baseline §8).
- 🔲 040, 041, 090.
- Work branch includes a merge of origin/master (ff1ff47690, 2026-12-09).

## Owner decisions (all in notes/decisions.md)

#d005, #archive-pin, #upload-wizard, #enqueue-fail, #chains-ok, #d021 (keep "Archival skipped" when archive is off; contract test host has a queue double), #finish-overlap-ok, #owner-cache-ok. Coordinator calls reported: Find Similar keeps its own index request; Matter sends still wait for counsel.

## Known limits recorded (no action unless they change)

- 012: first 3 s of polling ignore Retry-After (fine on S0 unless ~15+ analyses start together).
- 021: in a host whose queue does not answer, each interactive email waits 2 s then runs inline; partial job completion within the 2 s window can repeat enrichment/arrived; "Save to SharePoint" while the job is pending → #3986.
- 031: documents filed under a contact/account are indexed with no parent.
- 032/033: files over 10 MiB upload alone; same-name grouping uses lower-case comparison; per-user rate window on 20+ file batches.
- 034: dialog detection uses `[role=dialog],[aria-modal=true]` around the focused iframe — confirm on dev in 041; worst case = keeps polling under the wizard.
- 010: enrichment-created tasks and reply-into-existing-thread ask owner questions uncached (one read each).
- Deploy order: client builds (031–034) reach dev only after the BFF with 030/021 is live (040).

## Issues filed

#3977 (ISS-001 grid overview table-name check), #3986 (ISS-002 Save to SharePoint .eml without attachments; pending-window comment added).

## Machine notes

Very slow: git/gh/dotnet in the background. Never `python -` heredocs. Agents' publish folders go to the recycle bin when done.

## Applicable ADRs
ADR-004, ADR-007, ADR-009, ADR-010, ADR-012, ADR-021, ADR-028, ADR-038, ADR-052
