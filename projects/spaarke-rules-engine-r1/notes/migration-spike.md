# Migration spike: steps 0 to 3 (task 003)

> **Draft - not counsel-verified.** Everything the tool writes from the legacy database is `assurance: "migrated-draft"` until a lawyer verifies it. Nothing is labelled verified in R1.
> Written 2026-12-08 by task 003. Later tasks (004, 005, 006) append their own sections below. Sections for steps 4 to 6 do not exist yet.

## 1. What exists now

| Item | Where |
|---|---|
| Tool (console, net10.0, no packages) | `src/server/tools/Spaarke.Rules.Migration/` |
| Tests (xUnit, FluentAssertions) | `tests/unit/Spaarke.Rules.Migration.Tests/` |
| Reports | `content/docketing/migration/reports/`: `freeze-manifest.json`, `classification.json`, `vocabulary.json`, `counts.md` |
| Solution | Neither project is in `Spaarke.sln`; task 203 adds them (task 100 edits the solution file first). |

Run it from the worktree root:

```
dotnet run --project src/server/tools/Spaarke.Rules.Migration -- freeze classify vocabulary
```

| Argument | Meaning |
|---|---|
| `freeze`, `classify`, `vocabulary`, `all` | Which reports to write. `counts.md` is always written, because the self-check needs every step. |
| `--legacy <folder>` | The legacy JSON folder. Default `C:\code_files\spaarke-rules-legacy-data\legacy-json\`. Read in place; nothing is copied. |
| `--out <folder>` | Report folder. Default `content/docketing/migration/reports` under the folder that holds `Spaarke.sln`. |
| `--expect-rules <n>` | The rule count the self-check demands. Default 3,415 (the frozen database). Tests use it with small fixtures. |

Exit codes: 0 ok; 1 usage; 2 legacy folder or an allow-listed table missing or unreadable; 3 a forbidden file name was named (nothing opened); 4 a hard self-check failed (only `counts.md` is written, so the failure is explained and no draft report is produced from bad data); 5 a table not on the allow-list was requested.

## 2. Input and the guard (step 0)

- The folder holds 68 files. The tool reads 38 by exact name from an explicit allow-list (`Input/AllowedTables.cs`): the four rule tables, 19 lookup tables, 10 snapshots and the 5 abandoned `rule_*` prototype tables. It never lists or globs the folder (a source-scan test keeps it that way).
- Not read: 3 files whose names start `tblAppToken`, `tblUserInfo` or `Sessions` (credentials and personal data), and 27 DataSync bookkeeping files (`*_dss*`). The first group is refused by `Input/ForbiddenTables.cs` before any file-system call, on the final path segment, case-insensitively. The tool exits 3 for any argument that names one, whether it is a bare name or a path. The manifest lists the prefixes as excluded and never names, hashes or counts such a file.
- `freeze-manifest.json` records, per file: table, role, SHA-256, bytes, rows, column names. It records the folder by label (`legacy-json`), not by path, so the report does not change from machine to machine.
- Reports are deterministic: LF line endings, UTF-8 without a byte-order mark, ordinal sort order, no timestamps and no machine paths. Two runs gave byte-identical files (SHA-256 compared).

## 3. Results against the review (steps 1 to 3)

The self-check sets 149 numbers from the review beside what the tool measured. After the corrections in section 4, **all 149 match**; 9 hard checks pass (rule count, 6 manifest-against-typed-model row counts, normalised record count, privacy).

| Step | Measured | Review |
|---|---|---|
| Freeze | 38 files, 54,418 rows; 3,415 rules, 5,699 conditions, 9,485 outcomes, 346 field mappings, 328 countries, 733 treaty links | same |
| Normalise | 2,200 task rules with a due offset: 1,820 months, 323 days, 34 zero, 23 before the base; due = final due in 1,444; final after due in 656; final before due in 3 (data errors); 3 `ConditionFormat` count mismatches; 0 nested or unparsable | same |
| Classify | Every one of the 19 rule kinds equals review Q1.1 (for example ACT-TASK 857, IP-TASK 621, DOC-ACTION 602); verdicts A 1,807, B 1,414, C 194; gaps G0 to G9 (1, 24, 33, 8, 4, 5, 7, 8, 20, 94); 12 transforms; IP types, stages, rule types, triggers, 267 shared-jurisdiction rules, 327 distinct jurisdictions, rules per office | same |
| CalcCode cross-check | 1,058 empty, 1,257 caret, 1,055 slash, 45 unparsed; 2,014 compared; 40 number conflicts, 9 unit conflicts. Rule ids are in `classification.json`. Offsets come from `tblOutcomes`; `CalcCode` is never trusted. | same |
| Vocabulary | 769 Action names, 932 task labels, 792 document values (US 436, EP 208, WO 110, EM 35, plus one each AU, CN, UP), 50 description phrases, 5 status values; subject references 297 (288 resolved, 111 of them ambiguous, 6 dangling, 3 in another jurisdiction); Action type references 971 (917, 245, 34, 20); 4 master document codes never tested | same |

## 4. Findings and deviations

1. **The review's "52 labels differ only by whitespace or case" counts the labels of every outcome type**, not task labels (1,763 raw distinct against 1,711 normalised, over all 9,485 outcome rows). For the 932 task labels alone the figure is 10; for the 769 Action names it is 7. `counts.md` reports both. Read R13 and the Q3 table in the review as "52 across all outcome labels".
2. **"16 + 15 picklist labels" are distinct (operator, value) pairs**, not labels. As labels there are 12 for `Relationship to Parent` and 12 for `Procedure` (the review's own Q6.2 table lists 12 for Procedure). The pairs match 16 and 15 as stored; after trimming whitespace the Procedure pairs are 14. Both counts are in `vocabulary.json` (`testPairsAsStored`, `testPairsCleaned`).
3. **"24 names tested but created by no rule"** is the number of distinct cleaned values (case kept) among the 34 dangling Action-type references. A first reading (distinct lower-cased keys with no exact creator) gave 34, because it also counted Contains and StartsWith references that do resolve. The tool counts references that truly dangle.
4. **Six candidate-code collisions** are all pairs of labels that differ only by trailing punctuation (`.` or `..`): two Action names (the Rule 70(2) EPC communication and the Form 1081 reminder) and four task labels (confirm to proceed, request for examination, response to extended search report, pay designation fees). They are flagged `code-collision` for review. Step 3 detects spelling merges (whitespace, case) and identical-slug collisions; it does not do typo-level fuzzy matching, so near-duplicates that differ by a word are not found. Decide in task 004 or later whether that is needed.
5. **Privacy check (acceptance 6) needed one rule.** A rule's note often equals the task label it creates (for example rule 3927). That is vocabulary, not a leak, so the check ignores notes that repeat an outcome label or a condition value, and fires on every other note, reference, reference link or version note (equal to a report string, or, for 40 characters or more, contained in one) and on anything shaped like an email address. An independent scan with a separate script found no free-text value in any report that is not inside a vocabulary label, no email address and no machine path. A failing check withholds every report except `counts.md`.
6. **Reader defect fixed during the run:** integer columns read back as doubles (a C# ternary promoted the integer), so every rule row looked id-less. A test now pins integer typing.
7. **`counts.md` is written on every run and is the only file written on exit 4.** The brief did not say; this keeps a failing run diagnosable without leaving a draft report built from bad data.

## 5. What reports contain (ADR-015)

`classification.json` holds one line per rule: id, rule kind, artifact kind, stage, IP types, jurisdiction scope and ids, trigger set, verdict, gap ids, transform names, structural flags, and no name, note, reference or comment. `vocabulary.json` holds the legacy vocabulary: Action names, task labels, document codes and description phrases, with counts, the ids of the rules that create or test each, a proposed candidate code and an `unreviewed` review column. These labels come from the rule data (outcome labels and condition values). They are not client data, but a person should read the vocabulary once for client names or matter numbers before it is committed to the shared branch; the tool cannot tell. Candidate codes (`ACTION.<SLUG>`, `TASK.<SLUG>`, `<OFFICE>.<SLUG>`) are proposals. Identity is by code, never by label (design 6.7).

## 6. Quality gates (task-execute Step 9.5)

- **adr-check:** compliant with ADR-002, 007, 008, 010 (no DI, no single-implementation interface), 013, 028 (no credentials handled; the guard keeps the credential tables unread), 029 (no package added; BFF not touched), 001/036/052 (a one-shot console tool, not background work). ADR-015 holds by construction and by the leak check. **One tension, ADR-038:** `tests/unit/Spaarke.Rules.Migration.Tests/` is not one of the eight KEEP paths (constraints/testing.md "MUST NOT introduce a new test under any path other than the eight KEEP categories"). The task POML names this path, and spec U-17 already asks the owner for a Path A project exception for `tests/unit/Spaarke.Rules.Tests/`; the same exception should cover this project. Until the owner decides, test-diet must not delete it as a path violation. Recorded as known-limit, not fixed here.
- **code-review:** no F1, F3 or F4 finding. One F2 (important behaviour with no test: the classifier and the vocabulary extractor were only checked against the review on the real data, which is not in CI) was fixed by adding 10 tests with a synthetic fixture. Known limits: `Program.Run` writes the report files outside its `try` for I/O errors, so a locked or read-only output folder ends in an unhandled exception (still non-zero, K2); the default report folder is found by walking up from the current folder to `Spaarke.sln` (running from inside another checkout writes there; K4); `LegacyRow.Long` reads a JSON number such as `5.0` as null (the legacy data holds integers only; K4); the leak check ignores free-text values shorter than 12 characters (reports never carry such text by construction; K2). `RuleClassifier` (516 lines), `VocabularyExtractor` (439) and `CountsReport` (342) are cohesive: each has one reason to change (the classification rules, the vocabulary extraction, one report).
- **Mutation proofs (tests that fail before the change and pass after):** integer typing in the reader (10 tests fail without the fix); leak check disabled (7 fail); argument guard removed (1); reader guard removed (3); classifier gap G1 disabled (1); distinct-dangling count and spelling-merge count reverted (1 each). A restored file keeps its old timestamp, so an incremental build can keep serving the mutated assembly; touch the file or build with `--no-incremental` after a restore.

## 7. For later tasks

- **Task 004 (assemble US families), 005, 006:** extend the tool by adding a command in `Program.cs` and a stage after the vocabulary in `MigrationRunner.Run`. The typed model is `LegacyDataSet` with `NormalisedRule` (offsets, tests, created labels, condition groups from `ConditionFormat`). `RuleClassifier` already gives each rule a kind, gaps and transforms, so a family assembler can start from `classification.json`. `Offset.Unit` is `M` or `D`; years are always written as months in the legacy data.
- **Task 100:** edit `Spaarke.sln` first, but do not add the two migration projects; task 203 adds them. There is no `Directory.Packages.props` in the repo and no package was added: the test project reuses the versions of `Spaarke.Scheduling.Tests`.
- **Task 203:** the test project is small and fast (107 tests in about 2 seconds, no network, a synthetic fixture folder in the temp directory).
- The default legacy folder is a Windows path. Another machine passes `--legacy`.
- The snapshots (2019 to 2022) and the `rule_*` prototype tables are hashed and counted but not loaded row by row; later tasks may need them for change history.
