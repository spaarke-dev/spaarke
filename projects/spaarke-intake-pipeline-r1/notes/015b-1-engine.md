# Task 015b-1: engine part (by-hand comments for refused edits and notes)

> 2026-12-01. Branch `agent/015b-engine`. Implements decision row "Task 015b design" items (2), (3) and the engine half of (4) in `notes/decisions.md`. Python only; no C# changed. No document text appears below or in any report, log or message.

## Flags and plan key

| Item | Behaviour |
|---|---|
| `ooxml_redline.py ... --skip-unplaceable REPORT --comment-refused` | New opt-in flag. Valid only with `--skip-unplaceable` (without it: stderr JSON `error`, exit 2; `run(comment_refused=True)` without skip raises `ValueError`) |
| By-hand comment for a refused edit | When the edit's `para` resolved to exactly one paragraph (every refusal code except `para_not_found` / `para_not_unique`): a margin comment over that paragraph, text `Change to make by hand: ` + the edit's own `comment`, else the reason text from `EDIT_REFUSAL_CODES`. The paragraph is the one `Redliner.apply` had already resolved (`PlanError.para`, the restored copy); there is no second text search. Author and initials are the engine's own |
| Plan key `notes` | `[{"para": "<key>", "comment": "...", "topic": "..."}]` (`topic` optional). Accepted ONLY with the flag (`validate_plan(plan, allow_notes=True)`); without it `notes` is refused as an unknown plan key, exactly as today (exit 3, no `code`). Each note is anchored by `find_para` (exact, unique, whitespace-collapsed), before any edit runs (same moment as bookmarks). A note never changes text. Comment text `Change to make by hand: ` + note `comment`. Bad shape (missing/blank/non-string `para` or `comment`, extra keys, `notes` not a list) breaks the contract: exit 3, no `code`, no report, even in skip mode |
| Note whose `para` is not found / not unique | No comment. Listed in the report |
| Report additions (only with the flag) | `"notes_total": n, "notes_refused": [{"note": i, "code": "para_not_found"\|"para_not_unique"}]` (0-based). Both keys always present with the flag, so a flagged report is always `REPORT_KEYS` plus these two. Stdout of the engine gains `"by_hand_comments": n` with the flag only |
| Internal only | The by-hand comments are ordinary engine comments (`new_comments`), so the existing output code already keeps them out of the external copy (our comment ids stripped, only the original's comments kept) and the clean copy (all comments stripped). No new stripping code, no text matching. Prior markup and the engine's other comments are untouched. Proof: with the flag on and no notes, `redline-external.docx` and `clean.docx` are byte-identical to the flag-off run |
| `check_outputs.py --refused REPORT --comment-refused` | Needs `--refused` (else exit 2). The report must carry the note keys (else the `refusals` check fails). The `comments` check expects, in the internal redline, one by-hand comment per refused edit that resolved a paragraph (code not in `NO_PARAGRAPH_CODES`) plus one per resolved note, with the exact text, each starting in a paragraph that contains its edit's or note's `para` key. The existing `external` and `clean` checks already fail on any new comment there. Without the flag a flagged report fails `refusals` and notes fail `plan`; behaviour for unflagged runs is unchanged |
| `read_refusals` | Now also accepts the report with the two note keys (both or neither); `read_note_refusals(report, plan)` validates them against the plan (count, range, repeats, closed codes). `summary_table.py --refused` works unchanged on a flagged report (it needs no flag) |
| `summary_table.py` | Not changed. A refused edit still gets its "Not applied" row and "Changes to make by hand" row; notes get no summary row |

## Intake engine job (`src/server/services/Sprk.Intake.EngineJob`)

- `entrypoint/engines.py`: in skip mode the job always passes `--comment-refused` to `ooxml_redline.py` (dry run and real run) and to `check_outputs.py`. `summary_table.py` gets `--refused` only. The plan file is passed through untouched, so `notes` reach the engine without any job code. `parse_refused_report` now requires and validates `notes_total` / `notes_refused` (the job always passes the flag, so a report without them is a contract break); the note counts are not forwarded: envelope, completion message and operations set are unchanged. Default mode (switch off) is unchanged; a plan with `notes` there is a plan contract break (`plan_does_not_fit`, no outputs).
- Closed reason codes (`EDIT_REFUSAL_CODES`) are unchanged: the accelerator session need not update their skill docs for codes. New engine surface they may want to list: the two flags and the `notes` key, all opt-in.

## Fixtures

Regenerated only through `tests/fixtures/intake/nda-harness/generate_fixtures.py` (it now passes the flags, as the job does). Changed: `nda-02-refused/redline-internal.docx` (now carries the by-hand comment), `*/refused-report.json` (note keys), `*/check-report.json` (comments detail text). Unchanged and left byte-identical: both cases' external and clean .docx and nda-01's internal .docx. `plan.json` and `clauses.json` regenerate to the same JSON as committed (the committed files are only formatted differently by the commit hook), so they were not touched. The C# seam suite `NdaIntakeHarnessSeamTests` (filter on `Sprk.Bff.Api.Tests`) passes against the regenerated fixtures: 58 passed, 0 failed. The C# `ReadRefusedReport` does not require an exact key set, so the two new keys are tolerated. Synthetic corpus only; `answer-key/` never read.

## Tests

Run with a Python 3.13 that has lxml visible under `-I` (the job runs engines with `python -I`, which ignores the user site; here lxml is in the user site, so a venv with a `.pth` to it was used).

| Suite | Before | After |
|---|---|---|
| `src/accelerators/core/engines/tests` (`unittest discover -s tests`) | 86 pass | 103 pass (86 unchanged and untouched + 17 new `CommentRefusedTests`) |
| `src/server/services/Sprk.Intake.EngineJob/tests` (`discover -s tests -t .`) | 44 pass, 1 skipped | 46 pass, 1 skipped (2 new in `test_message_flow.py`; `test_report_validation` extended; `run_direct` in `test_golden_parity.py` passes the flags, so the runner-vs-direct byte parity still holds) |

New engine tests cover: comment on each refused edit's paragraph in the internal redline only (own comment text vs reason text, author, external has no comment marks, clean has no comments part); text unchanged by notes and refused edits; flag on changes nothing in external/clean bytes or the original report keys; note anchored; unresolved notes reported with code and no comment, no plan text in the report; near-miss note `para` not matched; notes without the flag rejected like an unknown key; flag without skip mode refused; malformed notes break the contract; refused plus applied edit and a note in one paragraph in both orders; prior markup (counterparty deletion) preserved in internal and external; `check_outputs` with the flag passes (function and `main`), without the flag does not accept a flagged run, needs the flagged report, and fails on a missing by-hand comment, a mis-anchored one, a leaked one in the external copy, and bad note counts.

### Fails-before evidence (revert or mutate in place, run, restore; files compared byte-for-byte after)

| Change | Result |
|---|---|
| `ooxml_redline.py` back to HEAD | the new test module cannot load (`BYHAND_MARKER` missing): all 17 error |
| `check_outputs.py` back to HEAD | 17 run, 10 error |
| job `engines.py` back to HEAD | 2 fail: `test_by_hand_comments_reach_the_internal_redline_only_and_plan_notes_are_passed_through`, `test_report_validation` |
| mutation: external copy keeps our comments | 5 new tests fail |
| mutation: comment on the wrong paragraph | 3 fail (including `check_outputs`) |
| mutation: `notes` accepted without the flag | 2 fail |
| mutation: note comment without the marker | 5 fail |
| mutation: note matched approximately (`para[:7]`) | 1 fail (`test_a_note_whose_para_is_not_exact_is_not_matched_by_approximation`) |
| mutation: comment step deletes a prior `w:del` (seeding proof for prior markup) | 1 fail (`test_prior_markup_is_preserved_in_the_internal_and_external_outputs`) |

## Not done / for the next tasks

- `src/accelerators/core/schemas/edit-plan.schema.json` (interactive plan schema, `additionalProperties` closed) and the BFF copies of the plan schema were not changed: `notes` is an intake-only, flag-gated key. 015b-3 must add `notes` to the BFF plan model and decide where the BFF writes it (the engine reads it from the staged plan file as-is).
- A refused edit with `para_not_found` / `para_not_unique` has no paragraph to anchor to: manual row only (decision item 5, known limit). A refused edit whose own `para` is not unique cannot be turned into a note by the BFF either.
- No fuzzy matching anywhere: edit comments use the paragraph the engine already resolved; notes use `find_para`.

## For the accelerator session (acclerator-r1)

What changed in `src/accelerators/core/engines/`: `ooxml_redline.py` and `check_outputs.py` each gained one opt-in flag, `--comment-refused`, usable only together with `--skip-unplaceable` (check_outputs: with `--refused`). With it, a refused edit whose paragraph was found gets a "Change to make by hand:" margin comment in the internal redline, and a plan can carry a comment-only `notes` list (exact paragraph match, never changes text); the external and clean copies never carry these comments. The report gains `notes_total` / `notes_refused` only with the flag. Why: the intake pipeline has no attorney at the keyboard when an edit cannot be placed, so the paragraph needs a visible marker in the internal copy. Default behaviour is unchanged: without the flag every output, exit code and error line is the same as before (all existing engine tests pass untouched, and the external and clean outputs are byte-identical with and without the flag), `notes` is still an unknown plan key, and the closed reason-code set did not change. Your skills do not need to use the flag.
