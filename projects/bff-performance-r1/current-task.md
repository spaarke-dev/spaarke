# Current Task State

> **Auto-updated by task-execute and context-handoff skills**
> **Last Updated**: 2026-12-08 (late, checkpoint at 86% context)
> **Protocol**: [Context Recovery](../../docs/procedures/context-recovery.md)
> **Format**: CURRENT state only. Each checkpoint REWRITES this file. Target ≤ 10 KB.

---

## Quick Recovery (READ THIS FIRST)

| Field | Value |
|-------|-------|
| **Task** | Waves 1–3 (coordinator session). Each task runs as an agent in its own worktree branch (`worktree-agent-*` under `C:\code_files\spaarke\.claude\worktrees\`), reset to `work/bff-performance-r1` first; the coordinator cherry-picks its commits onto `work/bff-performance-r1`. Agent cap = 4. |
| **Step** | Running agents: **fix-020** (opus), **fix-030** (opus), **wave3-032** (opus), **fix-031** (sonnet). |
| **Status** | in-progress (timebox started 2026-12-08) |
| **Next Action** | On each agent report: verify, cherry-pick its commit(s), update TASK-INDEX.md. Then: (1) after fix-020 + fix-030 land → merge origin/master into the work branch (known conflict: `ArchiveExistingAsync` `ArchiveToSpeAsync(...)` call from PR #3907 — keep master's form, add the two attachment args), build BFF, run scoped tests; (2) launch **021** (defer interactive send tail, opus) after fix-020 merged — it must move the enqueue after the attachment rows and use the pinned-version payload; (3) **034** (poll backoff, sonnet) after 021; **010** (owner-lookup cache, opus) after 021 → uac-r2 review; (4) 032 done → send its concurrency summary to uac-r2 (SendMessage to `uac-r2`), then **033** (opus) after 032 → uac-r2 review; (5) **004** after 010. |

## Task status (see tasks/TASK-INDEX.md)

- ✅ 002, 003, 005, 011 (uac-r2 OK 2026-12-08 with two conditions, pinned by tests eed1d3ca83), 012 (reviewed clean; K: fast-window polling ignores Retry-After for 3 s — fine on S0 unless ~15+ analyses start at once).
- 🟡 001 blocked on the owner: two Create Matter Finish runs on dev (with and without wizard files attached) — hand steps `notes/baseline-2026-12.md` §5; dev now runs **candidate 69** (87838be08e), which changes the send path, so the baseline is on 69.
- 🔄 020 merged (efee95072b, b129bc4629); fix round running (review findings 1,3,4,5,8 + owner decision #archive-pin).
- 🔄 030 merged (f9b7e55b4f, 6ea4e2851d); fix round running (parent not cleared, enqueue 5–10 s timeout + immediate bell, deleted-row bell, poison-bell + replay tests, attach budget baseline +1 Service Bus job).
- 🔄 031 merged (2c8e39c4ec); review found no runtime defect; fix-031 removes the dead `SdapApiClient.indexFile`, corrects two comments and the POML text.
- 🔄 032 running. 🔲 021, 034, 010, 004, 033, 040, 041, 090.

## Owner decisions this session (all in notes/decisions.md)

- Task 005 key use approved (done). #archive-pin: job archives exactly the sent attachment versions; unreadable version → archive-failed bell. #upload-wizard: Document Upload wizard also drops index-file (spec FR-02 amended). #enqueue-fail (coordinator, R2): attach-time enqueue failure → immediate bell. Find Similar keeps its own index request (coordinator call, reported).

## Open items / owed

- File the pre-existing grid-overview issue via `/project-defer-issue-tracking`: `GridOverviewHandler` uses a saved grid's root entity name in a metadata read without the logical-name normalisation the other chat handlers apply (describe as behaviour; public repo).
- Full `tsc --noEmit` for Spaarke.UI.Components and the Document Upload wizard (031 agent's typecheck ran on a partial install).
- Machine is very slow: git/gh/dotnet in the background. Never `python -` heredocs (Windows store stub spins).

## Applicable ADRs
ADR-004, ADR-007, ADR-009, ADR-010, ADR-012, ADR-021, ADR-028, ADR-038, ADR-052
