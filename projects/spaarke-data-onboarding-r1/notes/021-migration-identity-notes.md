# Task 021 notes: migration identity, application user and role

Status 2026-12-08: **code, tests and the read-only DEV dry runs are done. The live steps wait for the owner's OK** (task 022). Nothing was written to any environment.

## What was built

| File | Purpose |
|---|---|
| `scripts/onboarding/OnboardingMigrationRole.psm1` | The pure plan builder and refusals (`New-OnboardingMigrationRolePlan`, `Assert-OnboardingMigrationRolePlan`), the environment guard, the default-team Read preflight, and the user operations (`Invoke-OnboardingMigrationUser`, DryRun / Apply / Verify / Remove). Every Dataverse call goes through one seam (`Set-OnboardingDvTransport`). |
| `scripts/onboarding/Deploy-OnboardingMigrationRole.ps1` | Creates the role with a fixed id (`743346f6-f4ef-4fcc-b6b0-b7185a301e82`) in the root unit and adds the plan with `AddPrivilegesRole`. Dry run by default; `-Apply`, `-Verify`. Copies the structure of `Deploy-EbillingBillingAdminRole.ps1`. |
| `scripts/onboarding/Set-OnboardingMigrationUser.ps1` | The application user. Dry run by default; `-Apply`, `-Verify`, `-Remove`. |
| `tests/scripts/OnboardingMigrationRole.Tests.ps1` | Pester 3.4, 109 tests (62 before review round 1, 91 after it), no network. |
| `notes/migration-role-privileges.md` | Every privilege, its depth and its reason; Q-021-3; the override log. The Pester test parses its table. |

## Rulings applied (uac-r2, 2026-12-08; they supersede the POML's privilege lists)

- **Business unit (Q-021-4):** the customer's main unit, as H10 places users (`EnsureCustomerBusinessUnitAsync`). On DEV this is **Spaarke Business Unit 1**, and it is the script's default on DEV only. Outside DEV, `-BusinessUnitName` is required. DEV caveat: older DEV rows are owned in the ROOT unit, so DEV test parents must be owned in BU1.
- **Depths (Q-021-5..7):** R1 user-owned tables C/R/W/Append/AppendTo/Assign at Deep (Assign never Global). `_ref` Read + AppendTo at Global. `systemuser` Read at Deep. `team` and `businessunit` Read at Global. No Share, no Delete.
- **`sprk_processingjob`: SUPERSEDED by review round 2 (uac-r2): Assign at Deep, stage runs owned by the batch approver team.** The original decision, from the code: `DataverseServiceClientImpl.CreateProcessingJobAsync` sets no `ownerid`, and neither `Sprk.Onboarding.Job` nor the batch contract (011, 034, 036, 038) creates stage rows for another owner. They are owned by the application user. The same reasoning drops Assign on `sprk_importbatch`.
- **`sprk_recordtype_ref`:** left out. Task 015 has not derived the regarding pair (015 is not built).
- **`systemuser` AppendTo (Q-021-2):** left out until a task 035 descriptor maps a person lookup.
- **Q-021-3:** narrow default. The reference-pack seeder loads the taxonomy, so the role has no Create or Write on `_ref`. What changes if the owner picks the job: `migration-role-privileges.md` "Q-021-3".
- **Preflight:** the customer BU's default team must hold Read on each R1 table through its roles. It is implemented in the user script (every mode; it refuses `-Apply` before any write). The per-batch refusal is task 037's load gate (handoff below).
- **Unchanged conditions:** no Share; no Delete; not in Secure Record or its teams (the user script refuses the reserved unit as target and a reserved-unit team membership); never a BFF caller; not in `AccessConferringRoles` (that registry lists Assigned-To columns, which no script here writes); the auth-v4 §10.4 object-id match.

## Decisions (mine, within the rulings)

- **No solution membership for the role.** It is per environment and time-boxed, so a SpaarkeMaster release must not carry it. The ebilling role is a product role, which is why its script adds it to SpaarkeMaster.
- **`-Remove` with a foreign role present:** it removes the migration role only, does **not** disable the user, and exits 2. Disabling would break whatever the other role is for, and escalation 3 says stop on other roles. `-Remove` disables the user only when the migration role was its only role. Pester proves both paths.
- **Dry run on an existing user with other roles exits 2** (escalation 3 fires in the dry run, as the POML says "if a dry run shows …"). In `-Verify` it is a gap.
- **Environment guard:** DEV needs nothing. Elsewhere, `-Apply` / `-Remove` need `-Environment <host label>` (for example `contoso` for `https://contoso.crm.dynamics.com`), and a `-Environment` that doesn't match the URL is refused in every mode. Read-only modes work elsewhere without it.
- **The client id equal to the object id is refused** (the §10.4 trap in its simplest form).
- **Platform defaults** (the nine privileges Dataverse adds to every new role) are tolerated, with the same list as the ebilling role script. Any other out-of-plan privilege stops `-Apply`. The script never removes it.

## DEV facts (read-only GETs with the operator's az token, 2026-12-08)

The Dataverse MCP `read_query` refused ("User is not entitled to perform operation"), so these are Web API GETs. Nothing was written.

- Ownership: the eight R1 tables and `sprk_processingjob` are UserOwned. `sprk_eventtype_ref` is UserOwned. The other five `_ref` tables and `sprk_recordtype_ref` are OrganizationOwned. `systemuser`, `team` and `businessunit` are BusinessOwned. `sprk_importbatch` is **absent**: task 011's live apply is pending, and `-Apply` of the role script refuses until it exists.
- Units: root `Spaarke` (06fbf21c-…). Direct children: `Secure Record` (d9ec0b6f-…; a sibling of the customer units, not their parent), `Spaarke Business Unit 1` (cb15f587-baa0-f111-aaac-000d3a99d1d7), `Spaarke Direct Messages`, `External Collaborators`, `Spaarke Demo`, `Spaarke Dev 1`, `Spaarke Test 1`.
- BU1's default team holds one role, Spaarke Basic User. It holds Read on all eight R1 tables (Deep, except `sprk_communication` at Basic), so the preflight passes on DEV.
- No role named "*Onboarding*" or "*Migration*" exists, so the fixed role id has no conflict.
- `prvOverrideCreatedOnCreatedBy` and the three `prvBypass*` privileges can be held at Global only. `prvReadUser`, `prvReadTeam` and `prvReadBusinessUnit` can be held at Local, Deep or Global.
- A role can be assigned only from the user's own unit, so the user script assigns the role's copy in BU1 (as H10's `FindRoleCopiesAsync` does).

## Read-only DEV dry runs (2026-12-08)

`pwsh scripts/onboarding/Deploy-OnboardingMigrationRole.ps1` → exit 0. It planned 73 privileges and resolved 68 of them (the five on `sprk_importbatch` cannot be resolved while the table is absent). It printed WOULD CREATE for the role in the root unit and 68 WOULD ADD lines. `-Verify` would report: the table is absent, the role does not exist, and 68 privileges are missing.

`pwsh scripts/onboarding/Set-OnboardingMigrationUser.ps1 -ClientId 00000000-0000-0000-0000-0000000000c1 -ObjectId 00000000-0000-0000-0000-0000000000a1` → exit 0. The ids are placeholders, because task 018's identity is not deployed.

```
business unit 'Spaarke Business Unit 1' cb15f587-baa0-f111-aaac-000d3a99d1d7 (child of the root 06fbf21c-1872-f011-b4cb-7c1e52671ad0; reserved unit(s) d9ec0b6f-80a0-f111-aaac-000d3a99d1d7)
role 'Spaarke Onboarding Migration' (743346f6-…) does not exist yet: run Deploy-OnboardingMigrationRole.ps1 -Apply first
preflight: the default team 'Spaarke Business Unit 1' holds Read on every R1 table (roles: Spaarke Basic User)
WOULD CREATE application user applicationid …c1, azureactivedirectoryobjectid …a1, business unit cb15f587-… (one POST)
DRY RUN: nothing was written.
```

Escalation-path check: a dry run with the DEV BFF managed identity's ids (an existing application user in BU1) exited 2 with `onboarding.user.other_roles` (System Administrator, Spaarke Decision Record Reader). With a wrong object id, `-Verify` exited 1 with `onboarding.user.object_id`, `onboarding.user.other_roles` and `onboarding.user.role_missing`. This confirms escalation 3 and the §10.4 check against live data.

## Pending owner OK: the live steps (task 022)

Preconditions: task 011 is applied on DEV (`sprk_importbatch` exists), and task 018 is deployed (read the two outputs from the stamp deployment). Run in order. Each step needs the owner's OK in chat.

```powershell
# 1. Role (DEV). The dry run first, then apply, then verify.
pwsh scripts/onboarding/Deploy-OnboardingMigrationRole.ps1
pwsh scripts/onboarding/Deploy-OnboardingMigrationRole.ps1 -Apply
pwsh scripts/onboarding/Deploy-OnboardingMigrationRole.ps1 -Verify -MigrationClientId <client>   # after step 2 too: any other holder is a gap

# 2. Application user in Spaarke Business Unit 1, holding only the migration role.
#    <client> = customer.bicep output onboardingJobIdentityClientId, <object> = onboardingJobIdentityObjectId
#    <approver> = the BFF setting OnboardingAdmin:BatchApproverTeamId (or -ApproverTeamName with -ApproverBusinessUnitId instead)
pwsh scripts/onboarding/Set-OnboardingMigrationUser.ps1 -ClientId <client> -ObjectId <object> -ApproverTeamId <approver>
pwsh scripts/onboarding/Set-OnboardingMigrationUser.ps1 -ClientId <client> -ObjectId <object> -ApproverTeamId <approver> -Apply
pwsh scripts/onboarding/Set-OnboardingMigrationUser.ps1 -ClientId <client> -ObjectId <object> -ApproverTeamId <approver> -Verify
# BOTH -Verify runs are required: the user script trusts the role's fixed id and name and never re-checks its privileges;
# the role script checks the privileges and the holders. Re-run the role -Verify (with -MigrationClientId) after step 2.

# 3. After the customer's final batch is Released (runbook, task 080):
pwsh scripts/onboarding/Set-OnboardingMigrationUser.ps1 -ClientId <client> -ObjectId <object> -Remove
```

Live checks for task 022:
- **Reserved units (limit):** the names come from `config/secure-record-owner-role.json`, `config/external-collaborator-role.json` and provisioning's constants. A renamed reserved unit must be renamed in config too, or the script refuses (`onboarding.user.reserved_unit_missing`).
- **Batch approver team:** it must exist, be configured in the BFF (`OnboardingAdmin:BatchApproverTeamId`, task 036a), and hold Read on `sprk_processingjob`, or the user script refuses. On DEV it is not known to exist yet (036 is blocked on the owner), so step 2 waits for it.
- **Default team inheritance:** if the user script refuses with `onboarding.user.default_team_inherited_rights` on a real stamp, that is an owner escalation. Do not weaken the check.
- **Disabling and reactivating an application user** with a `PATCH isdisabled` is not proven live. The module reads the value back, so a rejection or a no-op fails the run (exit 1) and never produces a wrong outcome. If Dataverse rejects it, use the Power Platform admin centre and report.
- If the first load fails for a missing privilege the plan does not hold (for example a platform read), that is escalation 1: STOP, report it to the owner, and do not widen the role.

## Handoffs

- **Task 037 (load gate):** refuse the batch before the first row when the customer BU's default team lacks Read on an R1 table (the same rule as `Test-OnboardingDefaultTeamRead`).
- **Task 015 (binding, uac-r2):** refuse, before any send, a row whose resolved owner team is outside the application user's business-unit subtree (for example `invariant.owner_out_of_scope`). A row whose parent the job cannot read is undetermined and refused. R1 does not load children of secure records.
- **Task 035:** when a descriptor maps a `systemuser` lookup, add AppendTo at Deep to `Get-OnboardingMigrationRoleRules`, the notes table and the test's expected plan.
- **Task 015, if it derives the regarding pair:** add `sprk_recordtype_ref` Read + AppendTo at Global the same way.

## Quality gates

- Pester 3.4: 62 passed, 0 failed. Four mutation (seeding) checks each turned the guarding tests red, then the file was restored: bypass check removed → 2 fail; `-Remove` deleting every role → 1 fail; the preflight never firing → 2 fail; the object id dropped from the POST → 1 fail.
- Code review and ADR check (ADR-028, ADR-038, ADR-052) were run inline as checklists, not through the skills. No F-class findings. Known limits: K2, the `isdisabled` PATCH is unproven live but read back (fails closed); K4, Dataverse may inject defaults beyond the nine known, in which case `-Apply` stops after its write with "investigate".
- Not done (outside this task's files): `scripts/README.md` has no entry for `scripts/onboarding/`. Add one at the wave commit.

## Review round 1 (2026-12-08)

Adversarial review findings, fixed in scope. Pester 3.4: 91 passed, 0 failed (62 before). The reviewer's probe (fake Dataverse, `-ReservedBusinessUnitName 'Spaarke Demo'` with target `Secure Record`) now fails on the missing parameter; the same probe without it is refused with `onboarding.user.business_unit_reserved`.

| Finding | Fix | Where |
|---|---|---|
| F1: the Secure Record refusal could be disabled by `-ReservedBusinessUnitName` | Parameter removed from the script and the module. The reserved units are fixed in code: `Secure Record`, `Spaarke Direct Messages`, `External Collaborators`, compared with the target by id. The target is refused when it is a reserved unit (`onboarding.user.business_unit_reserved`), the root (`onboarding.user.business_unit_root`), or not exactly one unit / not a direct child of the root (`onboarding.user.business_unit`). | `OnboardingMigrationRole.psm1:57`, `:402-433`; `Set-OnboardingMigrationUser.ps1:19` and its param block |
| F1: other team memberships were never checked | Any membership other than the target unit's default team refuses `-Apply` / `-DryRun` and is a gap under `-Verify`: `onboarding.user.reserved_team` (a reserved unit's team) or `onboarding.user.other_team` (any other team, including an access team in the customer unit). The preflight now returns the default team's id. | `OnboardingMigrationRole.psm1:499`, `:602-612` |
| F1: a missing reserved unit gave a meaningless error | Each reserved lookup is assigned before use: 0 rows gives `onboarding.user.reserved_unit_missing`, 2+ gives `onboarding.user.reserved_unit_ambiguous`, both before the target is resolved. | `OnboardingMigrationRole.psm1:408-418` |
| F2: no tests for the reserved-unit lookup | Must-fire: the target is Secure Record, Direct Messages, External Collaborators, the root, or unresolvable; Secure Record or External Collaborators missing; Secure Record or Direct Messages duplicated (DryRun and Apply, zero writes each); Verify on a reserved target. Must-not-fire: the customer unit with all three resolved once. Parameter-absence test on the module and the script. | `OnboardingMigrationRole.Tests.ps1:376` |
| F1 tests for teams | Must-fire: an owner team in another unit (Apply and DryRun, zero writes), an access team in the customer unit, the Verify gap, a reserved-unit team under Verify. Must-not-fire: the default team only (Apply writes nothing, Verify passes). | `OnboardingMigrationRole.Tests.ps1:420` |
| K: the default team's inherited rights | The preflight REPORTS (never refuses, never a Verify gap) any Delete or Share on an R1 table held by the default team's roles, with depth and role (`Get-DefaultTeamInheritedRights`). Question for uac-r2 below. | `OnboardingMigrationRole.psm1:321`, `:497`, `:575`; tests `:450` |
| K: the holder check missed other application users | `Get-OnboardingRoleHolderGaps` (pure, tested): a team or a non-application user is a gap; with the new `-MigrationClientId`, any application user other than the migration user is a gap; without it, more than one application user is a gap. A `-MigrationClientId` that is not a GUID exits 2 before any call. | `OnboardingMigrationRole.psm1:341`; `Deploy-OnboardingMigrationRole.ps1:42`, `:77`, `:234`; tests `:474` |
| K: the user script trusts the role's id and name | Not changed in code. The runbook (above) runs BOTH `-Verify`s, and the role `-Verify` again after the user exists. Stated in the user script's help. | `Set-OnboardingMigrationUser.ps1:12` |

**Reserved-unit identification source.** The repo knows these units by NAME only; there is no fixed id anywhere (each environment creates its own units). The BFF resolves Secure Record from the setting `SecureRecord:BusinessUnitName`, default `Secure Record` (`SecureRecordOwnerTeam.DefaultBusinessUnitName`); the Direct Messages unit from `DirectMessage:BusinessUnitName`, which has no default and is unset on every environment (the name `Spaarke Direct Messages` is `scripts/Set-CustomerOwnerTeams.ps1`'s default and the DEV unit); External Collaborators from the constant `ExternalCollaboratorPlacement.BusinessUnitName`. A PowerShell script cannot read the BFF's App Service settings, so the names are fixed in the module.

**Known limits and questions for uac-r2:**
- An environment that renamed a reserved unit (a non-default `SecureRecord:BusinessUnitName`, or a Direct unit under another name) is not recognised by name. A missing name refuses (`reserved_unit_missing`), so a rename is caught when the old name no longer resolves, but not when a different unit carries the old name. Question: should the reserved units be identified another way (for example by a role only they hold, as `Set-CustomerOwnerTeams.ps1` R6 does for the Direct unit)?
- All three reserved units are required on every environment (fail closed). A customer environment without a Direct Messages or External Collaborators unit refuses the user script until one exists. Question: does provisioning guarantee both units, or should a missing one be allowed?
- The default team's inherited rights (reported, not refused): does Spaarke Basic User hold Delete or Share on any R1 table on DEV? If so, every member of the unit can delete or share a row the loader assigns to the default team, at that depth. Should that refuse, or is it accepted?

**Seed proofs** (each broke one guard, ran the full file, then restored; after all restores: 91 passed, 0 failed):

| Seed | Tests failed |
|---|---|
| S1 reserved-target comparison disabled | 5 (the three reserved targets, the existing reserved test, the Verify case) |
| S2 root check disabled | 1 (the target is the root) |
| S3 0-row reserved check disabled | 2 (Secure Record missing, External Collaborators missing) |
| S4 2+-row reserved check disabled | 2 (Secure Record duplicated, Direct Messages duplicated) |
| S5 other-team refusal disabled | 3 (owner team in another unit, access team in the unit, Verify gap) |
| S6 default team counted as "other" | 1 (must-not-fire: default team only) |
| S7 inherited-rights report dropped | 1 (live report) |
| S8 foreign application holder not flagged | 1 (another application user, migration user named) |
| S9 `-ReservedBusinessUnitName` put back on the script | 1 (parameter-absence test) |

## Review round 2 (uac-r2, 2026-12-08)

Pester 3.4: 109 passed, 0 failed (91 after round 1). Nothing live.

| Item | Fix | Where |
|---|---|---|
| 1. Reserved units: match provisioning exactly | Copied `DataverseWebApiAppUserCreator.EnsureCustomerBusinessUnitAsync`: the target is resolved first (top 2, exactly one, a direct child of the root, not the root); then each reserved NAME is resolved in Dataverse with a capped read (`$top=50`, H10's `ReservedLookupCap`; reaching it refuses, `onboarding.user.reserved_unit_cap`), EVERY unit that answers is reserved, and the target's ID among them refuses (`onboarding.user.business_unit_reserved`). Round 1's "exactly one match" (`reserved_unit_ambiguous`) is gone: it missed the collision case. A required name that answers nothing refuses (`onboarding.user.reserved_unit_missing`). | `OnboardingMigrationRole.psm1:444` (`Resolve-OnboardingBusinessUnit`) |
| 1b. Names from the per-environment source | `Get-OnboardingReservedUnits` (`psm1:418`), no operator parameter: Secure Record from `config/secure-record-owner-role.json` `businessUnitName`; External Collaborators from `config/external-collaborator-role.json` `businessUnit.name`; `Spaarke Direct Messages` and `Spaarke Ontology Writer` from provisioning's constants (`psm1:62`). A missing or blank config refuses (`onboarding.user.reserved_config`). Pester pins the constants and the cap to their C# sources. | `psm1:418`, `:62`; `Set-OnboardingMigrationUser.ps1:19-24` (header limit) |
| 2. Inherited Delete/Share refused at every depth | `Get-DefaultTeamInheritedRights` now counts only roles whose member privilege inheritance (`role.isinherited`) is 1, "Direct User (Basic) access level and Team privileges"; 0 (team privileges only) does not reach members; an unreadable value counts as on (fail closed). Tables: the 8 R1 tables and `sprk_processingjob` (missing from the environment: a finding, cannot be checked). `-Apply`/`-DryRun` refuse (`onboarding.user.default_team_inherited_rights`); `-Verify` reports one gap per role and privilege. Replaces round 1's report-only line. | `psm1:336`, `:541`, `:672` |
| 3. Assign at Deep on `sprk_processingjob` | Added to the rules and the reasons; the plan is 74 privileges (75 with the override). The notes table row, the Deploy header and the test's expected plan are updated; Assign on `sprk_processingjob` at Global is refused (depth), Assign on `sprk_importbatch` stays refused. | `psm1:82`, `:176`; `migration-role-privileges.md` |
| 4. Approver-team preflight | `Test-OnboardingApproverTeamRead` finds the team as the BFF's `ConfiguredOwnerTeam` does: `teamtype eq 0 and isdefault eq false`, by id (`-ApproverTeamId`, the BFF's `OnboardingAdmin:BatchApproverTeamId`) or by name + unit (`-ApproverTeamName` + `-ApproverBusinessUnitId`), top 2. Refusals: `approver_team_unset`, `_not_found`, `_ambiguous`, `onboarding.user.bad_id`, and `approver_team_read` when no role of the team holds `prvRead` on `sprk_processingjob` (team privileges, so inheritance does not matter). Runs in DryRun/Apply/Verify (Verify: a gap). | `psm1:570`, `:680`; `Set-OnboardingMigrationUser.ps1:63` |

**What I chose where no clean config source exists:**
- **`SecureRecord:BusinessUnitName`** is an App Service setting a script cannot read without an Azure call (not allowed here), and no template in `infra/`, `infrastructure/` or `deploy/` sets it (git grep, 2026-12-08), so every stamp runs the BFF default `Secure Record`. The script reads `config/secure-record-owner-role.json`, the file provisioning embeds (`SecureRecordOwnerRoleSet.Embedded`, which H10 passes as its reserved name). The two agree today.
- **Direct Messages:** the BFF's `DirectMessageOwnerTeam` has NO fallback (unset `DirectMessage:BusinessUnitName` means not configured, and no Direct ownership). The default that exists is provisioning's `CustomerOwnerTeamsProcedure.DefaultDirectMessageBusinessUnitName` = `Spaarke Direct Messages` (also `Set-CustomerOwnerTeams.ps1`'s default and the DEV unit's name). No config file carries it, so it is a module constant pinned to that C# line by a test.
- **Spaarke Ontology Writer:** provisioning reserves it (`CustomerBusinessUnitIntake.ReservedBusinessUnitNames`), so the script does too, but as OPTIONAL: provisioning creates it only where task 267 runs, and DEV has no such unit. Absent, it is listed ("not in this environment"); present, every unit answering it is reserved. If uac-r2 wants it required, flip `Required` in `Get-OnboardingReservedUnits`.
- **The approver team** is configured only in BFF settings (task 036a). The script takes the same values as inputs; it cannot read them.

**Limit (also in the script header):** a renamed reserved unit must be renamed in config too, or the script refuses.

**Owner escalation, not a weaker check:** if `onboarding.user.default_team_inherited_rights` fires on a real stamp (for example if Spaarke Basic User holds Delete with member inheritance on), the owner decides. The check is not weakened.

**Seed proofs** (each broke one guard, ran the full file, then restored; after all restores: 109 passed, 0 failed):

| Seed | Tests failed |
|---|---|
| R1 reserved id comparison disabled | 7 (each reserved target, the collision case, the Verify case, round 1's test) |
| R2 cap check disabled | 1 (the read reaches the cap) |
| R3 missing required reserved unit allowed | 3 (Secure Record, Direct Messages, External Collaborators missing) |
| R4 reserved read back to `$top=2` | 1 (capped `$top` call) |
| R5 Direct Messages made optional | 2 (the names test, Direct missing) |
| I1 member inheritance ignored (team-only counted) | 2 (pure and live must-not-fire with team-only inheritance) |
| I2 inherited rights not refused | 2 (live must-fire: inherited Delete at Basic; processingjob missing) |
| I3 `sprk_processingjob` left out of the Delete/Share check | 1 (live must-fire) |
| A1 approver Read not checked | 2 (Apply and Verify must-fire) |
| A2 unset approver allowed | 2 (not named; name without unit) |
| A3 approver ambiguity allowed | 1 (two teams match) |
| A4 default team accepted as the approver (`isdefault` filter dropped) | 24 (the fake answers only the exact filter; the must-not-fire test asserts the filter) |
| P1 Assign on `sprk_processingjob` dropped | 6 (the plan, the notes table, the Assign test, override count) |

rework: review rounds 1-2 task 021
