# Docketing extraction probe (task 013, D-DK-17)

Phase 0 measurement harness for `spaarke-rules-engine-r1`. It compares extraction engines on the synthetic notice corpus of task 012 (`tests/fixtures/docketing/notices/`). The decision and the numbers are in `projects/spaarke-rules-engine-r1/notes/extraction-probe.md`.

This is an **observation harness**, like `tests/eval/` beside it. It reports scores and does not gate CI. It is not part of the ADR-038 .NET test pyramid. The CI ratchet FR-32 asks for belongs to the production extraction task (506), which can reuse `scoring.py` and the corpus.

## What it measures

| Metric | Meaning |
|---|---|
| Field accuracy | A labelled fact is correct when the predicted value equals the label after normalising by fact type (`field-catalog.json` `factTypes`). Lists compare as sets. The asset number also accepts an alternate number of the same right. |
| Span grounding rate | Share of returned values whose `quote` occurs verbatim in one part of the item. This is the design 9.0a step 4 check. |
| Effective accuracy | Correct **and** grounded. The product treats a value without a verified quote as missing, so this is the number that matters. |
| Located | The grounded quote overlaps the labelled span, so it points at the right place rather than at a repeat of the same text. |
| Classification (interpret mode) | Predicted Action type against the label, with NONE expected for negatives. Includes a threshold sweep over verbalised and logprob confidence, for U-11. |
| Cost per item | Token usage times the list price in `probe-config.json`, with cached input tokens priced separately. |
| Latency p50/p95 | Wall-clock time per call, sequential, from the workstation. The service's own time to last token is recorded beside it when the API returns it. |

## Arms and runs (`probe-config.json`)

| Run | Arm | Mode | Items |
|---|---|---|---|
| `jps-gpt41mini-interpret` | Azure OpenAI strict structured outputs (the JPS Action shape) | The model chooses from all 18 Action types or NONE, then extracts that type's facts | 184 |
| `jps-gpt41mini-given-type` | same | The Action type is given (the deterministic signal map decided it); extraction only | 144 positives |
| `jps-gpt41mini-interpret-p2` | same | As interpret, with prompt `docket-extract.p2.jps.json` (two rules changed after reading the v1 errors on this corpus; **optimistic**) | 184 |
| `cu-docket-probe-v1` | Azure AI Content Understanding custom analyzer | interpret | **Blocked (U-02)**: no owner-approved resource. The analyzer definition `cu-analyzer.sprk-docket-probe-v1.json` is generated from the catalog and has never been deployed. |

The prompt is `docket-extract.jps.json` (JPS layout). The harness renders the allowed Action types, the declared facts and the strict JSON schema from `field-catalog.json`, the way `PromptSchemaRenderer` injects `$choices`. `promptVersion` in each result is a hash over both files.

## Files

```
field-catalog.json                      facts to extract per Action type, vocabularies, formats
docket-extract.jps.json                 the prompt v1 (JPS layout)
docket-extract.p2.jps.json              prompt p2 (tuned on this corpus; results optimistic)
probe-config.json                       runs, deployment names, request settings, prices (no endpoint, no key)
harness.py                              run / score / cu-analyzer / prompt-info
scoring.py                              metrics (pure functions, stdlib only)
test_harness_offline.py                 offline self-test of the scorer (no network)
cu-analyzer.sprk-docket-probe-v1.json   generated CU analyzer definition (NOT deployed)
recordings/{run}.jsonl                  raw model outputs per item, so a run can be re-scored offline
results/{run}.json                      results per arm run
```

## Run it

From the repository root. In isolated mode the user-site packages are invisible, so use `-E -P`.

```
# Offline: self-test the scorer (exit 0 = all checks pass)
python -E -P tests/eval/docketing-extraction/test_harness_offline.py

# Offline: re-score a saved recording (no network)
python -E -P tests/eval/docketing-extraction/harness.py score --run jps-gpt41mini-interpret

# Offline: the oracle answers from the labels; every metric must be 1.0
python -E -P tests/eval/docketing-extraction/harness.py run --run jps-gpt41mini-interpret --backend oracle

# Live (Azure OpenAI): read-only inference on the synthetic corpus. Needs `az login` with a data-plane
# role on the account (Cognitive Services OpenAI User or Contributor), and the endpoint in the environment.
$env:DOCKET_PROBE_AOAI_ENDPOINT = 'https://<account>.cognitiveservices.azure.com'
python -E -P tests/eval/docketing-extraction/harness.py run --run jps-gpt41mini-interpret --backend live
```

A live run rewrites its recording unless you pass `--resume`. The Entra token comes from `az account get-access-token` and is held in memory only. No key or endpoint is written to any file.

## Data rules

- Every item must say `synthetic: true`, or the harness refuses to load the corpus (ADR-015, spec A6).
- The console shows ids, status codes, timings and counts only. Model outputs quote the synthetic text, so they are written only to `recordings/` and `results/` (ADR-013, ADR-015).

## Running the CU arm once the owner approves (U-02)

1. Approve a resource: either a new AIServices resource for the probe, or adding the probe analyzer to an existing dev resource. Then deploy `cu-analyzer.sprk-docket-probe-v1.json` on API `2025-11-01` with `scripts/content-understanding/Deploy-Analyzers.ps1 -AnalyzerFile ...`. First verify the `classify` / `enum` / `enumDescriptions` keywords against the GA reference, and that the completion model `gpt-4.1-mini` (same model as the JPS arm) is mapped to a deployment through `PATCH /contentunderstanding/defaults`.
2. Add a `cu` backend to `harness.py`. For each item, send `render_user(item)` base64-encoded as `text/plain`. Text input is supported on GA and bills on the Document Minimal meter at 3,000 characters per page. Poll the async operation, then map the result to the harness output shape: field value, plus the field's `spans` (offsets into the result markdown) resolved to text as the `quote`. Grounding then uses the same verbatim check as the JPS arm.
3. Then repeat with real PDF renders of the attachments, to test page-polygon grounding. The corpus holds PDF text only.
