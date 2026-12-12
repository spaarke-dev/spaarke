# Task 015b-3b: repair-pass fixtures

> 2026-12-01. Branch `agent/015b-fixtures`. Fixtures only (no C# or engine change). Synthetic corpus; `answer-key/` never read. No document text below.

Made only by `tests/fixtures/intake/nda-harness/generate_fixtures.py`, which runs the job's engine sequence (`--skip-unplaceable --comment-refused`, `check_outputs.py --refused --comment-refused`) on the ORIGINAL draft for every case. Each folder holds `plan.json`, `clauses.json`, `redline-internal.docx`, `redline-external.docx`, `clean.docx`, `refused-report.json`, `check-report.json`. The script exits non-zero if any case's `check_outputs` fails.

The note in every case: one comment-only `notes` entry on `para` = `3. Use and Protection.` (a `para_key` in both drafts' `clauses.json`, exact and unique, no edit touches that clause).

| Folder | Plan shape | Engine report | check_outputs |
|---|---|---|---|
| `nda-01/precheck-first` | golden edits 0-18 + the note | 19/19 applied, 0 refused, notes 1 (0 refused) | pass, 11/11 checks; by-hand comments 1 expected, all anchored |
| `nda-01/precheck-repair` | golden edits 0-18 + extra edit 19 (a replace in `3. Use and Protection.`, stands in for the rewrite of a pre-check-refused edit) | 20/20 applied, 0 refused, notes 0 | pass, 11/11; by-hand 0 |
| `nda-02-refused/note-first` | the existing first-pass plan (edits 0-18, probe edit 19 refused) + the note | 19/20, edit 19 `not_found`, notes 1 (0 refused) | pass, 11/11; by-hand 2 expected (edit 19 and the note), all anchored |
| `nda-02-refused/repair-placed` | edits 0-18 + rewrite at index 19 (comment-only edit, find only, on the preamble paragraph) + the note | 20/20 applied, 0 refused, notes 1 (0 refused) | pass, 11/11; by-hand 1 (the note) |
| `nda-02-refused/repair-refused` | edits 0-18 + rewrite at index 19 quoting text absent from the draft + the note | 19/20, edit 19 `not_found`, notes 1 (0 refused) | pass, 11/11; by-hand 2 |

Prior markup (nda-02 carries one counterparty deletion and insertion): `check_outputs` `existing_revisions` reports "2 original revision(s) untouched" in all three nda-02 cases; a separate script confirmed both original revisions are still present in the internal and the external redline of each. nda-01 has none.

Existing fixture files are byte-identical (the .docx files) or semantically identical (the JSON files differ only in formatting from what the commit hook leaves; checked by loading both). The generator rewrites those JSON files when run, so after a run restore them with `git checkout -- <path>` (do not commit the reformatted copies).

Suites after the change: engines 103 pass; EngineJob 46 pass (1 skipped); `Sprk.Bff.Api.Tests --filter FullyQualifiedName~NdaIntakeHarness` 58 pass, 0 fail.
