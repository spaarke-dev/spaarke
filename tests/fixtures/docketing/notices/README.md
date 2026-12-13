# Synthetic notice corpus (task 012)

**All data here is synthetic.** Every party, person, firm, mark, invention title, docket number, email address and document is invented for testing. Nothing was copied from a real client, matter, office letter or third-party text (ADR-015). The wording of each notice is original: it follows the public *structure* of USPTO communications (header block, title line, document code, mailing date, stated response period) and no more. Email addresses end in `.example`. The corpus holds no customer data and no personal data, so it is safe in dev and CI (spec assumption A6).

The numbers are invented too. They follow real formats (application `18/412,345`, serial `97/612,345`, registration `6,123,456`, patent `11,934,567`) and so may coincide by chance with a real number. No real party is tied to any of them. Invented names and marks may likewise match real ones by accident. Do not read any item as a statement about a real right.

## Why it exists

One labelled corpus feeds three consumers:

| Consumer | Uses |
|---|---|
| Task 209 (US signal map) | Signal fixtures: each positive carries the code or title a map entry must match, the expected Action type code and base date. Items with `recognition.expected = interpreter` are the ones the map should leave unresolved (they need the AI). Every negative must resolve to `Unresolved`. |
| Task 013 (extraction probe, D-DK-17) | Field accuracy and span-grounding rate: every label field has a verified quote. |
| Task 509 (interpreter calibration) | Precision per Action type at the high threshold, abstention, and the negative look-alikes. |

Design: sections 9.0 (signal map), 9.0a (AI signal interpreter), 9.1 (email path). Spec: FR-29, FR-32, FR-33.

## Layout

```
tests/fixtures/docketing/notices/
  labels.schema.json          JSON Schema (2020-12) for one item file
  validate_corpus.py          the validator (see "Validate")
  README.md
  {actionTypeCode}/           18 folders, 8 positive items each: NTC-{TYPE}-{NNN}.json
  _negatives/{category}/      40 negative items: NTC-NEG-{CAT}-{NNN}.json
```

`{actionTypeCode}` is a folder named after the Action type code (for example `US.PAT.OA.NONFINAL.MAILED/`).

## Item shape

Each file is one item plus its label.

- `channel`: `email` (the notice is pasted or summarised in the body), `emailWithAttachment` (the notice is a PDF attachment, held as extracted text), or `pdfText` (a PDF with no email around it).
- `email`: `from`, `to`, `sentAt`, `subject`, `body`.
- `attachments[]`: `fileName`, `contentType: application/pdf`, `textSource: pdfText`, `text`. **No binary PDF is stored**, only the text a PDF text layer would give. The extraction probe (013) must render real PDFs itself if it wants to test the OCR arm.
- `document`: `fileName`, `text` for a PDF-only item.
- `label`: see below.

### Positive label

| Property | Meaning |
|---|---|
| `actionTypeCode` | The expected Action type code (design 6.7). |
| `recognition.expected` | `documentCode` (an IFW code is in the text), `titlePhrase` (only a standard title), or `interpreter` (no code and no standard title: only the AI signal interpreter can place it). Mirrors the design 9.0 precedence. |
| `recognition.signals[]` | Every code or title present, each with a span. Empty for `interpreter`. |
| `baseDate` | `kind` (`mailDate`, `notificationDate`, `documentDate`), ISO `value`, span. |
| `fields[]` | Key fields: `name`, normalised `value` (ISO date, ISO duration such as `P3M`, upper-case code, integer, or a list), span. At least one per item. |
| `assetMatch` | The expected asset-match number: `numberKind`, `normalised` (separators removed), span. Optional `fixtureRightId` (equals the identity number of a golden fact fixture), `alternates` (other numbers of the same right) and `distractors` (numbers of other rights that must **not** be matched, such as a parent application). |
| `variant[]` | Free tags saying what the item exercises. |

### Negative label

`negativeCategory` (`associate-report`, `client-instruction`, `marketing`, `other-court`, `office-lookalike`), `route` (`intake` or `ignore`), `routeReason`, and optionally `lookAlikeOf` (the Action type the item resembles; a detector must not produce it) and `assetMatch` (when the item names a right, intake still matches it).

Routes: associate reports and client instructions go to the docketing intake harness (design 9.1 step 6 and 9.2), so `intake`. Marketing, other courts' e-filing notices and look-alike solicitations or office administrative mail are `ignore`.

### Spans

A span is `{part, start, end, text}`. `part` is `email.subject`, `email.body`, `attachment.N` or `document`. Offsets are zero-based, `end` is exclusive, and `part[start:end] == text`. All text is printable ASCII plus newline, so an offset means the same in every language (characters, UTF-16 units and bytes agree). A span marks the **first** occurrence in the order subject, body, attachments, document. For a list value (for example refusal grounds) the span covers the whole enumerated phrase. This is the same "quoted span" check design 9.0a step 4 requires: a fact without a verified quote is treated as missing.

## Contents

18 Action types (10 patent, 8 trademark), 8 positives each, 40 negatives: 184 items, 21.7 percent negative.

| Action type code | IFW code in text | Items | by code | by title | interpreter only |
|---|---|---|---|---|---|
| `US.PAT.OA.NONFINAL.MAILED` | CTNF | 8 | 4 | 2 | 2 |
| `US.PAT.OA.FINAL.MAILED` | CTFR | 8 | 4 | 2 | 2 |
| `US.PAT.OA.RESTRICTION.MAILED` | CTRS | 8 | 4 | 2 | 2 |
| `US.PAT.OA.ADVISORY.MAILED` | ADVS | 8 | 4 | 2 | 2 |
| `US.PAT.NOA.MAILED` | NOA | 8 | 4 | 2 | 2 |
| `US.PAT.ABANDONED.NOTICE` | ABN5 (confirm) | 8 | 4 | 2 | 2 |
| `US.PAT.ISSUE.NOTIFICATION` | ISSUE.NTF (confirm) | 8 | 4 | 2 | 2 |
| `US.PAT.FILING.RECEIPT` | FLRCPT.O (confirm) | 8 | 4 | 2 | 2 |
| `US.PAT.MAINTFEE.REMINDER.MAILED` | none | 8 | 0 | 6 | 2 |
| `US.PAT.MISSINGPARTS.MAILED` | none | 8 | 0 | 6 | 2 |
| `US.TM.OA.NONFINAL.ISSUED` | none (TSDR title) | 8 | 0 | 6 | 2 |
| `US.TM.OA.FINAL.ISSUED` | none | 8 | 0 | 6 | 2 |
| `US.TM.PUBLICATION.NOTICE` | none | 8 | 0 | 6 | 2 |
| `US.TM.NOA.ISSUED` | none | 8 | 0 | 6 | 2 |
| `US.TM.REGISTRATION.CERTIFICATE` | none | 8 | 0 | 6 | 2 |
| `US.TM.ABANDONED.NOTICE` | none | 8 | 0 | 6 | 2 |
| `US.TM.SUSPENSION.NOTICE` | none | 8 | 0 | 6 | 2 |
| `US.TM.POSTREG.OA.ISSUED` | none | 8 | 0 | 6 | 2 |

Negatives: associate reports 10, client instructions 10, marketing 8, other courts 6, office look-alikes 6 (three solicitations that imitate renewal, maintenance and publication notices, and three office-style administrative messages that are not docketable).

Each type carries eight variants of the same notice: clean PDF text, email with a PDF attachment, a forwarded paste, a PDF with garbled filler words (OCR noise), an interpreter-only paraphrase forwarded by a client, a multi-number item with a parent-application distractor, a short notification email, and a scan-style interpreter-only PDF. Dates appear in four formats and numbers in five (`18/412,345`, `18/412345`, `18 / 412,345`, `18412345`, `18/412 345`).

## Caveats a later task must know

- **Action type codes are proposals.** The catalog (task 205/209) owns the final list. If a code is renamed there, rename the folder, the `actionTypeCode` and the `ipType` segment together. The validator checks the folder against the code.
- **IFW document codes are not yet verified against the USPTO code list.** CTNF, CTFR, CTRS, NOA and ADVS are well-known public codes. ABN5, ISSUE.NTF and FLRCPT.O are marked "confirm": task 209 must check them against the published list (the `researcher` agent, per the task brief) before they become signal-map entries, and correct the corpus if they differ. Maintenance-fee and missing-parts notices have no code here because none was confirmed. US trademark items have no code at all: TSDR documents are recognised by title, so they earn yellow at most (design 9.0).
- **Title phrases are plausible, not authoritative.** The two titles per type are original wording close to common office usage. They are test inputs, not the signal map's value list.
- **Fixture links are by number only.** Item 001 of 17 types (all except the maintenance-fee type, which has no fixture) carries `fixtureRightId` because its number equals a golden fact fixture's identity number (`content/docketing/golden/facts`). Dates in the notice are not coordinated with the fixture's stage, so do not use an item as an expected-plan oracle for that right.
- **Surface variety is limited.** Each type has two paragraph templates and one paraphrase, so a model may overfit on phrasing. Treat accuracy here as a floor for ordinary clean input and extend with redacted real notices (never customer data in dev or CI) before setting production thresholds (U-11).
- **Not covered:** EPO, PCT, Madrid and Hague notices; foreign-language letters; real `.eml` / `.msg` files; real PDFs, scans and polygons; trademark TTAB or patent PTAB papers; USPTO feed events (task 209 adds those under `tests/fixtures/docketing/signals/`).
- Sender domains are `.example` (for instance `notices.uspto.example`). The office-notice detector (task 505) tests need a known-sender list that includes these synthetic domains, or must treat them as office-like by configuration.

## Validate

From the repository root (needs the `jsonschema` package, 4.18 or later):

```
python tests/fixtures/docketing/notices/validate_corpus.py
```

Where Python runs in isolated mode (`-I`) and `jsonschema` lives in the user site, use `python -E -P tests/fixtures/docketing/notices/validate_corpus.py` instead. Exit code 0 means every file validates against `labels.schema.json` and every span quotes real text, and every signal, base date and asset number agrees with its span. Labelled field values are checked by their shape, not their name: an ISO date, an ISO duration (count and unit, so `P3M` must read "three months" or "3 months"), a number or list of numbers and claim ranges, and a group such as `A:1-6` (its range must appear in the span). Enumerated codes (such as `NO_REPLY`) and the mark text are only checked for a real span quote, because a code names a paraphrase and has no text to compare. It also enforces the counts (at least 15 Action types with at least 8 items, at least 20 percent negatives, every negative category present) and the synthetic guard (every address ends in `.example`; no phone-number or national-id shape). The script is a fixture checker, not test code (ADR-038); the CI tests that read this corpus belong to tasks 209, 013 and 509.

## Adding items

Copy a file of the same type, change the text, and recompute every span offset (the validator will tell you which are wrong). Keep every new item synthetic, keep the data ASCII, and re-run the validator.
