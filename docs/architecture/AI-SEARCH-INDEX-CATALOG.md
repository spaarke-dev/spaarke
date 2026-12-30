# AI Search Index Catalog — Canonical Source of Truth

> **Status**: Canonical — every Spaarke AI Search index ships against this catalog.
> **Created**: 2026-06-26 (`spaarke-ai-azure-setup-dev-r1` task 002, per FR-01)
> **Authority**: This document supersedes any inline index inventory in `AiSearchOptions.cs`, `AI-EMBEDDING-STRATEGY.md`, `MULTI-CONTAINER-MULTI-INDEX-OPERATOR-RUNBOOK.md`, or individual schema files when they disagree.
> **Companion guide (operator runbook)**: [`docs/guides/ai-search-azure-setup.md`](../guides/ai-search-azure-setup.md) (created by task 003 of this project).

---

## Purpose

Before this catalog existed, Spaarke had **12 indexes across 3 schema directories**, no single doc owning the inventory, and material code-vs-schema-vs-doc drift on 5 of 7 active indexes (see `projects/spaarke-ai-azure-setup-dev-r1/design.md` §Problem Statement). The 2026-06-25 incident that deleted `spaarke-search-dev` exposed this gap. This catalog closes it.

The catalog answers, for any environment (`dev`/`staging`/`prod`/`demo`):

1. Which indexes are active? (8 — listed in §4; was 7 prior to 2026-06-26 reactivation of `spaarke-discovery-index`)
2. What are they named? (env-agnostic per §1)
3. What schema policy must each field follow? (§2)
4. What vector + embedding configuration is canonical? (§3)
5. Which BFF service/endpoint consumes each? (§4 table)
6. Which historical indexes are retired, and what replaces them? (§5)
7. Where else should I read? (§6 cross-links)

---

## 1. Naming Convention

### Two-tier naming rule (binding, per NFR-03 + NFR-10)

Spaarke applies a **two-tier naming policy** that distinguishes top-level Azure resources from sub-resources scoped inside them.

| Tier | Pattern | Env-suffix? | Reason | Examples |
|---|---|---|---|---|
| **Top-level Azure resources** (have global DNS, exist independently) | `spaarke-{component}-{type}-{env}` | ✅ Yes (env-suffixed) | Required for global DNS uniqueness; visible in cost reports, RBAC scopes, RG listings | `spaarke-search-dev`, `spaarke-bff-redis-dev`, `spaarke-bff-prod`, `sprk-platform-prod-kv` |
| **Sub-resources** (scoped inside a top-level; env is implicit in parent) | `spaarke-{content}-{type}` | ❌ No (env-agnostic) | Code stays portable across environments; same name in dev / prod / demo; aligns with Spaarke's documented "build once, deploy anywhere" architecture (`SPAARKE-DEPLOYMENT-GUIDE.md:81`) | `spaarke-records-index`, `spaarke-rag-references`, `spaarke-session-files` |

### Why env-agnostic index names

Decision confirmed 2026-06-25 after explicit owner question. Rationale:

1. **Build-once-deploy-anywhere architecture** — env-suffix on indexes (e.g., `spaarke-records-index-dev` vs `spaarke-records-index-prod`) would force per-env config in BFF code. The same canonical name `spaarke-records-index` exists once per environment, scoped by its parent search service hostname.
2. **Hostname carries the env unambiguously** — `spaarke-search-dev.search.windows.net/indexes/spaarke-records-index` is unambiguous without redundant env tags on the child resource.
3. **Avoids redundancy** in fully-qualified identifiers.

### Canonical name pattern: `spaarke-{content}-{type}`

| Part | Allowed values | Examples |
|---|---|---|
| Prefix | `spaarke-` (mandatory) | — |
| Content | Singular OR plural noun for the conceptual category (plural when the index holds a collection-of-things and that reads naturally) | `records`, `rag`, `insights`, `session`, `files`, `invoices`, `playbook` |
| Type | `index`, `references`, `embeddings`, `files` | — |
| Full name | hyphenated, lowercase | `spaarke-records-index`, `spaarke-rag-references`, `spaarke-session-files` |

**Files index settled as plural** (`spaarke-files-index`, not `spaarke-file-index`) — matches code default in `AiSearchOptions.cs:19` and naming convention examples (`spaarke-rag-references`, `spaarke-session-files`).

### Forbidden patterns

- ❌ `spaarke-{content}-{type}-{env}` on an index name (env-suffix on a sub-resource)
- ❌ Indexes without the `spaarke-` prefix (e.g., `discovery-index`, `playbook-embeddings`, `invoice-index-schema`) — all 5 retired indexes violate this
- ❌ Mixed-case or underscored names — all lowercase, hyphen-separated

---

## 2. Schema Property Policy

### Binding policy (NFR-09)

For every field in every Spaarke AI Search index, the default field flags are:

| Field type | filterable | sortable | facetable | retrievable | searchable | Notes |
|---|---|---|---|---|---|---|
| Scalar `Edm.String` (ID, FK, code) | ✅ | ✅ | ✅ | ✅ | ❌ | IDs/GUIDs don't tokenize meaningfully |
| Scalar `Edm.String` (text content) | ✅ | ❌ | ❌ | ✅ | ✅ | Long text — sort/facet meaningless |
| `Edm.Int32` / `Edm.Double` | ✅ | ✅ | ✅ | ✅ | ❌ | — |
| `Edm.DateTimeOffset` | ✅ | ✅ | ❌ | ✅ | ❌ | Faceting datetime is rarely useful |
| `Collection(Edm.String)` (tags, IDs) | ✅ | ❌ (Azure forbids) | ✅ | ✅ | ❌ or ✅ depending on intent | — |
| `key` field | ✅ (Azure-required) | ❌ (Azure forbids) | ❌ (Azure forbids) | ✅ | ❌ | Azure has hard rules on the key |
| Vector (`Collection(Edm.Single)`) | n/a | n/a | n/a | ❌ (vector data is heavy; not returned in `$select`) | ✅ (enables vector search) | `stored=true` to retain for reranking |
| `ComplexType` / nested | container itself: not flag-aware | — | — | — | — | Apply policy to each leaf field per type |

**Short form**: every scalar field gets `filterable = sortable = facetable = retrievable = true` unless Azure forbids the combination OR the field has a documented JSON-comment override. `searchable = true` ONLY on text-content fields. Vector fields use `retrievable = false` + `stored = true`.

### Rationale

**Azure Search field flags cannot be changed post index creation.** A missing flag requires a full index rebuild + re-ingestion to fix. The cost-of-being-permissive (slightly larger index metadata) is far smaller than the cost-of-being-restrictive (silent zero-result bugs + multi-hour rebuilds).

### Past-bug evidence (FR-17)

The `spaarke-rag-references` index has carried a **writer/reader field-name mismatch** since deployment, confirmed 2026-06-26 by pre-pipeline investigation:

- **PowerShell writers** (`scripts/ai-search/Add-ReferenceToIndex.ps1`) populate the field named `domain` (see schema line 39 above).
- **C# mapper** (`KnowledgeDocumentSchemaMapper.cs:56`) wrote property `DocumentType` → field `documentType`. *(Historical: the mapper and its only consumer, `ReferenceIndexingService`, were removed by unified-access-control-r2 task 163 — the PowerShell scripts are now the index's only writers.)*
- **C# reader** (`ReferenceRetrievalService.cs:309`) filters on `documentType`.
- **Result**: PowerShell-indexed documents are invisible to C# readers; every query returns silent zero results for PS-written docs.

This bug is the canonical example of why the schema property policy + canonical field-name discipline must be machine-verified per deploy. The fix (rename schema field `domain` → `documentType`; update PS writer; C# unchanged) lands in Phase 2 of this project (FR-17 + NFR-08), and the post-deploy invariant verifier (FR-07) will assert canonical field names per index from this catalog forward.

A second class of past bug — `filterable` missing on a frequently-filtered knowledge-index field, causing silent zero results — is the original motivation for the **default-enable-everything-Azure-allows** stance in the table above.

### Override discipline

Any deviation from the default flags in a schema file MUST be commented inline in the JSON with the reason:

```json
{
  "name": "ssn",
  "type": "Edm.String",
  "filterable": false,
  "// retrievable": "false because field contains PII — exclude from $select per ADR-019",
  "retrievable": false
}
```

The post-deploy invariant verifier in `Deploy-AllIndexes.ps1` (FR-07) reads these comment overrides and skips the policy assertion for those fields; un-commented overrides fail the verifier.

---

## 3. Vector + Embedding Configuration

### Canonical configuration (binding, NFR-11 + FR-20)

| Setting | Value | Notes |
|---|---|---|
| **Embedding model** | `text-embedding-3-large` | Azure OpenAI deployment in `spaarke-openai-dev` (and per-env equivalents) |
| **Vector dimensions** | **3072** | 1536-dim vectors are FORBIDDEN in any restored index |
| **Algorithm** | HNSW | — |
| **Distance metric** | cosine | — |
| **HNSW parameters** | `m=4, efConstruction=400, efSearch=500` | Same across all 7 indexes for consistency |
| **Vector field naming** | `contentVector3072` (or `contentVector` legacy) | Suffix `3072` makes dimensionality explicit at field-name level |
| **Vector field flags** | `retrievable=false, stored=true, searchable=true` | Vector data is heavy; not returned in `$select`; retained for reranking |
| **Vector profile naming** | `{index-content}-vector-profile-3072` | Examples: `rag-references-vector-profile-3072`, `session-files-vector-profile-3072` |
| **HNSW algorithm naming** | `hnsw-{index-content}-3072` | Examples: `hnsw-rag-references-3072`, `hnsw-session-files-3072` |

### BFF appsettings dimensionality match (NFR-11 + FR-20)

The BFF embedding client MUST be configured for `text-embedding-3-large`. If `appsettings.template.json` or `appsettings.json` declares `text-embedding-3-small` (1536-dim), every embedding-generating ingestion will fail at upsert time with Azure Search `400 Bad Request: vector dimension mismatch`.

**Authoritative key**: `appsettings.template.json` → `EmbeddingModelName: "text-embedding-3-large"` (FR-20 fix on `appsettings.template.json:248`, 2026-06-26 audit).

Cross-refs:
- **NFR-11** — All 7 schemas use `text-embedding-3-large` (3072 dim); BFF appsettings MUST match.
- **FR-20** — Reconciles embedding-model name across spec, schemas, and BFF appsettings to the single canonical value.

### Why 3072-dim is canonical (not 1536)

The 3072-dim `text-embedding-3-large` model provides materially better retrieval quality on long-form legal text than the 1536-dim `text-embedding-3-small` model. The cost delta (~$0.13 vs $0.02 per 1M tokens) is negligible against the volume of Spaarke's embedding workload. Schema property cost is identical (3072 floats vs 1536 floats — both store as `Collection(Edm.Single)`).

Rolling back to 1536-dim would require: (a) re-deploying the OpenAI `text-embedding-3-small` deployment, (b) rewriting all 7 schema vector dimensions, (c) re-ingesting all data. Architectural rollback is **NOT recommended**; this catalog is authoritative.

---

## 4. Active Index Catalog (7 indexes)

> `spaarke-playbook-embeddings` (former #7) was RETIRED by `spaarke-ai-architecture-redesign-r1` task 035 / FR-P2-06 — the dispatcher stack it fed was deleted (ADR-039: the agent-turn loop dispatches from projected Bindings, no vector classifier). Schema file, indexing jobs, trigger endpoint, and ingestion script are deleted from the repo; delete the live Azure index during the P4 sweep.

| # | Canonical name | Purpose | Schema file | Scope (filter dimensions) | Ingestion source | Consumers (services + endpoints) | Post-deploy invariants |
|---|---|---|---|---|---|---|---|
> 🔴 **`tenantId` is NOT the customer boundary** (added 2026-09-28, D-12 §3). Every index below lists
> `tenantId` among its filter dimensions. Under **Model 1 every customer presents the same `tenantId`**
> (Spaarke's), so that filter **cannot separate customers** — and its tests pass anyway. Customer separation
> is the **dedicated per-customer AI Search service** (D-12 §3: AI Search is the highest-value dedication
> case after Dataverse, because it holds indexed document text and embeddings). The `tenantId` filter is
> retained as **belt-and-braces** and still separates Entra tenants under Model 2. ⚠️ Note row 3
> (`spaarke-rag-references`) uses the literal `tenantId = "system"` for genuinely cross-customer reference
> content — that is deliberate and remains correct, because the content is not customer data.

| 1 | **spaarke-files-index** | SPE document chunks (512-token / 2048-char chunks for fine-grained retrieval); replaces retired `spaarke-knowledge-index-v2`; T3 matter-scoped + universal ingest per D-P7 | `infrastructure/ai-search/spaarke-files-index.json` | `tenantId` + `privilege_group_ids` + `organizations` + `people` (party names, see "Party names on the files index" below) | `RagIndexingPipeline` (knowledge tier), `FilesIndexIngestDocumentSource`, `FileIndexingService` | `RagService` T3, `FilesIndexIngestDocumentSource`, AssistantQuery endpoints, `KnowledgeBaseEndpoints` | Key field present; vector fields `contentVector3072` + `documentVector3072` are 3072-dim HNSW cosine; `tenantId` + `privilege_group_ids` filterable; `organizations` + `people` are `Collection(Edm.String)`, filterable + searchable + facetable |
| 1b | **spaarke-discovery-index** *(renamed from `discovery-index` per FR-14)* | SPE document chunks (1024-token / 4096-char chunks — 2× larger than `spaarke-files-index` for broader-context retrieval). Reactivated 2026-06-26 after spaarke-ai-azure-setup-dev-r1 task 031 audit — the 2026-06-25 retirement was wrong; runtime audit found `RagIndexingPipeline` writes to BOTH indexes in parallel, `RagService.GetIndexHealthAsync` queries BOTH (the `EnsureKnownIndex` admin list/delete path was removed by unified-access-control-r2 task 163) | `infrastructure/ai-search/spaarke-discovery-index.json` | `tenantId` + `privilege_group_ids` | `RagIndexingPipeline` (discovery tier — `DiscoveryChunkingOptions`); chunk IDs suffixed `_d` | `RagService.GetIndexHealthAsync` (DiscoveryDocCount + DiscoveryIndexName fields on `KnowledgeIndexHealth` record), `KnowledgeBaseEndpoints` health surface (exposed as `DiscoveryDocCount` + `DiscoveryIndexName` on `KnowledgeIndexHealthResult`) | Key field present; vector fields `contentVector3072` + `documentVector3072` are 3072-dim HNSW cosine; `tenantId` + `privilege_group_ids` filterable; semantic config = `discovery-semantic-config`; vector profile = `discovery-vector-profile-3072` |
| 2 | **spaarke-records-index** | Dataverse record matching (matter / project / invoice / account) | `infrastructure/ai-search/spaarke-records-index.json` | `tenantId` (added Phase 2 per FR-12) + `recordType` + `dataverseEntityName` | `Sync-RecordsToIndex.ps1`, `DataverseIndexSyncService`, `RecordSyncJob` | `RecordSearchService` → `Api/Ai/RecordSearchEndpoints`, `SemanticSearchControl` PCF | Key field present; `tenantId` field exists + filterable + populated; `contentVector` is 3072-dim HNSW cosine; `recordType` + `dataverseRecordId` + `dataverseEntityName` filterable; `privilege_group_ids` filterable |
| 3 | **spaarke-rag-references** | Golden reference docs (clause libraries, terminology, KNW-*.md content) | `infrastructure/ai-search/spaarke-rag-references.json` | `tenantId` (`"system"` for shared) + `documentType` (renamed from `domain` per FR-17) | `Add-ReferenceToIndex.ps1`, `Index-AllReferences.ps1` (the only writers — the BFF's `ReferenceIndexingService` was removed by unified-access-control-r2 task 163) | `ReferenceRetrievalService`, `RagService` T4 | Key field present; canonical field name is `documentType` (NOT `domain`); `contentVector3072` is 3072-dim HNSW cosine; `tenantId` + `documentType` + `knowledgeSourceId` filterable; semantic config references `documentType` |
| 4 | **spaarke-insights-index** | Derived intelligence (Observations + Precedents) | `infrastructure/ai-search/spaarke-insights-index.json` (consolidated from `infra/insights/schemas/spaarke-insights-index.index.json` per FR-11) | `tenantId` + `scope.{matterId, entityType, entityId}` + `artifactType` | `ObservationIndexUpserter`, `PrecedentProjectionSync` | `Api/Insights/InsightsSearchEndpoint`, `InsightsAssistantEndpoint`, `IndexRetrieveNode` | Key field present; vector field is 3072-dim HNSW cosine; `tenantId` + scope fields filterable; `artifactType` filterable + facetable |
| 5 | **spaarke-session-files** | Chat session uploads (transient) — ADR-014 strict isolation per session | `infrastructure/ai-search/spaarke-session-files.json` | `tenantId` + `sessionId` (strict pair-filter required on every query) | `FileIndexingService`, `PostUploadIndexingEnqueuer`; cleanup: `SessionFilesCleanupJob` | `RecallSessionFileHandler`, `RagService` T2, `R5SummarizeTelemetry` | Key field present; `tenantId` AND `sessionId` BOTH filterable (canonical invariant per `deploy-session-files-index.ps1` lines 209-215); `contentVector3072` + `documentVector3072` are 3072-dim HNSW cosine |
| 6 | **spaarke-invoices-index** *(renamed from `spaarke-invoices-dev` per FR-10)* | Invoice semantic search and filtering (Financial Intelligence MVP; eBilling R1 FR-43). **One document per invoice, id = the `sprk_invoice` id, built from structured records** (the invoice row and its `sprk_billingevent` lines: firm, core record type / id / name, timekeepers, UTBMS task / activity / expense codes, billed and approved totals, `statuscode`, billing period, narratives in `content`), not from document text. The invoice PDF follows the standard document pipeline into the files index; a submission is never indexed. | `infrastructure/ai-search/spaarke-invoices-index.json` (renamed from `invoice-index-schema.json` per FR-10; eBilling fields added by task 152, additive) | `tenantId` (= `AzureAd:TenantId`, the value `InvoiceSearchService` filters on) + `invoiceId` + `matterId` + `projectId` + firm (`vendorOrgId`) + core record (`coreRecordType` / `coreRecordId`) | `InvoiceIndexingJobHandler` (job type `InvoiceIndexing`, ADR-004), from structured records via `InvoiceIndexDocument`. **Producers:** the acceptance (`InvoiceSubmissionAfterSteps`, change `accepted`; not for an automatic rejection) and every successful lifecycle move (`InvoiceLifecycleService`, change `v{replaced row version}`, which covers approval). Idempotency key `invoice-index-{invoiceId:N}-{change}`: a status change is never deduplicated away | `InvoiceSearchService` (`GET /api/finance/invoices/search`), `IInvoiceAi` facade, Financial Intelligence R1 endpoints | Key field present; index `name` field MUST be `spaarke-invoices-index` (NOT `spaarke-invoices-dev`); vector field is 3072-dim HNSW cosine; `tenantId` + scope IDs filterable; `vendorOrgId`, `coreRecordType`, `coreRecordId`, `timekeeperIds`, `taskCodes`, `activityCodes`, `expenseCodes`, `statusCode` filterable (the collections also facetable) |

### Party names on the files index (spaarke-ai-platform-consolidation-r1 task 041, FR-19)

`spaarke-files-index` carries two additive `Collection(Edm.String)` fields, named as in `spaarke-records-index`, so precedent search can filter documents by counterparty:

| Field | Source column | Flags |
|---|---|---|
| `organizations` | `sprk_document.sprk_extractorganization` | filterable, searchable (`standard.lucene`), facetable, retrievable; not sortable (Azure forbids it on collections: `// override-sortable` comment in the schema) |
| `people` | `sprk_document.sprk_extractpeople` | same |

- **Writer.** `FileIndexingService` reads the two columns once per document (app-only, the row's own `sprk_document` retrieve of those two columns) and stamps every chunk with the names (`ProfilePartyNames` splits the stored text on commas, semicolons and line breaks, or reads a JSON array of strings; trimmed, repeats ignored by case, spelling kept). The columns are written by the Document Profiler Action (ACT-011) via `DocumentProfileOutputMapper`.
- **States.** Names read: the list. Row read, columns null or blank: an **empty list, written** (the index write is merge-or-upload, so omitting would keep names a previous profile left). No document id, no row, or the read failed: the fields are **omitted** (null) and the chunks keep what an earlier index wrote; indexing never fails because of the read.
- **Other writers** (`RagIndexingPipeline` discovery and session-files chunks, `POST /api/ai/rag/index`) leave the properties null, so their writes are unchanged and the indexes that lack the fields are not sent them.
- **Filter.** Equality on a collection is exact and case-sensitive: `organizations/any(o: o eq 'Alpha Technologies Inc.')`. Full-text on the field is tokenized.
- **Limits.** A name that itself holds a comma (`Acme, Inc.`) is stored as two entries; the profile cannot tell it from two names. Names are index content only and are never logged (ADR-015).
- **Deploy order: schema first, then the BFF.** The change is additive (no existing field changes, so no rebuild), but a document write that names a field the live index lacks is rejected (`400`), and the writer sends both fields (an empty list when the profile found none) on every document that has a row. Deploy the index schema (dev: uac-r2, with the owner's go; consolidation-r1 task 044 checks the filter on dev) before the BFF build that carries this writer. Chunks indexed before the deploy have no names until the document is re-indexed.

### Party names on the records index (spaarke-ai-platform-consolidation-r1 task 042, FR-20)

`spaarke-records-index` already declares `organizations` and `people` (`Collection(Edm.String)`); no schema change. `RecordSyncJob` (the one writer; the admin re-sync `DataverseIndexSyncService` maps through it) fills them from each record's party lookups. **People** are `contact` rows only; **organizations** are `sprk_organization` rows only; `account` is not used.

| Record type | `people` | `organizations` |
|---|---|---|
| `sprk_matter`, `sprk_project` | `sprk_assignedattorney1`, `sprk_assignedattorney2`, `sprk_assignedparalegal1`, `sprk_assignedparalegal2`, `sprk_assignedtointernal`, `sprk_assignedtoexternal` | `sprk_assignedlawfirm1`, `sprk_assignedlawfirm2`, `sprk_billingfirm`, `sprk_billingresponsible` |
| `sprk_invoice` | empty (`sprk_createdbyperson` is a systemuser) | `sprk_vendororg` |
| `contact` | empty | `sprk_organization` (`parentcustomerid` is ignored) |
| `account` | empty | empty |

- **Source of the names.** The lookup's formatted-value annotation (`_<column>_value@OData.Community.Display.V1.FormattedValue`) in the same page response: the select adds the `_<column>_value` columns, no `$expand`, no request per record, page size unchanged (200). Both readers send `Prefer: odata.include-annotations=OData.Community.Display.V1.FormattedValue` (`RecordSyncJob.FormattedValuePreference`); without it the admin re-sync would write empty lists and a MergeOrUpload would wipe the names.
- **States.** A set lookup with a name: the name. An empty lookup, or a lookup the response carries no name for: nothing added; the record is still indexed with empty lists. Names are trimmed and repeats (ignoring case) kept once, first spelling wins (the `ProfilePartyNames` rule); a name holding a comma is kept whole.
- **Left out on purpose.** `sprk_assignedoutsidecounsel` is not in the `SpaarkeMaster` solution files, and selecting a column that does not exist fails the whole page, so it is not read. Matter and project have no billing-contact column (`sprk_billingresponsible` targets `sprk_organization`).
- **Backfill.** The sync is watermark-based, so existing rows get names when their record next changes; a full admin re-sync (`BulkSyncAsync`) on dev backfills them (an owner-go action through uac-r2).
- ADR-015: names are index content only and are never logged.

### Write-time routing: the index follows the content type (FR-40, #2502)

Binding since `field-mapping-server-write-path-r1` task 041:

1. The server picks the index for each content type from settings: SPE document chunks → `AiSearch:KnowledgeIndexName` (`spaarke-files-index`; discovery-tier chunks → `DiscoveryIndexName`), chat session files → `SessionFilesIndexName`, invoices → the invoice handler's index, and so on (the table above). No request field, record column or business-unit column changes it.
2. `FileIndexingService` takes no index argument: it passes none to `RagService`, so SPE document chunks land in the tenant default, the files index (`ISearchIndexNameResolver.GetDefaultIndexName()`). `RagService.IndexDocumentsBatchAsync` is the seam that still takes an optional index (`null` means the tenant default). Session files, discovery and invoices already follow rule 1.
3. `sprk_document.sprk_searchindexname` stays the **stamp** of where the file landed. It is written only by the indexing pipeline, app-only, and always equals the index actually written. `VisualizationService`, `RelocatedFileIndexing` and `DocumentContainerRelocator` read it, so it must be true.
4. Record columns `sprk_ai_search_index` / `sprk_searchindexname` on the six search-indexed tables: **no server writer**, **no client writer** (client values are dropped, `DATAVERSE-WRITE-PATH-ARCHITECTURE.md` I-5), **no reader on the indexing path**. Existing values stay; nothing is backfilled or cleared.

Search time is separate: a search route may still name an index, and one outside `AiSearch:AllowedIndexes` is refused `400 INDEX_NOT_ALLOWED`.

### Index restoration matrix (dev rebuild — `spaarke-ai-azure-setup-dev-r1` Phase 5)

| # | Index | Restoration strategy | Ingestion script | Notes |
|---|---|---|---|---|
| 1 | `spaarke-files-index` | Schema only | (deferred) | Re-ingest deferred per owner |
| 1b | `spaarke-discovery-index` | Schema only | (runtime — `RagIndexingPipeline` writes in parallel with files-index) | Re-ingest deferred per owner; populated automatically when files-index ingest runs |
| 2 | `spaarke-records-index` | Schema + data | `Sync-RecordsToIndex.ps1` | New `tenantId` field populated |
| 3 | `spaarke-rag-references` | Schema + data | `Index-AllReferences.ps1` | All KNW-*.md golden refs |
| 4 | `spaarke-insights-index` | Schema + Precedent data | `PrecedentProjectionSync`; Observations re-projected | Observation history loss accepted; re-project from event history |
| 5 | `spaarke-session-files` | Schema only | n/a | Sessions are transient by design |
| 6 | `spaarke-invoices-index` | Schema only | (deferred) | Was empty pre-deletion; MVP not in active testing. eBilling R1 task 152 adds fields only (no existing field's flags change), so `Deploy-AllIndexes.ps1` updates the live index in place; documents come from `InvoiceIndexingJobHandler` as invoices are accepted and move. |

### Deploy procedure

Indexes are deployed via the **single canonical deployer** `scripts/ai-search/Deploy-AllIndexes.ps1` (FR-07). The script is catalog-driven, supports `-DryRun` + `-VerifyOnly` + `-Indexes <subset>`, and runs the post-deploy invariant verifier per index that asserts the values in the **Post-deploy invariants** column above. Bicep deployment is retained for the Insights index only (`infra/insights/modules/search-index.bicep`); the other 7 indexes are PowerShell-deployed.

Full operator procedure: [`docs/guides/ai-search-azure-setup.md`](../guides/ai-search-azure-setup.md) (task 003 of this project).

---

## 5. Retired Indexes Appendix

These 4 indexes were deployed historically; they are **retired** as of this catalog publication. Do not recreate them. Any code, script, or doc still referencing them as live targets is a defect (the comprehensive FR-13 grep audit covers this scope across BFF + frontend + `.claude/` paths).

| Name | Last seen | Why retired | Replacement |
|---|---|---|---|
| `spaarke-knowledge-index-v2` | Deleted 2026-06-25 | Owner: "moved on from v2"; functionality moved to D-P7 universal ingest via `spaarke-files-index`. Five-generation drift created config + code + schema mismatch. | `spaarke-files-index` |
| `spaarke-knowledge-shared` | Live in `appsettings.json:122` until FR-14; planned retirement | R3 task 002 was supposed to remove this reference; the C# default in `AnalysisOptions.cs:69` had moved to v2, but the appsettings override survived. FR-14 removes the dangling reference. | `spaarke-files-index` |
| `spaarke-knowledge-index` (v1) | Deleted pre-2026-06-25 (PPI-036) | Superseded by `spaarke-knowledge-index-v2` (which is now itself superseded). | `spaarke-files-index` |
| `knowledge-index` | Only ever in `infrastructure/ai-search/_archive/`; never deployed | Early AIPL-016 design draft; never made it to production. | (none) |

### Previously-listed-as-retired (reactivated 2026-06-26)

| Name | Why initially marked retired | Why reactivated | Reactivation evidence |
|---|---|---|---|
| `discovery-index` → renamed to **`spaarke-discovery-index`** (now §4 entry 1b) | 2026-06-25 audit said "Provisioned by AIPL-016 but never wired into runtime; no live writer or query path found" | Audit was incorrect. `spaarke-ai-azure-setup-dev-r1` task 031 runtime inspection found the dual-index code path is LIVE: `RagIndexingPipeline.IndexDocumentAsync` writes to both `KnowledgeIndex` AND `DiscoveryIndex` (1024-token chunks); `RagService.GetIndexHealthAsync` queries BOTH for doc counts; `EnsureKnownIndex` accepts BOTH names; `KnowledgeIndexHealth` record exposes BOTH names on the BuilderAdmin API surface. | `src/server/api/Sprk.Bff.Api/Services/Ai/RagIndexingPipeline.cs:60-72` (DiscoveryChunkingOptions: 4096 char + 400 overlap); `RagService.cs:855-881` (GetIndexHealthAsync); `IRagService.cs:226-231` (KnowledgeIndexHealth record); `KnowledgeBaseEndpoints.cs:130-141, 575` (health surface) |

### Why these stay retired (NFR-05 + binding MUST rule)

The MUST rules in `spec.md` explicitly forbid restoring any retired index. The retired-index appendix is the canonical reference for code-review gates and the `Deploy-AllIndexes.ps1` post-deploy verifier — neither will accept a deploy that creates one of these names.

### How to verify

```bash
# Grep across BFF code, frontend code, and .claude/ — should return zero hits as live values
# (.claude/FAILURE-MODES.md AP-2 historical reference is the only acceptable hit)
grep -r "spaarke-knowledge-index-v2\|discovery-index\|spaarke-knowledge-shared" src/ .claude/

# Index list query against any environment — should return exactly the 7 active names from §4
az search indexes list -g spe-infrastructure-westus2 --service-name spaarke-search-dev --query "[].name" -o tsv
```

---

## 6. Cross-Links

This catalog is the canonical inventory. Related documents that consume or are consumed by it:

### Operational

- [`docs/guides/ai-search-azure-setup.md`](../guides/ai-search-azure-setup.md) — Operator runbook for setting up AI Search in any environment (task 003 of this project). Step-by-step procedure: provision service → set KV secret → run `Deploy-AllIndexes.ps1` → verify.
- [`docs/guides/AI-EMBEDDING-STRATEGY.md`](../guides/AI-EMBEDDING-STRATEGY.md) — Embedding-model and chunking strategy. Lines 63–69 (stale index inventory) are replaced per FR-04 by a one-line reference back to this catalog.
- [`docs/guides/MULTI-CONTAINER-MULTI-INDEX-OPERATOR-RUNBOOK.md`](../guides/MULTI-CONTAINER-MULTI-INDEX-OPERATOR-RUNBOOK.md) — Multi-container BU operator runbook. BU value table at lines 67–68 is updated per FR-04 to use canonical names from this catalog.
- [`docs/guides/RAG-CONFIGURATION.md`](../guides/RAG-CONFIGURATION.md) — RAG configuration and tuning knobs. Index references should resolve against this catalog.

### Architecture

- [`docs/architecture/AI-ARCHITECTURE.md`](AI-ARCHITECTURE.md) — Updated by FR-03 / task 004 with the per-index consumer map (single greppable table); links here for canonical index definitions.
- [`docs/architecture/rag-architecture.md`](rag-architecture.md) — RAG architecture; updated by FR-04 / task 005 to replace the dual-index narrative with the current 7-index landscape and cross-link here.
- [`docs/architecture/INSIGHTS-ENGINE-ARCHITECTURE.md`](INSIGHTS-ENGINE-ARCHITECTURE.md) — Insights engine architecture; consumer of `spaarke-insights-index` (catalog entry #4). Bicep deployment path retained for this index per FR-11 + Resolved Question.

### Project context

- [`projects/spaarke-ai-azure-setup-dev-r1/spec.md`](../../projects/spaarke-ai-azure-setup-dev-r1/spec.md) — FR-01 acceptance criteria; this catalog is the FR-01 deliverable.
- [`projects/spaarke-ai-azure-setup-dev-r1/design.md`](../../projects/spaarke-ai-azure-setup-dev-r1/design.md) — Design rationale + §Active Index Catalog seed table + §Schema Property Policy seed + §Retired Indexes seed.

---

*Catalog v1.0 — created 2026-06-26 (`spaarke-ai-azure-setup-dev-r1` task 002 per FR-01). Updated atomically when indexes are added, retired, or renamed; renames follow NFR-07 atomic-PR discipline.*
