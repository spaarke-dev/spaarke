# Task 012 notes: labelled synthetic notice corpus

Output: `tests/fixtures/docketing/notices/` (README there is the reference). 18 US Action types x 8 positives (10 patent, 8 trademark) + 40 negatives = 184 items, 21.7 percent negative. Validator: `python tests/fixtures/docketing/notices/validate_corpus.py` (exit 0). Seeding proof: 10 injected defects (shifted span, wrong base date, wrong number, missing route, bad route, no fields, no number, `synthetic: false`, non-`.example` address, 7 items for a type) each fail the validator.

## Deviations from the plan

1. **`researcher` agent not run.** The POML asks for USPTO document codes "checked via the researcher agent". Not done in this parallel run. CTNF, CTFR, CTRS, NOA and ADVS are well-known public codes; ABN5, ISSUE.NTF and FLRCPT.O are marked "confirm" in the corpus README. **Task 209 must verify all codes against the published IFW list before they become signal-map entries.** Items for types with no confirmed code (maintenance fee, missing parts, all trademark types) are recognised by title only.
2. **Validator script added** (`validate_corpus.py`, precedent: `content/docketing/golden/date-edge-cases/validate_corpus.py`). It is a fixture checker, not test code, so ADR-038's "no test code here" is respected. Needs `jsonschema` 4.18+. In `python -I` mode the user-site package is invisible; use `python -E -P` there (README says so).
3. **Negatives live in `_negatives/{category}/`**, beside the 18 Action-type folders, because the POML only names `{actionType}/`. Folder name equals the Action type code (dotted).
4. **Action type codes are proposals.** No catalog exists yet (task 205 owns it). Pattern follows design 6.7 (`US.PAT.OA.NONFINAL.MAILED`); the others are my naming. Rename folder, `actionTypeCode` and file ids together if 205 differs.

## For later tasks

- 209: items with `recognition.expected = interpreter` (36 of 144) are the ones the map should leave for the AI; all 40 negatives must resolve to `Unresolved`. Signal spans give the exact code or title text.
- 013: every field has a verified quote span (ASCII, so offsets agree across languages). Attachments are PDF text only; no binary PDFs, so the OCR arm needs real renders.
- 505: sender domains are `.example` (office-like: `notices.uspto.example`, `tmnotices.uspto.example`); the known-sender list must include them or treat them as configured office senders.
- 509: surface variety is limited (two paragraph templates plus one paraphrase per type). Treat thresholds set from this corpus alone as optimistic (U-11).
- Fixture links (`assetMatch.fixtureRightId`, 17 items) are by number only; dates are not coordinated with the fixture stage. Not a plan oracle.
- Gap noted, not fixed: the signal-map schema `baseDate` enum has no value for "registration date" or "filing receipt date"; the corpus uses `documentDate` (trademark registration, maintenance reminder) and `mailDate` (filing receipt). Task 209 may want a rule per entry.
