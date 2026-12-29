# Task 004: table, role and menu entry on dev

**State (2026-12-27): A and B are live on dev.** The owner said yes to A and to B on 2026-12-27, for dev and for the commit below. A: run by the release coordinator. B: uac-r2 agreed with the role script at this commit on 2026-12-27; after a new dry run it had the owner's yes for the role step in its own session as well; then the release coordinator ran it.

Commit for the live run: `c0c97731af9581f2eb1239893c150fc7a2c1851f`. Another commit needs a new dry run. `-Apply` runs from a clean export of that commit, by the release coordinator.

| Order | Script | Dry run on dev, 2026-12-27 | Owner's question |
|---|---|---|---|
| 1 | `scripts/Set-SystemAlertSchema.ps1` | Table and 15 columns to create; no conflict | A |
| 2 | `scripts/Set-SystemAlertRole.ps1` | New role with five rights; four rights to add to the application's role, which holds 65 | B |
| 3 | `scripts/Deploy-SystemAlertUi.ps1` | Two views, form, app component, one menu entry; the 113 other entries stay the same | A |

After each step: the script's read-back, then `-Verify`, and a second `-Apply` that writes nothing.

## Result of A

- Table: 16 items created, `-Verify` PASS, a second `-Apply` wrote nothing. Screens: `-Verify` PASS, a second `-Apply` wrote nothing. This session repeated both `-Verify` runs: PASS.
- The call that adds the table to the app did nothing, so the release coordinator added it in the app designer. The app gained this one table; the menu gained one entry and the 113 others are unchanged.
- The app designer switched change tracking of the table on. Task 005 takes that value into the source, and the schema script gets it too.
- The first read-back of the screens script reported two differences that were gone after publishing had finished. For the next change to that script: wait and repeat the read-back.
- The release coordinator opened the list in the app: "Active system alerts" shows, without rows.
- New dry run of the role script after the table existed: exit 0, nothing blocks `-Apply`.

## Result of B

- Dry run as agreed (exit 0), `-Apply` exit 0, `-Verify` PASS, a second `-Apply` wrote nothing. This session repeated `-Verify`: PASS.
- The new role holds its five rights and the nine that Dataverse adds by itself. The application's role went from 65 to 69 rights: the four of this task.
- Nobody was given the role. No setting changed, and no other environment was touched.
- Business-unit copies: 7 for each of the two roles, one per business unit below the root (read-only, this session). uac-r2 counts them as well.

## Choices in the role script

- The rights, names and id come from the two role files, so the script cannot differ from what `FeatureRolePrivilegeGuardTests` pins.
- It refuses (nothing written) when the table is missing, when a role with the name or the id already exists differently, or when a right is held at another depth or outside the set.
- Rights that Dataverse adds to a role by itself are listed and accepted; the list is the one of `scripts/ebilling/Set-BffDecisionRecordReaderRole.ps1`, and a test keeps the two equal.
- Tests: `tests/scripts/Set-SystemAlertRole.Tests.ps1`, 18, over a mocked Dataverse.
- For the next change to the script: compare the number of business-unit copies with the number of business units below the root, and print both. For this run uac-r2 counts them after `-Apply`.
