# Task 023c: short shape, before any code

Sent to `unified-access-control-r2` on 2026-12-29. No code until it has answered. Requirement: FR-27.

One row of `sprk_systemalert` per held e-mail, and one view. No new table, column, role, setting, endpoint, job or package.

| Part | Shape |
|---|---|
| Alert code | `communications:held-email`, area Communications, severity Information: by the existing rule it never rings, and mail is for Critical only. `communications:held` stays the one alert that rings |
| Subject | A new kind, "held e-mail". Its id is a SHA-256 hash of the mailbox message id, the value `CountHeldEmailsAsync` counts by; without one, the queue's sequence number. The same e-mail keeps its row when it is held again. The message id itself is not stored |
| Title | "Inbound e-mail held: " and a fixed text per reason code of 023b (closed list in code; anything else reads "reason not known") |
| Reason code | The code of 023b |
| Correlation id | `message:{sequence number}`, and `\|communication:{id}` when the e-mail is filed. The number is what "send again" and "remove" take. Neither is in the key or in a link |
| First Seen | The time the message was put on the queue |
| What to do | A fixed text that names the commands and the guide. Closing the row does not settle the e-mail: the next sweep opens it again |
| Never in a row | Sender, recipient, subject, mailbox, file name, error text |
| View | "Held e-mails": open and acknowledged rows of this code, oldest first, with reason code and correlation id. The default view leaves this code out; "All system alerts" shows every row, as FR-16 says. The filter is for reading only: the readers are those of the table |
| Link | `communications:held` gets the path of this view. Its id is fixed, the same in every environment. It is the first entry of `SystemAlertLinks`; the test "no record id in a link" then allows this one view id and still refuses every other id |

## How the sweep keeps the rows equal to the queue

1. It reads the queue once, for the count and for the rows. A failed read changes no row.
2. `SystemAlertService` reads the ids, reason codes and correlation ids of its own open rows of this code. That is a new kind of read for the service: many rows, to find those to close.
3. It opens a row for each e-mail without an open one, writes a row whose reason or message changed, and leaves the others alone, so a quiet sweep writes nothing.
4. It closes a row whose e-mail is no longer held, only when the queue was read to its end.
5. At most 100 new rows in one sweep; the next sweep goes on. The read stops at 1,000 messages, as today.

Nothing decides about an e-mail from a row: "send again" and "remove" read the queue. The only thing decided from the rows is which of these same rows to write (FR-19).

## Order on an environment

The view first (the script, run by the release coordinator after the owner's yes), then the build. Without the view the link opens the default view of the table.
