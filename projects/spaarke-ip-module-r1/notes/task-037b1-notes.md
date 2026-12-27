# Task 037b slice b1: the wizard run row (`sprk_ipwizardrun`) — state (2026-12-11)

Rigor FULL. Branch `ip-r1/task-037` (worktree `C:\wt\ip037`). Slice b1 only (coordinator decision 1, 2026-12-11): the schema script as a DRY RUN, the table's registry entry, the access plumbing (uac-r2 reviews), the run-row writer. The DEV apply waits for the owner's go. Nothing deployed, no Dataverse writes (the dry run read DEV only).

## Component justification (CLAUDE.md §11)

1. **Existing**: nothing holds a wizard run's audit anchor. `sprk_importbatch` is onboarding's batch; the Decision Record (037a) is written only when the run is final, so it cannot anchor a run in progress.
2. **Extension**: a column on the family cannot hold several runs over time, and the generic create path refuses a writer-only table by design.
3. **Cost of doing nothing**: uac-r2's binding 037b condition 1 (audit anchor, re-derivation of the completion from the server's row, re-drive) and the rules engine's per-member linksPending cannot be met.

## What was built

- **`scripts/Set-IpWizardRunSchema.ps1`** (dry run by default; `-Apply`, `-Verify`; no probe): 17 columns, alternate key `sprk_ipwizardrun_runid` on `sprk_runid`, user-owned, audit on. Family lookup required + Restrict; basis right, requester and completer RemoveLink. No landing, owner, access or free-text column (`-Verify` fails on a free-text-named or an unlisted column, a hierarchy, a plugin step). Dry run against spaarkedev1: prerequisites found, 20 items would be created, nothing written.
- **`docs/data-model/sprk_ipwizardrun.md`**.
- **Registry** (`RecordTableRules.Ip.cs`): `sprk_ipwizardrun`, Child, `CreatedOnlyByItsWriter`, `MappingExclusion = IpWizardRunIsNotMapped` (generic create, update and delete refused; Repair excludes it through `RecordRepairPassJob.ExcludedTables`).
- **`IpWizardRunWriter`** (`Services/Ip`, scoped in `IpModule`), as the application (`IGenericEntityService`):
  - `StartAsync`: validates (non-empty run, family, requester; basis unset or non-empty; action in `IpWizardActionMap`; 1..200 members; inputs a JSON object up to 100 000 chars), computes the inputs hash itself (SHA-256, lower-case hex), reads the run id's row: none -> owner through the resolver (`RecordOwnershipContext.ForChild`: the family is the one parent) and create (status Started) -> **Created**; a row with the same family, basis, action and inputs hash -> **Existing** (any person: binding is (family, run id), uac-r2 run-binding); anything else -> **NotBindable** (no row, no reason, nothing written); refused owner -> **OwnerRefused**, nothing written. A duplicate-key race re-reads and binds exactly as a read.
  - `FindAsync(runId)`: reads as the application (callers check the caller first).
  - `UpdateProgressAsync`: conditional on the row version read (`DBConcurrencyException`, nothing written); Completed is final; the completer is set once (a second person throws; the same person is not rewritten); Completed stamps `sprk_completedon`; reason must be a code, members a JSON array, attempts never go down.
- **IP roles** (`Set-IpPartySchema.ps1`): new `$ServerWrittenTables = @('sprk_ipwizardrun')`, granted **Read (Deep) only**; the table is not a core table (no Create/Write/Append/AppendTo).

## Access and guard changes (for uac-r2)

| File | Change |
|---|---|
| `SecureChildLineage.cs` | `T("sprk_ipwizardrun", "sprk_ipwizardruns", ExternalMarker.Never, ("sprk_regardingipfamily", IpFamily))`: the family stamp is the one parent; basis right and users left out |
| `RecordFamilyEdges.cs` | `Secure("sprk_ipwizardrun", ("sprk_regardingipfamily", IpFamily))` -> `Filing | sprk_ipwizardrun.sprk_regardingipfamily -> sprk_ipfamily | Stamp | secure` |
| `RecordFamilyReader.cs` | name column `sprk_name` |
| `RecordOwnershipResolver.CitationLookups` | `("sprk_ipwizardrun", "sprk_basisrightid")` |
| `config/external-collaborator-role.json` | never entry |
| `config/secure-record-owner-role.json` | child entry `prvReadsprk_ipwizardrun`, evidence PENDING (table not in dev; refusal probe and role sync after the owner's apply, before 037b deploys) |
| `scripts/Set-FieldMappingRuleSyncMode.ps1` | `$FilingColumns['sprk_ipwizardrun'] = @('sprk_regardingipfamily')` |
| `scripts/Set-IpPartySchema.ps1` | `$ServerWrittenTables`, Read (Deep) only |
| Pinned lists | `ExternalCollaboratorRoleGuardTests`, `RecordFamilyEdgesGuardTests` (+1 row), `RecordOwnerAssignmentCensusTests` (ChildTables + Routed entry `IpWizardRunWriter.cs`), `RecordTableRulesRegistryGuardTests` (writer-only count 4 -> 5), `RecordTableRulesTests` (3 pins), `SecureChildLineageTests`, `ExternalVisibilityTests`, `RecordFamilyEdgesTests` (AwaitingSpaarkeMaster), `SecureChildOwnershipAiToolTests.WriterOnlyTableUpdate` |
| Creator person (task 146 c1-r1) | The starter is the standard `sprk_createdbyperson` column, not a run-specific requester column: `RecordCreatorPerson.StampedChildTables` + `scripts/Set-ChildRecordCreatorPersonSchema.ps1` `$Tables` and `$SolutionHomes` (SpaarkeMaster) + `CreatorPersonColumnSecuredGuardTests.SecuredOnlyByDeployScript` (no Entity.xml yet). The writer passes the starter as the owner context's `RequestedBy`; `RecordOwnerResolution.ApplyTo` stamps it. `Set-IpWizardRunSchema.ps1` creates the column with the table (unsecured, empty; the ebilling precedent); the child creator script secures, grants and verifies it. Deploy order: run-table `-Apply`, child creator `-Apply`, child creator `-Verify`, then a BFF that writes run rows |
| Other guard snapshots | `WriterOnlyTablesUpdateGuardTests` (flagged list + sprk_ipwizardrun); `ExternalDocumentNarrowingGuardTests` r4e listed member `IpWizardRunWriter::UpdateProgressAsync` (progress columns on its own writer-only table, row-version conditional, never a link, owner or Access Permission) and 191b snapshots (`RecordCreatorPerson::StampedChildTables`, `RecordFamilyReader::NameColumnsBeyondTheRegardingMap`, `RecordOwnershipResolver::CitationLookups`) |
| `FeatureRolePrivilegeGuardTests` | **guard change**: new ratchet `WriterOnlyTablesAwaitingSource` (`sprk_ipwizardrun` until task 067 syncs the source). The writer-only native-write check required every writer-only table to be an entity in the solution source; an awaiting entry must NOT be in the source (stale fails) and must be a writer-only table |

Not changed, deliberately: `CoreAncestorResolver` stamp maps and their TS mirror, `RecordContainerResolver`, `IpLanding.Tables` (the writer sets the stamp to the family it binds to, the run is never a regarding target, and it has no landing columns). Same deferral as task 060's D3.

## Decisions folded in from the coordinator (2026-12-11)

- Run binding (uac-r2 run-binding constraint in the 037 POML): the row binds to (family, run id), not the person; the writer compares family, basis, action and inputs, never the requester; `sprk_completedbyid` holds a completer, set once, separate from the requester (the 037a decider stays A).
- Only a server-known run id binds: that check is the commit's (b2), before the first write. The writer refuses only an empty id.
- `IEngineRunConfirmation.VerifyAsync(runId, familyId, intentId, ct)`: b2. Its home is `Services/Rules/Evaluation` once the master merge brings that folder to the work branch (it is not on this branch yet); b2 adds the interface there (or an IP-owned contract file, flagged), a fake that models "the run's Confirm-gated intent, still open", and the ArchTest pinning its callers to the commit and completion paths, called only after the caller's fresh Write-on-family check.

## Fail-before evidence

- Writer suite (29 tests) does not compile without the writer. Mutation (binding compares the requester instead of the family, and drops the inputs hash): 4 fail (another family, a changed member, the race with another family, another person finds the row).
- Pester suite (17) fails without the script. Mutation (status labels reordered, a `sprk_title` column added): 4 fail (closed set, label order, free-text detector, doc).
- The registry, lineage and visibility pins failed with the new table before their lists were updated (9 unit, 6 ArchTests); the creator-person census, the update-refusal list, the r4e app-only update check and the 191b snapshots then failed (4 ArchTests) until the creator column and the listings above.
- Creator stamp: removing `RequestedBy` from the owner context fails 3 writer tests. The child creator script Pester suite failed 9 with the run table in `$Tables` before its pins (homes list, SpaarkeMaster-only simulated set) were updated.

## Gotchas

- **Never name a variable `$p` (or anything Pester uses) in the same PowerShell session as `Invoke-Pester`.** Pester's `Invoke-InNewScriptScope` set `$p` to its own `Pester.ps1` path in the caller's scope, and a following `Copy-Item <backup> $p -Force` overwrote `Documents\PowerShell\Modules\Pester\5.7.1\Pester.ps1` with the schema script. Every Pester 5 run on the machine then failed. The file was rebuilt (a three-line wrapper: `param ($ScriptBlock)` then `. $ScriptBlock`); reinstalling Pester 5.7.1 or restoring the file from OneDrive history brings back the signed original.
- Pester 6.2.0 (auto-loaded) fails these suites with "Export-ModuleMember can only be called from inside a module"; run them with `Import-Module Pester -RequiredVersion 5.7.1`.
- In PowerShell, `R` is an alias of `Invoke-History`: don't name a helper function `R`.
