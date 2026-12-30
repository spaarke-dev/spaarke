# Task 023c: short shape, before any code

Agreed by `unified-access-control-r2` on 2026-12-29, with the additions in "What changed after the review of the shape". Requirement: FR-27. Placement: in the BFF, for the reasons in `design.md` §9.

One row of `sprk_systemalert` per held e-mail, and one view. No new table, column, role, setting, endpoint, job or package. One existing column gets another format.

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

1. It reads its open rows first and then the queue. A failed read changes no row.
2. `SystemAlertService` reads the ids, keys, reason codes, correlation ids and totals of its own open rows of this code. That is a new kind of read for the service: many rows, to find those to close.
3. It opens a row for each e-mail without an open one, writes a row whose reason or message changed, and leaves the others alone, so a quiet sweep writes nothing.
4. It closes a row whose e-mail is no longer held, only when the queue was read to its end.
5. At most 100 new rows in one sweep; the next sweep goes on. The read stops at 1,000 messages, as today.

Nothing decides about an e-mail from a row: "send again" and "remove" read the queue. The only thing decided from the rows is which of these same rows to write (FR-19).

## What changed after the review of the shape

| Change | Why |
|---|---|
| A row is matched by its id only. It is closed only when its id is the one calculated from its own key, and the key starts with `communications:held-email:` | A column that has changed never decides which row it is. While the e-mail is held, the sweep writes a changed key back |
| The rows are read before the queue | A row another server opens in between must not be closed |
| "Affected" is the number of messages about the e-mail; the lowest number is shown | Two sources can queue the same e-mail; without a fixed rule every sweep would rewrite the row |
| The list is a source of its own in the sweep, and reads the queue itself | When the rows cannot be read, the alert that rings is still raised |
| The column `sprk_link` gets the format URL, the form its link control, and the row the full address (`Dataverse:EnvironmentUrl`) | A plain text field cannot be clicked, and the format URL puts `https://` before a path ([Microsoft Learn](https://learn.microsoft.com/power-apps/developer/data-platform/data-type-format-conversions)). The list of allowed paths stays |
| Closed rows stay; the guide says how to watch their number (NFR-04) | Deleting them needs a delete right, which the owner decides |

## Order on an environment

After the owner's yes, run by the release coordinator: `scripts/Set-SystemAlertSchema.ps1` (the format of the link), then `scripts/Deploy-SystemAlertUi.ps1` (the views and the form), then the build. Afterwards the solution source gets the export, as for tasks 001 and 003. Without the view the link opens the default view of the table.

Done on dev on 2026-12-30 from `332ffb4224` by the release coordinator, with the owner's yes: both `-Verify` runs pass. The export of dev after that differs from the source in five files of this table and nothing else of it; they are in the source, and both package types pack with the new view. Checked in the app on 2026-12-30, on build 115 with the alerts switched on: the view shows the same number of rows as "Affected" of the summary alert, and the address in that alert opens it.

## Two faults of the form, seen in the same check

| Fault | Cause | Fix |
|---|---|---|
| "Don't enter client or matter names" was not on the form (FR-17). The script's check passed, because it read the definition, not the screen | The app does not draw a section that holds only a spacer | The text is in the label of the note, and the check reads that label |
| "What To Do" showed one line | The column had the format Text | The column gets the format Text Area, and the field four rows |

Same order on an environment as above: the schema script, then the screen script. The solution source is edited by hand; the export of dev after the run has to equal it.

## Known limits

- The row a sweep closes is read again just before the write. If the e-mail is held again in that moment, the next sweep opens the row again, without its note.
- 100 rows whose writes always fail would use all places of a run. Rows that are right use none.
- The schema script has no Pester tests. Its dry run on dev on 2026-12-29 planned one change, the format of the link.

## Review

One independent review on 2026-12-29: no severe finding. Six small ones are fixed: First Seen follows the queue, a changed key is written back, the count stops at 100 e-mails, neutral wording, a test of every fixed text, and a check of the link format in the screen script.
