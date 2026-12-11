# Task 413 — design escalation (2026-12-11)

The 413 executor (opus, FULL) stopped at step 1 with nothing built. The worktree `C:\code_files\spaarke-wt-rre-t413` is still clean at 27a764efd3.

## Decisions needed

| # | Question | Recommendation | Who decides |
|---|---|---|---|
| D1 | How recalculation moves and protects `sprk_duedate`. 404 left it off the allow-list (D-404-10), `EngineEventWriter.Fields()` writes only final due date and base date, and no due-date provenance is recorded at create, so a recalculated due date is today either always held or written unchecked. | (a) Add a `DueDate` member to `EngineEventWriter` (via `EventStateColumns.AddDueDate`). Record its provenance at create and on update. Give it the ladder Human > Engine > Default, which rules cannot name. This edits 305/404 files and adds a site to the #3933 due-date ArchTest baseline. | Main session (project design); the diff goes to uac-r2. |
| D2 | Where change-set items live for secure families. `sprk_rulesimulation` is non-secure and parentless (303), there is no new table, and rollback needs before-values. | (c) First slice: the non-secure partition only. Secure partitions are reported "waiting" and nothing about them is stored. | uac-r2 (asked 2026-12-11; options (a) per-partition row owned by the family's Secure team, (b) child `sprk_event` items under the Task's source Action). |
| D3 | Approval and Decision Record. `DecisionCommitService.CommitAsync` needs a Signal and a catalog entry. 410 (the Decide-lane pattern) is blocked on IP 064, and approver authorization is 418. | 413 builds the services, taking `approvedBy` and a four-eyes check. The approval endpoint and one Decision Record per partition follow in a later task, after 410 and 418. | Main session. |
| D4 | `sprk_rulesimulation` is not registered in `RecordTableRules` (303 handed that to 414, which depends on 413). | 413 registers it (uac-r2 hot path; the diff goes to uac-r2). | Main session. |
| D5 | IP OQ-8 (renewal update-in-place vs supersede, Cancelled state) is open, so rollback for renewal rows is undefined. | 413 covers `sprk_event` Tasks only. Renewal recalculation moves to 405 once OQ-8 is decided. U-15 only changes which milestone Actions trigger. | Main session. |
| K3 key | `hfc:{target}:{column}:{raised-over}:{proposed}` keeps the values in the non-secured `sprk_intentkey`. | Hash the two values in the key for secure or Restricted targets. | uac-r2 (asked 2026-12-11). |

Not blocking:
- The held-change ids already differ when two proposals differ.
- K3 parent rule: file the held change under the target Task's own parent, and refuse a mismatch. Must-fire and must-not-fire tests.
- K4 is met by `AssignedToDefaults`.
- K2: no change.

## Proposed split

- **413a:** change-set model; compute for an anchor change and for a release change; apply; rollback of non-secure `sprk_event` Tasks. Uses D1(a), D2(c) and D4. Adds a `rules.recalculate` `IJobHandler`, and an `IReleaseImportedHandler` that only computes a change set (the default after a release is new Actions only). Includes the K3 and K4 tests.
- **413b:** approval endpoint, one Decision Record per partition, the approver's Write check per right at apply, four-eyes. Needs 410 and 418.
- **413c:** secure partitions, after uac-r2 decides D2.
- **405 (after OQ-8):** renewal-row recalculation and rollback.
