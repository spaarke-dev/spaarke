# Task 003: notes

`scripts/Deploy-SystemAlertUi.ps1`. `-Apply` has not been run anywhere. Dry run and `-Verify` were run read-only against dev on 2026-12-26; the table does not exist there yet.

## Choices made

| Choice | Instead of | Why |
|---|---|---|
| The default view carries `useraworderby="true"` | A plain sort on severity | FetchXML sorts a choice by its label, which would put Information before Warning |
| "Don't enter client or matter names" is the label of a section (with a spacer) directly under the note | Text in the note's own label | A form has no plain text element, and the text has to stand under the note |
| The generated default view and main form are rewritten in place | New items next to the generated ones | One default view and one main form |
| The generated "Inactive System Alerts" view is left as it is | Deactivating or rewriting it | Not asked for; it stays empty, because rows are not deactivated |
| The views filter on Alert Status only, not on `statecode` | The generated active-row filter | The status is `sprk_alertstatus`; an open row stays listed whatever its `statecode` |
| `-Apply` is refused outside the dev environment | Any environment | Other environments get these parts through the SpaarkeMaster package (ADR-027) |
| An existing, differing menu entry for the table stops the run | Rewriting it | Only the new entry may change |
| Unpublished changes of others (site map, table, app) stop the run before the first write | Publishing them along | Scoped publish rule (D-103) |

## Checks done

- Live, read-only: the insert into the dev site map adds exactly the new entry; site map and app module are in SpaarkeMaster; the reads the script uses for views, forms, site map, app components and collateral ran against an existing table.
- Offline fake (web calls stubbed, no `-Apply`): 65 scenarios, 0 failed, no request other than GET.

## To check in task 004

- Run order: schema `-Apply`, this script's dry run, `-Apply`, `-Verify`, then `-Apply` again (expected: nothing written).
- On screen: a Warning row sorts above an Information row; the text shows under the note; "What To Do" is readable in full; the "affected" label is not cut off.
- The read-back of the site map after the write passes (it expects Dataverse to store the text as sent).

## Not done here

- `SchemaScriptSolutionMembershipGuardTests` is run by the main session.
- Task status (POML, `TASK-INDEX.md`, `current-task.md`) is left to the main session.
- Nothing else: the main session added the entry in `scripts/README.md`.
