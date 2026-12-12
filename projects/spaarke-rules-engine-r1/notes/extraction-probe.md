# Extraction probe (task 013, D-DK-17, U-02, U-11)

Phase 0 note for FR-40. Harness, prompt, catalog and results: `tests/eval/docketing-extraction/` (README there). Corpus: task 012, `tests/fixtures/docketing/notices/` (144 positives across 18 US Action types, 40 negatives, all synthetic). Date: 2026-12-08.

The probe measures **extraction and classification only**. The AI never computes a date, never adds a period to a date and never chooses a rule (spec MUST NOT, FR-33). The prompt says so, and no harness output is a date computed by the model.

## 1. Proposals for the owner

| Item | Proposal |
|---|---|
| **D-DK-17** extraction engine | **JPS strict structured outputs over Azure OpenAI**: a catalog JPS Action behind a PublicContracts facade on the Standard tier, extracting with the **Action type's own fact list**. That is one call when the signal map decided the type, and classify-then-extract for the interpreter residue (section 3.4). Content Understanding is **not** adopted for R1. Re-open only if a later probe on real scanned PDFs shows that JPS over OCR text loses (section 5). |
| **U-02** status | **Proposed: resolved by D-DK-17 = JPS**, pending owner confirmation. The Content Understanding resource request is then not needed for R1. The CU arm **did not run**: it is blocked on an owner-approved resource, and none was created (section 4). |
| **U-11** minimum sample | Statistic: the one-sided 95% (Clopper-Pearson) lower bound on precision at the high threshold. **R1 gate** (pre-selection only; a person confirms every result): pooled, at least 299 positives at or above the high threshold with 0 errors; per Action type, at least 30 with 0 errors; and 0 negatives at or above it. **D-DK-30 auto-accept** (later): per Action type, at least 598 confirmed items with 0 errors (or 947 with at most 1). The design's "≥ 500" proves only 99.40%. |
| **U-11** thresholds | Confidence must be the **token probability of the chosen code (logprobs)**, never the model's self-reported number: self-reported confidence was 1.0 on every prediction, wrong ones included. For gpt-4.1-mini with prompt v1: **high = 0.999, low = 0.90**, provisional and re-calibrated on every model or prompt change (design 10.2). With v1 the two errors scored 0.963 and 0.998, and the lowest zero-error point was 0.99883. |

The escalation trigger "accuracy so low on both arms that FR-32 is doubtful" did **not** fire. The one arm that ran meets FR-32 comfortably once the type is known (section 3).

## 2. What ran

| Run | Arm | Mode | Items | Deployment (model) | Prompt |
|---|---|---|---|---|---|
| `jps-gpt41mini-given-type` | JPS structured outputs | The type is supplied (the signal map decided it); extraction only | 144 | DEV `spaarke-openai-dev` / `gpt-4o-mini` (reports `gpt-4.1-mini-2025-04-14`, SKU Standard) | v1 |
| `jps-gpt41mini-interpret` | same | The model chooses from **all 18** types or NONE, then extracts | 184 | same | v1 |
| `jps-gpt41mini-interpret-p2` | same | same | 184 | same | p2 (tuned, see 3.4) |
| `cu-docket-probe-v1` | Content Understanding | interpret | 0 | none | **not run (U-02)** |

How it ran:
- **Live, read-only inference** on the synthetic corpus. Calls went to the existing DEV Azure OpenAI account with the signed-in developer's Entra token. No new resource, no key, and no config or deployment change. API `2024-10-21`, `response_format: json_schema` with `strict: true`, temperature 0, seed 13, sequential calls.
- The endpoint came from an environment variable. No endpoint or key is in any file.
- **Spend: about $0.35 at list price** for all three runs (given-type $0.090, interpret $0.127, p2 $0.129, plus a 3-item smoke test). `.claude/constraints/ai.md` states no numeric budget; this is far below any plausible one.
- **Data:** every item is `synthetic: true` (the harness refuses any other). The console printed only ids, status, timings and counts. Model outputs, which quote the synthetic text, live only in `recordings/` and `results/`.

## 3. Results (JPS arm)

### 3.1 Headline

| Metric | Given type (extraction) | Interpret (classify + extract) |
|---|---|---|
| Field accuracy, all labelled fields (micro, n = 628) | **98.3%** | 91.6% |
| Effective accuracy (correct **and** quote verified) | **98.1%** | 91.4% |
| Declared facts only (n = 340) | 96.8% | 86.2% |
| Declared facts excluding `markText` (n = 284) | **99.6%** | 94.7% |
| Base date | 100% (kind 100%) | 95.8% (4 wrong, 2 empty; kind 90.8%) |
| Asset number (n = 144, 8 items carry a parent-number distractor) | 100%, 0 distractors picked | 100%, 0 distractors picked |
| Span grounding (returned values whose quote is verbatim in the source) | **99.8%** (616/617) | 99.7% (584/586) |
| Action type, positives | (given) | **144/144** |
| Negatives abstained (NONE) | n/a | 38/40 |
| Cost per item (list price) | $0.00063 | $0.00069 |
| Cost per 1,000 items | $0.63 | $0.69 |
| Latency p50 / p95, wall clock from the workstation | 2.02 s / 2.90 s | 1.94 s / 2.62 s |
| Latency p50 / p95, service time to last token | 1.30 s / 1.84 s | 1.20 s / 1.64 s |

Classification held across every recognition tier and channel. Interpreter-only items (no code, no standard title) scored 36/36 even with all 18 types offered. Production narrows the candidate set by the right's office and filing type, so this test is harder than R1 will be.

### 3.2 How it fails

- **Omission, not invention.** Almost every miss is a declared fact left out. The only wrong-but-present values are 4 base dates in interpret mode (0 in given-type). In 3 the model took the forwarding email's `Date:` header, and in 1 the client's "received on" date, instead of the office's issue date. Two more base dates were left empty. No fact value was invented, and no number was taken from a distractor.
- **`markText` dominates.** The trademark word mark sits on a plain `Mark:` header line. v1 left it out in 32 of 56 items (interpret) and 10 of 56 (given-type). Without it, given-type extraction is 283/284.
- **Grounding works as design 9.0a intends.** There were 3 ungrounded values across both runs:
  - Twice (once per run) the model quoted a correct `feeStage` from the OCR-noise variant but "corrected" `tl1e` to `the`, so the verbatim check rejected a correct value.
  - Once it returned the placeholder `NONE` (quote "NONE") for a fact the item does not state, and the check rejected it.

  Design 9.0a treats all three as missing.
- **Negatives.** Two foreign-associate reports that describe a US non-final office action were classified as that action, at token probability 0.963 and 0.998. In production the deterministic detector routes associate reports to intake before the interpreter runs (design 9.1 step 6), so these are the precision risk for that routing, not for extraction. Task 509 must keep such items in its precision set.

### 3.3 Confidence (input to U-11)

| Score | Predictions | Errors | Lowest threshold with 0 errors | Coverage there |
|---|---|---|---|---|
| Self-reported `confidence` | 146 | 2 | none (every value is 1.0, wrong ones included) | n/a |
| Token probability of the code (logprobs) | 146 | 2 | 0.99883 | 98.6% of positives |

The self-reported number carries no information, so the threshold has to come from logprobs or a calibrated score. Logprobs are a **model constraint** for DOCKET-INTERPRET:
- The gpt-4.1 family returns them.
- Reasoning-tier models (gpt-5 family) did not support `logprobs` as of prior knowledge (unverified here). Choosing one of those for the interpreter would need another calibrated score.

### 3.4 Prompt p2 (tuned, optimistic)

p2 changes two rules after reading the v1 errors **on this same corpus**: declared facts printed in header lines (the mark), and the office's own date for a forwarded notice. Its numbers are optimistic and are not the D-DK-17 evidence. They answer one question: were the v1 misses prompt-level?

| Metric (interpret mode) | v1 | p2 |
|---|---|---|
| Field accuracy, all fields | 91.6% | 94.4% |
| Declared facts | 86.2% | 90.6% |
| `markText` | 42.9% | 60.7% |
| Base date | 95.8% | 97.9% |
| Span grounding | 99.7% | 99.8% |
| Action type, positives / negatives abstained | 144/144, 38/40 | 144/144, 38/40 |
| Logprob threshold with 0 errors (coverage) | 0.99883 (98.6%) | 0.99877 (99.3%) |

p2 helps, but interpret mode still omits the mark in 22 of 56 trademark items, and the remaining errors are again omissions. Asking for one known type's facts helps far more: given-type with prompt v1 already scores 98.3%. So the design lever is **extract with the type's own fact list**, not prompt wording:
- When the signal map decided the type (75% of positives here), make one call with that type's facts.
- For the interpreter residue, classify first and then extract with the chosen type's facts.
- An alternative is a per-type schema in which every declared fact is a required slot (value or empty). It was not tested here; task 506 should measure it.

Either costs an extra call only for the residue. That is a trade-off against design 9.0a's "no second full LLM pass" (which is about reusing rung 5), so task 506 should state it.

## 4. Content Understanding arm: not run

- **Why:** CU needs an owner-approved resource (task brief; spec "Azure Content Understanding resource per stamp … owner approval"). No resource was approved and none was created. No analyzer was deployed and no CU call was made.
- **What is ready:** `cu-analyzer.sprk-docket-probe-v1.json`, generated from the same `field-catalog.json`, with 31 fields. It uses `classify` for the Action type and the codes, `extract` for dates and the mark, and `generate` for durations and lists. It sets `estimateFieldSourceAndConfidence` and uses completion model gpt-4.1-mini, so a run would compare like with like. The README gives the steps to add the `cu` backend.
- **Platform facts that bear on the decision** (researcher agent, Microsoft Learn, 2026-12-08):
  - CU GA `2025-11-01` accepts `.txt`, `.md` and `.eml` (only the top-level file is field-extracted), and analyze is async only.
  - Fields carry `confidence`, `source` and `spans` (offset/length into CU's **result markdown**, not the raw input). The `source` shape for text and email is not documented; for PDFs it is page plus polygon.
  - Billing: content extraction (text and email on the Document Minimal meter, 3,000 characters per page), plus contextualization tokens, plus the LLM tokens billed on the linked Foundry deployment. Rates are not shown on the pricing page.
  - No latency figure is documented.

## 5. Why JPS for D-DK-17

1. **Measured quality.**
   - With the type known (the deterministic path covers 108 of 144 positives here), extraction is 98.3% overall and 99.6% outside one prompt-fixable field.
   - Base dates are 144/144, asset numbers 144/144, and no distractor was picked.
   - The failures are omissions, which design 9.0a already turns red.
2. **Grounding is exactly the design's check.** A quote is character text verified verbatim against the item's parts, at 99.8%. CU's spans point into its own markdown, and its email grounding shape is undocumented, so CU would need a mapping layer before the same check could run.
3. **Reuse (design 9.0a "build on what exists").**
   - JPS is the same `IOpenAiClient` structured-output path as rung 5 and `TRIAGE-EMAIL`: a catalog Action and Binding behind a PublicContracts facade with a Null-Object (ADR-013, ADR-032).
   - The signal-map path needs one call. Only the interpreter residue may take a second, after classification (section 3.4).
   - CU adds an analyzer lifecycle (`Deploy-Analyzers.ps1`, api-version and analyzer id pinned together), a per-stamp resource and provisioning work.
4. **Cost.**
   - JPS costs $0.63–0.69 per 1,000 items at list price.
   - CU bills the same LLM tokens on the linked deployment, plus its extraction and contextualization meters, so for the same model it cannot cost less per item.
5. **Latency.**
   - Synchronous, with p95 under 3 s wall clock and under 1.9 s service time.
   - CU on GA is async with polling, and its latency is undocumented.

What CU could still win, unmeasured here: native OCR with page polygons on **scanned** PDFs, and direct `.eml` intake. Spaarke already turns PDFs into text through Document Intelligence, so the JPS path consumes OCR text. The open risk is OCR noise: the verbatim check rejects a correct value when the model normalises the quote (`tl1e`). That is the case a CU re-probe on real scans should test.

## 6. Caveats (thresholds from this corpus are optimistic)

- **Synthetic and narrow.** Two paragraph templates and one paraphrase per type, ASCII only, no binary PDFs, scans or real `.eml` files, and no EPO, PCT or foreign-language notices (corpus README). Treat these numbers as a ceiling for clean input. They are not production thresholds.
- **One prompt, one model, one run** at temperature 0. Run-to-run variance was not measured.
- **The candidate set was the full 18 types** without the right's prior, which is harder than production for classification.
- **Latency** was measured sequentially from a developer workstation; the service-time column is the better guide for the BFF.
- **"Located"** (quote overlaps the labelled span) is 85–88%, not 100%. Labels mark the first occurrence, for example in the subject, while the model often quotes a fuller phrase from the body. That is not an error, but task 506 should not gate on it.
- **Per-type statistics are not meaningful at n = 8:** zero errors in 8 items bounds precision only at 68.8%. Pooled, 144 positives bound at 97.9%.

## 7. Follow-ups for later tasks

- **506 (FR-32 extraction):**
  - Use JPS with strict schema and logprobs, and extract with the type's own fact list (section 3.4). Carry the p2 rules into the catalog Action, re-measured on a corpus extension, not on this one.
  - Keep the verbatim quote check.
  - Decide how to treat OCR-normalised quotes. Options: tell the model to copy OCR errors as they are, or add an anchored fuzzy match that still fails closed.
  - Gate CI on effective accuracy with a ratchet: start at 98% given-type on this corpus.
- **509 (calibration):**
  - Grow the corpus toward the U-11 numbers with generated variants and redacted real notices (never customer data).
  - Keep the associate-report look-alikes in the precision set.
  - Calibrate on logprobs.
- **Design 9.0a:** amend the auto-accept example from "≥ 500" to "≥ 598 with 0 errors (99.5% lower bound)", if the owner agrees.

## 8. What the owner must approve

1. **D-DK-17 = JPS structured outputs** (and U-02 closed). The main session then updates design section 17 D-DK-17; nothing else in the design changes.
2. **U-11:** the statistic, the R1 gate numbers, the auto-accept number (598, not 500) and the logprob-based provisional thresholds.
3. **Optional, only if the owner wants the CU comparison before deciding:**
   - Approve one of:
     - (a) adding the probe analyzer `sprk_docket_probe_v1` to an existing dev AIServices resource with Content Understanding, for example `spaarke-docintel-invoices-dev`, which `ebilling-r1` uses for invoices (coordinate with that project); or
     - (b) a new dev resource.
   - Also approve the gpt-4.1-mini default model mapping on that resource.
   - Expected spend for the 184-item corpus: well under $1.
   - Nothing is deployed until then.
4. **Noted, not needing approval:** the JPS runs used read-only inference on the existing DEV account under the developer's identity, with no change to any resource.

## 9. Deviations from the task plan

- **CU arm skipped** (step 3): blocked on U-02 as above.
- **Prompt p2 added** beyond the plan. It is reported separately and labelled optimistic, so the D-DK-17 evidence stays on v1.
- **`TASK-INDEX.md`** (step 5) and `design.md` section 17 were **not edited**, per the brief; the main session applies them.
- **`researcher` agent** used for the CU facts (task constraint). It saved its own memory note under `.claude/agent-memory/researcher/` in this worktree; the main session decides whether to keep it.
- **Acceptance check "no document text in any log":** the console log lists ids, status and milliseconds only. Recordings and results hold quotes of synthetic text, which the constraint allows ("outside the eval results files").
