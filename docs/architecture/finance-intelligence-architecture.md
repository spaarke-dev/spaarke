# Finance Intelligence Architecture

> **Last Updated**: December 15, 2026 (ebilling-r1 task 201: spend and budget alerts read as the caller)
> **Last Reviewed**: 2026-11-22
> **Reviewed By**: ai-procedure-refactoring-r2
> **Status**: Current
> **Purpose**: Architecture documentation for the Finance Intelligence module — AI-powered invoice classification and extraction, deterministic spend aggregation, signal evaluation, VisualHost visualization, and semantic invoice search.

---

## Overview

The Finance Intelligence module provides automated invoice processing with human-in-the-loop review, deterministic financial aggregation, threshold-based alerting, and semantic search over invoice content. It combines AI capabilities (classification, extraction, embeddings) with purely deterministic computation (snapshots, signals, rollups) to produce trusted financial data.

The core design decision is a **sequential pipeline with a human review gate**: AI classifies email attachments as invoice candidates, a human reviewer confirms or rejects, then AI extracts structured line items. All downstream aggregation and visualization is deterministic — no AI involvement in financial calculations.

---

## Component Structure

| Component | Path | Responsibility |
|-----------|------|---------------|
| InvoiceReviewService | `src/server/api/Sprk.Bff.Api/Services/Finance/InvoiceReviewService.cs` | Human review confirmation/rejection workflow; on confirm it creates an Internal invoice submission and enqueues `InvoiceSubmissionProcessing` (ebilling-r1 050a, D-134); it creates no invoice itself |
| FinanceSummaryService | `src/server/api/Sprk.Bff.Api/Services/Finance/FinanceSummaryService.cs` | A matter's Redis-cached summary: counted spend from `FinanceBaseValues.ReadCountedInvoicesAsync` (D-103 statuses with the approve record, EB-D-208), budget, variance and velocity with the rollup's own reads and formulas (so they equal the rollup's), and the last 5 invoices. No counted invoice and no Budget row = no financial data; a budget with no counted invoice gives spend 0 and variance = budget (owner decision 2026-12-07, EB-D-275). Active signals are always empty: the cached summary holds no alerts (owner decision 2026-12-07, EB-D-277). Only the Copilot tool reads them, as the caller, per request (task 201; see "Spend and Budget Alerts"); the matter-summary workflow never does. Task 198, ISS-063 (#3832) |
| FinanceRollupService | `src/server/api/Sprk.Bff.Api/Services/Finance/FinanceRollupService.cs` | Denormalizes financial fields onto Matter/Project entities for VisualHost |
| InvoiceSearchService | `src/server/api/Sprk.Bff.Api/Services/Finance/InvoiceSearchService.cs` | Hybrid semantic search (vector + keyword + reranking) via Azure AI Search |
| FinancialCalculationToolHandler | `src/server/api/Sprk.Bff.Api/Services/Finance/Tools/FinancialCalculationToolHandler.cs` | AI tool handler for finance calculations (ADR-013) |
| InvoiceExtractionToolHandler | `src/server/api/Sprk.Bff.Api/Services/Ai/Handlers/InvoiceExtractionToolHandler.cs` | AI tool handler for extraction (ADR-013) |
| Models/ | `src/server/api/Sprk.Bff.Api/Services/Finance/Models/` | DocumentClassification, InvoiceHints (classification hints). The extraction models (`ExtractionResult`, `InvoiceHeader`, `BillingEventLine`) and `FinanceJsonSchemas` were deleted by ebilling-r1 task 050b |

---

## Data Flow

### Job Pipeline (Sequential with Human Review Gate)

1. **Classification** (`AttachmentClassification` job, Fast tier): `AttachmentClassificationJobHandler` calls `IInvoiceAi.ClassifyAsync` (Action `invoice-classify`, INVOICE-CLASSIFY@v1, resolved through its `sprk_playbookconsumer` Binding) to classify an email attachment as `InvoiceCandidate`, `NotInvoice`, or `Unknown`. Returns confidence score (0-1) and six hint fields (vendor name, invoice number, invoice date, total amount, currency, matter reference). Feature-flagged trigger from `EmailToDocumentJobHandler`.

2. **Human Review Gate**: Reviewer confirms or rejects via `InvoiceReviewService`. On confirm (ebilling-r1 050a, D-134): marks `sprk_document` `ConfirmedInvoice`, creates one Internal invoice submission for the document through `InvoiceSubmissionService` and enqueues an `InvoiceSubmissionProcessing` job; no confirm path creates `sprk_invoice`. On reject: updates document status to `RejectedNotInvoice`.

3. **Extraction and persistence** (`InvoiceSubmissionProcessing` job, ebilling-r1 049): the submission job reads the invoice through `IInvoiceAi.ReadInvoiceAsync` (a Content Understanding custom analyzer; fail-closed), evaluates it, and its persister is the one writer that creates `sprk_invoice` and its lines. The legacy `InvoiceExtraction` job (`InvoiceExtractionJobHandler`, gpt-4o through a by-name playbook, `InvoiceAnalysisService.ExtractInvoiceFactsAsync`, `FinanceExtraction` / PB-013) was deleted by ebilling-r1 task 050b (D-71): nothing enqueues it, no handler is registered for it, and `FinanceOptions.ExtractionDeploymentName` / `InvoiceExtractionPlaybookId` are gone. A message of that type left on a queue now dead-letters as having no handler.

4. **Rollup**: `FinanceRollupService.RecalculateMatterAsync` denormalizes 9 fields onto `sprk_matter`/`sprk_project` (totalSpendToDate, invoiceCount, monthlySpendCurrent, totalBudget, remainingBudget, budgetUtilizationPercent, monthOverMonthVelocity, averageInvoiceAmount, monthlySpendTimeline JSON) from the counted invoices. MoM velocity is `FinanceBaseValues.VelocityPercent` (`(current - prior) / prior * 100`), and the rollup stores `velocity ?? 0`: 0 when prior = 0. The finance summary computes the same figure, rounded to 2 places as the column holds it (`FinanceBaseValues.AsStoredPercent`), and returns null when prior = 0. Called by the subgrid parent rollup web resource, the finance rollup routes and `SignalReevaluationJob`, and since task 199 (EB-D-274) by `FinanceRollupService.RefreshInvoiceParentsAsync` after a successful approve (once the approve record is written and the locks are released) and after an Approved -> Cancelled lifecycle move (after the status write). The refresh recalculates the invoice's matter and project through the same entry points, is best effort (a fault logs a Warning with ids and the exception type and never changes the verb's answer), and covers no other move: Sent to AP and Paid keep spend counted, and Rejected, Returned to Firm and In Review -> Cancelled were never counted. Remaining budget is 0 when the parent has no Budget row (`FinanceRollupService.RemainingBudget`, task 199); a Budget row that sums to 0 still gives `-spend`.

5. **Indexing** (`InvoiceIndexing` job): Embeds invoice content into `spaarke-invoices-dev` index (3072-dim `text-embedding-3-large` vectors) with contextual metadata header prepended to each chunk.

---

## VisualHost Integration

Finance visualization uses **denormalized fields** on `sprk_matter` / `sprk_project` entities rendered via the VisualHost PCF control with native Dataverse charts. This replaced a custom PCF chart implementation. The `FinanceRollupService` writes these fields each time a recalculation runs:

- `sprk_totalspendtodate`, `sprk_invoicecount`, `sprk_monthlyspendcurrent`
- `sprk_totalbudget`, `sprk_remainingbudget`, `sprk_budgetutilizationpercent`
- `sprk_monthovermonthvelocity`, `sprk_averageinvoiceamount`
- `sprk_monthlyspendtimeline` (JSON array: `[{month, spend}, ...]` for last 12 months)

**Tradeoff**: Update latency (fields are current at last job run) vs. real-time rendering complexity. For most legal finance use cases, near-real-time (post-extraction) is sufficient.

---

## Invoice Analysis (AI)

**Classification** (Action `invoice-classify`, INVOICE-CLASSIFY@v1; ebilling-r1 task 042): `IInvoiceAi.ClassifyAsync` resolves the Action only through the `invoice-classify` Binding and runs it through `IActionRunner` (ADR-039 / ADR-043); the prompt, output schema and model tier (Fast) live in the `sprk_analysisaction` row, mirrored in `infra/dataverse/actions/invoice-classify.action.json` and `infra/dataverse/outputschemas/invoice-classify.schema.json`. It fails closed (FR-46): a missing Binding, failed completion or invalid output raises `InvoiceAiException` (`ai.invoice.binding_missing` / `completion_failed` / `output_invalid`) and the job retries the first two a bounded number of times, then poisons; it never falls back to a hard-coded prompt. Returns a verdict with confidence score and six hint fields.

**Reading** (`IInvoiceAi.ReadInvoiceAsync`, ebilling-r1 task 043): reads the invoice document with the configured Content Understanding custom analyzer, then applies a deterministic completion step; it is called from the submission job (049). It is a document-model call, not a prompt, and fails closed.

**Retired (ebilling-r1 task 050b, D-71 / D-52):** the legacy Playbook B extraction (`FinanceExtraction`, by-name playbook lookup, `gpt-4o`, `ExtractionResult`) and the C# JSON schemas in `FinanceJsonSchemas.cs`. `IInvoiceAi` no longer has `GetPlaybookByNameAsync` or `GetStructuredCompletionAsync<T>`; every AI capability on it runs an Action through `IActionRunner` (prompt, output schema and model tier in the Action / Binding rows) except embeddings and reading.

---

## Spend Snapshots and Spend Signals (retired)

ebilling-r1 task 197 (#2641, #1923) retired the `SpendSnapshotGeneration` job, `SpendSnapshotService` (Month + ToDate snapshots of `sprk_billingevent` sums) and `SignalEvaluationService` (BudgetExceeded / BudgetWarning / VelocitySpike spend signals). Nothing enqueued the job, and its sums did not apply the approve-record rule (165b-4) that counted spend now follows. A message of that type left on a queue dead-letters as having no handler. The `sprk_spendsnapshot` and `sprk_spendsignal` tables stay, and no code reads them: task 198 (ISS-063, #3832) moved `FinanceSummaryService` to the shared counted-spend reader and the rollup's figures, and its `ActiveSignals` is empty.

## Spend and Budget Alerts (read as the caller)

ebilling-r1 task 201 (ontology-r1 conditions 1–7 and C1–C3). Design rules: narrowing only narrows (it adds conditions to the configuration's filters, never widens); the finance policies are resolved at read time by `FinanceSignalPolicies`, with no hard-coded ids; the Signals are read as the caller, per request (a fault or no signed-in user is "not available", never an app-only fallback); and alerts are never cached. A matter's open spend, budget and utilization alerts are the Ontology Threshold Signals that `SignalReevaluationJob` raises on the matter. They are read per request, as the caller, outside the cached summary:

- `MatterFinanceAlertReader` (`Services/Finance`, `IMatterFinanceAlertReader`, scoped in `FinanceModule`) calls `SignalReadService.ReadAsync` for the Lanes set with a `SignalReadNarrowing`: the core record (the `sprk_recordtype_ref` id of `sprk_matter` and the matter id, `sprk_corerecordid` written as lowercase "D" text) and the finance policy ids. The narrowing only adds conditions, AND-ed with the configuration's filters, so every hide rule of the read still applies; closed and suppressed Signals are not in the Lanes set.
- The finance policies are found at read time by `FinanceSignalPolicies` (`Services/Signals`): enabled Threshold policies whose current version compares a `FinanceBaseValues` column (`ThresholdComparison.BaseDerived`) on a matter or project. `SignalReevaluationJob` uses the same definition for its rollup subjects.
- The answer is `Ok` (the alerts, possibly none), `NotAvailable` (a fault, an incomplete policy read, or no catalog row) or `NoUser` (no signed-in caller; never an app-only fallback). No finance policy answers `Ok` with none, without a Signal read, and only after the caller step.
- `spaarke_get_matter_finance` attaches the alerts to a copy of the cached summary (the cache never holds them): "Spend and budget alerts: n" with one line per alert (type, severity, date raised, its sentence, clipped to 200 characters), "none", or "not available here." with no `activeSignals` list. **The matter summary never carries alerts** (owner decision 2026-12-15): `MatterSummaryWorkflow` has no alert reader, reads no alerts and does not read the summary's `ActiveSignals`, so the narrator's facts have no alert member and the narrator says nothing about alerts (never "no alerts"). The narrative is saved onto the matter as the card's summary, a store every reader of the matter shares, and alerts are per caller.
- Logs carry counts and exception types only, never the core id or policy ids (ADR-015).

---

## Data Model (Key Relationships)

- **sprk_document**: classification fields (3) + hint fields (6) + association fields (4) on existing entity
- **sprk_invoice**: links confirmed document to matter/vendor; stores reviewer-corrected values; alternate key on `sprk_invoice + sprk_linesequence` for BillingEvent
- **sprk_billingevent**: canonical financial fact (one per invoice line); `VisibilityState` set deterministically to `Invoiced` by handler code, never by AI
- **sprk_budget**: 1:N to matter/project across fiscal cycles; total budget = SUM of all records (not TopCount=1)
- **sprk_spendsnapshot**: pre-computed aggregation; 5-field composite alternate key (no writer since task 197; see "Spend Snapshots and Spend Signals (retired)")
- **sprk_spendsignal**: threshold alerts (no writer since task 197; no reader since task 198)

**Budget variance**: positive = under budget; negative = over budget. The finance summary and the rollup both report 0 when the matter has no Budget row (no budget is recorded, not over budget; task 198 review F1, rollup aligned in task 199 through the shared `FinanceRollupService.RemainingBudget`).
**Velocity**: `(current month - prior month) / prior month * 100`, month to date: this month so far against the whole of last month (the Copilot tool labels it "this month so far vs last month"). Null when prior = 0 (the rollup stores 0; the finance summary returns null).

---

## Integration Points

| Direction | Subsystem | Interface | Notes |
|-----------|-----------|-----------|-------|
| Depends on | Email/Communication | `EmailToDocumentJobHandler` | Feature-flagged trigger for classification |
| Depends on | AI Platform | `IOpenAiClient`, `IPlaybookService` | Structured output, playbook-driven prompts |
| Depends on | SPE/Documents | `SpeFileStore` | Document text extraction for AI analysis |
| Depends on | Azure AI Search | `SearchIndexClient` | Invoice semantic search index |
| Depends on | Redis | `IDistributedCache` | Finance summary caching (5-min TTL) |
| Depends on | Service Bus | `JobSubmissionService` | Background job enqueue/dequeue |
| Consumed by | VisualHost PCF | Denormalized fields on `sprk_matter`/`sprk_project` | Native Dataverse chart rendering |
| Consumed by | AI Playbooks | `FinancialCalculationToolHandler`, `InvoiceExtractionToolHandler` | IAiToolHandler implementations (ADR-013) |
| Consumed by | Financials section | `RecordSection` PCF on the Matter and Project main forms | Calls the recalculate route (`FinanceRollupService`) from its Refresh button and when the invoice or budget subgrid changes |

---

## Caching

| Cache | Key Pattern | TTL | Invalidation |
|-------|-------------|-----|-------------|
| Finance summary (Redis, `ITenantCache`) | `tenant:{tenantId}:finance-summary:{matterId}:v2` (Redis stores it under the configured instance prefix, e.g. `spaarke:`) | 5 min (configurable via `FinanceOptions.FinanceSummaryCacheTtlMinutes`) | TTL only (`InvalidateSummaryAsync` has no caller). The summary reads base rows, not the rollup's stored columns, so the rollup path does not invalidate it (task 198). Key version 2 since task 198 |
| Lookup services (IMemoryCache) | By code field | 1 hour | Manual (`ClearCache`) |

Per ADR-009: Redis-first with graceful degradation — cache failures are logged as warnings, never break functionality.

---

## Known Pitfalls

1. **Budget is 1:N, not 1:1**: A matter/project can have multiple `sprk_budget` records across fiscal cycles. Always SUM all records; never use TopCount=1 or FirstOrDefault.

2. **VisibilityState must be deterministic**: The `Invoiced` state is set in handler code, never inferred by AI. This prevents hallucination from bleeding into financial records.

3. **CorrelationId excluded from alternate key**: The SpendSnapshot alternate key intentionally excludes `sprk_correlationid` so re-extraction with new correlation IDs doesn't create duplicate snapshots.

4. **Contextual metadata before vectorization**: A metadata header (`Firm | Matter | Invoice | Date | Total`) must be prepended to each chunk before embedding. Without this, semantic search loses entity context in generic text chunks.

5. **No ServiceClient cast**: since task 198 `FinanceSummaryService` reads through the `IGenericEntityService` members of `IDataverseService` (app-only, the same connection), like the rollup, so it runs on the `SpendWorld` test double (`tests/integration/regression/Ebilling/Issue3832_FinanceSummaryCountedSpendTests.cs`). Endpoint tests still mock `IFinanceSummaryService`.

6. **Spend signals (retired)**: the deterministic-GUID re-evaluation of `sprk_spendsignal` went with `SignalEvaluationService` (task 197); nothing writes spend signals now.

7. **BudgetWarning suppressed when BudgetExceeded fires**: The warning rule explicitly checks `ratio < 1.0m` to avoid double-signaling when budget is exceeded.

---

## Design Decisions

| Decision | Choice | Rationale | ADR |
|----------|--------|-----------|-----|
| Hybrid VisualHost architecture | Denormalized fields + native charts | Avoids PCF lifecycle complexity for read-only visualizations | — |
| Structured output for AI | Action output schema (Dataverse row) run through `IActionRunner` | Prevents hallucinated formats; no C# schema, no by-name playbook (D-52) | ADR-013, ADR-039 |
| Idempotency via alternate keys | BillingEvent + SpendSnapshot composite keys | Safe re-runs without duplicates | — |
| Strategy pattern for signals | `ISignalRule` with 3 implementations | Extensible rule evaluation; new rules without modifying existing | — |
| App-only auth for background jobs | `GraphClientFactory.ForApp()` | No user context in job handlers | ADR-008 |
| Action-driven prompts | Loaded from Dataverse Action rows via `IActionResolver` + the Binding | Prompts travel with solution imports; not hardcoded | ADR-014, ADR-039 |

---

## Constraints

- **MUST**: Reach AI only through `IInvoiceAi` (Action-backed methods through `IActionRunner`; no by-name playbook, no C# output schema) (ADR-013, D-52)
- **MUST**: Set `VisibilityState` deterministically in handler code, never let AI infer it
- **MUST**: SUM all `sprk_budget` records for budget calculations (1:N relationship)
- **MUST NOT**: Log document content, extracted text, or prompts (ADR-015)
- **MUST NOT**: Use global auth middleware; use endpoint filters (ADR-008)
- **MUST**: Extend BFF API, not create separate service (ADR-013)

---

## Related

- [AI-ARCHITECTURE.md](AI-ARCHITECTURE.md) — Structured output platform capability
- [sdap-bff-api-patterns.md](sdap-bff-api-patterns.md) — BFF patterns including job handler pattern
- [sdap-auth-patterns.md](sdap-auth-patterns.md) — Auth patterns (app-only for background jobs)
- [VISUALHOST-ARCHITECTURE.md](VISUALHOST-ARCHITECTURE.md) — VisualHost PCF control

---

*Last Updated: November 22, 2026*
