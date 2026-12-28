# Decisions — admin-monitoring-list-r1

- **2026-12-25, owner**: all six recommendations accepted. Text and reasons: `design.md` §10.
- **2026-12-26, planning**: the bell rings on the version-checked write that brings the counter to its threshold (2, or 1 for jobs that run daily or less often). Alternative: a "bell sent" column. Rejected: one more column for a fact the counter already gives.
- **2026-12-26, planning**: the wrapper passes the job's definition to the service. Alternative: the service reads the job registrations. Rejected: a dependency cycle once the sweep exists.

## 2026-12-26: order of tasks 004, 005 and 017

- Task 017 (merge of step 1) now also waits for task 005. The role files name a table that enters the package source in task 005; merging both together keeps the package source on master complete at every moment. Alternative: merge 002 earlier and hold back the package. Not chosen, because it depends on nobody building a package in between.
- Task 004 runs from the project branch instead of from master, for the same reason, and first adds a script for the role (dry run by default). No script creates it today.
