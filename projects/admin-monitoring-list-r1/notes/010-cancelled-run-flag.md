# Task 010: cancelled run flag

`ScheduledJobHost` sets `JobRunResult.Cancelled` in two places:

1. In its private `Cancelled(...)` helper: the run is stopped before an attempt, during a retry delay, or the job lets the cancellation exception reach the host.
2. In `ExecuteWithRetryAsync`, on an unsuccessful result of a run whose token is cancelled.

## Departure from the task as written

The task named the helper as the only place. Reading the jobs showed 14 that catch the cancellation and return their own unsuccessful result, so the helper is never reached. A restart or a lost lease during one of them would have counted as a failed run (FR-08). The second place covers them, and also a last attempt that ends in another exception because the run was stopped. The job's status and message stay as they were, and no job class changes (FR-10).

A job that succeeds although the run was being stopped is not marked: it is a success.

Task 017 added: a run stopped because it passed `MaxRunDuration` is not marked. It is a failure of the job.

Accepted limit: a real failure that ends in the same moment as a stop is marked as cancelled. The next run of the job reports it.
