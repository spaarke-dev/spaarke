# Task 002: rights on `sprk_systemalert`

Reviewed by unified-access-control-r2 (section 7). Requirement: `spec.md` FR-18, `design.md` §5.

The table is organization-owned: one row per problem in Spaarke's own operation, with fixed texts, codes, technical ids and totals only. Its rights exist at Global depth only.

## 1. New role: Spaarke System Alert Administrator

An add-on to the holder's normal Spaarke user role. It holds exactly these five rights:

| Right | Table | Depth | Used for |
|---|---|---|---|
| `prvReadsprk_systemalert` | System Alert | Global | Read the list |
| `prvWritesprk_systemalert` | System Alert | Global | Set status, handled by and note in the form |
| `prvAppendsprk_systemalert` | System Alert | Global | Set the lookup "Handled by" on the row |
| `prvAppendToUser` | User | Global | Be the target of that lookup |
| `prvReadUser` | User | Global | Find and show the user in that lookup |

No Create, Delete, Assign or Share. Three rights are on the System Alert table; the two on User reach beyond it, because "Handled by" can be a user of any unit. The role is for named administrators, never for a team of ordinary users.

Role file: `src/dataverse/solutions/SpaarkeMaster/Roles/Spaarke System Alert Administrator.xml`, id `615fe5ba-9ce5-48d9-a460-1c28f54c11d0`.

## 2. The application's own role: Spaarke Ontology Service

Four rights are added; the rest of the role is unchanged:

| Right | Table | Depth | Used for |
|---|---|---|---|
| `prvCreatesprk_systemalert` | System Alert | Global | Open the row of a new problem |
| `prvReadsprk_systemalert` | System Alert | Global | Read status, counter and row version before a write |
| `prvWritesprk_systemalert` | System Alert | Global | Count a repeat, open again, close |
| `prvAppendsprk_systemalert` | System Alert | Global | Clear the lookup "Handled by" on a new opening; the application never fills it |

No Delete, Assign or Share on the table. `prvAppendToUser` at Global is already in this role.

**Why this role**

- It is the only role file with Create on the three tables that only the BFF creates rows in: `sprk_signal`, `sprk_decisionrecord` and `sprk_budgetrevision` (`docs/architecture/DATAVERSE-WRITE-PATH-ARCHITECTURE.md`, "Writer-only tables").
- It is the only role classified as the application users' role (`ExpectedAppUsersRoles` in `tests/Spaarke.ArchTests/FeatureRolePrivilegeGuardTests.cs`).
- Provisioning gives it to the BFF's runtime identity, and only application users may hold it (`SecureRecordSetupProcedure.OntologyServiceRoleName`, step S23). `SystemAlertService` writes through that identity (`IGenericEntityService`).
- Spaarke Decision Record Reader is held by the application too, but is pinned to one read.

The role is shared: the server writer identity (step S24) holds it as well, so it gets the same four rights. Included in the review.

## 3. Every other role

No other role file under `src/dataverse/solutions` names the table.

## 4. What holds this in place

`tests/Spaarke.ArchTests/FeatureRolePrivilegeGuardTests.cs`:

- `PinnedRolesHoldExactlyTheirSet`: the new role holds exactly the five rights of section 1.
- `SystemAlertTableIsHeldByItsTwoRolesOnly`: the two roles hold exactly the rights on the table listed above, and no other role file names it.
- `SystemAlertRightsFireOnAnAddedRight`: samples that must fail and samples that must pass.

Beyond the acceptance criteria: one sample with Delete added to the application's role, because "not Delete" is a rule of FR-18 and no other test shows that the guard reports it.

## 5. Choices

| Choice | Instead of | Why |
|---|---|---|
| `config/feature-role-privileges.json` is unchanged | Entries for the four rights | Neither role is managed there; it lists the rulings of another project |
| `Other/Solution.xml` is unchanged | Listing the new role now | The table joins the source in task 005; the role is listed together with it |
| The check on the table looks at every `Roles` folder under `src/dataverse/solutions` | SpaarkeMaster only | Same scan as the other role checks |

## 6. For tasks 004 and 005

- Create the role with the id of the role file, so that the source and dev name the same role.
- Dataverse adds platform rights to a new role by itself (the list `$PlatformAdded` in `scripts/ebilling/Set-BffDecisionRecordReaderRole.ps1`). Compare the live role with section 1 apart from those, and keep them out of the role file.
- Task 005 adds this line to `Other/Solution.xml`, in id order, between the roles `{51c924e2-…}` and `{75e1b627-…}`:
  `<RootComponent type="20" id="{615fe5ba-9ce5-48d9-a460-1c28f54c11d0}" behavior="0" />`
- The role files and the table reach master in the same pull request (task 017 waits for task 005).
- Order on dev: the table, then the new role, then the four rights on the application's own role. A script with a dry run and a read-back adds only those four; the role file is not imported over the live role.

## 7. Review result

uac-r2 reviewed the rights on the table on 2026-12-26: agreed with conditions on order and texts. The order is in section 6 and in tasks 004, 005 and 017. The texts: alert codes, subjects and links are closed lists with a test, and the note never goes into a bell or a log.
