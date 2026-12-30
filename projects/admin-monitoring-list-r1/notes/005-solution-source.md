# Task 005: parts from dev in the SpaarkeMaster source

Export of dev on 2026-12-27 (read-only), unpacked to a temporary folder. Only the parts of this project were copied; the change to the source holds additions only.

| Part | Where |
|---|---|
| Table, columns, relationships, forms, views | `Entities/sprk_systemalert/`, `Other/Relationships.xml`, `Other/Relationships/SystemUser.xml` and `Organization.xml` |
| Table as solution component | `Other/Solution.xml` (the role was already listed there) |
| Menu entry | `AppModuleSiteMaps/sprk_MatterManagement/` (both package types) |
| Table in the app | `AppModules/sprk_MatterManagement/` (both package types) |

Compared with the scripts: ownership, column types and lengths, choice values, audit flags, read-only fields of the form, menu entry. All equal.

## Choices

- The two role files stay as reviewed in task 002. The export of the new role also lists the nine rights that Dataverse adds by itself; they stay out of the file, as the guard pins the five.
- The solution version is not changed: a release raises it, with its own expectation file.
- Change tracking is on in the source, because the app designer switched it on. `Set-SystemAlertSchema.ps1` now sets and checks it.
- `Deploy-SystemAlertUi.ps1` repeats its read-back for up to five minutes after publishing. `Set-SystemAlertRole.ps1` compares the number of business-unit copies with the number of business units below the root.

## Differences between dev and the source that are not of this project

Not included, listed for the next release:

- Site map of Matter Management: icons and titles of some entries, two entries for renewals, one for teams, and two entries that dev no longer has.
- App Matter Management: `sprk_iprenewal`, `sprk_memo`, `sprk_patentclassification`, one app element, two app settings.
- Tables on dev that the source does not have: `sprk_patentclassification`, `sprk_rulesimulation`, `sprk_technologyarea`, `sprk_workassignmenttype`, with their relationships.
- `Other/Solution.xml`: other components and the version (dev has a lower number than the source).
- The export script's dependency check stops on dev: 16 references to four components that are not in the solution there (two icons and two form controls). None of them is of this project.
