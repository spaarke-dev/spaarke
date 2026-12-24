# Task 010 notes: RecordFieldSets (FR-14)

- Files: `src/server/api/Sprk.Bff.Api/Services/Records/RecordFieldSets.cs` (static, no DI, no I/O), `tests/unit/domain/Records/RecordFieldSetsTests.cs` (56 tests, KEEP path, no mocks).
- DEV check (task 003, `dev-fieldset-columns.md`): every logical name, lookup target and IsSecured flag matches the POML background; no change.
- Resolver shape: `Resolve(recordType, label)` returns `RecordFieldResolution { Outcome = Editable | NotEditable | NotFound, Field, ReasonCode, EditableLabels }`. `NotEditable` carries `record.field_not_editable`. An unknown record type returns NotFound with empty labels; an empty label or an unknown word ("owner") returns NotFound with the record type's editable labels (so a caller can still name them).
- Number is in `Fields` (read-only, for the card) but not in `EditableLabels`. The seven not-editable assignee columns are in `NotEditableFields` only, so a card never lists them.
- Lookup search columns (from SpaarkeMaster primary names): `sprk_mattertypename`, `sprk_practiceareaname`, `sprk_name` (project type), `fullname` (contact).

## Deviations / judgment calls
- Extra synonym beyond the POML list: "matter number" / "project number" resolve to Number (not editable). Unambiguous; one line of justification per the test-scope criterion.
- Not-editable generic words ("attorney", "paralegal", "law firm", "outside counsel") sit on the "1" column of each pair so each word names one column; the answer is the same either way.
- Record type accepts `matter`/`project` and the table names `sprk_matter`/`sprk_project`.
- A label that is also its own synonym ("title") is indexed once; a word naming two different fields throws at first use (pinned by `No_word_names_two_fields...`).

## Seeding proof (acceptance criterion 6)
Temporarily set `Number` editable (`Editable: true`) in `RecordFieldSets.Number(...)`: the run failed (more than the 12 failures listed), including `Every_editable_field_is_writable_under_RecordTableRules` for `sprk_matternumber` and `sprk_projectnumber` (RecordTableRules autonumber / mapping-protected) and every "not editable" resolver case. Restored; 56/56 pass.

## BFF hygiene (root §10)
- Placement: static domain definition beside `RecordTableRules` in `Services/Records/` (spec "Placement & New Components"); no endpoint, DI registration, package or background work; no `*Module.cs` touched.
- Publish size, fresh `origin/master` worktree at `C:\tmp\pubsize\010\m` vs the same plus this file, Release, framework-dependent linux-x64, `Compress-Archive`, 185 files each: master 43,866,968 B (41.83 MB), with task 010 43,872,747 B (41.84 MB), delta +5,779 B. Worktree removed through `Remove-WorktreeSafe.ps1 -Force` (it held only my copied file); output dirs and zips deleted.
- CVE: `dotnet list package --vulnerable --include-transitive` on `Sprk.Bff.Api`: no vulnerable packages.
- Build: `dotnet build src/server/api/Sprk.Bff.Api/` 0 warnings, 0 errors. `dotnet format whitespace --verify-no-changes` clean on both files (the repo editorconfig wants CRLF; the formatter converted them).

## Quality gates (Step 9.5)
- code-review (run on both files, all steps): no Critical or Warning. Cohesive single-responsibility file (247 lines, 2 public entry points `Get`/`Resolve`). No AI smells (no interface, no try/catch, no null checks on non-nullable, comments state why). Suggestions only, K4: `Get` uses a linear `FirstOrDefault` over two sets (negligible).
- adr-check: ADR-010 (static, no interface/DI, no module edit) pass; ADR-002 (no plugin; RecordTableRules lists not copied, the test asks its own methods) pass; ADR-029 (+5.8 KB, no new package) pass; ADR-038 (KEEP path `tests/unit/domain/Records/`, no mocks) pass.
- No out-of-scope defects found.

rework: none task 010
