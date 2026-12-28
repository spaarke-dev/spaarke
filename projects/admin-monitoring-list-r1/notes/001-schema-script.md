# Task 001: notes

- Dry run and `-Verify` were run read-only against dev on 2026-12-26. The table does not exist there yet, so the other `-Verify` paths ran only against an offline fake. Task 004 runs them live.
- "`-Apply` with `-Verify` stops before connecting" was checked by reading the script, not by running it.
- The display name of `sprk_alertstatus` is "Alert Status", to keep it apart from the row's own status.
- `-Apply` corrects a wrong audit flag; every other difference stops the run with exit 2.
- For task 004: if `-Apply` stops at the publish step, a second run with nothing left to create does not publish. Publish the table by hand in that case. Checks right after `-Apply` can read old metadata: run `-Verify` again.
