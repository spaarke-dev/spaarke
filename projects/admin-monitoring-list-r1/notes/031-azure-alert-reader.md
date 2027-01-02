# Task 031: choices and deviations

Placement: in the BFF, for the reasons in `design.md` §9. One more check in the existing sweep, with the BFF's `TokenCredential` singleton and a named `HttpClient`. No endpoint, background job, table or package.

## Choices

| Choice | Alternative | Why |
|---|---|---|
| The setting is the resource group's full id, `/subscriptions/{id}/resourceGroups/{name}` | Two settings; a bare group name | One setting holds the scope (note 030 section 3) |
| A value in another form does not stop the start: the read is refused before any call, so the run fails and `jobs:failed` shows it | Refuse to start | The options have no validator of their own, and the value is optional |
| 20 pages of up to 250 alerts, and 60 seconds for the token and all pages | | Hitting either makes the read incomplete |
| A next page is followed only when it is https on `management.azure.com` with the default port; the client follows no redirect | | The token goes nowhere else |
| An alert without a rule name, or whose condition is neither `Fired` nor `Resolved`, makes the whole read fail | Skip the alert | Skipping it could close a row |
| A missing start time or alert GUID is accepted | Fail the read | They only feed the correlation id |
| The reader is resolved inside the check | A constructor argument of the job | A fault stays within this source |

## Deviations

- Note 030 section 2 says no rule name goes into a log. FR-26 and the task file say the name of an unknown rule goes to the log: it is logged, for fired alerts only. No rule name goes into a row or a message.
- Added for task 032: each run logs how many alerts Azure returned and how many are fired. An identity that may not see the alerts can get an empty list, which no row would show; the number is compared with an administrator's read of the same minute.
- Files outside the task's list: `appsettings.template.json`, `CONFIGURATION-MATRIX.md`, `MONITORING-AND-ALERTING-GUIDE.md`.

## Known limits

- The read covers the last 30 days. A fired alert older than that is not returned: its row stays as it is, unless a newer resolved alert of the same code is returned, which closes it.
- Pages are read one after another; an alert that changes during the read can be missed or counted twice until the next run.
- An alert that fires and is resolved between two runs gets no row.
- Azure never reports a stateless alert (for example of an activity log rule) as resolved. All known rules resolve; under `azure:other` such an alert keeps the row open, and its text says to set it to Acknowledged.
- Not checked against Azure (task 032): that the call accepts a resource group as scope, and which read permissions it needs (note 030 section 3).

## Tests

- `AzureAlertSweepTests`: real reader as `SystemAlertsModule` registers it, with made-up answers and token. Beyond the acceptance criteria: the next-page host; one row per known rule (the mapping of note 030); a setting in another form (choice above).
- Final code: the SystemAlert, sweep and DiGraphValidation tests 181 passed, 0 failed. Filtered ArchTests (placement, DI, credentials, options, log templates, write census) 292 passed, 0 failed. Whitespace format check: clean.
- Shown to fail without the rules: with five turned off in one trial build (partial read refused, next-page host, nothing read without the setting, close when none is fired, number fired), 16 of the 21 cases of `AzureAlertSweepTests` failed.

## Measured for the pull request (2026-12-28)

Publish size, Release, framework-dependent linux-x64, zipped with `Compress-Archive` (Optimal, PDBs included): 45.958 MB, against 45.948 MB for a fresh build of master edbca08cb3 (the commit this branch starts from); +0.010 MB, 185 files in both. That covers tasks 023 and 031. No vulnerable package.
