# Task 010: cancelled run flag

## What is in place

`JobRunResult.Cancelled` is set by `ScheduledJobHost` in its private `Cancelled(...)` helper, as the task's constraint says. The helper is reached when a run is stopped before an attempt, during a retry delay, or when the job lets the cancellation exception reach the host.

## Departure from the task goal

The goal says every cancelled run is marked. A job that catches the cancellation itself and returns its own result never reaches the helper, so that run has `Success = false` and `Cancelled = false`. Found by reading the code; no test drives one of these jobs.

Jobs that do this today (all return `Success = false`):

`MembershipReconciliationJob`, `PlaybookSchedulerJob`, `CommunicationThreadFilingSweepJob`, `EmailArchiveCommunicationLinkSweepJob`, `EmailDocumentFilingAlignmentJob`, `CoreAncestorStampReconciliationJob`, `AssignedAccessReconciliationJob`, `ExternalAccessReconciliationJob`, `GrantExpiryReminderJob`, `IdentityLinkReconciliationJob`, `NoAccessShareReconciliationJob`, `RecordRuleSetRetireJob`, `RecordRepairPassJob`, `TodoAssigneeOwnerReconciliationJob`.

Effect on FR-08 (task 014): a restart or a lost lease during one of these runs would count as a failed run.

## Proposed change (not made)

In `ScheduledJobHost.ExecuteWithRetryAsync`, after `handler.ExecuteAsync` returns:

```csharp
if (runToken.IsCancellationRequested && !result.Success)
{
    result = result with { Cancelled = true };
}
```

It keeps the job's status and message and changes no job class (FR-10). It adds a second place that sets the flag, so the task's constraint would need to allow it.
