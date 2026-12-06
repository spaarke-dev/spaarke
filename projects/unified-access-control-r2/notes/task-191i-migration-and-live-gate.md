# Task 191i: dev migration and live gate (#2179, #3721)

> Owner go 2026-12-05 in uac-r2: "Yes, start 191i". The go covers starting the task and step 1, the read-only inventory.
> Each live write step (2, 3, 5, 6, 7, 8, 10, and the test-user writes in 11) needs its own owner go in uac-r2.
> Evidence holds ids and counts only. No names, emails, UPNs, or a named identity's role holdings.

## Gate (dependencies)

- 191c to 191h are merged. Dev BFF `82100e5dfb` (live 2026-12-04) carries them.
- On dev, the External-team share job and the placement job both run in report-only mode (App Insights, 24 h to 2026-12-05):
  - External team share: `writes=False`, `flaggedUserRevokes=0`.
  - Placement: `REPORT-ONLY`, `would move 0`, `1 cannot be placed (unit=missing, role=not-read)`.
- None of the new write switches is set on dev: `ExternalAccess:ExternalTeamShare:WritesEnabled`, `...:ReownWritesEnabled` and `ExternalAccess:FlaggedUserPlacement:WritesEnabled` are all absent (names checked only).

## Step 1: read-only inventory (dev, 2026-12-05, GET only)

Script and raw output are outside the repo (session scratchpad `inv191i.ps1`, `inv191i/`).

| Item | Result |
|---|---|
| Hierarchy security | off (`ishierarchicalsecuritymodelenabled = false`, 0 configurations) |
| Matrix business units | `EnableOwnershipAcrossBusinessUnits = true`. `DoNotRemoveRolesOnChangeBusinessUnit` and `AlwaysMoveRecordToOwnerBusinessUnit` are unset (defaults: a move removes the user's roles; owned rows do not move, spike F4). |
| Business units | 7, 1 root. No `External Collaborators` unit and no `Spaarke External Collaborator` role yet. |
| Flagged users (`sprk_isexternal = true`) | **1**: `e44317a0-bb2e-f111-88b5-7ced8d1dc988`. Enabled, not an application user, not a System Administrator, no manager. |
| Its business unit | `cb15f587-baa0-f111-aaac-000d3a99d1d7`: a direct child of the root, with no child units. |
| Its roles | 3 direct roles, all assigned from its own unit (none from another unit). Its unit's default team holds 1 role. Names are kept privately. |
| Its teams | 1, its unit's default team. No other team, so no team role survives a move. |
| Its direct shares (POA) | 3 rows, none on a lineage table (activitypointer 1, systemuser 1, usersettings 1). |
| Rows it owns | 0 on every lineage table checked (matter, project, work assignment, document, communication, thread, event, to-do, memo, invoice, procedure, procedure version, stored file). |
| Users whose manager is a flagged user | 0 |
| Enabled non-application users with a blank flag | 7 (blank counts as internal by design; for information) |

**What it reaches today.** Its unit owns matter 52, project 30, document 713, communication 411, event 137 and to-do 130 rows, through the unit's default team. Its roles' depth and that team give it Read on those rows, Restricted and internal-only included (design §1.2). This is the gap steps 2 to 8 close.

**Escalation triggers checked.** Hierarchy security is off, and no Deep role is assigned from another unit that a move would leave in place. Neither stop condition fired.

## Step 2: External Collaborators unit and role (dev, 2026-12-06)

Owner go in uac-r2 on 2026-12-06 ("yes proceed", in answer to "the go for 191i step 2"). Script `scripts/Set-ExternalCollaboratorRole.ps1` and `config/external-collaborator-role.json` from master 389364da16 (unchanged at origin/master f816144132), run from the master checkout `C:/wtrib`.

| Run (UTC) | Mode | Result |
|---|---|---|
| ~00:20 | dry run | Plan: create the unit as a direct child of the root; create the role in it (isinherited 1); 105 declared privileges (51 lineage at Basic, 10 catalog at Global, 44 platform); 17 never tables. Gaps now: BU MISSING, ROLE MISSING. No user, team, share or profile in the plan. |
| 00:22:03 | `-Apply` | CREATED the unit `External Collaborators` (`cc8d322f-0bf1-f111-a5ed-002248359bb2`) under the root. CREATED the role `Spaarke External Collaborator` (`c40baa44-0bf1-f111-a5ed-3833c5eb8024`) in it. REMOVED 2 platform-injected privileges outside the file (`prvCreateSharePointData`, `prvWriteSharePointData`). GAP AFTER: none. Exit 0. |
| 00:26:48 | `-Verify` | PASS. Unit parent = root, no container. Role isinherited 1, 0 copies, 0 user holders, 0 team holders, 105 privileges. Exit 0. |
| 00:28:23 | `-Verify` | PASS, same read-back (re-run for the privilege cache lag). Exit 0. |

Nothing else changed: no user moved, no role assigned, no share or field-security profile touched (that is steps 3 onward).

## Step 3: reader column profiles for the new unit's default team (dev, 2026-12-06): a no-op by owner decision

The owner gave the go for step 3 in uac-r2 (2026-12-06), then decided 191d OQ-1 = **(a)**: the External Collaborators default team holds NO field-security profile (`notes/decisions.md`, 2026-12-06). On dev the only reader profile, "Spaarke BFF-Managed Field Readers", also reads 15 `sprk_storedfile` columns, which ebilling's rule keeps from this team. Flagged external users use only the partner SPA, which reads through the BFF app-only.

So step 3 writes nothing. Evidence: `Set-ExternalCollaboratorRole.ps1 -Verify` at 04:32:16Z from master 389364da16 found default team `ce8d322f-0bf1-f111-a5ed-002248359bb2` with roles 0, profiles 0, no gaps: PASS.

Code follow-up, needed before step 6: the every-default-team scripts must skip this unit (shared helper `scripts/common/OntologyWriterUnit.ps1`), and the access-marker target's (p2) check must expect the team OFF the reader profile. Branch `fix/uac-191-external-team-no-reader-profile`. Until it merges, no every-default-team `-Apply` runs on dev.

**Next:** step 4, a report-only run of the team-share job: review its planned grants and refusals per table. No write, so no owner go is needed.
