# Configuration Matrix Guide

> ## 🔴 Secret-free BFF identity — read before following any credential step on this page
>
> **2026-08-24, `spaarke-auth-v4-dataverse-MI` task 033 (ADR-028 **A4**; exception **E-3 CLOSED**).**
> The BFF authenticates as a confidential client — **including on the OBO / delegated path** — using a
> **federated credential issued to its user-assigned managed identity**. It holds **no client secret**.
>
> | Removed | |
> |---|---|
> | App settings | `API_CLIENT_SECRET`, `AzureAd__ClientSecret`, `Dataverse__ClientSecret`, `AgentToken__ClientSecret` |
> | Key Vault | `BFF-API-ClientSecret`, `bff-api-client-secret`, and the orphaned `Graph-API-ClientSecret` |
>
> Set instead: `Graph__Credentials__Order__0=ManagedIdentityFederated` and
> `Graph__Credentials__RequireSecretFreeIdentity=true`.
>
> **Do not re-create the secret.** A secret listed *beneath* MI-FIC in the order is worse than no migration:
> a broken federated credential would fall through to it silently while every health signal stayed green.
> With `RequireSecretFreeIdentity=true` the app **refuses to start** outside Development if `ClientSecret`
> returns to the order.
>
> Any instruction below that tells you to create, store, reference or rotate a BFF client secret is
> **superseded**. Still valid: ADR-028 **E-1** per-customer SPE owning-app secrets, and
> `PowerBi:ClientSecret` while task 042 is deferred.
> Canonical: [`ADR-028`](../../.claude/adr/ADR-028-spaarke-auth-architecture.md) ·
> [`auth-deployment-setup.md`](auth-deployment-setup.md)


> **Last Updated**: April 5, 2026
> **Last Reviewed**: 2026-04-05
> **Reviewed By**: ai-procedure-refactoring-r2
> **Status**: New
> **Purpose**: Complete reference of all BFF API configuration settings -- where they live, what values they accept, and their defaults
> **Audience**: Developer, Admin, Operator

---

## Prerequisites

- [ ] Access to `src/server/api/Sprk.Bff.Api/` source code
- [ ] Access to Azure Key Vault for secret values
- [ ] Access to Azure App Service for environment-specific overrides

## Quick Reference

| Item | Value |
|------|-------|
| Template file | `src/server/api/Sprk.Bff.Api/appsettings.template.json` |
| Options classes | `src/server/api/Sprk.Bff.Api/Configuration/*.cs` and `Options/*.cs` |
| Dev App Service | `spe-api-dev-67e2xz` |
| Dev Key Vault | `sprkspaarkedev-aif-kv` |
| Override hierarchy | appsettings.json < appsettings.{Environment}.json < Environment Variables < Key Vault |

---

## How Configuration Works

.NET configuration binds settings from multiple sources in priority order (last wins):

1. **`appsettings.json`** -- Base defaults (checked into repo as template)
2. **`appsettings.{Environment}.json`** -- Environment overrides (gitignored for local dev)
3. **Environment Variables** -- Azure App Service App Settings (set via `az webapp config appsettings set`)
4. **Key Vault References** -- Secrets resolved at runtime via `@Microsoft.KeyVault(SecretUri=...)` syntax
5. **Dataverse Environment Variables** -- Some AI features read config from Dataverse `sprk_*` entities

**Nested keys in environment variables** use double underscore: `DocumentIntelligence__Enabled=true`

---

## Configuration Matrix

### Core Platform

| Setting | Section | Default | Location | Description |
|---------|---------|---------|----------|-------------|
| `ASPNETCORE_ENVIRONMENT` | (root) | `Development` | Env Var | Runtime environment; `Production` requires CORS |
| `AllowedHosts` | (root) | `*` | appsettings | Host filtering |
| `TENANT_ID` | (root) | -- | Env Var / appsettings | Azure AD Tenant ID |
| `API_APP_ID` | (root) | -- | Env Var / appsettings | BFF API app registration client ID |

### Azure AD / Authentication (`AzureAd`)

| Setting | Default | Location | Description |
|---------|---------|----------|-------------|
| `AzureAd:Instance` | `https://login.microsoftonline.com/` | appsettings | Azure AD authority |
| `AzureAd:TenantId` | `common` | appsettings | Tenant ID (use `common` for multi-tenant) |
| `AzureAd:ClientId` | -- | Env Var | BFF API app registration client ID |
| `AzureAd:Audience` | `api://{ClientId}` | appsettings | Token audience |

### CORS (`Cors`)

| Setting | Default | Location | Description |
|---------|---------|----------|-------------|
| `Cors:AllowedOrigins:0` | -- | Env Var | Primary Dataverse origin (e.g., `https://spaarkedev1.crm.dynamics.com`) |
| `Cors:AllowedOrigins:1` | -- | Env Var | API subdomain (e.g., `https://spaarkedev1.api.crm.dynamics.com`) |
| `Cors:AllowedOrigins:2` | `https://copilot.microsoft.com` | appsettings | Copilot origin |
| `Cors:AllowedOrigins:3` | `https://teams.microsoft.com` | appsettings | Teams origin |

### Microsoft Graph (`Graph`)

Options class: `GraphOptions` (`Configuration/GraphOptions.cs`)

| Setting | Default | Location | Required | Description |
|---------|---------|----------|----------|-------------|
| `Graph:TenantId` | -- | appsettings / Env Var | Yes | Azure AD Tenant ID |
| `Graph:ClientId` | -- | appsettings / Env Var | Yes | App registration client ID |
| `Graph:ClientSecret` | -- | Key Vault | Local dev only (when MI disabled) | Client secret for app-only Graph — superseded by MI in production per ADR-028 |
| `Graph:Scopes` | `["https://graph.microsoft.com/.default"]` | appsettings | Yes | Graph API scopes |
| `Graph:ManagedIdentity:Enabled` | `true` (production canonical per [ADR-028](../../.claude/adr/ADR-028-spaarke-auth-architecture.md)) | Env Var | **Yes (production)** | Use Managed Identity for app-only Graph (canonical per ADR-028). Default `false` in code is for local-dev convenience only. |
| `Graph:ManagedIdentity:ClientId` | -- | Env Var | When using UAMI (system-assigned MI does not require this) | UAMI Client ID |

### Graph Resilience (`GraphResilience`)

Options class: `GraphResilienceOptions` (`Configuration/GraphResilienceOptions.cs`)

| Setting | Default | Range | Description |
|---------|---------|-------|-------------|
| `GraphResilience:RetryCount` | `3` | 1-10 | Retry attempts for 429/503/504 |
| `GraphResilience:RetryBackoffSeconds` | `2` | 1-30 | Base exponential backoff (2^attempt * N) |
| `GraphResilience:CircuitBreakerFailureThreshold` | `5` | 3-20 | Consecutive failures before circuit opens |
| `GraphResilience:CircuitBreakerBreakDurationSeconds` | `30` | 10-300 | Open-state duration before half-open |
| `GraphResilience:TimeoutSeconds` | `30` | 5-300 | Per-request timeout |
| `GraphResilience:HonorRetryAfterHeader` | `true` | bool | Honor Graph 429 Retry-After header |

### Redis Cache (`Redis`)

Options class: `RedisOptions` (`Configuration/RedisOptions.cs`)

| Setting | Default | Location | Description |
|---------|---------|----------|-------------|
| `Redis:Enabled` | `false` | Env Var / appsettings | Enable Redis (false = in-memory fallback) |
| `Redis:Endpoint` | -- | App Setting (plain) | Azure Managed Redis `host:10000`. When set, the BFF authenticates with its managed identity (`ManagedIdentity:ClientId`) over RESP3; required with `Redis:Enabled=true` outside Development/Testing (task 242) |
| `Redis:ConnectionString` | -- | user-secrets / local config | Development/Testing only, and only without `Redis:Endpoint` (e.g. `localhost:6379`); refused elsewhere |
| `Redis:InstanceName` | `spaarke:` | appsettings | Cache key prefix |
| `Redis:DefaultExpirationMinutes` | `60` | appsettings | Sliding expiration |
| `Redis:AbsoluteExpirationMinutes` | `1440` | appsettings | Absolute expiration (24h) |

### Service Bus (`ServiceBus`)

Options class: `ServiceBusOptions` (`Configuration/ServiceBusOptions.cs`)

| Setting | Default | Range | Location | Description |
|---------|---------|-------|----------|-------------|
| `ServiceBus:ConnectionString` | -- | -- | Key Vault | Service Bus connection string |
| `ServiceBus:QueueName` | `sdap-jobs` | -- | appsettings | Main job queue name |
| `ServiceBus:CommunicationQueueName` | `sdap-communication` | -- | appsettings | Dedicated email processing queue |
| `ServiceBus:MaxConcurrentCalls` | `5` | 1-100 | appsettings | Max concurrent message handlers |
| `ServiceBus:MaxAutoLockRenewalDuration` | `00:05:00` | -- | appsettings | Lock renewal duration |

### Dataverse (`Dataverse`)

Options class: `DataverseOptions` (`Configuration/DataverseOptions.cs`)

> **Auth v2 (ADR-028)**: On Azure-hosted environments with `Graph__ManagedIdentity__Enabled=true`, the BFF accesses Dataverse via Managed Identity (`DefaultAzureCredential`); the App Service MI is the Dataverse Application User. `Dataverse:ClientSecret` is **only required for local-dev fallback**. See [`auth-deployment-setup.md`](auth-deployment-setup.md) §6.

| Setting | Default | Location | Required | Description |
|---------|---------|----------|----------|-------------|
| `Dataverse:EnvironmentUrl` | -- | Key Vault / Env Var | Yes | Dataverse URL (e.g., `https://spaarkedev1.crm.dynamics.com`) |
| `Dataverse:ClientId` | -- | Env Var | Yes | App registration client ID |
| `Dataverse:ClientSecret` | -- | Key Vault | Local dev only (when MI disabled) | Client secret — superseded by MI in production per ADR-028 |
| `Dataverse:TenantId` | -- | Env Var | Yes | Azure AD Tenant ID |

### Document Intelligence / AI (`DocumentIntelligence`)

Options class: `DocumentIntelligenceOptions` (`Configuration/DocumentIntelligenceOptions.cs`)

| Setting | Default | Range | Location | Description |
|---------|---------|-------|----------|-------------|
| `DocumentIntelligence:Enabled` | `false` when unset (the DI gates read `GetValue<bool>`; the options class's own `true` default does not apply to them) | bool | Env Var | Master switch for the AI platform (text extraction, analysis, playbooks, search). Customer stamps get `true` from H4b (catalog per-env literal, task 243) |
| `DocumentIntelligence:StreamingEnabled` | `true` | bool | appsettings | Enable SSE streaming responses |
| `DocumentIntelligence:OpenAiEndpoint` | -- | URL | Key Vault | Azure OpenAI endpoint |
| `DocumentIntelligence:OpenAiKey` | -- | -- | Key Vault | Azure OpenAI API key |
| `DocumentIntelligence:SummarizeModel` | `gpt-4o-mini` | string | Env Var | Model deployment name |
| `DocumentIntelligence:EmbeddingModel` | `text-embedding-3-large` | string | Env Var | Embedding model name |
| `DocumentIntelligence:EmbeddingDimensions` | `3072` | int | appsettings | Vector dimensions |
| `DocumentIntelligence:MaxOutputTokens` | `500` | 100-4000 | appsettings | Max summary tokens |
| `DocumentIntelligence:Temperature` | `0.3` | 0.0-1.0 | appsettings | Generation temperature |
| `DocumentIntelligence:DocIntelEndpoint` | -- | URL | Key Vault | Document Intelligence endpoint |
| `DocumentIntelligence:DocIntelKey` | -- | -- | Key Vault | Document Intelligence API key — optional: when unset the BFF uses its managed identity (customer stamps carry no key since task 243; the account needs a custom subdomain) |
| `DocumentIntelligence:DocIntelTimeoutSeconds` | `30` | 5-300 | appsettings | Doc Intel request timeout |
| `DocumentIntelligence:DocIntelCircuitBreakerThreshold` | `3` | 1-20 | appsettings | CB failure threshold |
| `DocumentIntelligence:DocIntelCircuitBreakerBreakSeconds` | `60` | 10-600 | appsettings | CB open duration |
| `DocumentIntelligence:MaxFileSizeBytes` | `10485760` | int | appsettings | Max file size (10MB) |
| `DocumentIntelligence:MaxInputTokens` | `100000` | int | appsettings | Max tokens sent to model |
| `DocumentIntelligence:MaxConcurrentStreams` | `3` | 1-10 | appsettings | Max SSE streams per user |
| `DocumentIntelligence:RecordMatchingEnabled` | `false` | bool | Env Var | Enable record matching |
| `DocumentIntelligence:AiSearchEndpoint` | -- | URL | Key Vault | AI Search endpoint |
| `DocumentIntelligence:AiSearchKey` | -- | -- | Key Vault | AI Search API key |
| `DocumentIntelligence:AiSearchIndexName` | `spaarke-records-index` | string | appsettings | Search index name |
| `DocumentIntelligence:StructuredOutputEnabled` | `true` | bool | appsettings | Enable JSON structured output |

### Analysis (`Analysis`)

Options class: `AnalysisOptions` (`Configuration/AnalysisOptions.cs`)

| Setting | Default | Range | Location | Description |
|---------|---------|-------|----------|-------------|
| `Analysis:Enabled` | `true` | bool | Env Var / Dataverse | Master switch (maps to `sprk_EnableAiFeatures`) |
| `Analysis:MultiDocumentEnabled` | `false` | bool | Env Var / Dataverse | Multi-document analysis |
| `Analysis:PromptFlowEndpoint` | -- | URL | Key Vault | AI Foundry Prompt Flow endpoint |
| `Analysis:PromptFlowKey` | -- | -- | Key Vault | Prompt Flow API key |
| `Analysis:ExecuteFlowName` | `analysis-execute` | string | appsettings | Execute flow deployment name |
| `Analysis:ContinueFlowName` | `analysis-continue` | string | appsettings | Continue flow deployment name |
| `Analysis:DefaultRagModel` | `Shared` | Shared/Dedicated | appsettings | Default RAG deployment model. `CustomerOwned` was removed (task 230b) — any other value fails at startup |
| `Analysis:SharedIndexName` | `spaarke-files-index` | string | appsettings | Shared RAG index name |
| `Analysis:TenantFilterField` | `customerId` | string | appsettings | Tenant isolation field |
| `Analysis:MaxKnowledgeResults` | `5` | 1-20 | appsettings | Knowledge results per query |
| `Analysis:MinRelevanceScore` | `0.7` | 0.0-1.0 | appsettings | Min relevance threshold |
| `Analysis:MaxWorkingVersions` | `10` | 1-50 | appsettings | Working version limit |
| `Analysis:SessionTimeoutMinutes` | `60` | 5-1440 | appsettings | Session timeout |
| `Analysis:MaxChatHistoryMessages` | `20` | 1-50 | appsettings | Chat history depth |
| `Analysis:MaxChatInputTokens` | `50000` | int | appsettings | Max input tokens for chat |
| `Analysis:MaxDocumentContextLength` | `100000` | 1000-200000 | appsettings | Max doc text in prompt |
| `Analysis:MaxConcurrentStreams` | `3` | 1-10 | appsettings | Max concurrent streams |
| `Analysis:StreamChunkDelayMs` | `10` | 0-100 | appsettings | SSE chunk delay |
| `Analysis:DeploymentEnvironment` | `Development` | string | Env Var / Dataverse | Environment name |
| `Analysis:CustomerTenantId` | -- | string | Env Var / Dataverse | Customer tenant ID |
| `Analysis:KeyVaultUrl` | -- | URL | Env Var / Dataverse | Key Vault URL |

### AI Search (`AiSearch`)

Options class: `AiSearchOptions` (`Options/AiSearchOptions.cs`)

| Setting | Default | Location | Description |
|---------|---------|----------|-------------|
| `AiSearch:Endpoint` | -- | Env Var / Key Vault | AI Search endpoint |
| `AiSearch:ApiKeySecretName` | `AzureAISearchApiKey` | appsettings | Key Vault secret name for API key |
| `AiSearch:KnowledgeIndexName` | `spaarke-files-index` | appsettings | Knowledge base index. Its `chunkIndex` must be filterable: a re-index and a no-query document search filter on it |
| `AiSearch:DiscoveryIndexName` | `discovery-index` | appsettings | Discovery search index |
| `AiSearch:RagReferencesIndexName` | `spaarke-rag-references` | appsettings | RAG references index |
| `AiSearch:SemanticConfigName` | `semantic-config` | appsettings | Semantic search config |

### Tool Framework (`ToolFramework`)

Options class: `ToolFrameworkOptions` (`Configuration/ToolFrameworkOptions.cs`)

| Setting | Default | Range | Description |
|---------|---------|-------|-------------|
| `ToolFramework:Enabled` | `true` | bool | Master switch for tool framework |
| `ToolFramework:DisabledHandlers` | `[]` | string[] | Handler IDs to disable |
| `ToolFramework:DefaultExecutionTimeoutSeconds` | `60` | int | Default tool timeout |
| `ToolFramework:MaxParallelToolExecutions` | `3` | int | Max parallel tools |
| `ToolFramework:VerboseLogging` | `false` | bool | Debug logging (false in production) |

### Email Processing (`Email` / `EmailProcessing`)

Options class: `EmailProcessingOptions` (`Configuration/EmailProcessingOptions.cs`)

| Setting | Default | Location | Description |
|---------|---------|----------|-------------|
| `Email:Enabled` | `true` | Env Var | Master switch |
| `EmailProcessing:DefaultContainerId` | -- | App setting (stamps: H4b, from H8's container — T227c) | SPE container ID for email docs (`Email:DefaultContainerId` was never read) |
| `SharePointEmbedded:OwnedContainerIds` | -- | App setting (operator; dev/demo only) | Comma-separated SPE containers this environment owns that predate the ownership marker (T227d). App-only SPE calls on any container that is neither configured nor marked `spaarkeCustomerId` = `Customer:Id` are refused (404 `spe_container_not_owned`). Stamps never set it. Prefer marking the containers with `Backfill-SpeContainerBusinessUnitStamp.ps1 -CustomerId <Customer:Id>` (issue #1889) to listing their ids here. |
| `Email:ProcessInbound` | `true` | appsettings | Process received emails |
| `Email:ProcessOutbound` | `true` | appsettings | Process sent emails |
| `Email:MaxAttachmentSizeMB` | `25` | appsettings | Max per-attachment size |
| `Email:MaxTotalSizeMB` | `100` | appsettings | Max total email size |
| `Email:FilterRuleCacheTtlMinutes` | `5` | appsettings | Filter rule cache TTL |
| `Email:DefaultAction` | `Ignore` | appsettings | Action when no filter matches (AutoSave/Ignore/ReviewRequired) |
| `Email:EnableWebhook` | `true` | appsettings | Webhook-based processing |
| `Email:EnablePolling` | `true` | appsettings | Polling-based backup |
| `Email:PollingIntervalMinutes` | `5` | appsettings | Polling interval |
| `Email:PollingLookbackHours` | `24` | appsettings | Lookback window |
| `Email:PollingBatchSize` | `100` | appsettings | Max emails per poll |
| `Email:MinImageSizeKB` | `5` | appsettings | Min image size (skip signature images) |
| `Email:MaxEmlFileNameLength` | `100` | appsettings | Max .eml filename length |
| `Email:WebhookSecret` | -- | Key Vault | ⚠️ DEPRECATED (`[Obsolete]` in `EmailProcessingOptions.cs`). Auth v2 canonical is `EmailProcessing:WebhookSigningKey` (HMAC-SHA256, 48-byte base64 — see below). |
| `EmailProcessing:WebhookSigningKey` | -- | Key Vault | **Canonical (Auth v2 Phase C)** — HMAC-SHA256 key for Dataverse Service Endpoint webhook signature validation. Generate via `openssl rand -base64 48`. See [`auth-deployment-setup.md`](auth-deployment-setup.md) §3-§4. |

### Communication (`Communication`)

Options class: `CommunicationOptions` (`Configuration/CommunicationOptions.cs`)

| Setting | Default | Location | Required | Description |
|---------|---------|----------|----------|-------------|
| `Communication:DefaultMailbox` | -- | Env Var | No | Default sender mailbox |
| `Communication:ArchiveContainerId` | -- | Env Var | Yes, for inbound mail | SPE container for the files and .eml archive of emails without a container of their own. Without it such an inbound email is filed but its job ends dead-lettered as unfinished |
| `Communication:FiledEmailContainerSince` | -- | Env Var | No (off) | UTC time `yyyy-MM-ddTHH:mm:ssZ`. Files of an email created on or after it and filed to a record are stored in that record's container (its business unit's) instead of the archive, unless an Access Permission stricter than Standard applies to the file itself, to the email or to any record above it. Email filed only to a contact, an organization, a budget, an analysis, a report card or an IP record stays in the archive. Unset or malformed: off; a malformed value is logged as an error at start. Set it per environment only with the owner's go. While it is set, filing an email later, or making its Access Permission stricter, moves its files (into the record's container, or back to the archive) once that change has been written to the email's documents, usually within a few minutes; one run moves at most 25 files (`SecureChild:Reconciliation:MaxRelocationsPerRun`, default 25). Files do not move when nothing is written to the documents: an email filed by the system without a person, a document the person who files may not change, or an email edited directly in Dataverse. The files of an email whose record is not confirmed never move into a record's container; they only go back to the archive when its Access Permission is made stricter. **To stop, set a date in the future.** Unsetting it also stops the way back to the archive |
| `Communication:OwnershipHoldAlertUserIds` | `[]` | Env Var | Recommended for inbound mail | Dataverse user ids of the administrators who are told when an inbound email is held, has missing files, or is not in Spaarke. When empty, the Error in the log and the dead-lettered message are the only signs |
| `Communication:WebhookNotificationUrl` | -- | Env Var | Yes | Public HTTPS callback URL for Graph webhooks |
| `Communication:WebhookClientState` | -- | Key Vault | Yes | Graph-native subscription validation secret (returned during Graph subscription challenge — separate from HMAC signing) |
| `Communication:WebhookSigningKey` | -- | Key Vault | **Yes (Auth v2 Phase C)** | HMAC-SHA256 key for Graph webhook signature validation. Generate via `openssl rand -base64 48`. See [`auth-deployment-setup.md`](auth-deployment-setup.md) §3-§4. |
| `Communication:ApprovedSenders` | `[]` | appsettings | Yes (min 1) | Approved sender configurations |

### Repair pass (`RecordRepair:Pass`)

Read by `RecordRepairPassJob` (`Services/RecordCreation/RecordRepairPassJob.cs`). Steps: [deployment guide §6.5.6](SPAARKE-CUSTOMER-DEPLOYMENT-GUIDE.md#656-repair-pass-start-recordrepair__pass__golive--off-until-the-owner-decides).

| Setting | Default | Location | Required | Description |
|---------|---------|----------|----------|-------------|
| `RecordRepair:Pass:GoLive` | -- (off) | Env Var | No; the owner's go | The moment the pass is switched on (ISO 8601 with 7 decimals and an offset). The pass completes records created outside Spaarke at or after it. Unset: it reads and writes nothing. Never set an earlier moment |
| `RecordRepair:Pass:ProductPrincipalIds` | -- | Env Var | Only after a change of BFF identity | Comma-separated Dataverse `systemuser` ids of earlier BFF identities; the pass never writes the records they created |
| `RecordRepair:Pass:MaxRowsPerTable` | `200` | Env Var | No | Records per table in one run |

### Retired agent settings (`AgentToken:*`)

Nothing reads any `AgentToken:*` key. `AgentToken:CopilotAudience` was merged into the default scheme's valid audiences for the legacy M365 Copilot agent; that merge was removed on 2026-12-01 (spaarkeai-mcp-bff-api-r2, owner decision), so a token for that audience is refused even if the setting is still present. The other keys (`TenantId`, `ClientId`, `AgentAppId`, `GraphScopes`, `DataverseEnvironmentUrl`, `CacheTtlMinutes`) configured only the removed agent gateway. Remove them from App Service settings when convenient.

### LlamaParse (`LlamaParse`)

Options class: `LlamaParseOptions` (`Options/LlamaParseOptions.cs`)

| Setting | Default | Description |
|---------|---------|-------------|
| `LlamaParse:ApiKeySecretName` | `LlamaParseApiKey` | Key Vault secret name |
| `LlamaParse:BaseUrl` | `https://api.cloud.llamaindex.ai` | API base URL |
| `LlamaParse:ParseTimeoutSeconds` | `120` | Parse operation timeout |
| `LlamaParse:MaxPages` | `500` | Max pages to parse |
| `LlamaParse:Enabled` | `false` | Feature flag |

### Miscellaneous Sections

| Section | Key Settings | Location |
|---------|-------------|----------|
| `Logging:LogLevel:Default` | `Information` | appsettings |
| `ApplicationInsights:ConnectionString` | Key Vault reference | Key Vault |
| `PowerPages:BaseUrl` | Environment-specific URL | Env Var |
| `BingSearch:ApiKey` | Key Vault reference | Key Vault |
| `BingSearch:Endpoint` | `https://api.bing.microsoft.com/v7.0/search` | appsettings |
| `BingSearch:MaxResults` | `10` | appsettings |
| `AzureOpenAI:Endpoint` | Key Vault reference | Key Vault |
| `AzureOpenAI:ChatModelName` | Environment-specific | Env Var |
| `AzureOpenAI:EmbeddingModelName` | `text-embedding-3-small` | appsettings |
| `EmbeddingMigration:Enabled` | `false` (deprecated) | appsettings |
| `ScheduledRagIndexing:Enabled` | `false` | appsettings |
| `ScheduledRagIndexing:IntervalMinutes` | `60` | appsettings |
| `DemoProvisioning:DefaultEnvironment` | `Dev` | appsettings |
| `SystemAlerts:Enabled` | `false`. Set to `true` on an environment after its `sprk_systemalert` table exists; the BFF then writes the "System alerts" list | Env Var |
| `SystemAlerts:AdministratorTeamId` | Empty: nobody is told. Per environment: the id of the Dataverse Access team whose members get a bell when an alert opens, and also an e-mail when it is Critical | Env Var |
| `SystemAlerts:AzureResourceGroupId` | Empty: nothing is read from Azure. Per environment: `/subscriptions/{subscription id}/resourceGroups/{name}` of the resource group whose fired Azure alerts are shown in the list | Env Var |

---

## Key Vault Secrets Reference

Secrets stored in Azure Key Vault and referenced via `@Microsoft.KeyVault(SecretUri=...)`:

| Secret Name | Used By | Description |
|-------------|---------|-------------|
| `ServiceBus-ConnectionString` | `ConnectionStrings:ServiceBus`, `ServiceBus:ConnectionString` | Azure Service Bus |
| ~~`Redis-ConnectionString`~~ | ~~`ConnectionStrings:Redis`~~ | Retired by task 242 — Redis is Entra-only; use the plain `Redis:Endpoint` setting |
| ~~`BFF-API-ClientSecret`~~ | ~~`Dataverse:ClientSecret`, `AgentToken:ClientSecret`~~ | 🔴 **All DELETED 2026-08-24** (task 033). BFF identity is secret-free; use `Graph:Credentials:Order=[ManagedIdentityFederated]` |
| `Dataverse-ServiceUrl` | `Dataverse:ServiceUrl` | Dataverse environment URL |
| `ai-openai-endpoint` | `DocumentIntelligence:OpenAiEndpoint` | Azure OpenAI endpoint |
| `ai-openai-key` | `DocumentIntelligence:OpenAiKey` | Azure OpenAI API key |
| `ai-docintel-endpoint` | `DocumentIntelligence:DocIntelEndpoint` | Document Intelligence endpoint |
| `ai-docintel-key` | `DocumentIntelligence:DocIntelKey` | Document Intelligence key |
| `ai-search-endpoint` | `DocumentIntelligence:AiSearchEndpoint` | AI Search endpoint |
| `ai-search-key` | `DocumentIntelligence:AiSearchKey` | AI Search key |
| `AzureAISearchApiKey` | `AiSearch` (resolved by secret name) | AI Search API key |
| `LlamaParseApiKey` | `LlamaParse` (resolved by secret name) | LlamaParse API key |
| `PromptFlow-Endpoint` | `Analysis:PromptFlowEndpoint` | Prompt Flow scoring endpoint |
| `PromptFlow-Key` | `Analysis:PromptFlowKey` | Prompt Flow API key |
| `AppInsights-ConnectionString` | `ApplicationInsights:ConnectionString` | Application Insights |
| `Email-WebhookSecret` | `Email:WebhookSecret` | ⚠️ Deprecated (pre-v2). Use `Email-WebhookSigningKey` below for v2 HMAC validation. |
| `Email-WebhookSigningKey` | `EmailProcessing:WebhookSigningKey` | **Canonical (Auth v2 Phase C)** — HMAC-SHA256 for Dataverse webhook signature |
| `communication-webhook-secret` | `Communication:WebhookClientState` | Graph webhook validation secret (challenge-response) |
| `communication-webhook-signing-key` | `Communication:WebhookSigningKey` | **Canonical (Auth v2 Phase C)** — HMAC-SHA256 for Graph webhook signature |
| `BingSearch-ApiKey` | `BingSearch:ApiKey` | Bing Search v7 key — **not provisioned on customer stamps** (owner D18, 2026-10-02: the v7 API was retired 2025-08-11) |

---

## Verification

After changing configuration:

1. **Local**: Restart the API and check `/healthz` returns `Healthy`
2. **Azure**: After `az webapp config appsettings set`, verify with `curl https://spe-api-dev-67e2xz.azurewebsites.net/healthz`
3. **Startup validation**: Options with `[Required]` annotations and `ValidateOnStart()` will fail fast if missing

---

## Troubleshooting

| Symptom | Cause | Fix |
|---------|-------|-----|
| App fails to start with `OptionsValidationException` | Required config missing | Check the error message for the exact setting name; add it to App Settings or Key Vault |
| `503 Service Unavailable` on AI endpoints | `DocumentIntelligence:Enabled` or `Analysis:Enabled` is `false` | Set to `true` in App Settings |
| CORS errors in browser console | Missing allowed origin | Add origin to `Cors:AllowedOrigins:N` App Setting |
| Key Vault reference shows literal `@Microsoft.KeyVault(...)` | App Service Key Vault integration not configured | Enable managed identity and Key Vault reference resolution on the App Service |
| Graph calls fail with 401 | `Graph:ClientSecret` expired or `ManagedIdentity:Enabled` mismatch | Rotate secret in Key Vault or verify MI config |
| Redis startup or timeout errors | `Redis:Endpoint` wrong, the managed identity lacks the cache's access policy, or Redis unreachable | Check `Redis:Endpoint` is host:10000 and `ManagedIdentity:ClientId` names the identity with the access-policy assignment; in Development only, `Redis:Enabled=false` + `AllowInMemoryFallback=true` falls back to in-memory |

---

## Related

- [ENVIRONMENT-DEPLOYMENT-GUIDE.md](ENVIRONMENT-DEPLOYMENT-GUIDE.md) -- Full deployment procedures
- [azure-deploy skill](../../.claude/skills/azure-deploy/SKILL.md) -- Azure deployment operations
- [azure-deployment constraints](../../.claude/constraints/azure-deployment.md) -- Required App Settings reference

---

*Last updated: April 5, 2026*
