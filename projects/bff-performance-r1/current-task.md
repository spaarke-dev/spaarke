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
| **Next Action** | 2026-12-10 05:00Z: 041 MEASURED (notes/results-2026-12.md, notes/remeasure-2026-12-10.md): Finish 10.5 s / 17.8 s (targets met); send server 5.5 s / 8.3 s; all jobs completed 1st attempt. FINDING: dev by-regarding load is CommunicationConversationPanel (fixed 5 s setInterval, Matter/Project/SR/WA forms); CommunicationTimelineRegarding is on no form, so P4 cannot move NFR-03. WAITING ON OWNER: extend P4 to the panel (poll via useRegardingPoll, deploy the panel)? Yes → new task 035 (agent, own worktree), panel deploy needs owner OK, then mark 041 done. No → file issue, mark 041 done. Branch pushed with 492e7aa2df (retry fixes, NOT on dev yet), 0c701cdba3 (PCF bumps), notes; follow-up PR open. 090: delete MAT-000122..125, 7-day NFR-03 re-read. |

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
