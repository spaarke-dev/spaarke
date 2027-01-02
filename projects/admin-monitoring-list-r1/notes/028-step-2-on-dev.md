# Task 028: step 2 on dev

Checked read-only on dev on 2027-01-02. The alerts are on there since 2026-12-30 18:31 UTC; the server was deployed by the release coordinator. This session changed nothing on dev.

| Criterion | Result |
|---|---|
| The number in each row equals the read route, or says "100 or more" | Yes. `intake-engine-requests`: 2 in the row, 2 on the queue. `sdap-jobs`: 100 in the row, 4,116 on the queue, and the text says 100 means 100 or more. `intake-engine-completions`: none on the queue, no row. Held e-mail: 18 rows for 18 e-mails, with 78 messages in all; the command `GET /api/admin/communications/held` lists 78 |
| One heartbeat per run | Yes. 265 runs and 265 heartbeats from 2026-12-30 18:45 to 2027-01-02 13:15 UTC, one every 15 minutes; two of the 267 times were left out, 2026-12-31 12:15 and 23:30 |
| Nothing of others changed | Yes. Only reads |

- **Unreadable source (step 3).** It did not happen: all 265 runs read every source. That a failed read changes no row is shown by `SystemAlertSweepJobTests` only.
- **The daily renewal check** is read as a source since 2027-01-01 (task 025): 6 sources instead of 5, no fault.
- **Number per queue.** Compared with the counts Service Bus itself gives, because the read route looks at 100 messages at most, as the row does.
- **Not part of this result:** a bell or e-mail (no group is named yet, task 018) and the commands "send again" and "remove" (task 023d, step 1).
- The failed messages in `sdap-jobs` are #2848. Queues without an alert are #4835.
