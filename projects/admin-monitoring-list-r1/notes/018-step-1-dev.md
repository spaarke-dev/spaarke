# Task 018: step 1 on dev

State on 2027-01-02: partly checked, read-only. The rest waits for two decisions of the owner: which group is told, and who gets the role.

| Criterion | State |
|---|---|
| Two failures give one row; a third changes only the counter | Seen with the real job `record-repair-pass` on 2026-12-30: failures at 21:10, 21:15 and 21:20 UTC gave occurrences 1, 2 and 3 of one row |
| One bell per recipient at the second failure | Open. The log shows the bell due once, at the second failure and not at the third; nobody was told, because no group is named |
| A success closes the row; a new failure opens it with a new "first seen" | Seen with real jobs: seven rows closed by themselves after the next good run. The row above closed at 21:25 and opened again on 2026-12-31 at 23:35, as occurrence 1 with a new "first seen" |
| Without the role, the table cannot be read and no bell comes | Open. Needs a test user |
| Only the three fields can be edited on the form | Seen in the app on 2026-12-31: status, handled by and note can be edited; the others show a lock |
| The test job and row are gone | No test job was needed so far |

- **Jobs that already failed (step 5):** two, one open row each.
- **Writes given up:** in three days 19 closings and 6 raises were given up, after 10 seconds or for a fault, and logged. The next run of the job tries again, as designed (FR-07); no row was open on 2027-01-02 because of it.
- **Known limit:** a job has one row. While it is open, a second cause in the same job changes only the counter; the log shows the difference. A change of the number of findings or of the verdict is not shown. Proposed by uac-r2 as a later addition: show that a number or verdict changed, without names.
