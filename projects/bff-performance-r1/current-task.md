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
| **Next Action** | 2026-12-10 ~05:50Z: 041 DONE (notes/results-2026-12.md; Finish 10.5 s / 17.8 s). Owner said "Yes, extend P4" → task 035 (panel polls via useRegardingPoll). 035: agent commit 1fb9532cf3; adversarial review found F1 (paused=modalOpen locks the panel when the modal is asked for before the first read) → coordinator fix paused=modalOpen && result!==null + regression test (fail-before proven), panel jest 36/36, build:prod OK (bundle 719,994 B, out/ not yet copied to Solution/). Review table in notes/task-035-notes.md. DONE: fix 48936d1df5 pushed to PR #4040. ALSO: uac-r2 filed #4044 (archive pin: no exception text in 502 detail; bind pin to drive item id; unit tests) → task 022 POML b3e40879fd, DONE 6edc0baee4 + review fix 99b045ccb0 pushed to #4040; ISS-004 (other exception-text sites) added to #3903. uac-r2 ACCEPTED 022 (2026-12-10; next DEV candidate after #4040 merges). WAITING: PR #4040 CI (read Tier 2 annotations). PANEL 1.18.14 DEPLOYED to dev 10:25 UTC (owner OK) and live-checked on MAT-000125: all pass (deploy-log.md). PR #4040 CI: 2 fails = repo-wide NU1903 advisory on Microsoft.Bcl.Cryptography 10.0.2 (master fails too), not ours. Master ArchTests also red: consolidation's #4019 durable-host guard false-positives on CommunicationPostSendJobHandler (CommunicationTelemetry is metrics only); consolidation fixes the guard in #4050 (test-only, waits on owner go + the NU1903 fix). Agreed: NO change to post-send code, NO baseline entry. NU1903 fix = uac-r2 #4049 (pin Bcl.Cryptography 10.0.16), folded into #4050 (19971c647d); #4050 now fixes guard + restore, waits on owner merge go. #4050 MERGED 2acfb2fa73; master merged into work branch 8b17bd928d (post-send 144/144, ArchTests 3309/3309), pushed; #4040 CI: all test shards green (Tier 2 annotations read; advisory link/prettier/skill-size failures are not ours), last shard "rest" was pending. 090: steps 1,2,3,4,6 DONE (fc72718daf, 63af0d40c1, dc03756b36; follow-ups #4064 #4065 #4066 = ISS-005..007). HELD: steps 5,7,8,9 until #4040 merged (owner go) + NFR-03 7-day re-read on/after 2026-12-17. #4040 MERGED 15:07Z 4ab0c73918 (owner go); uac-r2: #4040 queued for DEV candidate 77 (needs owner deploy go there); uac-r2 accepted 492e7aa2df (fail closed); its RAG half overlaps consolidation's open #4069 K1 fix (uac-r2 told consolidation; theirs rebases onto merged master). OWNER 2026-12-10: KEEP test matters MAT-000122..125 until the NFR-03 re-read on/after 2026-12-17, then delete them (with their emails and documents) as part of 090. Candidate 76 LIVE+GATE PASS 15:23Z (rollback a1af4ab364), does not carry #4040. Candidate 77 (95f9c76302, rollback e9d1161deb) LIVE + GATE PASS 23:38:37Z: #4040 + 022 + #4069 live; all project parts on dev. 2026-12-11 owner live send OK (deploy-log). Owner "these need to be fixed": (a) double index = consolidation #4160 merged 1ea131f5e6, dev candidate 80 via uac-r2 -> check App Insights "[ProfileReindex] No re-index after the profile" + one RagIndexing per saved email; (b) task 023 PR #4166 MERGED 2026-12-12 04:00Z 8599517c8b (uac-r2 accepted); needs a DEV candidate (owner deploy go in uac-r2). Filed: ISS-008 #4163, ISS-009 #4164, ISS-010 #4167 (owner decision: refuse or keep when the sender account read fails). NEXT: on/after 2026-12-17 NFR-03 re-read, then delete MAT-000122..125 (owner OK given) and finish 090 steps 5,7,8,9. |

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
