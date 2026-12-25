# Task 030 notes: registries and table descriptors

Status 2026-12-25: code and tests done, nothing live. Seven descriptors (owner Q-O5: no `sprk_externalidentifier`).

## What a descriptor holds, and what it does not

Files: `src/server/services/Sprk.Onboarding.Job/Registry/`. A descriptor is one JSON file under `Descriptors/`, embedded in the job, in the reference packs' row shape. The set is read and checked when the job starts, before any stage (`JobRunner`): a set that does not fit gives exit 1 and one log line with the file and the reason.

| Fact | Where it is |
|---|---|
| Table, entity set, primary key, alternate key, columns, lookups, `overriddenCreatedOn`, `hasSourceChoice`, `triggerPolicy` | The descriptor |
| Landing columns | `LandingColumns` (`Spaarke.Dataverse/Bulk`). The same on every table and set by the writer, so no descriptor lists them; one that does is refused. A mapping that targets `sprk_sourceid` is checked against `LandingColumns`, not the descriptor (032, 031) |
| Which invariants apply to a table | `RecordInvariants.Entries` (task 015). The seven descriptors name none. `invariants` in a descriptor is a demand: the job does not start when a named one is not registered for that table |
| Whether a column is field-secured | Not in the descriptor. No descriptor holds a secured column (below), so there is no fact to carry |

`columns` holds the columns that are not lookups; `parentLookups` holds the lookups. `Holds(column)` answers for both. A lookup to a table without a descriptor carries `"reference": true`: its rows come from the reference packs, and it is no step of the load order.

## Fields added to the task file's list

- `reference` on a lookup: without it an unknown target cannot be told from a reference table, and the refusal at start needs that.
- `SourceAdapterRegistry`: 031 registers its adapters "in 030's registry"; the file list named none.
- `JobRunner.cs` builds the descriptor registry at start: the registry is lazy otherwise, and the refusal would come during a stage.

## What is left out, on purpose

| Left out | Why |
|---|---|
| Every field-secured column | The bulk path refuses each of them on these tables. A test fails if a descriptor names one |
| `sprk_primarycontact1`, `sprk_primarycontact2`, `sprk_billingcontact` on the organisation | They make a cycle with the contact's organisation. 033 defers the fewest edges, which would be the contact's one lookup, and the order organisations, contacts (FR-08) would be lost. **R1 cannot load a primary contact until this is decided** |
| The event's lookups to an event and to a communication; the document's lookups to a document and to a communication | A cycle or a self-reference; the document's are also refused by the bulk path |
| Lookups to a user | The migration role has no AppendTo on `systemuser` until a descriptor needs it (task 035 adds both) |
| Lookups to an invoice, a work assignment, an account and other tables outside R1 | No descriptor, and no AppendTo in the migration role |
| Money columns | They need the currency lookup, which the migration role cannot bind |
| The regarding pair | A record type from a source file is never written (task 021) |
| `sprk_eventstatus` | Retired; `statuscode` is the status |
| `sprk_monitor` and `sprk_source` | Set by the trigger policy and by the writer |
| Columns written by AI, finance roll-ups, the search index or a job | Not customer data |

With these, the parent graph has no cycle: organisations, contacts, matters, projects, events, communications, documents.

## Contact: columns the solution source cannot prove

The export of a platform table holds only the columns we added, so `firstname`, `lastname`, `jobtitle`, `emailaddress1`, `telephone1` and `mobilephone` are not in Contact's `Entity.xml`. A contact without a name cannot be used, so the descriptor holds them. The metadata test takes a missing column only when the export has no primary key column AND the name is on a closed list in the test (`PlatformColumns`). Any other missing column fails, on contact too. The contact has no status in its `triggerPolicy` block, because `statuscode` is not in the export.

## Trigger policy defaults

- Active and inactive codes follow the state each status code has in the metadata; the test checks them.
- Three finished statuses have the Active state in Dataverse: matter Closed (659490005), event Completed (659490002) and Closed (659490003). They are in neither list: the "initial-import" preset baselines them and stamps nothing. In the active list, a finished record inside the cutoff would go live.
- Record dates: matter and project `sprk_openeddate`, event `sprk_duedate`, communication `sprk_sentat`, document `sprk_createddatetime`. The organisation and the contact have no date, so the preset makes none of their rows live.

## For later tasks

- **037**: the invariant registry has no entry for `sprk_organization` (Q-F5), so the bulk writer refuses that table. `ClosedToLoads` still holds the other six.
- **037**: a row with an inactive status code. `statecode` cannot be set at create, and it is not proven here that a create accepts an inactive `statuscode` alone.
- **032**: a transform gets argument values; which arguments name source columns is the definition's to say. `MinArguments` and `MaxArguments` are checked when the definition loads.
- **031, 033, 034**: a contributor and a check get the batch id and take `IStagingStore` by constructor. A registry is built when a stage first asks for it, so a plug-in's dependencies are not built for `noop`.

## Seeding proof: no table name in the job's code

2026-12-25, `OnboardingJobNoTableNameLiteralGuardTests`:

1. `internal const string Table = "sprk_matter";` added as line 32 of `Stages/NoopStage.cs`. The guard failed with `src\server\services\Sprk.Onboarding.Job\Stages\NoopStage.cs:32: "sprk_matter"`.
2. Line removed: 15 of 15 pass.

The guard sees literals only. The batch's own table (`sprk_importbatch`) is a constant of `Spaarke.Dataverse`, which the job may use.
