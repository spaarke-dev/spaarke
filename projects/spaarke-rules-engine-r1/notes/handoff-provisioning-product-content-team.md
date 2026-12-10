# Hand-off to customer-provisioning-orchestration-r1: the product content owner team

**From:** spaarke-rules-engine-r1, Q-700-1 (owner decision 2026-12-10), with uac-r2's conditions of the same date.
**To:** provisioning-r1, for an environment-level step in the style of H7c.

## Why the step exists

Official rules releases are Spaarke product content. The BFF's release importer (`POST /api/rules/releases`) owns each release row (`sprk_ruleset`) and its stored files (`sprk_storedfile`, purpose 100000005) to a named, memberless Owner team in the environment's ROOT business unit.

Without that team, every import is refused with 409 `rules.release.owner_unresolved` and resolver code `record_owner_product_content_team_unresolved`, and nothing is written. Every environment that receives rules releases needs the team: DEV, demo, and each customer environment.

## What the step does (once per environment, not per customer unit)

Every value is read from `config/product-content-owner-role.json`, the one definition; nothing is copied into the step.

| Item | Value |
|---|---|
| Team | "Spaarke Product Content Owners": Owner (`teamtype` 0), not default, in the root business unit (the one with no parent), **no members ever** |
| Role | "Product Content Owner", created in the root (Dataverse copies it to child units); the team holds the root copy and no other role |
| Privileges | `prvReadsprk_ruleset` and `prvReadsprk_StoredFile` at Basic (User) depth, and nothing else |
| BFF setting | `ProductContent:OwnerTeamName` is optional; it defaults to the team name above |

**Do not** reuse or rename "Spaarke Restricted Content Owners". H13 and the repair path match that name in each customer's top unit.

## How

- **Script:** `scripts/rules/Deploy-RulesProductContentOwnerTeam.ps1`, with `-PlanOnly` (read and report), `-Apply` (write, owner go) and `-Verify` (exit code). Pester tests: `tests/scripts/Deploy-RulesProductContentOwnerTeam.Tests.ps1`.
- **Idempotent:** a re-run writes nothing.
- **Refuses (exit 2), writing nothing,** when any of these holds:
  - the team has a member;
  - a team of the name sits in a non-root unit;
  - there are two such teams;
  - the role holds any extra privilege;
  - the team holds another role;
  - a user, or a team other than this one, holds the root role or any business-unit copy of it.
- **Creator membership:** creating the team makes the caller a member. The script removes that membership immediately, as `Set-CustomerOwnerTeams.ps1` does.
- **Role assignment check (review K1, pass 2):** `-Verify`, and the read-back after `-Apply`, read `systemuserroles_association` and `teamroles_association` of the root role and of every business-unit copy (the roles whose `parentrootroleid` is the root role). They print the counts (`Assignments : ...`) and fail (exit 1; `-Apply` exits 2 and writes nothing) on any user holding the root role or a copy (`ROLE HELD BY USER`), or on any team other than this one holding one (`ROLE HELD BY OTHER TEAM`). The script never removes an assignment; an administrator does, after deciding why it was made.
- **Known limits (review K2, K3):**
  - If a run stops between creating the team and removing the creator's membership, the team keeps that member, every later run exits 2, and the BFF refuses. An administrator removes the member by hand, then re-runs `-Verify`.
  - **Interrupted after the role is created, before the injected-privilege strip.** The platform adds privileges nobody asked for (SDK reads, the SharePoint four) when the role is created and on every `AddPrivilegesRole`; the script takes them off in the same run. If the run stops in between, those privileges stay on the role. There is no exposure: the role goes onto the team last, so it is held by nobody. Every later run exits 2 (`PRIVILEGE OUTSIDE THE FILE`, nothing written) and `-Verify` exits 1 (that line, plus `ROLE NOT ASSIGNED`). The script never takes a privilege off a role that was already there. This state is pinned by a Pester test. Recovery:
    1. Run `-Verify`. Each `DRIFT : PRIVILEGE OUTSIDE THE FILE: ... holds <name> at <depth>` line names one privilege to remove.
    2. In the root business unit, open the "Product Content Owner" role (the root copy, not a child unit's) and set each listed privilege to None. Keep the two Read privileges of the config at Basic.
    3. Run `-Apply` (owner go). It adds a missing declared privilege, strips what the platform re-injects, and associates the role to the team.
    4. Run `-Verify`; require exit 0.
  - Do not set `ProductContent:OwnerTeamName` to another name unless the config file's `teamName` changes with it. The script provisions the file's name, so the BFF would look for a team the script never made.
- **Gate for the step:** run `-Verify` and require exit 0. The BFF identifies the team at import time and refuses on drift, so a failed Verify shows up as a refused import, not as wrong ownership.

## Rollback

The script has no delete mode, by design. Rolling the step back is a manual, owner-gated sequence, in this order:

1. **Take the role off the team.** Team "Spaarke Product Content Owners" > Manage Roles > untick "Product Content Owner" (or disassociate through `teamroles_association`). From here the BFF refuses every import (409 `rules.release.owner_unresolved`).
2. **Delete the root role** "Product Content Owner" (in the root business unit). Dataverse removes the copies it made in the child units with it.
3. **Delete the team.** Dataverse refuses this while the team owns any row, so do step 4 first if any exist.
4. **Rows already owned by the team (after imports).** Find them: `sprk_rulesets?$filter=_ownerid_value eq <teamid>` and `sprk_storedfiles?$filter=_ownerid_value eq <teamid>` (the release row and its bundle files). Reassign each before step 3 (Assign action: `POST sprk_rulesets(<id>)/Microsoft.Dynamics.CRM.Assign`, body `{ "Assignee": { "@odata.type": "Microsoft.Dynamics.CRM.systemuser", "systemuserid": "<id>" } }`, and the same on `sprk_storedfiles`). **To whom:** the administrator performing the rollback, a user in the root business unit, so the rows stay in the root and no customer unit receives product content. Never the root default team or the application user (the importer refuses both as owners). **If the releases are being withdrawn,** delete the rows instead (bundle files first, then the release row) once the owner agrees; reassigning is only for rows that stay. Record the row ids and the new owner in the project notes. A re-provisioned team does not take these rows back: a release row keeps its old owner (review K5).

After the rollback, `-Verify` exits 1 (`TEAM MISSING`, `ROLE MISSING`), which is the correct state for an environment that receives no rules releases.

## Suggested placement

Run it as an environment-level handler beside H7c (environment configuration, before any rules release import), not inside the per-customer-unit H10/H13 path. It depends only on the Dataverse environment existing and the `sprk_ruleset` and `sprk_storedfile` tables being deployed (their Read privileges must exist in metadata).

## Status

- **DEV (spaarkedev1):** the team and role exist and `-Verify` passes (exit 0, including the role assignment check: 0 users, this team the only holder of the root role and its 7 business-unit copies; read-only run 2026-12-10).
- **Other environments:** not started; provisioning-r1 owns the step.
