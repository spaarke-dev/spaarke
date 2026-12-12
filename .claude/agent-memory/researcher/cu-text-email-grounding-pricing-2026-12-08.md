---
name: cu-text-email-grounding-pricing-2026-12-08
description: Content Understanding GA 2025-11-01 for rules-engine extraction probe (D-DK-17) - txt/md/eml input, inline-via-base64, field spans vs source, pricing meters, completion model requirement, latency (undocumented)
metadata:
  type: reference
---

## 2026-12-08: CU custom analyzer for text/email input (rules-engine task 013)
**Question**: Does CU GA accept .txt/.md/.eml (inline?), what grounding shape for text vs PDF, pricing meters/dollars, linked model requirement, latency?
**Findings**:
- service-limits lists .txt .md .html .rtf .xml .json .csv .eml .msg as document inputs; async <=200 MB / 10M chars; sync <=30K chars. Embedded files: only top-level field-extracted. Text/email billed as page-equivalents: 3,000 chars = 1 page (rounded up), Document **Minimal** meter.
- Inline: AnalysisInput has `data` (base64 bytes) + `mimeType` OR `url`; no raw-text field. GA analyze is async only (202 + Operation-Location poll). Sync `analyzeInline/analyzeBinaryInline` = preview 2026-06-01-preview, prebuilt-read/layout only.
- Grounding: every field has `confidence`, `source` (string), `spans[]` (offset,length in the result **markdown**, not the raw input; stringEncoding default codePoint). PDF source = page + polygon `D(page,x1,y1..x4,y4)` (inch). The `source` shape for text/eml is NOT documented (unverified); spans are the only documented text anchor.
- Pricing: pricing page shows "$-" placeholders (2026-12-08). Explainer illustrative only: standard extraction $5/1000 pg, standard contextualization $1/1M tokens (=1000 tok/page = $1/1000 pg), advanced $3/1000 pg (preview workflow); minimal rate not stated. Illustrative invoice 10 pg w/ grounding ~ $0.084 total. LLM tokens billed on the Foundry deployment, not CU. Grounding+confidence ~2x field-extraction tokens. Failed requests not billed for CU meters.
- Models: field extraction needs a Foundry chat-completion deployment (analyzer `models.completion` alias, mapped via PATCH /defaults or per-request `modelDeployments`). Embedding only for labeled samples. GA list incl gpt-4o/4.1/5/5.1/5.2/5.4/5.5/5.6-*/6-* (all marked 2025-11-01 GA); gpt-5.2 recommended. Max 1,000 fields, 300 classify categories.
- Latency: no documented figure for CU. Q&A anecdote: >2 min when LLM throttled. Limits: 1,000 pages/min, 3,000 ops/min.
**Sources**: learn.microsoft.com/azure/ai-services/content-understanding/{service-limits, pricing-explainer, concepts/models-deployments, concepts/analyzer-reference, document/analyzer-improvement, quickstart/use-synchronous-rest-api}; rest/api/contentunderstanding/content-analyzers/analyze (2025-11-01); azure.microsoft.com pricing page (placeholders).
**Open questions**: source string for txt/eml; real latency; minimal-meter dollar rate; whether embedding deployment is mandatory for custom analyzers without labels.

Related: [[content-understanding-vs-docintel-invoices-2026-10-14]]
