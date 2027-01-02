# AI Azure Resources

> **Last Updated**: 2026-10-06
> **Last Reviewed**: 2026-10-06
> **Reviewed By**: customer-provisioning-orchestration-r1 (task 246 — Content Safety sections corrected; earlier: spaarke-ai-platform-unification-r2 AIPU2-003)
> **Status**: Current — Content Safety is keyless (managed identity); shared dev serves it from `spaarke-openai-dev`
> **Purpose**: Quick reference for AI-related Azure resource IDs and configuration.
> **Secrets**: Actual secrets stored in `config/ai-config.local.json` (gitignored)
> **Verified**: AI Search & Visualization Module (2026-01-12), RAG Pipeline R1 (2026-01-16), Semantic Search R1 (2026-01-20), Config keys re-verified (2026-04-05), Content Safety re-verified against Azure + BFF app settings (2026-10-06)

---

## Quick Reference - All Endpoints

| Service | Endpoint |
|---------|----------|
| Azure OpenAI | `https://spaarke-openai-dev.openai.azure.com/` |
| Document Intelligence | `https://westus2.api.cognitive.microsoft.com/` |
| Azure AI Search | `https://spaarke-search-dev.search.windows.net/` |
| Azure AI Content Safety | `https://spaarke-openai-dev.cognitiveservices.azure.com/` (served by the multi-service AIServices account) |
| AI Foundry Studio | [Portal Link](https://ai.azure.com) |

---

## Azure OpenAI Service

| Property | Value |
|----------|-------|
| **Resource Name** | `spaarke-openai-dev` |
| **Resource Group** | `spe-infrastructure-westus2` |
| **Region** | West US 2 |
| **SKU** | S0 (Standard) |
| **Endpoint** | `https://spaarke-openai-dev.openai.azure.com/` |
| **Resource ID** | `/subscriptions/484bc857-3802-427f-9ea5-ca47b43db0f0/resourceGroups/spe-infrastructure-westus2/providers/Microsoft.CognitiveServices/accounts/spaarke-openai-dev` |

### Model Deployments

| Deployment Name | Model | Version | Capacity | Purpose |
|-----------------|-------|---------|----------|---------|
| `gpt-4o` | gpt-4o | 2024-08-06 | 150K TPM | Complex reasoning, document analysis, scope generation, default fallback |
| `gpt-4o-mini` | gpt-4o-mini | 2024-07-18 | 200K TPM | General-purpose classification, tool handlers, summarization, explanation |
| `spaarke-gpt4o-mini` | gpt-4o-mini | 2024-07-18 | 30K TPM | Layer 2 classification workloads: capability routing, safety pre-checks, feedback triage, session summarization (~4K token inputs) — isolated from general mini usage per Microsoft workload-mixing guidance |
| `text-embedding-3-small` | text-embedding-3-small | 1 | 120K TPM | Vector embeddings (legacy 1536 dims) - **DEPRECATED** |
| `text-embedding-3-large` | text-embedding-3-large | 1 | 350K TPM | Vector embeddings for RAG (3072 dims) - **PRIMARY** |

**MIGRATION COMPLETE (2026-01-12)**: All RAG documents migrated to 3072-dim vectors via `text-embedding-3-large`. The 1536-dim fields remain for backward compatibility but new indexing uses 3072-dim exclusively.

**R2 DEPLOYMENT (2026-05-17, AIPU2-004)**: `spaarke-gpt4o-mini` added as a dedicated Layer 2 classification deployment. Isolated from the general `gpt-4o-mini` deployment to prevent workload mixing and enable independent TPM accounting for classification traffic.

### Create spaarke-gpt4o-mini Deployment (AIPU2-004)

```bash
az cognitiveservices account deployment create \
  --name spaarke-openai-dev \
  --resource-group spe-infrastructure-westus2 \
  --deployment-name spaarke-gpt4o-mini \
  --model-name gpt-4o-mini \
  --model-version "2024-07-18" \
  --model-format OpenAI \
  --sku-capacity 30 \
  --sku-name Standard
```

### Create text-embedding-3-large Deployment

```bash
az cognitiveservices account deployment create \
  --name spaarke-openai-dev \
  --resource-group spe-infrastructure-westus2 \
  --deployment-name text-embedding-3-large \
  --model-name text-embedding-3-large \
  --model-version "1" \
  --model-format OpenAI \
  --sku-capacity 120 \
  --sku-name Standard
```

### Rate Limits

| Limit Type | Value |
|------------|-------|
| Requests per minute | 100 |
| Tokens per minute (gpt-4o) | 150,000 |
| Tokens per minute (gpt-4o-mini) | 200,000 |
| Tokens per minute (spaarke-gpt4o-mini) | 30,000 — classification workload only |

---

## Key Vault Secrets

Secrets are stored in Key Vault: `spaarke-spekvcert` (SharePointEmbedded resource group)

| Secret Name | Description | Last Updated |
|-------------|-------------|--------------|
| `ai-openai-endpoint` | Azure OpenAI endpoint URL | 2025-12-09 |
| `ai-openai-key` | Azure OpenAI API key (Key1) | 2025-12-09 |
| `ai-docintel-endpoint` | Document Intelligence endpoint URL | 2025-12-09 |
| `ai-docintel-key` | Document Intelligence API key (Key1) | 2025-12-09 |
| `rag-api-key` | RAG indexing API key for `/api/ai/rag/enqueue-indexing` | 2026-01-17 |
| `servicebus-connection-string` | Azure Service Bus connection string | 2026-01-17 |

No Content Safety key is stored in this vault (checked 2026-10-06: no secret whose name contains `ContentSafety`). The BFF calls Content Safety with its managed identity — see [Azure AI Content Safety](#azure-ai-content-safety).

### Key Vault Access

The App Service (`spe-api-dev-67e2xz`) needs `Key Vault Secrets User` role to access these secrets.

---

## App Service Configuration

Settings configured in `spe-api-dev-67e2xz`. The BFF binds `DocumentIntelligenceOptions` from the configuration section `DocumentIntelligence` (see `src/server/api/Sprk.Bff.Api/Configuration/DocumentIntelligenceOptions.cs`: `public const string SectionName = "DocumentIntelligence";`). App Service environment variables use `__` as the hierarchy separator:

| Setting | Value | Notes |
|---------|-------|-------|
| `DocumentIntelligence__Enabled` | `true` | Master switch for AI features |
| `DocumentIntelligence__OpenAiEndpoint` | `https://spaarke-openai-dev.openai.azure.com/` | Can use Key Vault reference |
| `DocumentIntelligence__OpenAiKey` | (configured) | Should use Key Vault reference in production |
| `DocumentIntelligence__SummarizeModel` | `gpt-4o-mini` | Deployment name, not model name |
| `DocumentIntelligence__DocIntelEndpoint` | `https://westus2.api.cognitive.microsoft.com/` | Document Intelligence endpoint |
| `DocumentIntelligence__DocIntelKey` | (configured) | Should use Key Vault reference in production |

### Key Vault Reference Format (Production)

```
DocumentIntelligence__OpenAiEndpoint=@Microsoft.KeyVault(SecretUri=https://spaarke-spekvcert.vault.azure.net/secrets/ai-openai-endpoint/)
DocumentIntelligence__OpenAiKey=@Microsoft.KeyVault(SecretUri=https://spaarke-spekvcert.vault.azure.net/secrets/ai-openai-key/)
DocumentIntelligence__DocIntelEndpoint=@Microsoft.KeyVault(SecretUri=https://spaarke-spekvcert.vault.azure.net/secrets/ai-docintel-endpoint/)
DocumentIntelligence__DocIntelKey=@Microsoft.KeyVault(SecretUri=https://spaarke-spekvcert.vault.azure.net/secrets/ai-docintel-key/)
```

---

## Azure CLI Commands

### View OpenAI Resource
```bash
az cognitiveservices account show \
  --name spaarke-openai-dev \
  --resource-group spe-infrastructure-westus2
```

### List Model Deployments
```bash
az cognitiveservices account deployment list \
  --name spaarke-openai-dev \
  --resource-group spe-infrastructure-westus2 \
  -o table
```

### Get API Keys
```bash
az cognitiveservices account keys list \
  --name spaarke-openai-dev \
  --resource-group spe-infrastructure-westus2
```

### Rotate API Key
```bash
az cognitiveservices account keys regenerate \
  --name spaarke-openai-dev \
  --resource-group spe-infrastructure-westus2 \
  --key-name key1
```

---

## Azure AI Content Safety

> **Added**: 2026-05-17 — AIPU2-003 (Spaarke AI Platform Unification R2)
> **Corrected**: 2026-10-06 — task 246 (customer-provisioning-orchestration-r1). Superseded: the dedicated `spaarke-contentsafety-dev` account, the `ContentSafety--ApiKey` Key Vault secret, and the `AiSafety__Enabled` / `AiSafety__Endpoint` / `AiSafety__ApiKey` / `AiSafety__PromptShieldsApiVersion` / `AiSafety__GroundednessApiVersion` app settings this section used to list. None of them exist: there is no such Azure resource or secret, and no BFF code reads those keys.
> **Purpose**: Safety perimeter for AI inputs and outputs — Prompt Shields (jailbreak + indirect attack detection) and Groundedness Detection (RAG answer validation).

### Shared dev

Shared dev has **no dedicated Content Safety account**. Content Safety is served by the multi-service AIServices account `spaarke-openai-dev` (the same account as [Azure OpenAI](#azure-openai-service)).

| Property | Value |
|----------|-------|
| **Resource Name** | `spaarke-openai-dev` (kind `AIServices`) |
| **Resource Group** | `spe-infrastructure-westus2` |
| **Region** | East US (as Azure reports it, 2026-10-06; the resource group name says westus2) |
| **SKU** | S0 (Standard) |
| **Endpoint** | `https://spaarke-openai-dev.cognitiveservices.azure.com/` |
| **Auth** | Managed identity (Microsoft Entra). No API key is stored or configured. |
| **Required role** | **Cognitive Services User** for the BFF identity. "Cognitive Services OpenAI User" does NOT cover Content Safety dataActions. |
| **Verify Script** | `scripts/Verify-ContentSafetyResource.ps1` |

### Customer stamps

Each customer stamp has its own account, deployed by `infrastructure/bicep/customer.bicep` through `infrastructure/bicep/modules/content-safety.bicep` (task 246):

| Property | Value |
|----------|-------|
| **Resource Name** | `sprk-{customer}-{env}-contentsafety` (kind `ContentSafety`; also its custom subdomain) |
| **Resource Group** | The stamp resource group |
| **Region** | `contentSafetyLocation` parameter (default `westus` — must offer Prompt Shields and Groundedness Detection; `westus2` has no Groundedness) |
| **Auth** | Local (key) auth **disabled**. The stamp's user-assigned managed identity holds **Cognitive Services User**. |
| **Endpoint wiring** | `customer.bicep` sets `AiSafety__ContentSafety__Endpoint`; provisioning handler H4b re-applies it from H2a's `contentSafetyEndpoint` output. |
| **Key** | None. No customer vault holds a Content Safety key; the manifest secret `ContentSafety-ApiKey` was removed. |

### API Capabilities

| API | Endpoint Path | API Version | Status |
|-----|--------------|-------------|--------|
| Prompt Shields | `/contentsafety/text:shieldPrompt` | `2024-09-01` | Verified |
| Groundedness Detection | `/contentsafety/text:detectGroundedness` | `2024-09-15-preview` | Verified |

The API versions are constants in `PromptShieldService.cs` and `GroundednessCheckService.cs`, not configuration.

**Prompt Shields** detects two attack classes:
- `userPromptAttack` — direct jailbreak attempts in the user turn
- `documentAttack` — indirect prompt injection embedded in retrieved documents (RAG poisoning)

**Groundedness Detection** validates whether an AI-generated answer is supported by the provided grounding sources. Used by the R2 retroactive annotation pipeline to flag ungrounded citations before they are streamed to the client.

### Regional Requirement

Prompt Shields and Groundedness Detection are regional. Confirm both are offered in a region before placing an account there. Per the [region table](https://learn.microsoft.com/azure/ai-services/content-safety/region-availability) (updated 2026-09-18) the US regions with both are westus, eastus, eastus2 and canadaeast — not westus2. Customer stamps therefore default `contentSafetyLocation` to `westus`; shared dev's account is in eastus.

### App Service Configuration

The BFF reads these keys (code: `Infrastructure/DI/AiSafetyModule.cs`, `Services/Ai/Safety/ContentSafetyAuthHandler.cs`, `Services/Ai/Safety/PromptShieldService.cs`, `Services/Ai/Chat/Middleware/PromptShieldChatMiddleware.cs`). Values on the shared dev BFF `spaarke-bff-dev` (RG `rg-spaarke-dev`) as of 2026-10-06:

| Setting | Value | Notes |
|---------|-------|-------|
| `AiSafety__ContentSafety__Endpoint` | `https://spaarke-openai-dev.cognitiveservices.azure.com/` | **Required** outside Development/Testing: the BFF refuses to start without it. There is no default. |
| `AiSafety__ContentSafety__ManagedIdentity__Enabled` | `true` | Bearer-token auth with the BFF's managed identity. |
| `AiSafety__PromptShield__ChatPipelineEnabled` | `true` | Turns on the pre-LLM Prompt Shield scan in the chat pipeline (template default `false`). |

Optional: `AiSafety__PromptShield__TimeoutMs` (time limit in milliseconds of a Prompt Shield check that is one call; default `2000`; a whole number from `2000` to `10000`, any other value is not used). No API key setting is present. `AiSafety__ContentSafety__ApiKey` is for local development only. Do not set it in a deployed environment: when it is non-empty and managed identity is not enabled, the BFF sends the key instead of a token.

### Azure CLI Commands

```bash
# View the shared-dev account that serves Content Safety
az cognitiveservices account show \
  --name spaarke-openai-dev \
  --resource-group spe-infrastructure-westus2

# List who holds Cognitive Services User on it (the BFF identity must be listed)
az role assignment list \
  --scope "$(az cognitiveservices account show --name spaarke-openai-dev --resource-group spe-infrastructure-westus2 --query id -o tsv)" \
  --query "[?roleDefinitionName=='Cognitive Services User'].principalId" -o tsv
```

### Verification

The verification script is keyless and read-only. It gets a Microsoft Entra token with `az account get-access-token --resource https://cognitiveservices.azure.com` (your own `az login`, which needs Cognitive Services User on the account) and calls shieldPrompt and detectGroundedness. It reads no key and writes nothing to Key Vault.

```powershell
# Shared dev (defaults: -ResourceGroup spe-infrastructure-westus2 -ResourceName spaarke-openai-dev)
./scripts/Verify-ContentSafetyResource.ps1

# A customer stamp
./scripts/Verify-ContentSafetyResource.ps1 -SubscriptionId <sub> -ResourceGroup <stamp-rg> -ResourceName sprk-acme-prod-contentsafety
```

---

## Azure Document Intelligence

| Property | Value |
|----------|-------|
| **Resource Name** | `spaarke-docintel-dev` |
| **Resource Group** | `spe-infrastructure-westus2` |
| **Region** | West US 2 |
| **SKU** | S0 (Standard) |
| **Endpoint** | `https://westus2.api.cognitive.microsoft.com/` |
| **Resource ID** | `/subscriptions/484bc857-3802-427f-9ea5-ca47b43db0f0/resourceGroups/spe-infrastructure-westus2/providers/Microsoft.CognitiveServices/accounts/spaarke-docintel-dev` |

### Supported Document Types

| Extension | Model Used | Notes |
|-----------|------------|-------|
| `.pdf` | prebuilt-read | Full text extraction |
| `.docx` | prebuilt-read | Word documents |
| `.doc` | prebuilt-read | Legacy Word documents |

### Rate Limits

| Limit Type | Value |
|------------|-------|
| Requests per second | 15 |
| Concurrent requests | 15 |

### Azure CLI Commands

```bash
# View Document Intelligence Resource
az cognitiveservices account show \
  --name spaarke-docintel-dev \
  --resource-group spe-infrastructure-westus2

# Get API Keys
az cognitiveservices account keys list \
  --name spaarke-docintel-dev \
  --resource-group spe-infrastructure-westus2

# Rotate API Key
az cognitiveservices account keys regenerate \
  --name spaarke-docintel-dev \
  --resource-group spe-infrastructure-westus2 \
  --key-name key1
```

---

## Azure AI Search

| Property | Value |
|----------|-------|
| **Resource Name** | `spaarke-search-dev` |
| **Resource Group** | `spe-infrastructure-westus2` |
| **Region** | West US 2 |
| **SKU** | Standard |
| **Endpoint** | `https://spaarke-search-dev.search.windows.net/` |

### Indexes

| Index Name | Purpose | Vector Dims | Status |
|------------|---------|-------------|--------|
| `spaarke-records-index` | Record matching (Matters, Projects, etc.) | N/A | Active |
| `spaarke-knowledge-index-v2` | RAG knowledge retrieval + Document Visualization | 3072 | **Active** |

### RAG Knowledge Index (`spaarke-knowledge-index-v2`)

Current production index with 3072-dim vectors and document visualization support:

| Feature | Configuration |
|---------|---------------|
| **Chunk Vector Field** | `contentVector3072` - 3072 dimensions (text-embedding-3-large) |
| **Document Vector Field** | `documentVector3072` - 3072 dimensions (averaged from chunks) |
| **Vector Algorithm** | HNSW (m=4, efConstruction=400, efSearch=500, cosine) |
| **Semantic Config** | `knowledge-semantic-config` |
| **Tenant-scoping Fields** | `tenantId`, `deploymentId`, `deploymentModel` — ⚠️ `tenantId` is an **Entra tenant GUID**. It scopes queries by tenant and is defence in depth; it does **not** separate customers (see *RAG Deployment Models* below) |
| **File Fields** | `speFileId` (required), `documentId` (optional for orphans), `fileName`, `fileType` |
| **Parent Entity Fields** | `parentEntityType`, `parentEntityId`, `parentEntityName` *(R1 - NEW)* |

**New Features (AI Search & Visualization Module - 2026-01-12)**:
- **Document-level vectors**: `documentVector3072` enables similarity search across entire documents
- **Orphan file support**: Files without Dataverse records supported (`documentId` nullable)
- **File metadata**: `speFileId`, `fileName`, `fileType` for better identification

**New Features (Semantic Search Foundation R1 - 2026-01-20)**:
- **Parent entity scoping**: `parentEntityType`, `parentEntityId`, `parentEntityName` enable entity-scoped search
- **Entity types supported**: matter, project, invoice, account, contact
- **Semantic Search API**: `/api/ai/search` endpoint with hybrid RRF, vector-only, and keyword-only modes

**Index Definition**: [`infrastructure/ai-search/spaarke-knowledge-index-v2.json`](../../infrastructure/ai-search/_archive/spaarke-knowledge-index-v2.json)

### RAG knowledge-index placement

> 🔴 **REWRITTEN 2026-09-28 for owner decision D-12** ([note](../../projects/unified-access-control-r2/notes/D-12-deployment-model-redefinition.md)).
> This section previously said the RAG system *"supports 3 deployment models"* and marked **Shared** —
> one `spaarke-knowledge-index-v2` for everyone behind a `tenantId` filter — as the **Default**. Under D-12
> Model 1, every customer's environment lives in **Spaarke's** Azure tenant, so `tenantId` holds the **same
> GUID for every Model 1 customer** and that filter **cannot separate customers**, while its tests pass. The
> Shared option is **retired as a customer-serving placement.** The old "Dedicated" row named the index
> `{tenantId}-knowledge`, which has the same defect in the *name*: it is per-**tenant**, not per-customer.

**Spaarke has two deployment models, and the AI Search service is dedicated per customer in both.** The
difference is only which Azure tenant owns the customer's subscription.

| Deployment model | AI Search placement | Notes |
|---|---|---|
| **Model 1** (customer's subscription in **Spaarke's** Azure tenant) | A **dedicated AI Search service per customer**, in that customer's own subscription and resource group | Spaarke operates it. No admin consent, no Lighthouse delegation |
| **Model 2** (customer's subscription in the **customer's own** Azure tenant) | A **dedicated AI Search service per customer**, in the customer's tenant (BYOK) | Requires H0.5 admin consent + Azure Lighthouse delegation |

**Why a boundary and not a filter**: this index holds document text and embeddings — the highest-value
segregation case after Dataverse. A shared service means one filter defect exposes another firm's
privileged material. A filter must be written correctly in every query, forever, by everyone; a resource
boundary cannot be forgotten.

**Still in force as belt-and-braces**: every document carries `tenantId` and every query filters on it.
That control is retained, just no longer credited with separating customers.

**Service**: `IKnowledgeDeploymentService` routes requests to the configured index. Its default `Shared`
value reads `AiSearch:KnowledgeIndexName` — on a stamp, the stamp's own index in its own AI Search service — and
is the value every stamp uses; `Dedicated` reads `{tenantId}-knowledge`, which nothing creates (#1432; corrected
2026-10-08, T235). Customer isolation comes from the per-customer service, never from `tenantId`, which is
identical across Model 1 customers.

---

## AI Foundry Infrastructure

### AI Foundry Hub

| Property | Value |
|----------|-------|
| **Name** | `sprkspaarkedev-aif-hub` |
| **Resource Group** | `spe-infrastructure-westus2` |
| **Region** | West US 2 |
| **Type** | Microsoft.MachineLearningServices/workspaces |

### AI Foundry Project

| Property | Value |
|----------|-------|
| **Name** | `sprkspaarkedev-aif-proj` |
| **Resource Group** | `spe-infrastructure-westus2` |
| **Region** | West US 2 |
| **Parent Hub** | `sprkspaarkedev-aif-hub` |

### Configured Connections

| Connection Name | Target Service | Endpoint |
|-----------------|---------------|----------|
| azure-openai-connection | Azure OpenAI | `https://spaarke-openai-dev.openai.azure.com/` |
| ai-search-connection | Azure AI Search | `https://spaarke-search-dev.search.windows.net/` |

### Supporting Resources

| Resource | Name | Purpose |
|----------|------|---------|
| Key Vault | `sprkspaarkedev-aif-kv` | Connection secrets |
| Storage Account | `sprkspaarkedevaifsa` | Flow artifacts, models |
| Application Insights | `sprkspaarkedev-aif-insights` | Runtime monitoring |
| Log Analytics | `sprkspaarkedev-aif-logs` | Diagnostic logs |

### Azure CLI Commands

```bash
# View AI Foundry Hub
az ml workspace show \
  --name sprkspaarkedev-aif-hub \
  --resource-group spe-infrastructure-westus2

# View AI Foundry Project
az ml workspace show \
  --name sprkspaarkedev-aif-proj \
  --resource-group spe-infrastructure-westus2

# List Connections
az ml connection list \
  --workspace-name sprkspaarkedev-aif-proj \
  --resource-group spe-infrastructure-westus2
```

---

## Local Development

For local development, copy `config/ai-config.local.json.template` to `config/ai-config.local.json` and fill in the values.

The local config file is gitignored and contains:
- OpenAI endpoint
- OpenAI API key (for local testing only)

---

## Dataverse Entity Extraction Fields

The following Dataverse fields store AI-extracted entity data on the `sprk_document` entity:

### Extraction Fields

| Display Name | Logical Name | Type | Purpose |
|--------------|--------------|------|---------|
| Extract Dates | `sprk_extractdates` | Multiline Text | Dates found in document (newline-separated) |
| Extract Document Type | `sprk_extractdocumenttype` | Text | AI classification (contract, invoice, etc.) |
| Extract Fees | `sprk_extractfees` | Multiline Text | Monetary amounts (newline-separated) |
| Extract Organization | `sprk_extractorganization` | Multiline Text | Organization names (newline-separated) |
| Extract People | `sprk_extractpeople` | Multiline Text | Person names (newline-separated) |
| Extract Reference | `sprk_extractreference` | Multiline Text | Reference numbers (newline-separated) |

### Document Type Choice Field

The `sprk_DocumentType` choice field maps AI classifications to validated options:

| Label | Value | AI Mapping |
|-------|-------|------------|
| Contract | 100000000 | `contract` |
| Invoice | 100000001 | `invoice` |
| Proposal | 100000002 | `proposal` |
| Report | 100000003 | `report` |
| Letter | 100000004 | `letter` |
| Memo | 100000005 | `memo` |
| Email | 100000006 | `email` |
| Agreement | 100000007 | `agreement` |
| Statement | 100000008 | `statement` |
| Other | 100000009 | `other` (default) |

### Data Flow

```
Document Upload → AI Analysis → ExtractedEntities model → Dataverse fields
                                      │
                                      ├─ Organizations → sprk_extractorganization
                                      ├─ People → sprk_extractpeople
                                      ├─ Amounts → sprk_extractfees
                                      ├─ Dates → sprk_extractdates
                                      ├─ References → sprk_extractreference
                                      └─ DocumentType → sprk_extractdocumenttype + sprk_DocumentType (choice)
```

See [AI-ARCHITECTURE.md](AI-ARCHITECTURE.md) for extensibility details.

---

## Azure Service Bus (RAG Job Queue)

| Property | Value |
|----------|-------|
| **Namespace** | `spaarke-servicebus-dev` |
| **Resource Group** | `spe-infrastructure-westus2` |
| **Region** | West US 2 |
| **SKU** | Standard |
| **Queue** | `sdap-jobs` |

### Queue Configuration

| Setting | Value | Description |
|---------|-------|-------------|
| Max delivery count | 3 | Retries before dead-letter |
| Lock duration | 5 minutes | Message processing window |
| Max size | 1 GB | Queue size limit |

### Job Types Processed

| Job Type | Handler | Description |
|----------|---------|-------------|
| `RagIndexing` | `RagIndexingJobHandler` | Index files to AI Search |
| `ProcessEmailToDocument` | `EmailToDocumentJobHandler` | Convert emails to documents |

### Azure CLI Commands

```bash
# View Service Bus namespace
az servicebus namespace show \
  --name spaarke-servicebus-dev \
  --resource-group spe-infrastructure-westus2

# View queue
az servicebus queue show \
  --name sdap-jobs \
  --namespace-name spaarke-servicebus-dev \
  --resource-group spe-infrastructure-westus2

# Get connection string
az servicebus namespace authorization-rule keys list \
  --name RootManageSharedAccessKey \
  --namespace-name spaarke-servicebus-dev \
  --resource-group spe-infrastructure-westus2 \
  --query primaryConnectionString -o tsv
```

---

## RAG Pipeline Services (R1)

The RAG Pipeline (Phase 1 Complete) adds file indexing capabilities:

| Service | Purpose | Entry Points |
|---------|---------|--------------|
| `IFileIndexingService` | End-to-end file indexing | `IndexFileAsync`, `IndexFileAppOnlyAsync`, `IndexContentAsync` |
| `ITextChunkingService` | Text chunking with overlap | `ChunkTextAsync` |
| `IIdempotencyService` | Duplicate prevention | Locks, processed markers |
| `RagIndexingJobHandler` | Background job processing | `ProcessAsync` |

**Documentation**: See [RAG-ARCHITECTURE.md](../guides/RAG-ARCHITECTURE.md) for full pipeline details.

---

## Related Documents

- [auth-azure-resources.md](auth-azure-resources.md) - All Azure resource inventory
- [../guides/ai-document-summary.md](../guides/ai-document-summary.md) - AI feature documentation
- [../guides/RAG-ARCHITECTURE.md](../guides/RAG-ARCHITECTURE.md) - RAG architecture and file indexing pipeline
- [../guides/RAG-CONFIGURATION.md](../guides/RAG-CONFIGURATION.md) - RAG configuration reference
- [../../reference/adr/ADR-013-ai-architecture.md](../adr/ADR-013-ai-architecture.md) - AI architecture decisions

---

*Created: December 9, 2025*
*Updated: January 20, 2026 (Semantic Search Foundation R1)*
