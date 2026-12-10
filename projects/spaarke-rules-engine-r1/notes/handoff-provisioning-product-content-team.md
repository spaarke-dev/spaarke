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
  - the team holds another role.
- **Creator membership:** creating the team makes the caller a member. The script removes that membership immediately, as `Set-CustomerOwnerTeams.ps1` does.
- **Known limits (review K2, K3):**
  - If a run stops between creating the team and removing the creator's membership, the team keeps that member, every later run exits 2, and the BFF refuses. An administrator removes the member by hand, then re-runs `-Verify`.
  - Do not set `ProductContent:OwnerTeamName` to another name unless the config file's `teamName` changes with it. The script provisions the file's name, so the BFF would look for a team the script never made.
- **Gate for the step:** run `-Verify` and require exit 0. The BFF identifies the team at import time and refuses on drift, so a failed Verify shows up as a refused import, not as wrong ownership.

## Suggested placement

Run it as an environment-level handler beside H7c (environment configuration, before any rules release import), not inside the per-customer-unit H10/H13 path. It depends only on the Dataverse environment existing and the `sprk_ruleset` and `sprk_storedfile` tables being deployed (their Read privileges must exist in metadata).

## Status

- **DEV (spaarkedev1):** the team is missing (read-only check 2026-12-09). The root copy of the role does not exist yet either. Creating them is a live step that needs the owner's go: `-PlanOnly`, then `-Apply`, then `-Verify`.
- **Other environments:** not started; provisioning-r1 owns the step.
