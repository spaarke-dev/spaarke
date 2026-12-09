Task 155, part 155b-1: the Office test host only. NO product change.

Read the "Setup and rules" section of C:\Users\RALPHS~1\AppData\Local\Temp\claude\209538ce9c5d7b60\7f04408f-387f-4eed-87c1-8a2e70d5a445\scratchpad\brief155-impl.md. All of it applies: worktree C:\wt155, no push, no stash, `git commit -F`, the test env, never the unfiltered BFF suite, and the files you must never edit.
HEAD is 6bd87990d0. The worktree is clean. Make one commit.

## Why
Part 155b-2 will make the Outlook email save read C app-only (`EmailDocumentFilingMirror.CurrentColumns`) and run `EmailDocumentFilingMirror.CreateFiling.PlanAsync` / `DecideAccessOnlyAsync` for every save that identifies a C. The shared Office test host can't answer either one today:
- the production `CoreAncestorResolver` opens a real `MetadataService`;
- the world returns null for a `sprk_communication` read (`tests/integration/contract/Api/Office/OfficeEndpointsContractTests.cs`, about :1439-1468, mock about :2391-2398).

Unless the host is fixed first, every existing email-save test would be refused once 155b-2 lands.

## Scope
In the shared Office host (`OfficeTestWebAppFactory` / `OfficeVersionSaveTestWebAppFactory` and the world they use), with NO change under `src/`:
1. Replace the column probe `CoreAncestorResolver` uses with an in-memory one. Copy `tests/.../OfficeTodoRegardingContractTests.cs` about :668-674, and check how 158's `EmailDocumentFilingCreatePathTests` builds `CoreAncestorResolver` without metadata.
2. Make the world answer an app-only read of `sprk_communication` with the columns in `EmailDocumentFilingMirror.CurrentColumns`.
   - The default is an unfiled email C with no association status, so today's tests see a C that isn't Resolved (owner decision D3 keeps their expected results).
   - Expose a way for a test to seed a C: filed to records, a status, a stored access value.
3. Answer the access walk's parent reads with Standard rows by default, and expose a way for a test to seed a parent's access value or a read fault.
4. Expose a hook for the caller-rights probe (`CallerRecordAccessProbe` / `GetCallerRightsForRecordsOrUnknownAsync`) per record, if there is none. Default: full rights, as today.
5. Make no change to any test's assertions. Every existing test keeps its expected results.

Keep the defaults such that the host behaves exactly as today for every existing test. The point is only to make the new reads answerable.

## Proof the host can now answer (one new test, NEW file)
Using the host's own DI container, resolve `EmailDocumentFilingMirror.CreateFiling` and run:
- `PlanAsync` on a probe .eml for the default C → the outcome is not a fault (`NotYetConfirmed`);
- `DecideAccessOnlyAsync` on a staged row (a pick matter + `sprk_relatedcommunication` = C) → `IsDecided == true`, Standard;
- with a seeded Resolved C filed to matter X → Filed, with X in the columns.

Name it e.g. `OfficeHostEmailFilingDecisionSmokeTests`. This test exists only to show that 155b-2 can rely on the host; justify that in one line in the report.

## Gates
- `dotnet build src/server/api/Sprk.Bff.Api/` and the test project: 0 errors.
- Run with the filter `FullyQualifiedName~Office`, then the `EmailDocumentFiling` filter:
  - Every test that passed at 6bd87990d0 still passes.
  - Run the Office filter BEFORE your change, to get the baseline numbers, and AFTER it, and report both.
  - List pre-existing failures with evidence.
- `dotnet test tests/Spaarke.ArchTests/`: all pass.
- `dotnet format` on the files you changed.

## Report
- Files changed (`git diff 6bd87990d0 HEAD --stat`).
- The commit SHA.
- The before and after numbers.
- The exact seeding API a test will use: method names and signatures for seeding C, a parent's access value or fault, and caller rights.
- Anything found wrong.
