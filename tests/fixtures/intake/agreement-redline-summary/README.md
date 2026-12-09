# agreement-redline-summary fixtures

Golden `markup.json` documents for task 021 of `specialist-legal-agents-contracts-r2` (redline summary, FR-18). Every file is the OUTPUT of running the
accelerator's reader, never a hand-written change list:

```
python src/accelerators/core/engines/markup_reader.py <input> > <name>.markup.json
```

| Fixture | Input (synthetic eval corpus) |
|---|---|
| `msa-01-text-markup.markup.json` | `src/accelerators/practices/msa/evals/corpus/msa-01-text-markup.md` |
| `svc-01-text-markup.markup.json` | `src/accelerators/practices/services/evals/corpus/svc-01-text-markup.md` |
| `dpa-01-text-markup.markup.json` | `src/accelerators/practices/dpa/evals/corpus/dpa-01-text-markup.md` |
| `lic-01-text-markup.markup.json` | `src/accelerators/practices/licence/evals/corpus/lic-01-text-markup.md` |
| `nda-02-bluefin-harbor-counterparty-markup.markup.json` | `src/accelerators/practices/nda/evals/corpus/nda-02-bluefin-harbor-counterparty-markup.docx` |
| `msa-01-redline.markup.json` | `src/accelerators/practices/msa/evals/corpus/msa-01-redline.docx` (the one fixture with a `format_only` change: none of the five above has one) |

Regenerate by re-running the command; a fixture changes only when the reader or its corpus input does. Every input is synthetic.

## Reader warnings (`warnings/`)

The reader raises a warning when a part of the markup was not read as a change. One tiny synthetic input per code of the schema's `warnings[].code` enum, and the reader's
output for it (the same command; `clause-topics-unmatched` also passes `--clause-topics warnings/clause-topics-unmatched.topics.json`). Each output raises exactly its one code
and still carries one change, so `ContractRedlineMarkupTests` and the redline job tests prove that the CODE (never the message) reaches the stored summary and the status tool.

| Code | Input (a clause heading, one clause with one insertion, plus the one thing that triggers the warning) |
|---|---|
| `revisions-outside-body` | `.docx` whose `word/footer1.xml` has a tracked insertion |
| `unpaired-move` | `.docx` with a `w:moveFrom` and no `w:moveTo` |
| `inserted-then-deleted` | `.docx` with text inserted and then deleted by a second revision |
| `comment-not-anchored` | `.docx` whose `word/comments.xml` has a comment the body never references |
| `comment-state-not-read` | `.docx` with a `word/commentsExtended.xml` part |
| `hidden-text` | `.docx` whose inserted run is formatted hidden (`w:vanish`) |
| `unmatched-markup` | text markup with a `[-` that has no `-]` |
| `clause-topics-unmatched` | text markup read with a clause-to-topic map naming a clause the document does not have |

The `.docx` inputs are minimal hand-built packages (content types, one relationship, `word/document.xml`, and the one extra part where the row says so), zipped with fixed
timestamps so the reader's `sha256` is stable. Regenerate by re-running the reader on them; a fixture changes only when the reader changes.
