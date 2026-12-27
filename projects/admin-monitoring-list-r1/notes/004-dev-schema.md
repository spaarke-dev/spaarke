# Task 004: table, role and menu entry on dev

**State (2026-12-27): approved for dev, not applied.** The owner said yes to A and to B on 2026-12-27, for dev and for the commit below. A: request sent to the release coordinator. B: uac-r2 agreed with the role script at this commit on 2026-12-27; after the table exists it gets a new dry run and asks the owner for the role step itself.

Commit for the live run: `c0c97731af9581f2eb1239893c150fc7a2c1851f`. Another commit needs a new dry run. `-Apply` runs from a clean export of that commit, by the release coordinator.

| Order | Script | Dry run on dev, 2026-12-27 | Owner's question |
|---|---|---|---|
| 1 | `scripts/Set-SystemAlertSchema.ps1` | Table and 15 columns to create; no conflict | A |
| 2 | `scripts/Set-SystemAlertRole.ps1` | New role with five rights; four rights to add to the application's role, which holds 65 | B |
| 3 | `scripts/Deploy-SystemAlertUi.ps1` | Two views, form, app component, one menu entry; the 113 other entries stay the same | A |

After each step: the script's read-back, then `-Verify`, and a second `-Apply` that writes nothing.

## Choices in the role script

- The rights, names and id come from the two role files, so the script cannot differ from what `FeatureRolePrivilegeGuardTests` pins.
- It refuses (nothing written) when the table is missing, when a role with the name or the id already exists differently, or when a right is held at another depth or outside the set.
- Rights that Dataverse adds to a role by itself are listed and accepted; the list is the one of `scripts/ebilling/Set-BffDecisionRecordReaderRole.ps1`, and a test keeps the two equal.
- Tests: `tests/scripts/Set-SystemAlertRole.Tests.ps1`, 18, over a mocked Dataverse.
- For the next change to the script: compare the number of business-unit copies with the number of business units below the root, and print both. For this run uac-r2 counts them after `-Apply`.
