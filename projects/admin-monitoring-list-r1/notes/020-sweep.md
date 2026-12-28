# Task 020: choices and deviations

Placement: in the BFF, for the reasons in `design.md` §9. One scheduled job (ADR-036), no endpoint, no new package.

## Choices

| Choice | Alternative | Why |
|---|---|---|
| A run is a list of (source name, check). The loop catches what a check throws | Each check catches its own read | A later source is one entry and gets the same rule: unreadable leaves its row, the others run, the run is not successful |
| With `SystemAlerts:Enabled` off nothing is read; the run succeeds, one heartbeat, not marked skipped | Read the queues and let the service drop the result; or `Skipped: true` | Nothing could be written. `JobRunResult.Skipped` is for the host to set |
| "100 or more" is a fixed sentence in "what to do" of `queues:failed` | Text that appears only from 100 on | Texts are fixed per code (FR-06) and are written when a row opens, so a conditional text would be wrong once the number changes |
| No correlation id on the row | The run's correlation id | A second run changes only counter and last seen; a run of the sweep does not lead to the cause |
| No reason code and no link | | Queues have no screen; the list of links stays empty |

`AlertSubject.Queue` existed already. The bell follows `SystemAlertState.BellThreshold`: first occurrence.

## Changes outside the task's file list

- `Program.cs`: the comment that said "no background work".
- `docs/guides/MONITORING-AND-ALERTING-GUIDE.md`: one row for the new code, as its "Adding an Alert Code" section asks.

## Tests beyond the acceptance criteria

- Setting off: no read and no write. It is a choice of this task that would otherwise go unseen.

## Known limit

- The number is what one peek of up to 100 returns (`DeadLetterQueueService.GetSummaryAsync`). Service Bus may return fewer than are there, so below 100 the number can be low.

## Measured for the pull request (020 and 021 together, 2026-12-28)

Publish size, zipped with `Compress-Archive`: 45.880 MB, against 45.875 MB for a fresh build of master a80601b512; +0.005 MB, 185 files in both. No vulnerable package.
