# Task 017: review of step 1

One full independent review of the whole change (head `4a096fae63`). Six findings, all fixed:

| Finding | Class | Change |
|---|---|---|
| A run stopped by `MaxRunDuration` was marked as cancelled, so it raised no alert | F1 | The lease hold says when a run took too long; such a run is recorded as failed. The message is unchanged |
| Two log lines passed the exception with its message | F4 (NFR-01) | They log the Dataverse error code or the exception's type |
| The guard on the table did not scan `.js` | F4 (FR-19) | `.js` added, with a must-fire case |
| No test ran a failed job with the setting off | F4 (FR-20) | Test added |
| The schema script had no dev check on `-Apply` | F2 | Same check as in the two other scripts |
| The switch-on steps did not name the role | F2 | Step added to the guide |

A second look at only these fixes found two more, also fixed:

| Finding | Class | Change |
|---|---|---|
| A job that leaves its loop early at a stop and returns a success closed an open alert, also past `MaxRunDuration` | F1, F4 (FR-08) | The host records a run past the maximum as failed whatever the job returns, and marks a stopped run as cancelled also when it returns a success |
| No test failed if the store's log line got the exception's message back | F2 | The test asserts that the message is absent |

The automated review on GitHub found one more, also fixed: `scripts/Deploy-SystemAlertUi.ps1` left the views and the form it rewrites out of its check for unpublished changes, so `-Apply` could overwrite someone's saved work on them. Any unpublished change on the table now stops the run. Test: `tests/scripts/Deploy-SystemAlertUi.Tests.ps1` (Pester 5; no CI job runs it, as with `Set-SystemAlertRole.Tests.ps1`). What the script writes is unchanged, so dev needs nothing.

## Known limits

- A run that finishes all its work in the moment it is stopped is treated as stopped. The next run closes the alert.
- A run cancelled because its lease could not be renewed counts as a lost lease and changes nothing. If the lease store stays unreachable, the job's next run fails and raises.
- A job that hangs and ignores its cancellation never ends, so no run result reaches the list. The log has the error of the maximum run time.
- Servers that cannot reach the lease store each count their own failed tick, so an hourly job can ring one failure early.
- A write that lands after its time limit can leave a row open until the job's next success, or an opening without a bell.
- The guard does not see a table name put together at run time.

## Requirements and tests

Every criterion of FR-02 to FR-15, FR-19 and FR-20 has a test, except FR-10 "no job class changed", which the list of changed files shows. Tests: `tests/unit/domain/SystemAlerts/` (row rules, codes, thresholds), `tests/integration/data-mutation/SystemAlerts/` (`SystemAlertServiceTests` FR-02 to FR-07 and FR-20, `SystemAlertBellTests` FR-11 to FR-15, `AlertingBackgroundJobStoreTests` FR-07 to FR-10 and FR-20) and `tests/Spaarke.ArchTests/SystemAlertTableGuardTests.cs` (FR-19).

## Publish size and packages

Fresh master `7c8fe6bcde` against the branch at `78aae9ae7b`, both zipped with `Compress-Archive`: 45.786 MB and 45.807 MB, +0.021 MB, 185 files each. No vulnerable packages.

## Agreement and merge

uac-r2 agreed at `aca86a425d` for access, on condition that the full CI run passes. The later merges of master had no conflict in the role files, the guards, `SystemAlertRecipients` or `WriteRowAsync`. The owner said yes to the merge on 2026-12-28.

uac-r2 reads again: each new producer that counts business records, and the rights on the table before anyone who is not an administrator gets Write.
