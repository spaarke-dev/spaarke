# C: Azure resources, BFF app settings, Entra identity (parity audit 2026-12-05)

The agent could not write files. The main session saved this report from the agent's final message. Key names only, no values.

## Method
- **App settings:** key names only (`az webapp config appsettings list --query "[].name"`).
  - Dev BFF: `spaarke-bff-dev` (rg `rg-spaarke-dev`).
  - ACME BFF: `sprk-acme-prod-api` (rg `rg-spaarke-acme-prod`).
  - Also compared connection-string names, slot-sticky names and slots.
- **Resources:** `az resource list` on dev and on the ACME subscription, against `infrastructure/bicep/customer.bicep` and its modules.
- **AI:** OpenAI deployment names for dev and ACME OpenAI and CU. AI Search index names via REST.
- **Service Bus:** queue and topic names for dev and ACME.
- **Entra:** `az ad app show` for the dev BFF (SDAP-BFF-SPE-API) and the ACME BFF (b4882848…), against `Handlers/EntraAppReg/EntraAppRegPermissionCatalog.cs`.

## Gaps

| # | Item (what dev has) | Fresh stamp gets it? | Evidence | Where it should come from | Effect on a stamp | Issue |
|---|---|---|---|---|---|---|
| C1 | Intake engine: queues `intake-engine-requests`/`-completions`, its managed identity, keys `IntakePipeline__Engine__StagingBlobEndpoint` and `ServiceBus__IntakeEngineCompletionQueueName` | No | `customer.bicep:146`: `deployIntakeEngine` defaults to false | Bicep (H2a) + H4b | No intake engine processing | #3210 |
| C2 | OpenAI deployments `gpt-5-reasoning`, `gpt-5.4-mini`, `gpt-5.6-luna`, `text-embedding-3-small` | No | ACME has gpt-4o, gpt-4o-mini and text-embedding-3-large. `DocumentIntelligence__ReasoningModel` exists on dev only. Template line 251: an empty reasoning model falls back to the standard model | `openai.bicep` / PinnedModelCatalog | Reasoning-tier Actions run on the standard model. Whether any dev config names a model a stamp lacks needs a value-level check | none |
| C3 | 152 keys on dev only (dev 236, ACME 84), in these groups: `EmailProcessing__*`, `RecordSync__*`, `Reindexing__*`, `Mcp__Enabled/OriginCheck`, `Analysis__*`/`AgentService__*`, `Membership__EventPublisher/JunctionUpdater__*`, `DeletedDocumentIndexSweep__Enabled`, `Notifications__Suggestions__Enabled`, `Communication__AutoFile/SemanticMatch/AiClassification/TrackingFooter__*`, `ExternalAccess__*` writes flags, `SecureRoot/SecureChild/IdentityLink/Ontology__*WritesEnabled`, `AiSearch__DiscoveryIndexName/KnowledgeIndexName/ReferencesEndpoint/SemanticConfigName`, `AzureOpenAI__EmbeddingModelName`, `AiSafety__PromptShield__ChatPipelineEnabled` | Partly | Most of these sections are absent from `appsettings.template.json`, and the H4b catalog `PerEnvSourceCatalog.cs` does not set them | H4b catalog or template defaults, per key | A stamp runs with code defaults. Most of these features are on by default (EmailProcessing Enabled/Polling/Webhook, Reindexing, AutoFile, SemanticMatch, AiClassification). Default OFF: Membership EventPublisher, TrackingFooter, AgentService, SuggestionGate, CategoryRouting, AutoIndexToRag. Whether dev turns any of those on, and whether a stamp should, was not checked | none |
| C4 | Queue `office-jobs` and key `ServiceBus__OfficeQueueName` | No | Not in BFF code or Bicep | none | None (stale on dev) | — |
| C5 | Queue `document-events` | No | Only in an old BFF technical overview | none | None (stale on dev) | — |

## Not gaps
- **AI Search:** the same 7 index names on both.
- **Queues:** `sdap-jobs`, `sdap-communication` and the three `office-*` queues on both; topic `sprk-membership-changes` on both.
- **Services:**
  - Stamp Bicep creates OpenAI, DocIntel, Search, Redis, Cosmos, KV, Storage, Content Safety, Content Understanding, eBilling storage, the ontology-writer UAMI and Log Analytics.
  - No SignalR, by design. ACS is opt-in.
- **Entra:**
  - Mail.ReadWrite is now in the H3 catalog (`EntraAppRegPermissionCatalog.cs:76-78`).
  - ACME has 3 SPA redirects, including both sign-in pages.

## Dev-only by design
- **Dev BFF app:** its broad Graph permissions, used for operator, SPE-admin and demo-provisioning work.
- **Operator and dev-tenant keys:** `SpeAdmin__PlatformOperatorEnvironment` (never on a stamp; correctly absent), `BuilderAdmin__ApiKey`, `DemoProvisioning__*`, `Onboarding__EnableDevBypass`, `Ciam__*`, `PowerBi__*`, `PowerPages__BaseUrl`, extra CORS and audience entries.
- **Legacy key-based settings:** stamps are keyless (`ArmStampKeylessVerifier.cs:305`).
- **`Ebilling__StoredFileReconcileEnabled`:** written "false" by H4b when eBilling is on (DEF-044). Correct.

## Not checked
- App-setting values.
- The stamp UAMI's Graph app-role assignments (#1543 not re-verified).
- Worker app settings.
- In-BFF scheduled-job flags, one by one.
