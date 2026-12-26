# Decisions — admin-monitoring-list-r1

- **2026-12-25, owner**: all six recommendations accepted. Text and reasons: `design.md` §10.
- **2026-12-26, planning**: the bell rings on the version-checked write that brings the counter to its threshold (2, or 1 for jobs that run daily or less often). Alternative: a "bell sent" column. Rejected: one more column for a fact the counter already gives.
- **2026-12-26, planning**: the wrapper passes the job's definition to the service. Alternative: the service reads the job registrations. Rejected: a dependency cycle once the sweep exists.
