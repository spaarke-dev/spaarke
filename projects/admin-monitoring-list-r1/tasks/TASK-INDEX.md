# Task Index — admin-monitoring-list-r1

> Generated 2026-12-26 by `/project-pipeline`. 30 tasks (27 at first; 023 was split into four on 2026-12-28). After any status write, run `pwsh scripts/check-task-status-drift.ps1`.
> Spec: `../spec.md` · Plan: `../plan.md` · Project manual: `../CLAUDE.md`

## Tasks

| ID | Title | Phase | Status | Dependencies | Group | Model | Rigor | Requirements | Gate |
|----|-------|-------|--------|--------------|-------|-------|-------|--------------|------|
| 001 | Schema script and data-model page for sprk_systemalert | 1 | ✅ [done] | none | A | sonnet | FULL | FR-01, NFR-05 | startable |
| 002 | Role for the alerts table, pinned in the guard | 1 | ✅ [done] | 001 | B | opus | FULL | FR-18 | after 001 |
| 003 | Script for views, form and the ADMIN menu entry | 1 | ✅ [done] | 001 | B | sonnet | FULL | FR-16, FR-17 | after 001 |
| 004 | Create table, screen and role on dev | 1 | ✅ [done] | 001, 002, 003 | — | sonnet | STANDARD | FR-01, FR-16, FR-17, FR-18 | owner yes for dev; uac-r2 review of 002 done |
| 005 | Bring the created parts into the SpaarkeMaster source | 1 | ✅ [done] | 004 | — | sonnet | STANDARD | FR-01, FR-16, FR-18 | after 004 |
| 010 | Mark cancelled runs on JobRunResult | 2 | ✅ [done] | none | A | sonnet | FULL | FR-08 | startable |
| 011 | Alert codes, reason codes, subjects, key and state rules | 2 | ✅ [done] | none | A | opus | FULL | FR-02, FR-03, FR-04, FR-06, FR-11, NFR-01 | startable |
| 012 | SystemAlertService: raise and resolve | 2 | ✅ [done] | 011 | B | opus | FULL | FR-02 to FR-07, FR-20, NFR-02, NFR-03 | after 011 |
| 013 | Recipients and bell | 2 | ✅ [done] | 012 | C | opus | FULL | FR-11 to FR-15, NFR-02 | after 012 |
| 014 | Wrapper around IBackgroundJobStore | 2 | ✅ [done] | 010, 012, 013 | D | opus | FULL | FR-08, FR-09, FR-10 | after 010, 012, 013 |
| 015 | Guard: nothing decides from this table | 2 | ✅ [done] | 012 | C | sonnet | STANDARD | FR-19 | after 012 |
| 016 | Update the guides | 2 | ✅ [done] | 014 | — | sonnet | MINIMAL | FR-06, FR-20 | after 014 |
| 017 | Step 1 review and merge | 2 | ✅ [done] | 002, 005, 013, 014, 015, 016 | — | opus | FULL | all of step 1 | uac-r2 reviews the code of step 1 |
| 018 | Step 1 on dev | 2 | 🔲 [open] | 004, 005, 017 | — | sonnet | STANDARD | FR-16 to FR-18, FR-20; success criteria 1 to 9 | owner: give the role to people on dev; name the administrator group |
| 020 | Sweep of failed messages per queue | 3 | ✅ [done] | 017 | F | sonnet | FULL | FR-21 | after 017 |
| 021 | E-mail for Critical alerts | 3 | ✅ [done] | 017 | F | opus | FULL | FR-25 | after 017 |
| 022 | Held e-mail: settle the two open questions | 3 | ✅ [done] | 017 | F | opus | FULL | FR-22, FR-23 | after 017 |
| 023 | Held e-mail: the row in the list | 3 | ✅ [done] | 020, 022 | — | opus | FULL | FR-22 | 022 settled |
| 023b | Held e-mail: list, send again, remove | 3 | 🔲 [open] | 023 | — | opus | FULL | FR-22 | after 023; uac-r2 reviews the route |
| 023c | Held e-mail: clickable list in the app | 3 | 🔲 [open] | 023, 023b | — | opus | FULL | FR-27 | uac-r2 agrees to the shape; owner yes before the script runs |
| 023d | Held e-mail: remove the bells the row replaces | 3 | 🔲 [open] | 023, 023b, 023c, 028 | — | opus | FULL | FR-23 | shown to work on dev |
| 024 | Rules: runs that failed for good | 3 | ✅ [done] | 017, 020 | G | sonnet | FULL | FR-24 | after 020 (same code list); agree with spaarke-rules-engine-r1 before starting |
| 025 | Rules: daily check not finished, rights without a paralegal | 3 | 🔲 [open] | 020 | — | opus | FULL | FR-24 | blocked: rules-engine tasks 405l, 405m and 405o; uac-r2 reviews the producer |
| 026 | Rules: Tasks nobody could be given, run stopped at its limit | 3 | 🔲 [open] | 017 | — | opus | FULL | FR-24 | blocked: lapse of rights in spaarke-rules-engine-r1; uac-r2 reviews the producer |
| 027 | Rules: job outside the BFF | 3 | 🔲 [open] | 020 | — | sonnet | FULL | FR-24 | blocked: the completion message of the rules job in spaarke-rules-engine-r1 |
| 028 | Step 2 on dev | 3 | 🔲 [open] | 018, 020, 021 | — | sonnet | STANDARD | FR-21 to FR-25 | release coordinator; 023 to 027 follow when they are ready |
| 030 | Azure alerts: names, codes and permission | 4 | ✅ [done] | 017 | F | sonnet | STANDARD | FR-26 | after 017 |
| 031 | Read fired Azure alerts in the sweep | 4 | ✅ [done] | 020, 030 | — | sonnet | FULL | FR-26 | after 020, 030 |
| 032 | Step 3 on dev | 4 | 🔲 [open] | 028, 031 | — | sonnet | STANDARD | FR-26 | owner yes: permission to read Azure alerts on dev |
| 090 | Project wrap-up | Wrap-up | 🔲 [open] | 005, 018, 023d, 024, 025, 026, 027, 028, 032 | — | sonnet | FULL | all | all other tasks done or deferred by the owner |

Effort is `high` for every task. FR-10 to FR-15 are covered by 013 and 014; NFR-04 by the calculated row id (011, 012); NFR-06 and NFR-07 by every task.

## Critical path

011 → 012 → 013 → 014 → 016 → 017 → 018 → 028 → 032 → 090. The live part 001 → 002 and 003 → 004 → 005 must be done before 018.

High-risk: 002 (rights of the role), 012 (concurrent writes), 013 (recipient checks), 023d (removes an existing alert).

## Parallel Execution Plan

```
Wave 1 (parallel, 3): 001, 010, 011                 goal-eligible: YES
  goal-condition: "All of the following hold in this session: (1) every task in Wave 1 (001, 010, 011) either shows its
  acceptance criteria passing in transcript output (dry run of the script; dotnet test of Spaarke.Scheduling.Tests and of
  the SystemAlerts tests exits 0) or is listed in projects/admin-monitoring-list-r1/BLOCKED.md with the question it waits
  on; (2) each completed task's Step 9.5 gates have been run and their findings are in the transcript; (3) git status
  shows only the wave's expected files. Stop after 18 turns if this state is not reached."
Wave 2 (parallel, 3): 002, 003, 012 after wave 1    goal-eligible: NO (002 has the tag auth)
Owner gate:           004, then 005                 goal-eligible: NO (live change)
Wave 3 (parallel, 2): 013, 015 after 012            goal-eligible: NO (2 tasks; auth)
Wave 4:               014                           goal-eligible: NO (1 task)
Wave 5:               016, main session             goal-eligible: NO (1 task; touches .claude/)
Wave 6:               017                           goal-eligible: NO (review and merge)
Owner gate:           018                           goal-eligible: NO (live change)
Wave 7 (parallel, 4): 020, 021, 022, 030 after 017  goal-eligible: NO (021 has the tag auth; 022 is design work)
Wave 8:               024 after 017 and 020         goal-eligible: NO (1 task)
Wave 9:               031 after 020 and 030         goal-eligible: NO (1 task)
Gated:                023, 023b, 023c, 023d, 025, 026, 027, 028, 032  goal-eligible: NO (wait for others, or live)
Last:                 090
```

## Parallel Execution Groups

| Group | Tasks | Prerequisite | Files touched | Safe to parallelize |
|---|---|---|---|---|
| A | 001, 010, 011 | none | Script; `Spaarke.Scheduling`; new `Services/SystemAlerts` files | ✅ Yes |
| B | 002, 003, 012 | 001; 011 | Role and guard; UI script; service and module | ✅ Yes |
| C | 013, 015 | 012 | Recipients and service; new guard file | ✅ Yes |
| D | 014 | 010, 012, 013 | Wrapper, `SchedulingModule.cs` | One task |
| F | 020, 021, 022, 030 | 017 | Sweep; service and recipients; two notes | ✅ Yes |
| G | 024 | 017, 020 | Rules handler, code list | One task |

ArchTests: one local run at a time on this PC, also across groups.

**How to execute a group:** confirm the prerequisites → one task-execute sub-agent per task in one message, with the model named → wait for all → build the BFF → next group.

## Requirement coverage

| Requirement | Tasks |
|---|---|
| FR-01, NFR-05 | 001, 004, 005 |
| FR-02 to FR-07, FR-20, NFR-02, NFR-03 | 011, 012, 018 |
| FR-08 to FR-10 | 010, 014 |
| FR-11 to FR-15 | 011, 013 |
| FR-16, FR-17 | 003, 004, 018 |
| FR-18 | 002, 004, 018 |
| FR-19 | 015 |
| FR-21 | 020 |
| FR-22, FR-23, FR-27 | 022, 023, 023b, 023c, 023d |
| FR-24 | 024 to 027 |
| FR-25 | 021 |
| FR-26 | 030 to 032 |
| NFR-01 | 011, 013, and every producer |
