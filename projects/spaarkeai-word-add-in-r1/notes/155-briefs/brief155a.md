Task 155, part 155a: the create contract. This is the first of four sequential parts.

Read the full brief first: C:\Users\RALPHS~1\AppData\Local\Temp\claude\209538ce9c5d7b60\7f04408f-387f-4eed-87c1-8a2e70d5a445\scratchpad\brief155-impl.md
Its "Setup and rules", "Read first" and STOP conditions all apply. Do ONLY the scope below. Parts b, c and d come later in separate runs.

HEAD is 64c7b3cafd. The worktree is clean.

## Scope (155a only)
1. **`CreateDocumentRequest`** (`src/server/shared/Spaarke.Dataverse/Models.cs`): add a server-only member carrying the related filing lookups.
   - It is `[JsonIgnore]` and internal-set, like `Association`. Model it on how `Association` / `DocumentAssociationBind` carries a lookup.
   - It must carry several `sprk_related{type}` binds, using the same column names and target sets that `EmailDocumentFilingMirror` / `CreateFiling` already use. Reuse their column map; do not write a second one.
   - `DataverseServiceClientImpl.CreateDocumentAsync` stages them in the ONE create, exactly as it stages `Association`. No upsert, and the id stays server-minted.
   - Give the documents' Access Permission + inheritance record a way through the same create, if `CreateDocumentRequest` lacks one. It has `AccessPermission` and `AccessInheritanceRecord` today; verify they are staged, and add nothing new if they are.
2. **`SaveResponse`**: add the additive member `EmailFiledTo { EntityType, Id, Name }`, serialised camelCase.
   - It is omitted when null; check how the other optional members are omitted and do the same.
   - Nothing sets it yet; that is part b.
3. **`EmailDocumentFilingMirror.CreateFiling`**: make these callable from the Office save and the linkers (internal), without changing the behaviour of any existing caller:
   - a. the post-create steps `CreateAsync` runs after the create (re-filed-meanwhile mark / retry entry; secure sharee mirror), as ONE internal method taking the created document id + the plan;
   - b. `AddCreateEntryAsync` (the "unfiled at create" entry);
   - c. a new internal access-only decision. It runs the existing `_decideAccess` (`CoreAncestorResolver.DecideNewDocumentAccessPermissionAsync`) on a staged row and returns the Access Permission + inheritance record. Use it for a C that is not Resolved, where `PlanAsync` gives `NotYetConfirmed` with no columns.
   - `CreateAsync` must call the refactored post-create method, so its behaviour is identical. The 158 tests prove it: run `EmailDocumentFilingCreatePathTests` and every `EmailDocumentFiling*` test class, before and after.

## Tests for 155a
- Brief test 11 (G4): the new `CreateDocumentRequest` member is not bound from the wire.
  - If a contract test already pins `[JsonIgnore]` on the request's server-only members (e.g. `DocumentCreateOwnershipContractTests`), extend it.
  - Otherwise write one new test that posts JSON naming the member and asserts it is ignored.
- One test: the staged create carries the related binds AND the direct `Association` in a single create call.
  - Copy how the existing `DataverseServiceClientImpl` / G2 tests observe the staged entity.
  - Fail-before: it fails before your change.
- One test: `SaveResponse` serialises `emailFiledTo` when it is set, and omits it when it is null.
- The access-only decision: one test giving a staged row whose parent is a hand-Restricted C, expecting Restricted.
  - Copy 158's way of building the world.
  - This needs no Office wiring.
- Write the tests first and confirm each fails for the right reason (a compile failure counts for the new members). Then implement.

## Gates
- `dotnet build src/server/api/Sprk.Bff.Api/`: 0 errors.
- Your tests, every `EmailDocumentFiling*` class, `OfficeDocumentSaveGuardTests`, and every class whose name contains `CreateDocument` or `DocumentCreate`: all pass.
- `dotnet test tests/Spaarke.ArchTests/`: all pass.
- `dotnet format` on the files you changed.

## Report
- Files changed (`git diff 64c7b3cafd HEAD --stat`).
- The commit SHAs.
- The test names and the fail-before evidence.
- The gate numbers.
- The exact signatures of the new internal members, because parts b–d will call them.
- The §11 lines (existing / extension / cost of doing nothing) for: the new request member, `EmailFiledTo`, and each newly exposed helper.
