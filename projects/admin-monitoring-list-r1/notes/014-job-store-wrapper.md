# Task 014: choices, limits and additions

Placement: in the BFF, for the reasons in `design.md` §9. No endpoint, no background work, no new package. The registration of `IBackgroundJobStore` now gives the wrapper; `InMemoryBackgroundJobStore` stays registered as before.

## Choices where the task left room

| Choice | Alternative | Why |
|---|---|---|
| The call waits for the alert | Start it and return | The scheduler releases the job before it records the completion, on a task it tracks. The wait delays no run and no reply, and the shutdown knows about the work |
| The alert work of one job is done one after the other, and an older run never follows a later one | No order | Two runs can complete close together (a daily run fails, a manual one succeeds). Without an order the row can end with the outcome of the older run |
| At most 1000 started runs are remembered, the oldest goes first | A time limit | A count needs no clock and no clean-up |
| When the inner store throws, no alert is written | Raise all the same | FR-08: the run is recorded first |

## Known limits

- The order holds on one server. Between servers the next run corrects the row.
- A second run of the same job waits for the row work and bells of the first (at most 40 seconds) before its own alert is written.
- At shutdown the scheduler waits for alert work as it does for a running job: at most 30 seconds in all. The cancellation described in `012-service-choices.md` is for other callers; the scheduler passes no token.
- A scheduled run whose start could not be recorded has no completion record, so no alert. With the in-memory store this does not happen.
- `LoadJobsAsync` is outside the time limit of the service. It reads memory now; a store in Dataverse must bring its own limit.
- A server that cannot reach the lease store records a failed tick (FR-08), also when another server ran it. The next successful run closes the row.

## Tests beyond the acceptance criteria

- The inner store throws; the definitions cannot be read: a constraint of the task ("exceptions unchanged") and FR-07.
- The memory limit, and that a completed run is forgotten: a constraint of the task.
- Two runs close together, in both orders: found in the review.
- Proved by breaking the code: without the rule for skipped and cancelled runs three tests fail; without the order one fails.

## Publish size

Fresh worktrees, `Compress-Archive` (Optimal), 2026-12-27: master `aee6f64718` 45.757 MB, this branch 45.775 MB, 185 files on both sides, change +0.018 MB (all of step 1 so far). No new package; no vulnerable package.
