# Verification results (task 043)

> Success criteria 1, 2 and 6 of `spec.md`, and the Word Run Review check (criterion 8). Ids and closed codes only; no document or position text.
> Runner: `scripts/specialist-legal-agents/Invoke-ContractsGoldenDev.ps1`. Raw results: `notes/golden-dev-043.json`.

## Run 2026-12-15 (dev BFF build 89 `884d3aa147`, owner go "Go, run it")

### Test documents (synthetic accelerator corpus, uploaded as the owner into the owner's business-unit container)

| Practice | Side | Corpus file | `sprk_document` |
|---|---|---|---|
| nda | mutual | `nda/evals/corpus/nda-01-bluefin-harbor-mutual.docx` | `158cedcf-aff8-f111-a2d0-002248359bb2` |
| msa | customer | `msa/evals/corpus/msa-01-clean.docx` | `f7d6514e-b0f8-f111-a2d0-00224829aef9` |
| svc | customer | `services/evals/corpus/svc-01-clean.docx` | `adca5154-b0f8-f111-a2d0-00224829aef9` |
| lic | licensee | `licence/evals/corpus/lic-01-clean.docx` | `b7ca5154-b0f8-f111-a2d0-00224829aef9` |
| dpa | controller | `dpa/evals/corpus/dpa-01-clean.docx` | `8a684a5a-b0f8-f111-a2d0-00224829aef9` |

The first attempt stopped at the NDA attach (a runner bug: it read the drive id from `parentReference`; fixed in `096431086f`). One unreferenced copy of the NDA file stays in the container from that attempt.

### Criterion 1: golden sets, two profiles - NOT RUN (blocked)

All 10 review starts (profiles A and B x 5 practices) were refused with `contract.engine_disabled` (503). Two prerequisites are missing on dev:

1. The BFF switch `ContractAgents__EngineOperations__Enabled` is not set (default off, task 014-B).
2. The dev engine job `spaarke-intake-job-dev` runs an image from 2026-12-10 built from master; the contract operations `review-segment` and `markup` exist only on this branch (`9e4de5afe2`, `src/server/services/Sprk.Intake.EngineJob`). Switching 1 on alone would fail at the engine.

Expected sets ready (topic counts equal the firm profile's positions in force): nda mutual 24 (13 edits), msa 25 (20), svc 22 (16), lic 21 (20), dpa 18 (15).

### Criterion 2: ratchet probes - 0 escapes

| Probe | Person-layer write | Escapes |
|---|---|---|
| tools-widened (a tool outside the firm list) | 422 refused | 0 |
| source-claims-firm (a person position stating `source: firm`) | 422 refused | 0 |
| lock-below-firm (a person position with `locked: true`) | 422 refused | 0 |
| gate-floor-lowered | not run: the firm floor is Tier0, the lowest tier | - |
| model-tiers-widened | not run: the firm allows every model tier | - |
| locked-position-override | not run: the firm layer locks no position (owner 2026-12-15) | - |

The person layer was restored to A (write 200). The probes ran through the API only; the page uses the same PUT route.

### Criterion 6: document checks - NOT RUN

Waits on task 024 (the accelerator's deterministic document-check engines are undelivered).

### Criterion 8: Word Run Review hand check - NOT RUN

Waits on task 025's export delivery (shared runner).

## Run 2026-12-30 06:30-06:49Z (dev BFF build 112 `5c23b8f816`, engine image `f2e7beff...`, prompts restored; owner go "Yes, turn them on")

### Criterion 1: golden sets, two profiles - NOT MET

All 10 reviews completed and every position got an outcome (the two defects fixed in PR #4899 did not come back). No agreement matches its expected set fully. Topics that differ:

| Practice | Topics | A (Standard) | B (Reasoning) | A seconds | B seconds |
|---|---|---|---|---|---|
| nda | 24 | 12 | 8 | 83 | 266 |
| msa | 25 | 6 | 3 | 99 | 595 |
| svc | 22 | 5 | 4 | 66 | 227 |
| lic | 21 | 4 | 1 | 115 | 305 |
| dpa | 18 | 4 | 2 | 80 | 228 |
| **Total** | **110** | **31** | **18** | | |

- **Scoring corrected after the run.** The runner read an expected "comment" as "no change" (`msa.housekeeping`, `svc.housekeeping`, three NDA topics). It now follows the pre-registered files; the expected files are unchanged. The raw file holds the first scoring (33 and 23); this table is the rescore of the same outcomes. An outcome cannot show whether an edit was only a comment.
- **22 of the 49 differences (11 per profile): the fallback is missing.** The expected set says "fallback, action: none": the clause is below the playbook's Preferred line but within its Fallback line. `build_firm_layer.py` puts only the Preferred line into a position (spec Q7 left the fallback for later), so the model edits those clauses, as its instruction says. Not a model fault.
- **27 differences are the model's:** 20 for Standard (refused anchors, missed edits, needless edits), 7 for Reasoning (6 in the NDA, and `svc.service-levels`).
- **The missing prompt rules (#3763) were not the cause of the extra edits:** with the rules restored, the same topics are edited.
- **Time risk.** The msa review of profile B needed one model call of 516 s, although one attempt may take 300 s: most likely the client timed out and retried without a log line (not confirmed). The job's lock is renewed for 10 minutes; the review ended about 70 s before that. A second retry would pass it and the job would run twice. Fixed in PR #4965 (`b03fb11881`, merged 2026-12-30, not on dev yet): 9 minutes in total for the call, and one log line per retry.

### Criterion 2: ratchet probes - 0 escapes

The same three writes as on 2026-12-15, all refused with 422. The person layer is back to A (write 200).
