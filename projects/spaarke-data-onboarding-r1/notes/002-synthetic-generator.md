# Task 002 — source-shaped synthetic generator (SPAARKE-DATA-CLI)

Status: built and tested; committed on a local branch of the Data CLI repo only (commit `fb14508`, no push, no PR; that needs the owner). Generated Mid output was deleted after the measurements (reproducible from the seed).

## Where

| Item | Value |
|---|---|
| Repo | `C:\code_files\SPAARKE-DATA-CLI` (main checkout untouched: its `scripts/setup/Load-AppNotifications.ps1` change and `.claude/` are still exactly as found) |
| Worktree | `C:\code_files\SPAARKE-DATA-CLI-wt-source-gen` |
| Branch | `work/source-shaped-generator` (from `origin/master`, d327948) |
| Command | `spaarke-data generate-source --profile {fixture\|small\|mid\|large} [--seed N] --out DIR` (default seed 20261207) |
| Code | `src/generators/source-shaped/{profiles,rng,legacyTables,defects,docketVariants,csvWriter,index}.ts`, `src/cli/index.ts` (one command added), `tests/generators/sourceShaped.test.ts`, `jest.config.js`, one README Commands line |

Run it from a built worktree: `npm install --legacy-peer-deps --no-audit --no-fund && npm run build && node dist/cli/index.js generate-source --profile mid --out C:\tmp\sg`. Write Mid and Large outside both repos (the CLI's `output/` is gitignored, but keep them out of the tree anyway). Do not commit generated Mid or Large data.

## Output layout (fixed; tasks 004, 034, 039, 057, 066 cite it)

```
DIR/{profile}/manifest.json
DIR/{profile}/tables/{legacyTable}.csv            UTF-8, header row, RFC 4180 (CRLF, quoted when needed)
DIR/{profile}/answer-key/known-answers.json       array: id, kind, expectedCheck, table, sourceIds, column, note
DIR/{profile}/answer-key/docket-variants.json     array: variantKind, legacyCode, legacyLabel, context{office,jurisdiction,ipType,matterType},
                                                  intendedTarget, canonicalGroupId, offsetPattern{triggerColumn,medianDays,spreadDays}, sourceIds
```

Manifest: profile, seed, generatorVersion, `synthetic: true`, provenance statement, asOfDate (2026-12-07), totalRows, per table {name, file, rowCount, columns[{name, type (FieldType names), required, maxLength, codeList, format}], primarySourceIdColumn, parentReferences[{column, parentTable, parentColumn}]}, and answerKey counts (including per-kind defect counts).

Legacy tables (14): users, organisations, contacts, matters, ip_families, ip_rights, ip_parties, ip_classes, ip_links, ip_renewals, ip_actions (history), docket_deadlines, documents (metadata only), code_lists. Primary source-id columns: user_id, org_id, contact_id, matter_id, family_id, right_id, party_id, class_id, link_id, renewal_id, action_id, deadline_id, document_id, code_id. Docket codes and labels are deliberately in no code list (the crosswalk maps them).

## Planted defects (every one listed in `known-answers.json`; the test finds exactly the listed set from the CSVs alone)

| kind | expectedCheck | where |
|---|---|---|
| unmapped-code | code-list | ip_rights.status_code, ip_parties.role_code, ip_actions.action_code |
| orphan | referential | ip_rights.family_id, ip_parties / ip_classes / ip_actions / ip_renewals / documents `.right_id` |
| duplicate-contact-exact, duplicate-contact-near | dedupe | contacts (sourceIds = [planted row, its original]); near variants: upper-case email, first-name initial, transposed last-name letters, case change plus trailing space |
| source-id-reserved-char | schema | party_id, class_id, link_id, renewal_id, action_id, deadline_id, document_id (leaf tables, so no foreign key repeats the id); all ten characters `/ < > * % & : \ ? +` appear |
| date-order-due-before-trigger | invariant | docket_deadlines.due_date |
| date-order-closed-before-opened | invariant | matters.closed_on, ip_rights.closed_on (closed rows only) |
| over-length-text | schema | ip_rights.title (max 200), documents.title (max 250) |
| missing-required-value | schema | ip_rights.application_no, contacts.last_name, matters.matter_name |
| docket-missing-deadline | plausibility | ip_actions: a `TRG-*` history action on an in-force right whose implied open deadline is absent from docket_deadlines; the note names the right, group and implied due date |
| docket-wrong-date | plausibility | docket_deadlines.due_date outside its action's offset pattern |

Rates (fraction of the table, small/mid/large; floor 1, or 2 for reserved-char): see `DEFECT_SPECS` in `defects.ts`. Fixture plants fixed counts (2 per spec; 4 near-duplicates; 3 missing deadlines). The `volume` check has no planted defect (it compares counts, which the manifest provides).

## Docket variants

20 canonical actions in 10 pairs (fixture uses the first 6). Per action: 1 abbreviation, 1 typo, 2 per-office, 2 merged (two legacy codes to one target), and one split entry (a legacy code shared by the pair's two actions; they differ by context) = 7 entries per action, 140 for the full set (42 in the fixture). Every row carries the due-minus-trigger offset of its canonical action (median plus or minus spread; the trigger is the one date column named by `offsetPattern.triggerColumn`, the other five are blank). Offsets of actions sharing a trigger column never overlap (tested), so offset grouping can recover the groups. Each variant has both open (O, due on or after 2026-12-07) and completed (C) tasks. Targets include `Custom` (group 12) and `HistoryOnly` (group 08); note group 08's open tasks therefore exercise FR-22's coverage rule if a test feeds them to the crosswalk gate.

## Measured runs (this machine, seed 20261207, Node 22)

| Profile | Rows | Planted defects | Size | Generation time |
|---|---|---|---|---|
| fixture | 908 | 60 | ~165 KB on disk | < 0.1 s |
| small | 285,548 | 182 | 22 MB | 0.4 s |
| mid | 2,619,737 | 1,603 | 193 MB | 4.7 s (11.4 s wall incl. Node start) |
| large | not generated (layout only: 5x rights, total within 5% of 5x mid, tested) | — | ~1 GB expected | — |

Mid per table: users 250; organisations 9,000; contacts 26,000; matters 8,000; ip_families 70,000; ip_rights 138,000 (TM 90,000, patents 40,000, designs 8,000; 31% closed = 42,780); ip_parties 329,418; ip_classes 197,253; ip_links 102,242; ip_renewals 99,937; ip_actions 1,399,524; docket_deadlines 180,000; documents 60,000; code_lists 113. Total 2,619,737 (target 2.4M to 2.8M; history about 1.4M). Largest file ip_actions.csv 106 MB. Mid was also generated with `--max-old-space-size=256` and came out byte-identical, which shows memory stays bounded (rows are streamed; the per-right facts are typed arrays; only the answer keys and the docket variants' id lists are held).

## Tests (Jest, ts-jest)

`tests/generators/sourceShaped.test.ts`, 39 tests, all pass: determinism (byte-identical for the same seed, different for another seed), manifest counts equal CSV counts, every defect kind present with its check, independent detectors reproduce exactly the listed rows for fixture AND small (no unlisted defect, no entry without a row), reserved-character rule, variants (all kinds; both statuses; offsets within pattern; merged and split structure; unique code plus context), Mid and Large layout sizes without writing files, CLI negatives (unknown profile, missing `--out`, bad seed: non-zero exit, usage message, nothing written, through the real CLI), RNG/CSV/date building blocks. Extra cases beyond the brief, each with a reason: the small-profile detector run (the rate-based planting path differs from the fixture's fixed counts); the offset-separation test (it is the property FR-21 method 2 relies on); the unique-ids test (the alternate key of FR-13).

## Deviations and decisions

- Worktree location and branch were chosen as the POML recommends; the owner allowed creating them for this run. Nothing is pushed; `package-lock.json` is untracked and not committed (needs the owner's OK per the POML).
- `docs/DATA-PROVENANCE.md` does not exist on `origin/master` (only on `work/phase-0-data-in-dataverse`), so the provenance statement lives in the manifest and the module header instead of a docs edit (the file is not in the task's file list).
- The docket table keeps its own trigger date per row; it is not derived from the right's dates (a legacy docket stores its own). The history trigger action date is, for the planted known-missing deadlines.
- Answer-key arrays are plain JSON arrays (the brief says "one entry per ..."; no wrapper object).
- A manifest column `maxLength` is the declared length the over-length defect exceeds.
- Open items for the owner: OK to push `work/source-shaped-generator` and open a PR in the Data CLI repo; OK to commit `package-lock.json`; whether the Phase 3 spec in the Data CLI should now get its superseded notice (out of scope here).
