# Import batch delete behaviour on the IP tables

## Rule

An import batch (`sprk_importbatch`) that has IP rows must not be deletable. Every IP table's `sprk_importbatchid` relationship is `Delete = Restrict`. The other cascade values do not change (`Archive` stays `RemoveLink`, as on the IP tables' other `Restrict` lookups).

## Tables

| Table | Relationship | Script |
|---|---|---|
| `sprk_ipfamily` | `sprk_importbatch_sprk_ipfamily_importbatchid` | `scripts/Set-IpRecordSchema.ps1` |
| `sprk_ipright` | `sprk_importbatch_sprk_ipright_importbatchid` | `scripts/Set-IpRecordSchema.ps1` |
| `sprk_iptrademarkclass` | `sprk_importbatch_sprk_iptrademarkclass_importbatchid` | `scripts/Set-IpClassDesignSchema.ps1` |
| `sprk_ipdesignitem` | `sprk_importbatch_sprk_ipdesignitem_importbatchid` | `scripts/Set-IpClassDesignSchema.ps1` |
| `sprk_iprightlink` | `sprk_importbatch_sprk_iprightlink_importbatchid` | `scripts/Set-IpLinkSchema.ps1` |
| `sprk_ipinventor` | `sprk_importbatch_sprk_ipinventor_importbatchid` | `scripts/Set-IpPartySchema.ps1` |
| `sprk_ipinventorlink` | `sprk_importbatch_sprk_ipinventorlink_importbatchid` | `scripts/Set-IpPartySchema.ps1` |
| `sprk_ipownership` | `sprk_importbatch_sprk_ipownership_importbatchid` | `scripts/Set-IpPartySchema.ps1` |
| `sprk_iprenewal` | `sprk_importbatch_sprk_iprenewal_importbatchid` | `scripts/Set-IpRenewalSchema.ps1` |

Lookups to `sprk_importbatch` from tables that are not IP tables belong to `spaarke-data-onboarding-r1` and are not part of this change.

## Where the rule is held

- Solution source: `src/dataverse/solutions/SpaarkeMaster/Other/Relationships/sprk_importbatch.xml`.
- Scripts: the lookup is created with `Restrict`. `-Apply` also corrects an existing relationship, once, and publishes both tables (`Add-Lookup -EnforceDelete` in `scripts/ebilling/EbillingSchema.psm1`). A re-run publishes even when the value is already right, so a run that stopped before its publish is completed by running it again. A dry run, still the default, lists the change. `-Verify` fails on any other value, or when the relationship cannot be read.
- Enforced by: `tests/scripts/Set-IpImportBatchDelete.Tests.ps1`.

## What an administrator sees

Dataverse refuses to delete a batch while any of the nine tables has a row that points to it. Microsoft documents `Restrict` as preventing the delete of the primary row while related rows exist ([table relationship behavior](https://learn.microsoft.com/power-apps/maker/data-platform/create-edit-entity-relationships#table-relationship-behavior)). To delete the batch, first delete its rows (children before parents) or clear their Import Batch value. The lookups are hidden from the batch's Related menu, so find the rows by filtering each table on Import Batch (for example with Advanced Find).

Not verified: the wording of the refusal in the app or the Web API, and how bulk delete jobs report it.

## Live step (needs the owner's go; not run)

For each of the five scripts, against the target environment:

1. `pwsh scripts/<script>.ps1 -EnvironmentUrl <url>` (dry run). It should list `WOULD SET sprk_importbatchid delete behaviour RemoveLink -> Restrict` for each of its tables. `-Apply` runs the whole script, so read every other `WOULD` line before going on.
2. `pwsh scripts/<script>.ps1 -EnvironmentUrl <url> -Apply`.
3. `pwsh scripts/<script>.ps1 -EnvironmentUrl <url> -Verify`. Each table reports `OK <table>.sprk_importbatchid (delete Restrict)`.

## Managed environments

An environment that has SpaarkeMaster installed as managed gets the change through a solution upgrade or update, not through these scripts. That import needs a solution version higher than the installed one; the version is bumped at release time (`docs/procedures/SPAARKE-SOLUTION-RELEASE-PROCESS.md`), not by this change.

Not verified against Microsoft documentation: that an upgrade or update carries a changed cascade value onto a relationship that is already installed. After the import, check one relationship (or run `-Verify` for each script). Microsoft documents that an unmanaged layer on a component can keep an imported change from taking effect ([changes aren't effective after solution import](https://learn.microsoft.com/troubleshoot/power-platform/dataverse/working-with-solutions/changes-not-effective-solution-import)).
