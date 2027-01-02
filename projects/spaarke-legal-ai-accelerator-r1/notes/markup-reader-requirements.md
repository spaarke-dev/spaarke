# Markup reader (task 5, Phase 1 row 24): output requirements

Status: requirements agreed with specialist-legal-agents-r1 on 2026-12-05. The schema is not drafted yet. The specialist reviews the draft before it is final, because its BFF Action consumes the output.

Placement: `src/accelerators/core/engines` (D7-2 single source). The BFF reaches it through intake's engine job image. Before changing the engine CLI contract, message intake-pipeline-r1.

## Inputs
- A `.docx` with tracked changes (OOXML `w:ins`, `w:del`, `w:moveFrom`/`w:moveTo`, `w:rPrChange`/`w:pPrChange`) and comments.
- Text markup: `[-deleted-]` and `[+inserted+]`.

## Output: one change list per document
For each change:
1. **Change id**: stable, and the same for the same input, so findings and route code can cite it.
2. **Anchors**: paragraph index; character offsets in the clean (accepted) text; the `segment_clauses.py` clause id. A topic key alone is not enough, because a topic can span clauses.
3. **Topic key**: when the clause maps to a catalogue topic.
4. **Kind**: `insert` | `delete` | `replace` (a delete paired with an insert) | `move` | `format`. Format-only changes carry a flag so the summary can drop them.
5. **Old and new text.**
6. **Author and date**, when OOXML has them. Text markup has neither, so both are null.
7. **Comments**: existing reviewer comments, attached to the change they sit on.

For the document:
- A fingerprint (hash of the input bytes), the reader version and the schema version. The run record needs all three.

Text-markup input gives the same shape as `.docx` input.

## Out of scope
- No rating. The server rates each change against positions.
- The reader stays deterministic and makes no LLM or network calls.

Topic-id prefixes for the new practices: `msa`, `svc`, `lic`, `dpa` (agreed 2026-12-05).
