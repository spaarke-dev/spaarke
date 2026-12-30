# Task 157 — ADR-024 pair planner rule 5 (cross-type Change)

Owner 2026-12-15: "Server fills the type". Agreed by uac-r2 (access gate, two review passes) and field-mapping-r1 (planner owner; reviews the diff before merge). Build on branch `task/wai-157-outlook-refile-dialog` in `C:\wt157` AFTER fix round 1 is committed.

## The rule

In `src/server/api/Sprk.Bff.Api/Services/Dataverse/OwnedChildWrite.cs` `PlanRegardingPairAsync`: an update that sets a new pair id (`sprk_regardingrecordid` = X, non-blank, X ≠ the row's current id), sends NO pair type, and leaves exactly one typed regarding lookup bound to X → the planner fills the pair type from the catalog row of that lookup's table. Rule 3 then re-derives the display columns from the NEW type.

## Binding conditions

uac-r2:
- (a) The type comes only from the catalog row for the bound lookup's table, never from the body.
- (b) If the body also sends a pair type, rule 5 does not apply (today's rules decide, including the mismatch refusal).
- (c) Two lookups binding X, none binding X, or a catalog 403/404 → no fill, write as sent. Must-not-fire test for each.
- (d) Must-fire test per pair family touched: at least communication matter→project, and one document or event path.
- (e) A cross-type communication re-file runs the inherited Access Permission refresh. Full form (hand-set narrowing kept, inherited part dropped, Restricted matter → Standard project) depends on #4311 (uac-r2, not merged): write the test that runs today (the refresh runs on a cross-type move) and leave a note that the narrowing assertion lands with #4311.

field-mapping-r1:
- **Placement**: inside `if (change.WritesPair)`, after rule 2 and before rule 3. Fires only when `change.SetsId` with non-blank X, `!change.SetsType`, X ≠ `row.IdText`. Set `columns[PairTypeColumn]` and make rule 3 use the FILLED type (`typeAfter != row.TypeId`, `movedRead`) — compute typeAfter after rule 5. Today rule 3 reads the old table for X, gets 404, and clears the display: that is the must-fire baseline.
- **Catalog read is new** (table → catalog row id, on `sprk_recordlogicalname`): a new reader on `RegardingPairReaders`, run AS THE CALLER on caller paths like `Type` (model: `CallerWriteAuthorization.cs` ~306). Exactly one row → fill; zero, several, 403, 404 → no fill, write as sent; any other failure → the read's own failure, nothing written (as rules 2 and 3).
- **Candidates**: same filter as rule 2's `FillRecords` — only agreement columns (`PairAgreementColumns(table)`); never an I-1 stamp column while an intermediate source is bound, judged on the row as it will be (`after`). Reuse `FillRecords` with the lookup's table. "Exactly one lookup binding X" is judged over `after` (update's lookups + row's kept ones). State in the summary what (c) counts.
- **Push** (`lookupsAreMapped: true`): rule 5 never fires from the update's own lookups (owner ruling Q2, 045a step 4½). Must-not-fire test with `lookupsAreMapped: true`.
- **Early return** stays: BFF-managed pair tables and non-pair tables get `Nothing`. Don't move it.
- **Checks see the filled type**: confirm (and test on the communication PATCH filing path) that the plan's columns are merged before the path's own pair checks (AppendTo on the catalog row, pair agreement), exactly as if the caller had sent the type. If the type column becomes an `@odata.bind` anywhere on the path, use `OwnedChildWrite.RegardingRecordTypeNavigationPropertyOf(table)` (`PairTypeBindSpellingGuardTests`).
- **Contract doc**: add rule 5 to the planner summary's numbered list; keep "columns the update itself sends are never overwritten".

## Client widening (same round)

- The dialog offers both Matter and Project (the one-line `refileTargetTypesFor` change).
- Cross-type Change body: new typed bind, the old typed lookup nulled, `sprk_regardingrecordid` = the new id (no type), then the status-only confirm as today. Same-type body unchanged.
- Tests for both bodies; the dialog test that expected no Project radio is updated deliberately.

## Gates

As in `157-brief.md` (BFF Release 0/0, ArchTests incl. `PairTypeBindSpellingGuardTests`, filtered BFF tests incl. `FullyQualifiedName~OwnedChildWrite|FullyQualifiedName~RegardingPair|FullyQualifiedName~ChildRecord` single process without --no-build, format; full office-addins jest, typecheck, production build). Show every must-fire test red before the rule. Append a "Rule 5" section to `157-notes.md`.
