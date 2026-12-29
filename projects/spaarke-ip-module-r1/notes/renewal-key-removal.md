# Removal of the renewal period key (2026-12-22)

Ruling: end of `defer-issues.md`, "Renewal period key, 2026-12-22" (uac-r2 AGREE). Repo change only; nothing was run against an environment.

## What changed

- The alternate key `sprk_iprenewal_rightperiod` (`sprk_rightid` + `sprk_designitemid` + `sprk_periodnumber`) on `sprk_iprenewal` is removed from the schema. `sprk_iprenewal_source` stays.
- Reason: those three columns are to be field-secured, and Dataverse does not allow column security on an alternate key column.
- One row per period comes from the computed row id (`IpRenewalPeriodRules.RowIdOf`), written with Create.
- `scripts/Set-IpRenewalSchema.ps1`: no longer creates the key; `-RemovePeriodKey` (dry run) and `-RemovePeriodKey -Apply` delete it and nothing else; `-Verify` fails while it exists and reports, as information, whether the three columns are field-secured; `-Probe` no longer relies on the key.
- Solution source: the `EntityKey` element is removed from `Entities/sprk_iprenewal/Entity.xml`. The solution version is not bumped here; the release sets it.

## DEV order (needs the owner's go)

Before it: data-onboarding-r1 confirms that rows are found by the landing key or the computed id, and that imported rows are created with the computed id (ruling point 6).

Order (uac-r2, 2026-12-22): PeriodStanding is merged with the three columns on its secured list, and a field-security script that carries them exists. Then uac-r2 runs both dry runs and asks the owner once for both steps.

First, read-only: `-CheckRowIds` counts the rows whose id is not the computed one for their right, design item and period. It must be 0.

Both steps in one session:

1. Remove the key: `pwsh scripts/Set-IpRenewalSchema.ps1 -RemovePeriodKey` (dry run), then `-RemovePeriodKey -Apply`, then `-Verify` (the key reads as absent). If the delete takes longer than 360 s the script stops before the publish: run `-RemovePeriodKey -Apply` again, which publishes.
2. Secure `sprk_rightid`, `sprk_designitemid` and `sprk_periodnumber` with the field-security script that carries them (not this one). Read stays for everyone who can read the row; only the BFF writer profile may create or update them. Then `-Verify` here reports all three as field-secured, and a person's read of the grid and the form is tested.

The renewal switch stays off until all three are secured.

## Customer environments

- **A solution UPGRADE is required, not an update:** only an upgrade removes a component. The release that carries this change needs a higher `SpaarkeMaster` version than the installed one.
- **Release notes:** list the removed component: alternate key `sprk_iprenewal_rightperiod` on `sprk_iprenewal`.
- **Switch-on check:** both facts, in each environment: the key is absent, and the three columns are field-secured.
- An environment that holds the package unmanaged does not lose components by importing it: there the key is removed with `-RemovePeriodKey -Apply`, on the owner's go.
