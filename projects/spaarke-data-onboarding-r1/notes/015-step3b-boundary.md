# Task 015 step 3b: what moves to `Spaarke.Dataverse` (proposal, 2026-12-11)

> **Status:** PROPOSED. It needs the file owners' agreement before code moves: field-mapping-r1 (`RecordTableRules`, `CreateTimeFieldMapping`, mapping protections) and uac-r2 (`ParentLineage.cs` access sets, secure predicate). Q-F6 (field-mapping-r1, 2026-12-07) is "OK in principle … move only a part shown to have no I/O".

## Why not move `RecordTableRules.cs` whole

The file is 1,397 lines; 19 BFF files and 59 test files use it. Its code (comments excluded) uses ten BFF types that other projects own:
- `InvoiceFamilyCoreRecordGuard` / `InvoiceFamilyCoreRecord` (ebilling-r1);
- `AssignedToDefaults`;
- `SearchIndexNameResolver`;
- `PreWriteRules` / `PreWriteRule`;
- `OwnedChildWrite`;
- `InheritedAccessPermission` (uac-r2);
- `DataverseUserResponse` / `IDataverseUserClient`;
- `RecordCreatorPerson`;
- `DirectMessageOwnerStep`.

Moving it would drag those along, or split them across layers. The rules objects (`ForPersonLookup`, `ServerDefault`, `PreWriteRules`, owner exceptions) serve the single path only.

## Proposal: move the data the bulk checks read, and make the BFF read it from there

One new static data surface in `src/server/shared/Spaarke.Dataverse/Invariants/RecordColumnSets.cs`: pure, constants and set lookups only, no I/O. The BFF's `RecordTableRules`, `InheritedAccessPermission` and `CreateTimeFieldMapping` replace their literals with references to it, so there is ONE source and no copy:

| Set | Today | Bulk check |
|---|---|---|
| `CommonServerOwnedColumns`, `RootServerOwnedColumns`, per-table owned sets (matter, project, document access record) | `RecordTableRules.cs:57`, `:82`, `:215`, `:244`, `:363` | row 1, U4 |
| Autonumber column per table | `RecordTableRules.cs:201`, `:234`, `:304` | rows 1 and 10 |
| Search-index columns per table | `SearchIndexNameResolver` + `OwnsSearchIndex` `:745` | row 9, U5 |
| Access, owner and creator column sets | `ParentLineage.cs:1287`, `:840`, `:859` (uac-r2) | row 2, U10 |
| BFF-owned communication columns | `ParentLineage.cs:749`, `:799` | NEW-3, U2 |
| Fixed-after-create columns | `RecordTableRules` `FixedAfterCreateColumns` | U2 |
| Mapping-protected and copy-invariant columns | `RecordCreationService.Mapping.cs:554` + `MappingProtectedColumns` | row 3 |

The pure cores move whole, because they are already pure:
- `CreateTimeFieldMapping.ApplyFillOnly` / `ApplyCopyOverwrite` (`CreateTimeFieldMapping.cs:126`, `:161`; `internal static`): row 3.
- The stamp core of `CoreAncestorResolver.ApplyStamps` (`:889`/`:930`), the part with no I/O: row 4. Its I/O variants stay in the BFF.

**Stays in the BFF:** the `RecordTableRule` objects and every `Table = "…"` entry. So `noClientRegistryCreate.test.ts`'s `REGISTRY_SOURCE` and the ArchTest client-list and census file pins do not move. The gate's caller-probe half also stays (Q-F6).

**Checks:** each bulk check in `Spaarke.Dataverse/Invariants/` reads `RecordColumnSets`. The BFF single path reads the same sets through its existing methods, and the parity tests (step 5) prove both give the same outcome and code.

## Order of small changes (each builds and tests on its own)

1. `RecordColumnSets` holds the sets; `RecordTableRules` and `ParentLineage` reference them (no behaviour change; the existing tests pass unchanged).
2. Move the `CreateTimeFieldMapping` pure core (field-mapping review).
3. Move the `ApplyStamps` pure core.
4. Add `RecordInvariantRegistry` and the E checks and derivations, plus the uac-r2 producer ArchTest and the IP wiring in the same diff (uac-r2 review).
