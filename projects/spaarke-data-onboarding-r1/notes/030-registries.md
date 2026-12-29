# Task 030 notes: registries and table descriptors

Status 2026-12-25: code and tests done, nothing live. Seven descriptors (owner Q-O5: no `sprk_externalidentifier`).

## What a descriptor holds, and what it does not

Files: `src/server/services/Sprk.Onboarding.Job/Registry/`. A descriptor is one JSON file under `Descriptors/`, embedded in the job, in the reference packs' row shape. The set is read and checked when the job starts, before any stage (`JobRunner`): a set that does not fit gives exit 1 and one log line with the file and the reason.

| Fact | Where it is |
|---|---|
| Table, entity set, primary key, alternate key, columns, lookups, `hasSourceChoice`, `triggerPolicy` | The descriptor |
| Landing columns | `LandingColumns` (`Spaarke.Dataverse/Bulk`). The same on every table and set by the writer, so no descriptor lists them; one that does is refused. A mapping that targets `sprk_sourceid` is checked against `LandingColumns`, not the descriptor (032, 031) |
| Which invariants apply to a table | `RecordInvariants.Entries` (task 015). The seven descriptors name none. `invariants` in a descriptor is a demand: the job does not start when a named one is not registered for that table |
| The created date | Nowhere. No R1 table sets it, and a descriptor that names `overriddenCreatedOn` is refused as an unknown member. A table that needs it (D-ON-12) brings the property together with the agreement of the owners of `OverriddenCreatedOnWriteGuardTests` (ebilling-r1, uac-r2): that guard allows no mention of the column in `src/server` |
| Whether a column is field-secured | Not in the descriptor. No descriptor holds a secured column (below), so there is no fact to carry |

`columns` holds the columns that are not lookups; `parentLookups` holds the lookups. `Holds(column)` answers for both. A lookup to a table without a descriptor carries `"reference": true`: its rows come from the reference packs, and it is no step of the load order.

A descriptor file is named after its table. When a file cannot be read, the registry takes the table from the name and does not also report the files that point at it.

## The second pass

A lookup with `"deferred": true` is filled in a second pass, by an update after every table is loaded (FR-08). It is no edge of the load order. `ParentLookup.OrdersTheLoad` says which lookups are.

| Table | Deferred lookups | Why |
|---|---|---|
| `sprk_organization` | `sprk_primarycontact1`, `sprk_primarycontact2`, `sprk_billingcontact` | A cycle with the contact's organisation. The primary contact loads in the second pass |
| `sprk_event` | `sprk_regardingevent` | It points at its own table |
| `sprk_event` | `sprk_regardingcommunication` | A cycle with the communication's event |

At start the registry refuses a deferred lookup to a reference table, and a set whose other lookups form a cycle or point at their own table; it names the files, the lookups and the tables. So the load order is organisations, contacts, matters, projects, events, communications, documents, and 033 has no edge to choose.

## Fields added to the task file's list

- `reference` on a lookup: without it an unknown target cannot be told from a reference table, and the refusal at start needs that.
- `SourceAdapterRegistry`: 031 registers its adapters "in 030's registry"; the file list named none.
- `JobRunner.cs` builds the descriptor registry at start: the registry is lazy otherwise, and the refusal would come during a stage.

## What is left out, on purpose

| Left out | Why |
|---|---|
| Every field-secured column | The bulk path refuses each of them on these tables. A test fails if a descriptor names one |
| The document's lookups to a document and to a communication; its relationship type | The bulk path refuses them: such a document comes from an email or hangs under another document |
| The document's `sprk_contentnotmigrated` | The writer sets it on every document it creates (037). A test fails if a descriptor names it |
| Lookups to a user | The migration role has no AppendTo on `systemuser` until a descriptor needs it (task 035 adds both) |
| Lookups to an invoice, a work assignment, an account and other tables outside R1 | No descriptor, and no AppendTo in the migration role |
| Money columns | They need the currency lookup, which the migration role cannot bind |
| The regarding pair | A record type from a source file is never written (task 021) |
| `sprk_eventstatus` | Retired; `statuscode` is the status |
| `sprk_monitor` | A user's own subscription to a record, so an import does not fill it. The trigger policy's column is another one, `sprk_dontmonitor`, which the writer stamps (044) |
| `sprk_source` | Set by the writer |
| Columns written by AI, finance roll-ups, the search index or a job | Not customer data |

`sprk_event.sprk_remindat` is in the descriptor: no job acts on it. Its readers are `DataverseWebApiService` (into `EventEntity.RemindAt`, which nothing uses), the event side pane, the event type's field settings and a filter choice of the calendar. If a reminder job is ever built on it, it needs the migration guard first.

## Contact: columns the solution source cannot prove

The export of a platform table holds only the columns we added, so `firstname`, `lastname`, `jobtitle`, `emailaddress1`, `telephone1`, `mobilephone` and the address (`address1_line1`, `address1_line2`, `address1_city`, `address1_stateorprovince`, `address1_postalcode`, `address1_country`) are not in Contact's `Entity.xml`. A contact without a name cannot be used, and sources hold the address, so the descriptor holds them. The metadata test takes a missing column only when the export has no primary key column AND the name is on a closed list in the test (`PlatformColumns`). Any other missing column fails, on contact too. The contact has no status in its `triggerPolicy` block, because `statuscode` is not in the export.

## Trigger policy defaults

- Only matter, project, communication and event carry inactive codes. The preset turns those codes into a Don't Monitor stamp, and of the seven tables only these four get `sprk_dontmonitor` (012). On an organisation, a contact or a document the preset stamps nothing. The list stands in a test, because no code states it yet; 041's guard computes it.
- Active and inactive codes follow the state each status code has in the metadata; the test checks them.
- Three finished statuses have the Active state in Dataverse: matter Closed (659490005), event Completed (659490002) and Closed (659490003). They are in neither list: the "initial-import" preset baselines them and stamps nothing. In the active list, a finished record inside the cutoff would go live.
- Record dates: matter and project `sprk_openeddate`, event `sprk_duedate`, communication `sprk_sentat`, document `sprk_createddatetime`. The organisation and the contact have no date, so the preset makes none of their rows live.

## The plug-in seams

- **Arguments are checked when the definition loads.** `ITransformFunction.CheckArguments` gets each argument as a source column or a constant and returns the reasons, after the loader has checked the number. `IQualityRule.CheckArguments` also gets the table's descriptor, because only the rule knows which of its arguments are columns.
- **`TransformResult.RuleDetail`** is what the provenance names as the rule when the function's name does not say enough (055: `docket_crosswalk:{entry key hash}`). (Since task 034 slice 2: only when it depends on the row; the map stage stages it as `$rule.{column}`.)
- **`code_list` and `user_ref` read the batch's loaded definition**, prepared before the rows are mapped. `Apply` is synchronous and reads nothing.
- **Findings are handed over one by one.** A check calls `report` for each row it rejects or warns about and returns the section and whether it blocks. The section's counts are only known after the last row, so a stream returned with them would need a second pass; the call does it in one. A quality rule judges one row and returns its answer, so it has nothing to stream: the check that runs the rules hands the findings over.
- **A finding names the staged row** by part and 1-based row number (`StagedRowPosition`), the key `IStagingStore` keeps rows under (019 notes). The source id may be null.
- **A check writes no row of a loaded table.** It may write the batch's own record; 054 does.

## For later tasks

- **037, organisation**: the invariant registry has no entry for `sprk_organization` (Q-F5), so the bulk writer refuses that table in both passes. `ClosedToLoads` still holds the other six.
- **037, second pass**: read from the code, nothing run. The writer has no rule that refuses the five columns by name. What stands in the way:
  1. A second `WriteAsync` for the same batch and table numbers its chunks from `c000000` again, so it meets the first pass's ledger entries and the whole call is refused (`ledger-input-mismatch`). The ledger key needs a part for the pass.
  2. `sprk_sourceetag` is the hash of the columns that are sent. A pass that sends only the deferred columns overwrites the hash of the whole row, and a delta then sees every such row as changed. The pass sends the whole row again, or the writer keeps the etag.
  3. An event is judged again when the pass files it. The event or message must hold the same matter or project as the event itself, and the owner Spaarke answers for the new filing must be the stored one; otherwise the row is refused and goes to the re-file pass. An event filed under nothing but another event is created for its mapped creator, so it is often refused here.
  4. An event under an event of the same call is refused (`onboarding.parent_in_same_call`): one call for each level.
  5. An event with both lookups is refused (`invariant.I-1.ambiguous_source`), because no source row carries the regarding pair that would say which one counts. 034 can report it.
  6. The load states its own user (`LoadingIdentityId`), or every update is undecided.
- **037, inactive status codes**: `statecode` cannot be set at create, and it is not proven here that a create accepts an inactive `statuscode` alone.
- **032**: which arguments are source columns and which are constants is the definition's to say.
- **033, 035**: whether the list a rule names exists in the definition is the loader's check; `CheckArguments` does not get the definition.
- **034**: `IStagingStore` streams rows without their part and cannot list a table's parts. A check that needs the position reads part by part, so the map stage writes parts from 0 without a gap and a non-empty one each, or the store gets a way to list them.
- **031, 033, 034**: a contributor and a check get the batch id and take `IStagingStore` by constructor. A registry is built when a stage first asks for it, so a plug-in's dependencies are not built for `noop`.

## Seeding proof: no table name in the job's code

2026-12-25, `OnboardingJobNoTableNameLiteralGuardTests`:

1. `internal const string Table = "sprk_matter";` added as line 32 of `Stages/NoopStage.cs`. The guard failed with `src\server\services\Sprk.Onboarding.Job\Stages\NoopStage.cs:32: "sprk_matter"`.
2. Line removed: 15 of 15 pass.

The names it looks for are the tables of the solution, and each descriptor's table and entity set. It sees literals only. The batch's own table (`sprk_importbatch`) is a constant of `Spaarke.Dataverse`, which the job may use.
