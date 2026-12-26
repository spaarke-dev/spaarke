# Task 011: choices and additions

## Choices where the task left room

| Choice | Alternative | Why |
|---|---|---|
| A small type `SystemAlertProblem` (in `AlertSubject.cs`) joins a code and its subject and holds key, row id and title | Three methods on the code, each with its own check | Each code states which kind of subject it needs. A refused subject (null) or one of another kind gives no problem, so it cannot become a row without a subject |
| Reason codes are a closed type (`SystemAlertReason`), not strings | String constants with a check at run time | The compiler then refuses free text. `Find(string)` maps an existing code, for the producers of step 2 |
| One reason code now: `run-failed` | An empty list | The job producer needs one, and `AlertSubject.Reason` needs a list to check against |
| The list of links is empty | Paths for later codes | `jobs:failed` has no link; a path comes with the code that uses it |
| A new opening also writes the fixed texts again (title, severity, "what to do", link) | Only the columns named in the state table | A text changed in a later release would otherwise never reach a row that exists already. Columns that did not change make no audit entry |
| A repeat without a number, reason or correlation id clears the old value (`DBNull.Value`) | Keep the old value | An old correlation id beside a new "last seen" points to the wrong run |
| A correlation id that does not look like a technical id (letters, digits, `- _ . : \|`, at most 100) is not written | Write it cut to 100 characters | NFR-01: no text in a row. A longer value would also make the write fail |
| A row without a status counts as Closed | Treat it as Open | The list shows Open and Acknowledged only, so the next occurrence makes the row visible again |
| A schedule that cannot be read rings at the first failure | Ring at the second | Same side as "fewer than two next occurrences" |

## Tests beyond the acceptance criteria

- Length of "what to do" (at most 1000): a longer text would make every write of that row fail, and the service only logs that.
- Threshold of a producer that is not a job: it is part of FR-11 and uses the same method.
- A refused subject gives no problem, and a listed queue or reason gives the listed value: the other half of the negative criterion.
- Text in place of a correlation id: the rule is new here.
- An hourly job rings at the second failure only: the threshold together with the counter.
- A schedule that cannot be read, and a row without a status: a fault or a wrong branch there would lose the alert without a sign.

- Subject kinds are a closed set, and no link holds a record id: a condition of the rights review of task 002, added on 2026-12-26.

## Known duplication

The choice between a 5-field and a 6-field schedule now stands in three places: `ScheduledJobHost.ParseCron` (internal to `Spaarke.Scheduling`), `Api/Admin/JobsEndpoints.cs` and `SystemAlertState.cs`. One public method in the shared library would replace the two copies; that library is outside this task.
