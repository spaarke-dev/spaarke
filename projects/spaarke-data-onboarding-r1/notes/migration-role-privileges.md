# Migration role privileges: "Spaarke Onboarding Migration"

> Task 021 (FR-29, NFR-08). Source of the table: the uac-r2 rulings of 2026-12-08 (recorded in `021-migration-identity-notes.md`), which supersede the POML's privilege lists where they differ.
> The plan itself is `config/onboarding-migration-role.json`; a change of that file is uac-r2's decision (2026-12-29). The scripts read it and the onboarding job embeds it (`environment.role`); both refuse a missing or unknown field and print its SHA-256.
> Code: `scripts/onboarding/OnboardingMigrationRole.psm1` (`Get-OnboardingMigrationRoleRules`, `New-OnboardingMigrationRolePlan`). `tests/scripts/OnboardingMigrationRole.Tests.ps1` parses the table below and fails if it differs from the plan the builder produces.

## Identity

| Item | Value |
|---|---|
| Role name | Spaarke Onboarding Migration |
| Role id (fixed) | `743346f6-f4ef-4fcc-b6b0-b7185a301e82`, created in the root business unit. Dataverse copies it to every unit; the user holds the copy in its own unit. |
| Solution | None. The role is per environment and time-boxed (FR-29: removed after the customer's final batch is Released), so a release should not carry it. |
| Holder | Only the onboarding job's application user (task 018's user-assigned identity). It is never assigned to a person or a team. `-Verify` reports any team holder, and any holder that is not an application user, as a gap. |
| Application user's unit | The customer's main business unit (H10's rule). On DEV this is **Spaarke Business Unit 1** (`cb15f587-baa0-f111-aaac-000d3a99d1d7`). Never the root, never Secure Record, and never a member of a Secure Record team. |
| Depth model | Deep is measured from the customer unit: it covers that unit's subtree and does **not** reach the Secure Record unit (a sibling on DEV) or another customer's unit. Global is used only on organisation-wide lookups (`_ref`, mapping tables, `workflow`, `team`, `businessunit`). |

## Privileges (71; 72 with the override)

Depth names: Deep = Parent: Child Business Units; Global = Organization.

| Table | Privileges | Depth | Reason |
|---|---|---|---|
| `sprk_organization` | Create, Read, Write, Append, AppendTo, Assign | Deep | R1 landing table. Create: CreateMultiple of new rows. Read: the keyed read before send that decides Create or Update, plus parent reads for the owner and lineage checks. Write: Update of a landed row (delta, correction, deferred second-pass columns). Append: the row sets lookups (parents, `_ref` types, `sprk_importbatch`). AppendTo: child R1 rows point at it. Assign: a new row is created owned by the team the batch owner route answers (FR-10), which Dataverse treats as an assignment. |
| `contact` | Create, Read, Write, Append, AppendTo, Assign | Deep | As above. Contacts go to the customer BU's default team (contract row 5). |
| `sprk_matter` | Create, Read, Write, Append, AppendTo, Assign | Deep | As above. |
| `sprk_project` | Create, Read, Write, Append, AppendTo, Assign | Deep | As above. |
| `sprk_event` | Create, Read, Write, Append, AppendTo, Assign | Deep | As above. |
| `sprk_communication` | Create, Read, Write, Append, AppendTo, Assign | Deep | As above. |
| `sprk_document` | Create, Read, Write, Append, AppendTo, Assign | Deep | As above. |
| `sprk_importbatch` | Create, Read, Write, Append, AppendTo | Deep | Batch bookkeeping (task 011 writer split). The job creates Correction batch rows (task 038) and writes its stage statuses, counts, hashes and run metrics. Every R1 row and stage run points at the batch (AppendTo). **No Assign:** the job sets no owner on these rows, so they are owned by the application user. |
| `sprk_processingjob` | Create, Read, Write, Append, AppendTo, Assign | Deep | Stage runs (FR-02). **Assign at Deep (uac-r2 round 2, 2026-12-08, accepted):** stage runs are owned by the batch approver team, so the job creates them and assigns them to that team (one answer per batch: the Decision Record, the StoredFile and the stage runs, coordination-log). The approver team must hold Read on this table; `Set-OnboardingMigrationUser.ps1` refuses otherwise (approver-team preflight). Superseded: the round-0 "no Assign, decided from the code" (`CreateProcessingJobAsync` sets no `ownerid`). |
| `sprk_mattertype_ref` | Read, AppendTo | Global | A code list R1 rows bind (matter, project). Read resolves a value by natural key. AppendTo lets a row point at the reference row and changes nothing on it. Organisation-owned, so Global is the only depth. |
| `sprk_practicearea_ref` | Read, AppendTo | Global | As above (matter, project). |
| `sprk_eventtype_ref` | Read, AppendTo | Global | As above (event; the FR-23 crosswalk target). User-owned on DEV; Global by the uac-r2 ruling, because type rows are not customer data and Deep would miss types owned outside the customer's subtree. |
| `sprk_organizationtype_ref` | Read, AppendTo | Global | As above (organisation). |
| `sprk_contacttype_ref` | Read, AppendTo | Global | As above (contact). |
| `sprk_projecttype_ref` | Read, AppendTo | Global | As above (project). |
| `sprk_recordtype_ref` | Read | Global | The load reads the field mappings (uac-r2, 2026-12-24). At a narrower depth Dataverse leaves rows out and says nothing. Read only: no AppendTo until task 015 derives the regarding pair server-side. |
| `sprk_fieldmappingprofile` | Read | Global | As above. |
| `sprk_fieldmappingrule` | Read | Global | As above. |
| `workflow` | Read | Global | The job lists the active classic workflows, business rules and cloud flows before a batch is approved (uac-r2, 2026-12-29). At a narrower depth Dataverse leaves rows out and says nothing. |
| `team` | Read | Global | The registry recognises the BU default teams and the reserved teams by id. |
| `businessunit` | Read | Global | The registry recognises the customer unit and the reserved units by id. |

**Never in the plan, and refused by the builder with a named error:** any bypass privilege (`prvBypassCustomBusinessLogic`, `prvBypassCustomPlugins`, `prvBypassMSBusinessLogic`, or any other name containing "bypass"; `onboarding.role.bypass_privilege`), any Delete (`onboarding.role.delete_privilege`), any Share (`onboarding.role.share_privilege`), any table outside the lists above (`onboarding.role.table_out_of_list`), any other privilege or depth (`onboarding.role.privilege_out_of_list`, `onboarding.role.depth_out_of_list`). No System Administrator or System Customizer role is ever assigned to the user: `Set-OnboardingMigrationUser.ps1` refuses a user that holds any role other than the migration role (`onboarding.user.other_roles`).

**Left out on purpose:**
- `sprk_externalidentifier`: not loaded in R1 (owner Q-O5, 2026-12-10). A Pester test keeps it out.
- `sprk_recordtype_ref` AppendTo: out unless task 015 **derives** the regarding pair server-side. A record type taken from the source file is never written.
- `systemuser`, every verb (uac-r2, 2026-12-27): the BFF resolves source users since task 035 and the job reads no user row. Dataverse offers Read on it at Local, Deep and Global only, so there is no own-row depth. The DEV proof tests that the connection works without it. If it fails, stop and report the exact error and the call to uac-r2; Local is not added without uac-r2 and the owner.
- Create and Write on `_ref` (Q-021-3): see below.

## Platform defaults

Dataverse adds these privileges to every new role. The plan does not request them, and the scripts do not count them as out of plan (the same list as `Deploy-EbillingBillingAdminRole.ps1`): `prvReadPluginAssembly`, `prvReadPluginType`, `prvReadSdkMessage`, `prvReadSdkMessageProcessingStep`, `prvReadSdkMessageProcessingStepImage`, `prvCreateSharePointData`, `prvReadSharePointData`, `prvWriteSharePointData`, `prvReadSharePointDocument`. Any other privilege the role holds outside the plan stops `-Apply` (exit 2). The script never removes it: take it to the owner.

## `prvOverrideCreatedOnCreatedBy` (D-ON-12, open)

Not in the plan by default. `Deploy-OnboardingMigrationRole.ps1 -IncludeCreatedOnOverride -Reason "<why>"` adds it at Global, the only depth it has. Without `-Reason` the script exits 2 before any call. When it is used, record the run here:

| Date | Environment | Reason | Operator |
|---|---|---|---|
| — | — | — (not used) | — |

## Q-021-3: who loads the reference taxonomy

**Built on the narrow default** (owner's call; uac-r2 agrees): the reference-pack seeder loads the customer's taxonomy under its own identity, so this role holds only Read and AppendTo on `_ref`.

If the owner chooses the onboarding job instead, then:
1. Add **Create and Write at Global** on the six `_ref` tables to `config/onboarding-migration-role.json` and the table above. They are organisation-owned (`sprk_eventtype_ref` is user-owned: Deep is enough there only if every type row is created in the customer's subtree; Global otherwise). Never Delete.
2. The role can then edit the shared taxonomy that every customer user reads. FR-08's "merged with or replacing the H12b starter pack" would run as this identity. Replacement must still be done by update, never by delete.
3. Tests: move the `_ref` Create case in `OnboardingMigrationRole.Tests.ps1` from the refusal list to the plan, and update the 71 count.

## Default-team Read preflight

uac-r2 ruling: for each R1 table, the customer BU's default team must hold Read through its roles. A row the loader assigns to that team would otherwise fail, because Dataverse requires the assignee to hold Read on the table. `Set-OnboardingMigrationUser.ps1` checks this in every mode. In `-Apply` and the dry run a gap refuses the run before any write (`onboarding.user.default_team_read`, exit 2); in `-Verify` it is a gap. Any depth counts. Must-fire and must-not-fire tests are in `OnboardingMigrationRole.Tests.ps1`. On DEV (2026-12-08) the BU1 default team held Read on all eight tables of that time through Spaarke Basic User: Deep on seven, Basic on `sprk_communication`.

The per-batch refusal ("the batch is refused before the first row") is the load stage's job (task 037's gate). It applies the same rule at load time.

Review round 1 (2026-12-08): the same preflight also REPORTS, never refuses, any Delete or Share on an R1 table that the default team's roles hold (every member of the unit can use it on a row assigned to the team). The open question for uac-r2 is in `021-migration-identity-notes.md` "Review round 1".

uac-r2, 2026-12-25: a Delete or Share on a loaded table or `sprk_processingjob` that the default team's roles hold is refused at every depth, whatever the role's `isinherited` is, because a member reaches the rows the team owns. The one exception is the closed list below (contact, owner decision 2026-12-25). An unreadable value is refused too.

## The identity's roles (uac-r2, 2026-12-25)

`Set-OnboardingMigrationUser.ps1 -ClientId <id> -VerifyRoles` checks them by itself, with read calls only; `-Verify` includes it. It must pass in an environment before the first load there (task 037).

| Planned role (compared by root role id) | Only route |
|---|---|
| Spaarke Onboarding Migration | held directly by the application user |
| Spaarke Basic User | the default Owner team of the business unit the user is in now |

- Any other role, or either role by another route, is refused by name and route and goes to uac-r2. Whatever cannot be read in full, all pages included, is refused.
- On the R1 tables, `sprk_importbatch` and `sprk_processingjob`, a role held through a team adds no Create, Write, Delete, Share or Assign, read on the root role and on the unit's copy. The closed list of exceptions (`teamRightExceptions` in the plan file): Spaarke Basic User, `contact`, default team, up to Basic: Create, Write and Assign, because the migration role holds them at a greater depth; Delete and Share, by the owner's decision of 2026-12-25 (the packaged role stays as it is). The job's code calls neither (`OnboardingJobMessageGuardTests`).
- The identity's effective Read on the three mapping tables and on `workflow`, over all its roles, is Global.
- The results, and which roles an identity or a team holds, stay out of git.

## Constraints for task 015 (from the uac-r2 ruling, binding)

- The registry refuses, before any send, every row whose resolved owner team is outside the application user's business-unit subtree (a code such as `invariant.owner_out_of_scope`).
- A row whose parent the job cannot read is undetermined and refused.
- So R1 cannot load children of secure records. That needs its own design, not a wider role.
