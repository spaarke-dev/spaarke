# Authentication Azure Resources & GUIDs

> **Source**: AUTHENTICATION-ARCHITECTURE.md
> **Last Updated**: 2026-10-06
> **Last Reviewed**: 2026-10-06 (Content Safety section only)
> **Reviewed By**: customer-provisioning-orchestration-r1 task 246 (Content Safety); earlier ai-platform-unification-r2
> **Status**: Current (R2: Cosmos DB containers added; RBAC updated. 2026-10-06: Content Safety section corrected — keyless, served by `spaarke-openai-dev` in shared dev)
> **Applies To**: Debugging, deployment, configuration lookup

---

## 🆕 Structured Truth Source (added 2026-06-26)

**For machine-parseable lookup** (Claude / scripts / CI) — use **[`config/spaarke-resources.yaml`](../../config/spaarke-resources.yaml)**:
- Tenant + subscription IDs
- All app registrations (BFF API, MSAL, code page, PCF, deprecated)
- SharePoint Embedded container TYPE + container INSTANCES per environment
- Per-environment Azure / Dataverse / AI / SPE resources
- Key Vault secret references (`kv:NAME` — never values)
- Lifecycle metadata: `_meta` blocks with status/created/retired/history; `_changelog` at top
- Key Vault inventory snapshot: referenced / not-secret-but-stored-as-secret / duplicates

**Materialize secret values** locally (gitignored): `./scripts/Sync-LocalConfig.ps1`
**Detect drift** vs Azure: `./scripts/Validate-Manifest.ps1`

This prose document remains the canonical narrative reference for **debugging steps + worked examples**. The YAML is canonical for IDs, names, and KV references.

---

## TL;DR

Quick reference for all Azure resource IDs, app registration GUIDs, and configuration values used in SDAP authentication. Use this when debugging auth issues or configuring new environments.

---

## Applies When

- Debugging authentication errors (need to verify correct IDs)
- Deploying to new environment
- Configuring app settings
- Checking which app registration to modify
- Verifying token audiences/issuers

---

## Azure AD App Registrations

### Dataverse App (PCF Client)

| Property | Value |
|----------|-------|
| **Application (client) ID** | `5175798e-f23e-41c3-b09b-7a90b9218189` |
| **Display Name** | Dataverse App (or similar) |
| **Platform** | Single-page application (SPA) |
| **Purpose** | PCF control acquires tokens for BFF |

**Redirect URIs**:
```
https://spaarkedev1.crm.dynamics.com
http://localhost:8181  (dev only)
```

**API Permissions** (Delegated):
- Microsoft Graph: `User.Read`, `offline_access`
- BFF API: `user_impersonation`

---

### BFF API App (Middle-Tier)

| Property | Value |
|----------|-------|
| **Application (client) ID** | `1e40baad-e065-4aea-a8d4-4b7ab273458c` |
| **Application ID URI** | `api://1e40baad-e065-4aea-a8d4-4b7ab273458c` |
| **Display Name** | SPE BFF API (or similar) |
| **Platform** | Web |
| **Purpose** | Validates user tokens, performs OBO, connects to Dataverse |

**Exposed API Scopes**:
```
api://1e40baad-e065-4aea-a8d4-4b7ab273458c/user_impersonation
```

**API Permissions** (Delegated):
- Microsoft Graph: `Files.ReadWrite.All`, `Sites.ReadWrite.All`, `User.Read`
- Dynamics CRM: `user_impersonation`

**Known Client Applications** (for consent propagation):
```json
"knownClientApplications": [
    "5175798e-f23e-41c3-b09b-7a90b9218189",
    "170c98e1-d486-4355-bcbe-170454e0207c"
]
```

---

### Why Two Client App Registrations?

SDAP has two separate SPA app registrations that both acquire tokens for the BFF API:

| App Registration | Client ID | Used By | SPA Redirect URI |
|------------------|-----------|---------|------------------|
| **Dataverse App** (PCF Client) | `5175798e-f23e-41c3-b09b-7a90b9218189` | PCF controls | `https://spaarkedev1.crm.dynamics.com` |
| **DSM-SPE Dev 2** (Code Page Client) | `170c98e1-d486-4355-bcbe-170454e0207c` | Code Pages (HTML web resources) | Code page contexts (Dataverse environment origins) |

Both are listed in `knownClientApplications` on the BFF API app (`1e40baad-e065-4aea-a8d4-4b7ab273458c`) to enable consent propagation.

**Historical reason**: PCF controls were the original SPA client and used the Dataverse App registration with a redirect URI pointing to the Dataverse org URL. When Code Pages were introduced, they required their own app registration because SPA redirect URIs must differ per registration — Code Pages run in a different context (HTML web resources loaded as iframes) and needed separate redirect URI configuration.

**v2 update (ADR-028)**: `@spaarke/auth` standardizes token acquisition across PCF, Code Pages, and Office Add-ins via `useAuth()` / `authenticatedFetch`. Two separate client app registrations remain because PCF and Code Pages have different redirect URI requirements; consolidation requires SPA redirect-URI engineering and is not currently scheduled.

**For new-environment setup, see**: [`docs/guides/auth-deployment-setup.md`](../guides/auth-deployment-setup.md) — 10-section operator runbook including §3 App Service settings, §5 MI Graph permission grants, §6 Dataverse Application User, §7 Exchange ApplicationAccessPolicy (required when Email/Communication modules enabled).

---

## Azure AD Tenant

| Property | Value |
|----------|-------|
| **Tenant ID** | `a221a95e-6abc-4434-aecc-e48338a1b2f2` |
| **Authority** | `https://login.microsoftonline.com/a221a95e-6abc-4434-aecc-e48338a1b2f2/v2.0` |
| **Token Issuer** | `https://login.microsoftonline.com/a221a95e-6abc-4434-aecc-e48338a1b2f2/v2.0` |

---

## Azure Resources

### App Service (BFF API)

| Property | Value |
|----------|-------|
| **Name** | `spaarke-bff-dev` (Linux; deployment slot `staging`) |
| **Resource Group** | `rg-spaarke-dev` |
| **Region** | West US 2 |
| **URL** | `https://spaarke-bff-dev.azurewebsites.net` |

> **Corrected 2026-10-07.** The dev BFF moved on 2026-05-24 from the Windows app `spe-api-dev-67e2xz`
> (`spe-infrastructure-westus2`) to the Linux app `spaarke-bff-dev` (`rg-spaarke-dev`) —
> `config/spaarke-resources.yaml` (`environments.dev.bff`, `_changelog` 2026-05-24) and the `bff-deploy` skill. The old
> name is NOT the dev BFF; every command on this page now names `spaarke-bff-dev`.

**View Logs**:
```bash
az webapp log tail --name spaarke-bff-dev --resource-group rg-spaarke-dev
```

---

### Application Insights

| Property | Value |
|----------|-------|
| **Name** | `spe-insights-dev-67e2xz` |
| **Resource Group** | `spe-infrastructure-westus2` |
| **Connection String** | In App Service configuration |

**Query Auth Failures**:
```kusto
requests
| where resultCode == 401 or resultCode == 403
| project timestamp, name, resultCode, duration
| order by timestamp desc
```

---

### Key Vault

| Property | Value |
|----------|-------|
| **Name** | `spaarke-spekvcert` |
| **Resource Group** | `SharePointEmbedded` |
| **Purpose** | Stores BFF API secrets including certificates and AI keys |

**Key Vault Secrets**:
| Secret Name | Purpose |
|-------------|---------|
| `ai-openai-endpoint` | Azure OpenAI endpoint URL |
| `ai-openai-key` | Azure OpenAI API key |

**Secret Reference** (in App Service):
```
@Microsoft.KeyVault(SecretUri=https://spe-kv-dev-67e2xz.vault.azure.net/secrets/API-CLIENT-SECRET/)
```

---

### Azure OpenAI

| Property | Value |
|----------|-------|
| **Name** | `spaarke-openai-dev` |
| **Resource Group** | `spe-infrastructure-westus2` |
| **Region** | East US (`spaarke-openai-dev` — Azure reports `eastus`, checked 2026-10-06; customer stamps deploy OpenAI to `openAiLocation`, default `westus3`) |
| **Endpoint** | `https://spaarke-openai-dev.openai.azure.com/` |
| **SKU** | S0 (Standard) |

**Model Deployments**:
| Deployment Name | Model | Purpose |
|-----------------|-------|---------|
| `gpt-4o-mini` | gpt-4o-mini (2024-07-18) | Document summarization; Fast/Standard model-tier default (ADR-016) |

**NOT yet deployed** (recommended, per `ai-advanced-capabilities-nda-r1` task 013 — see
`projects/ai-advanced-capabilities-nda-r1/notes/task-013-reasoning-provisioning.md`): a Reasoning-tier
deployment (recommended model `gpt-5`, `GlobalStandard` SKU) for `DocumentIntelligence:ReasoningModel`
(ADR-016 Reasoning tier — advisory/multi-step Actions, e.g. NDA-REVIEW). Env-blocked pending Azure
provisioning access; `ModelTierDeploymentResolver` falls back to `StandardModel` (`gpt-4o-mini`) until
this lands.

**App Service Settings** (bound to `DocumentIntelligenceOptions`, section `DocumentIntelligence`):
```
DocumentIntelligence__Enabled=true
DocumentIntelligence__OpenAiEndpoint=https://spaarke-openai-dev.openai.azure.com/
DocumentIntelligence__OpenAiKey=(from Key Vault: ai-openai-key)
DocumentIntelligence__SummarizeModel=gpt-4o-mini
DocumentIntelligence__ReasoningModel=(unset until task 013 provisioning lands; target deployment name TBD, recommended model gpt-5)
```

---

### Cosmos DB (AI Platform — spaarke-ai)

| Property | Value |
|----------|-------|
| **Name** | `spaarke-cosmos-dev` |
| **Resource Group** | `spe-infrastructure-westus2` |
| **Region** | West US 2 |
| **Capacity Mode** | Serverless |
| **Endpoint** | `https://spaarke-cosmos-dev.documents.azure.com:443/` |
| **Database** | `spaarke-ai` |
| **Bicep Module** | `infrastructure/bicep/modules/cosmos-db.bicep` |
| **Provisioning Script** | `scripts/Provision-CosmosDb.ps1` |

**Containers**:

| Container | Partition Key | TTL | Notes |
|-----------|--------------|-----|-------|
| `sessions` | `/userId` | 90 days (7,776,000 s) | AI conversation sessions |
| `prompts` | `/sessionId` | 90 days (7,776,000 s) | Individual prompt/completion pairs |
| `audit` | `/tenantId` | None (-1) | Immutable audit trail; analyticalStorageTtl=-1 |
| `memory` | `/userId` | 90 days (7,776,000 s) | AI memory snapshots |
| `feedback` | `/userId` | None (-1) | User feedback on AI responses |

**Access Pattern**: Application code uses `DefaultAzureCredential` (Managed Identity). No connection strings or master keys in app settings. App Service managed identity is granted `Cosmos DB Built-in Data Contributor` (role ID `00000000-0000-0000-0000-000000000002`) scoped to the account.

**Deploy**:
```powershell
# Preview changes
.\scripts\Provision-CosmosDb.ps1 -Environment dev -WhatIf

# Apply
.\scripts\Provision-CosmosDb.ps1 -Environment dev
```

---

### Azure AI Content Safety (R2)

> **Corrected 2026-10-06 (task 246)**: there is no `spaarke-contentsafety-dev` account and no Content Safety API key. Shared dev serves Content Safety from the multi-service AIServices account `spaarke-openai-dev`, and the BFF authenticates with its managed identity.

| Property | Value |
|----------|-------|
| **Name** | `spaarke-openai-dev` (kind `AIServices`; shared with Azure OpenAI) |
| **Resource Group** | `spe-infrastructure-westus2` |
| **Region** | East US (as Azure reports it, 2026-10-06) |
| **Endpoint** | `https://spaarke-openai-dev.cognitiveservices.azure.com/` |
| **SKU** | S0 (Standard) |
| **Auth** | Managed identity. The BFF identity needs **Cognitive Services User** on the account ("Cognitive Services OpenAI User" does NOT cover Content Safety dataActions). |
| **Purpose** | Prompt injection detection (PromptShieldService) and groundedness annotation (GroundednessCheckService) |

**App Service Settings** (read by `AiSafetyModule` / `ContentSafetyAuthHandler`; shared dev BFF `spaarke-bff-dev`, RG `rg-spaarke-dev`):
```
AiSafety__ContentSafety__Endpoint=https://spaarke-openai-dev.cognitiveservices.azure.com/
AiSafety__ContentSafety__ManagedIdentity__Enabled=true
AiSafety__PromptShield__ChatPipelineEnabled=true
```

`AiSafety__ContentSafety__Endpoint` is **required** outside Development/Testing: the BFF refuses to start without it, and there is no default. `AiSafety__ContentSafety__ApiKey` is read only when set and is for local development; do not set it in a deployed environment.

**Customer stamps**: each stamp has its own `sprk-{customer}-{env}-contentsafety` account (kind `ContentSafety`, custom subdomain, local auth disabled; the stamp's user-assigned managed identity holds Cognitive Services User), deployed by `infrastructure/bicep/customer.bicep` via `modules/content-safety.bicep`. `customer.bicep` sets `AiSafety__ContentSafety__Endpoint`, and provisioning handler H4b re-applies it from H2a's `contentSafetyEndpoint` output. No customer vault holds a Content Safety key.

**APIs used**: `POST {endpoint}/contentsafety/text:shieldPrompt?api-version=2024-09-01` and `POST {endpoint}/contentsafety/text:detectGroundedness?api-version=2024-09-15-preview`

**Verify**: `./scripts/Verify-ContentSafetyResource.ps1` (keyless and read-only; calls both APIs with your own Entra token).

---

### Managed Identity

| Property | Value |
|----------|-------|
| **Type** | **User-assigned (UAMI)** — the App Service has **no** system-assigned identity (corrected 2026-08-14, code-quality-and-assurance-r3 task 060 / BFF Auth Surface Map §C) |
| **Principal (dev)** | `mi-bff-api-dev` — clientId `5967251e-171c-46fe-a6c2-ef843c90309d`, principalId `9fd47efb-7962-492b-ac44-e5ccd0268ebb` |
| **Principal (demo)** | _None — the old demo BFF identity `mi-bff-api-demo` was deleted on 2026-10-14 with the old demo environment; the demo is now the ACME stamp built by provisioning (T186), which gets its own stamp identity._ |
| **Purpose** | App-only Graph, `Services/Ai` Dataverse, Cosmos DB data plane, Key Vault secrets, Content Safety, AI Search, Service Bus (partial) |

> **Note**: The App Service pins the UAMI via the `AZURE_CLIENT_ID` app setting. The
> earlier `56ae2188-c978-4734-ad16-0bc288973f20` principal is **retired** (Phase-C-era) —
> any reference to it elsewhere is drift.

**Required Role Assignments**:
- Key Vault: `Key Vault Secrets User`
- Cosmos DB: `Cosmos DB Built-in Data Contributor` (role ID `00000000-0000-0000-0000-000000000002`, scoped to account `spaarke-cosmos-{env}`, granted by `infrastructure/bicep/modules/cosmos-db.bicep`)

---

## Dataverse Environment

| Property | Value |
|----------|-------|
| **Environment URL** | `https://spaarkedev1.crm.dynamics.com` |
| **Environment Name** | SPAARKE DEV 1 |
| **Application User** | `1e40baad-e065-4aea-a8d4-4b7ab273458c` |
| **Security Role** | System Administrator |

---

## Configuration Quick Reference

### PCF Control (MSAL.js)

```typescript
const msalConfig = {
    auth: {
        clientId: "5175798e-f23e-41c3-b09b-7a90b9218189",
        authority: "https://login.microsoftonline.com/a221a95e-6abc-4434-aecc-e48338a1b2f2",
        redirectUri: "https://spaarkedev1.crm.dynamics.com"
    }
};

const tokenScope = "api://1e40baad-e065-4aea-a8d4-4b7ab273458c/user_impersonation";
```

### BFF API (appsettings.json)

```json
{
  "AzureAd": {
    "Instance": "https://login.microsoftonline.com/",
    "TenantId": "a221a95e-6abc-4434-aecc-e48338a1b2f2",
    "ClientId": "1e40baad-e065-4aea-a8d4-4b7ab273458c",
    "Audience": "api://1e40baad-e065-4aea-a8d4-4b7ab273458c"
  },
  "Dataverse": {
    "ServiceUrl": "https://spaarkedev1.crm.dynamics.com"
  }
}
```

### BFF API (Environment Variables)

```
API_APP_ID=1e40baad-e065-4aea-a8d4-4b7ab273458c
API_CLIENT_SECRET=@Microsoft.KeyVault(SecretUri=...)
TENANT_ID=a221a95e-6abc-4434-aecc-e48338a1b2f2
Customer__Id=<customerId>
```

### Customer identity — the naming/identity chain

> Added 2026-09-29 by `unified-access-control-r2` task 123, per
> [D-14](../../projects/unified-access-control-r2/notes/D-14-customer-discriminator.md).
> Operator procedure (including what to do for a stamp that is not per-customer):
> [`SPAARKE-CUSTOMER-DEPLOYMENT-GUIDE.md` § 6.5.1](../guides/SPAARKE-CUSTOMER-DEPLOYMENT-GUIDE.md).

One value threads the whole customer stamp, and the BFF now reads it:

```
customerId  (assigned at provisioning intake; stored on sprk_dataverseenvironment.sprk_customerid)
   │
   ├─► rg-spaarke-{customerId}-{env}          the resource group
   │      ├─► sprk-{customerId}-{env}-kv      Key Vault  (the 8-char cap comes from THIS name)
   │      ├─► sprk{customerId}{env}sa         Storage    (strips hyphens — collision risk)
   │      ├─► sprk-{env}-{customerId}-uami    the BFF's managed identity
   │      └─► tags: { customer: customerId }
   │
   └─► Customer__Id app setting ──► CustomerOptions ──► CustomerIdentity   ← the runtime handle
```

🔴 **`tenantId` is NOT a customer discriminator.** Per D-12 every Model 1 customer lives in the *same*
Spaarke Entra tenant, so `tenantId` separates Entra tenants and nothing else. Anything keyed per customer
— a cache-key prefix, a log scope, a metric dimension — takes `CustomerIdentity.Id`, never `tenantId`.

⚠️ **`CustomerIdentity` is defence in depth, not the boundary.** The boundary is the dedicated
per-customer resource: per D-12 §3 and the ADR-009 amendment, Redis access control is per-**instance**,
not per-keyspace, so a customer-id key prefix is a convention our code enforces rather than one Redis
enforces. Nothing here softens the dedicated-per-customer-resource decision.

For the canonical user identifier — Entra `oid`, not `systemuserid`, because external CIAM contacts are
`contact` rows with no `systemuserid` at all — see D-14 §7.

---

## Client Secrets Lifecycle

### Client Secrets Inventory

Two app registrations have active client secrets used by the BFF API:

| App Registration | Client ID | Secret Prefix | Expires | Purpose |
|------------------|-----------|---------------|---------|---------|
| **BFF API App** | `1e40baad-e065-4aea-a8d4-4b7ab273458c` | `[redacted]` | 2027-12-18 | ~~OBO token exchange (Graph, Dataverse), Playbook retrieval~~ — **nothing reads this since 2026-08-24** (task 033); the BFF uses a managed-identity federated credential |
| **DSM-SPE Dev 2** | `170c98e1-d486-4355-bcbe-170454e0207c` | `[redacted]` | 2027-09-22 | Dataverse ServiceClient S2S auth (`AuthType=ClientSecret`) |

### BFF API App Secrets (`1e40baad`)

> ### 🔴 Security note added 2026-08-24 (`spaarke-auth-v4-dataverse-MI` task 033)
>
> **Partial client-secret values were committed to this file and are in git history.** The column was
> captioned *"First 5 chars"*, but the entries held **7 and 12** characters of live 40-character Entra
> client secrets — committed 2026-03-09 in `c1803e99a`. They have been
> **redacted here**, which fixes the working tree but **not the history**.
>
> Assessment, stated plainly rather than reassuringly:
> - A 12-character prefix is **not** directly usable, but it is a real partial-credential disclosure and it
>   narrows an offline search. It should never have been written down.
> - `BFF-API-ClientSecret` (the 12-char entry) is **retired** — deleted from Key Vault and app settings on
>   2026-08-24 — so its exposure is now moot.
> - `Dataverse-Checkout-20251218` (the 7-char entry) is **still a valid credential on the app registration
>   until 2027-12-18**, even though nothing reads it any more. Its prefix remains in history.
>
> **Owner decision required — not taken here.** Rewriting git history is destructive, affects every clone,
> and is out of this task's scope. The proportionate options are (a) rotate/delete
> `Dataverse-Checkout-20251218` on the app registration, which makes the historical prefix worthless and is
> cheap **because nothing reads it any more**, or (b) accept the residual risk and leave history alone.
> **(a) is recommended.** Booked to task 090.
>
> **Convention going forward**: never record any portion of a secret value. Use a **SHA-256 prefix**
> (`Convert.ToHexString(SHA256.HashData(...))[..12]`) — the same construction
> `IdentityConfigurationValidator.Fingerprint` and `OrderedCredentialClientProvider` already use to compare
> secrets in logs without either appearing.

| Created | Expires | Description | Fingerprint | Used By | Status |
|---------|---------|-------------|---------------|---------|--------|
| 2025-12-18 | 2027-12-18 | Dataverse-Checkout-20251218 | `[redacted]` | ~~Graph (OBO), Dataverse (OBO), Playbooks~~ — **no longer used by the BFF** since 2026-08-24 (task 033); the app-registration credential itself remains valid until expiry | ⚠️ Exists in Entra, **unreferenced** |

### DSM-SPE Dev 2 Secrets (`170c98e1`)

| Created | Expires | Description | First 5 chars | Used By | Status |
|---------|---------|-------------|---------------|---------|--------|
| 2025-09-29 | 2027-09-22 | BFF-API-ClientSecret | `[redacted]` | ~~Dataverse ServiceClient (S2S)~~ — attribution was already flagged stale further down this page; the KV entry was **deleted 2026-08-24** | ❌ Retired |

### Secret Storage Locations

| Environment | Storage Method | Config Key |
|-------------|----------------|------------|
| **Local Dev** | User Secrets (`dotnet user-secrets`) | `API_CLIENT_SECRET` |
| **Azure App Service** | App Settings (Environment Variables) | `API_CLIENT_SECRET` |
| **Production** (future) | Azure Key Vault reference | `@Microsoft.KeyVault(SecretUri=...)` |

### How to Set Secrets

**Local Development**:
```bash
cd src/server/api/Sprk.Bff.Api
dotnet user-secrets set "API_CLIENT_SECRET" "your-secret-value"
```

**Azure App Service**:
```bash
az webapp config appsettings set \
  --name spaarke-bff-dev \
  --resource-group rg-spaarke-dev \
  --settings API_CLIENT_SECRET="your-secret-value"
```

**Azure Key Vault** (future):
```bash
az keyvault secret set \
  --vault-name spaarke-spekvcert \
  --name API-CLIENT-SECRET \
  --value "your-secret-value"

# Then reference in App Service:
az webapp config appsettings set \
  --name spaarke-bff-dev \
  --resource-group rg-spaarke-dev \
  --settings API_CLIENT_SECRET="@Microsoft.KeyVault(SecretUri=https://spaarke-spekvcert.vault.azure.net/secrets/API-CLIENT-SECRET/)"
```

### Configuration Migration History

| Date | Change | Reason |
|------|--------|--------|
| 2025-12-18 | Created `[redacted]` secret | Document checkout feature deployment |
| 2026-01-07 | Consolidated to `API_CLIENT_SECRET` | Unified Graph, Dataverse, Playbook auth under single secret |

### Where This Secret Is Used

The `API_CLIENT_SECRET` is used by multiple services for service principal authentication:

1. **GraphClientFactory** - Microsoft Graph API calls (SPE operations)
2. **DataverseAccessDataSource** - Dataverse Web API calls (OBO token exchange for authorization)
3. **PlaybookService** - Dataverse Web API calls (playbook retrieval)

All three use the **same app registration** (`1e40baad-e065-4aea-a8d4-4b7ab273458c`) with different scopes:
- Graph: `https://graph.microsoft.com/.default`
- Dataverse: `https://spaarkedev1.crm.dynamics.com/.default`

---

## OBO Token Exchange for Dataverse

**Pattern**: On-Behalf-Of (OBO) authentication allows the BFF API to call Dataverse Web API with the user's permissions, not the service principal's permissions.

### When OBO Is Used

| Service | OBO Usage | Purpose |
|---------|-----------|---------|
| **GraphClientFactory** | ✅ Yes (SPE operations) | Download files from SharePoint Embedded using user's Graph token |
| **DataverseAccessDataSource** | ✅ Yes (authorization checks) | Validate user has Read access to documents via direct query |
| **PlaybookService** | ❌ No (service principal) | Retrieve playbook definitions (system operation, no user context required) |

### OBO Flow for Dataverse Authorization

This is the complete flow for AI Summary/Analysis authorization:

```
1. User authenticates to PCF (MSAL.js)
   → Acquires token for BFF API scope: api://1e40baad-e065-4aea-a8d4-4b7ab273458c/user_impersonation
   → Token contains user's Azure AD OID claim

2. PCF calls BFF endpoint: POST /api/ai/analysis/execute
   → Headers: Authorization: Bearer {user_bff_token}

3. BFF extracts user token from request
   → TokenHelper.ExtractBearerToken(httpContext)
   → Validates token audience and signature

4. BFF performs OBO exchange for Dataverse token
   → Uses MSAL.NET (Microsoft.Identity.Client)
   → Calls ConfidentialClientApplicationBuilder.AcquireTokenOnBehalfOf()
   → Input: User's BFF token
   → Output: Dataverse token with user's permissions
   → Scopes: https://spaarkedev1.crm.dynamics.com/.default

5. BFF sets Dataverse token on HttpClient
   → _httpClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", dataverseToken)

6. BFF queries Dataverse as the user
   → GET /api/data/v9.2/systemusers?$filter=azureactivedirectoryobjectid eq '{user_oid}'
   → GET /api/data/v9.2/sprk_documents({documentId})?$select=sprk_documentid
   → Both queries execute with user's permissions (row-level security enforced)

7. If queries succeed → User has access
   → Proceed with AI analysis
   → If queries fail (403/404) → User doesn't have access
   → Return 403 to PCF
```

### MSAL Configuration for OBO (delegated only)

**Code Location**: `src/server/shared/Spaarke.Dataverse/DataverseAccessDataSource.cs`

```csharp
// Build confidential client application — OBO requires a confidential client per OAuth spec
var app = ConfidentialClientApplicationBuilder
    .Create(clientId: "1e40baad-e065-4aea-a8d4-4b7ab273458c")
    .WithClientSecret(clientSecret: API_CLIENT_SECRET)  // BFF-API-ClientSecret from KV; retained for OBO only
    .WithAuthority(authority: "https://login.microsoftonline.com/a221a95e-6abc-4434-aecc-e48338a1b2f2")
    .Build();

// Acquire Dataverse token on behalf of user
var result = await app.AcquireTokenOnBehalfOf(
    scopes: new[] { "https://spaarkedev1.crm.dynamics.com/.default" },
    userAssertion: new UserAssertion(userAccessToken))
    .ExecuteAsync(cancellationToken);

string dataverseToken = result.AccessToken;
```

> **Auth v2 (ADR-028) note**: This `ConfidentialClientApplication` + `AcquireTokenOnBehalfOf` pattern applies ONLY to OBO exchange (acting on behalf of a user). For **app-only** Dataverse calls (background jobs, system operations), v2 mandates `DefaultAzureCredential` (managed identity) — the BFF App Service's MI is the Dataverse Application User. See [`docs/guides/auth-deployment-setup.md`](../guides/auth-deployment-setup.md) §6 for MI registration as Dataverse Application User.

### Required Azure AD Permissions

For OBO to work, the BFF API app registration **must** have:

**API Permissions (Delegated)**:
- `Dynamics CRM` → `user_impersonation` (delegated)
  - This allows the API to call Dataverse **as the user**

**Exposed API Scopes**:
- `api://1e40baad-e065-4aea-a8d4-4b7ab273458c/user_impersonation`
  - This is what the PCF control requests when acquiring tokens

**Known Client Applications**:
```json
{
  "knownClientApplications": ["5175798e-f23e-41c3-b09b-7a90b9218189"]
}
```
- This enables consent propagation: When user consents to PCF app, they also consent to BFF API calling Dataverse on their behalf

### OBO Token Characteristics

**User Token (Input)**:
- Audience: `api://1e40baad-e065-4aea-a8d4-4b7ab273458c`
- Contains: `oid` (user's Azure AD object ID), `scp` (scopes granted)
- Lifetime: 1 hour (default)

**Dataverse Token (Output)**:
- Audience: `https://spaarkedev1.crm.dynamics.com`
- Contains: `oid` (same user), `scp: user_impersonation`
- Lifetime: 1 hour (default)
- **Critical**: This token has the user's Dataverse permissions, NOT the service principal's

### Debugging OBO Issues

**A successful OBO read logs nothing at Warning or above.** Since #3730 the `[UAC-DIAG]` success lines
(`Using OBO authentication for user context`, the `GetUserAccessManyAsync START` line, the response bodies) are
`Debug`, so they do not reach Application Insights at the default level. Look for the failure markers instead,
which `DataverseAccessDataSource` still logs at `Warning` (or `Error`):

```kusto
traces
| where timestamp > ago(1h)
| where severityLevel >= 2
| where message has_any ("[UAC-DIAG]", "Could not find Dataverse user", "Failed to fetch access data", "OBO failed")
| project timestamp, severityLevel, message
| order by timestamp desc
```

| Marker (message starts with / contains) | Level | Meaning |
|---|---|---|
| `[UAC-DIAG] systemuser lookup failed: {StatusCode}` / `[UAC-DIAG] systemuser lookup threw` | Warning | The oid → systemuser lookup faulted (every document of the request denies, not cached) |
| `Could not find Dataverse user for Azure AD OID` | Warning | The lookup found no systemuser (`lookup faulted: False`) or faulted (`True`) |
| `[UAC-DIAG] RPA-FALLBACK: RetrievePrincipalAccess returned {StatusCode}` / `returned an unparseable body` / `threw` | Warning | No RPA answer; fell back to the read probe (rights capped at Read, not cached) |
| `[UAC-DIAG] Document query FAILED: StatusCode=` | Warning | The read probe did not return 2xx |
| `[UAC-DIAG] Access denied: {FailureReason}` | Warning | The probe was refused (403) or the document was not found (404) |
| `Failed to fetch access data for user` | Error | A document read (or the whole batch) threw; fail closed with None |
| `OBO failed - ...` | Error | The MSAL on-behalf-of exchange failed |

To see the success sequence, raise the `Spaarke.Dataverse.DataverseAccessDataSource` category to `Debug` on the
App Service temporarily.

**Common OBO Errors**:

| Error | Cause | Solution |
|-------|-------|----------|
| `AADSTS65001: The user or administrator has not consented` | Missing `user_impersonation` permission | Add Dynamics CRM delegated permission in Azure AD |
| `AADSTS50013: Assertion failed signature validation` | Wrong client secret | Verify `API_CLIENT_SECRET` matches Azure AD |
| `AADSTS700016: Application not found` | Wrong tenant or client ID | Verify tenant ID and BFF API client ID |
| `401 Unauthorized` after OBO | Token not set on HttpClient | Ensure `_httpClient.DefaultRequestHeaders.Authorization` is set |
| `404 RetrievePrincipalAccess not found` | Using wrong API with OBO token | Use direct query pattern instead |

### Direct Query Authorization Pattern

**Why**: `RetrievePrincipalAccess` Dataverse action doesn't work with OBO (delegated) tokens, only with application tokens.

**Solution**: Query the document directly. If the query succeeds, the user has Read access (Dataverse enforces this).

```csharp
// Direct query approach (works with OBO tokens)
var url = $"sprk_documents({resourceId})?$select=sprk_documentid";

using var requestMessage = new HttpRequestMessage(HttpMethod.Get, url)
{
    Headers = { Authorization = new AuthenticationHeaderValue("Bearer", dataverseToken) }
};

var response = await _httpClient.SendAsync(requestMessage, ct);

if (response.IsSuccessStatusCode)
{
    // User has Read access
    return AccessRights.Read;
}
else
{
    // 403 or 404 → User doesn't have access
    return AccessRights.None;
}
```

### Related Documentation

- **Full OBO Pattern**: `.claude/patterns/auth/obo-flow.md` (includes Dataverse-specific implementation)
- **Architecture Changes**: `projects/ai-summary-and-analysis-enhancements/ARCHITECTURE-CHANGES.md` (section 3: OBO Authentication Implementation)
- **Auth Patterns**: `docs/architecture/sdap-auth-patterns.md` (Dataverse OBO flow)

---

## Email Processing Configuration

### App Service Settings for Email Processing

| Setting | Value | Notes |
|---------|-------|-------|
| `EmailProcessing__Enabled` | `true` | Feature toggle |
| `EmailProcessing__EnableWebhook` | `true` | Enable webhook endpoint |
| `EmailProcessing__WebhookSecret` | (Key Vault) | HMAC-SHA256 secret |
| `EmailProcessing__DefaultContainerId` | `b!yLRdWEO...` | **MUST be Drive ID format** |

### DefaultContainerId Format

**Critical**: The `DefaultContainerId` must be in **Drive ID format** (`b!xxx`), NOT a raw GUID.

```
❌ WRONG: "58dd5db4-8043-4676-965e-c92e45f07221"
✅ CORRECT: "b!yLRdWEOAdkaWXskuRfByIRiz1S9kb_xPveFbearu6y9k1_PqePezTIDObGJTYq50"
```

**Setting via Azure CLI**:
```powershell
# Use PowerShell to avoid bash escaping issues with '!' character
az webapp config appsettings set `
  --name spaarke-bff-dev `
  --resource-group rg-spaarke-dev `
  --settings "EmailProcessing__DefaultContainerId=b!yLRdWEOAdkaWXskuRfByIRiz1S9kb_xPveFbearu6y9k1_PqePezTIDObGJTYq50"
```

**Note**: In bash, the `!` character causes history expansion issues. Use PowerShell or escape with `\!`.

### Email Processing Authentication

Email processing uses **app-only authentication** (not OBO) because:
1. Dataverse webhooks arrive without user context
2. Background job handlers have no `HttpContext`
3. The app uploads files on its own behalf

See [sdap-auth-patterns.md](sdap-auth-patterns.md) Pattern 6 for details.

---

## GUID Quick Lookup

| What | GUID |
|------|------|
| Tenant ID | `a221a95e-6abc-4434-aecc-e48338a1b2f2` |
| Dataverse (PCF) App | `5175798e-f23e-41c3-b09b-7a90b9218189` |
| BFF API App | `1e40baad-e065-4aea-a8d4-4b7ab273458c` |
| Graph Resource | `https://graph.microsoft.com` |
| Dataverse Resource | `https://spaarkedev1.crm.dynamics.com` |
| Email Container (Dev) | `b!yLRdWEOAdkaWXskuRfByIRiz1S9kb_xPveFbearu6y9k1_PqePezTIDObGJTYq50` |

---

## Verification Commands

```bash
# Check App Service configuration
az webapp config appsettings list --name spaarke-bff-dev -g rg-spaarke-dev

# Verify Key Vault access
az keyvault secret show --vault-name spe-kv-dev-67e2xz --name API-CLIENT-SECRET

# List Dataverse Application Users
pac admin list-service-principals --environment https://spaarkedev1.crm.dynamics.com

# Test token acquisition (PowerShell)
$token = az account get-access-token --resource api://1e40baad-e065-4aea-a8d4-4b7ab273458c
```

---

## Secret Rotation Procedure

When a client secret approaches expiration or is compromised, follow this procedure to rotate it with minimal downtime.

### Step 1: Identify Which Secret to Rotate

Refer to the [Client Secrets Inventory](#client-secrets-inventory) above. Determine which app registration's secret needs rotation:

| App Registration | Client ID | Current Secret Prefix | Expires |
|------------------|-----------|----------------------|---------|
| **BFF API App** | `1e40baad-e065-4aea-a8d4-4b7ab273458c` | `[redacted]` | 2027-12-18 |
| **DSM-SPE Dev 2** | `170c98e1-d486-4355-bcbe-170454e0207c` | `[redacted]` | 2027-09-22 |

### Step 2: Create New Secret in Azure AD

```bash
# Create a new client secret (valid for 24 months)
az ad app credential reset \
  --id <APP_CLIENT_ID> \
  --append \
  --display-name "Rotation-$(date +%Y%m%d)" \
  --end-date $(date -d "+24 months" +%Y-%m-%dT%H:%M:%SZ)
```

**Important**: Copy the secret value immediately -- it is only shown once.

### Step 3: Update Azure Key Vault

```bash
# Store the new secret in Key Vault
az keyvault secret set \
  --vault-name spaarke-spekvcert \
  --name <SECRET_NAME> \
  --value "<NEW_SECRET_VALUE>"
```

Secret names by app registration:

| App Registration | Key Vault Secret Name |
|------------------|-----------------------|
| **BFF API App** (`1e40baad-e065-4aea-a8d4-4b7ab273458c`) | `BFF-API-ClientSecret` (surfaced to config as `API_CLIENT_SECRET` and 4 other keys — see the shared-secret note in this doc) |

> **Corrected 2026-08-14 (code-quality-and-assurance-r3 task 060 / BFF Auth Surface Map §D).**
> This table previously mapped `BFF-API-ClientSecret` to "DSM-SPE Dev 2" (`170c98e1`). That
> was stale: `BFF-API-ClientSecret` holds the **BFF app registration** (`1e40baad`) secret
> (verified via `config/environments.json`), which is what the code requires for OBO.
> `170c98e1` ("DSM-SPE Dev 2") is a client SPA / `msalClient` (the Code Page client, see the
> `knownClientApplications` section earlier), **not** the BFF-secret holder.
>
> Other tables in this document that still attribute `BFF-API-ClientSecret` /
> "Dataverse ServiceClient (S2S)" to "DSM-SPE Dev 2" (the secret-history and rotation-inventory
> tables) are the same stale drift; the separate Dataverse S2S credential path has **zero code
> consumers** (consolidated to `API_CLIENT_SECRET` 2026-01-07). Reconciling the live-secret
> provenance in those tables requires portal confirmation and is left to the r1 provisioning /
> #3b (task 011) track — task 060 does not touch live secrets or the client-SPA app registration.

### Step 4: Update App Service Configuration

If using direct App Service settings (not Key Vault references):

```bash
az webapp config appsettings set \
  --name spaarke-bff-dev \
  --resource-group rg-spaarke-dev \
  --settings API_CLIENT_SECRET="<NEW_SECRET_VALUE>"
```

If using Key Vault references, the App Service will pick up the new secret automatically on next restart.

### Step 5: Restart App Service

The App Service must be restarted to pick up the new secret value:

```bash
az webapp restart \
  --name spaarke-bff-dev \
  --resource-group rg-spaarke-dev
```

Allow 30-60 seconds for the app to fully restart.

### Step 6: Verify the Rotation Worked

```bash
# Check health endpoint
curl https://spaarke-bff-dev.azurewebsites.net/healthz

# Check Dataverse-specific health (if applicable)
curl https://spaarke-bff-dev.azurewebsites.net/healthz/dataverse

# Check App Service logs for auth errors
az webapp log tail --name spaarke-bff-dev --resource-group rg-spaarke-dev
```

Expected results:
- Health endpoint returns 200 "Healthy"
- No `AADSTS` errors in logs
- No `401` or `403` responses in Application Insights

### Step 7: Remove Old Secret

Once the new secret is confirmed working (wait at least 1 hour to ensure all cached tokens have expired):

```bash
# List credentials to find the old secret's key ID
az ad app credential list --id <APP_CLIENT_ID> --query "[].{keyId:keyId, hint:hint, endDateTime:endDateTime}"

# Remove the old secret by key ID
az ad app credential delete --id <APP_CLIENT_ID> --key-id <OLD_KEY_ID>
```

### Step 8: Update Documentation

Update the [Client Secrets Inventory](#client-secrets-inventory) section in this document with the new secret prefix, creation date, and expiration date.

### Rotation Checklist

- [ ] New secret created in Azure AD (with `--append` to avoid downtime)
- [ ] New secret stored in Key Vault (`spaarke-spekvcert`)
- [ ] App Service configuration updated (if using direct settings)
- [ ] App Service restarted
- [ ] Health check passes
- [ ] No auth errors in logs for 1+ hour
- [ ] Old secret removed from Azure AD
- [ ] Documentation updated (this file)

---

## Production App Registrations

> ⚠️ **Historical: this no longer exists.** The shared production stack (`rg-spaarke-platform-prod`, `spaarke-bff-prod`,
> `sprk-platform-prod-kv`, `api.spaarke.com`) was deleted on 2026-08-31
> ([record](../assessments/azure-prod-stack-decommission-2026-08-31.md)). Provisioning step H3 now creates one
> BFF app registration per customer, which signs in with a federated credential instead of a client secret. The tables and
> manual steps up to "Related Articles" are kept as a record; do not follow them.

> **Created by**: `scripts/Register-EntraAppRegistrations.ps1`
> **Verified by**: `scripts/Test-EntraAppRegistrations.ps1`
> **Tenant**: Same as dev (`a221a95e-6abc-4434-aecc-e48338a1b2f2`)

### Production BFF API App (spaarke-bff-api-prod)

| Property | Value |
|----------|-------|
| **Display Name** | `spaarke-bff-api-prod` |
| **Application (client) ID** | *(set after creation — stored in Key Vault as `BFF-API-ClientId`)* |
| **Application ID URI** | `api://{client-id}` |
| **Platform** | Web |
| **Purpose** | Production BFF API: validates user tokens, performs OBO for Graph + Dataverse |

**Redirect URIs**:
```
https://api.spaarke.com/.auth/login/aad/callback
```

**Exposed API Scopes**:
```
api://{client-id}/user_impersonation
```

**API Permissions** (Delegated):
- Microsoft Graph: `Files.ReadWrite.All`, `Sites.ReadWrite.All`, `User.Read`, `Mail.Send`, `Mail.ReadWrite` (threaded replies: Graph `createReply` makes a draft)
- Dynamics CRM: `user_impersonation`

**Known Client Applications**: *(configured after PCF and Code Page prod client registrations are created)*

**Key Vault Secrets** (`sprk-platform-prod-kv`):

| Secret Name | Content |
|-------------|---------|
| `TenantId` | `a221a95e-6abc-4434-aecc-e48338a1b2f2` |
| `BFF-API-ClientId` | Application (client) ID |
| `BFF-API-ClientSecret` | Client secret (24-month expiry) |
| `BFF-API-Audience` | `api://{client-id}` |

---

### Production Dataverse S2S App — REMOVED

> **Removed 2026-08-14 (code-quality-and-assurance-r3 task 060).** There is no separate
> Dataverse server-to-server app registration in the provisioning model. The former
> `spaarke-dataverse-s2s-*` credential path had **zero code consumers** — Dataverse S2S
> access was consolidated onto the **BFF app registration's** credential (`API_CLIENT_SECRET` /
> KV `BFF-API-ClientSecret`) on 2026-01-07 (see the consolidation note earlier in this
> document). The BFF app registration (`1e40baad-e065-4aea-a8d4-4b7ab273458c` in dev) is the
> single Dataverse Application User. The `Dataverse-S2S-ClientId` / `Dataverse-S2S-ClientSecret`
> Key Vault secrets are obsolete and were dropped from provisioning; an operator should delete
> them from any live vault.
>
> **Scope note**: the dev-era docs conflated the S2S label with the "DSM-SPE Dev 2"
> (`170c98e1`) **client SPA** used by Code Pages (still live as a `knownClientApplications`
> client). Task 060 removes only the *separate Dataverse S2S credential/app-reg concept + its
> `Dataverse-S2S-*` KV secrets*; it does **not** retire the `170c98e1` client-SPA registration,
> and any live-env app-registration deletion is the r1 provisioning track's job.

---

### Production vs Dev Comparison

| Property | Dev | Production |
|----------|-----|------------|
| **BFF API Name** | SPE BFF API | spaarke-bff-api-prod |
| **BFF API Client ID** | `1e40baad-e065-4aea-a8d4-4b7ab273458c` | *(after creation)* |
| **App Service** | `https://spaarke-bff-dev.azurewebsites.net` (until 2026-05-24: `spe-api-dev-67e2xz`) | `https://api.spaarke.com` |
| **Secret Storage** | App Service settings / user-secrets | Key Vault (`sprk-platform-prod-kv`) |
| **Naming** | Legacy (pre-convention) | FR-11 compliant (`spaarke-` prefix) |

---

### Post-Creation Manual Steps

1. **Admin Consent**: Global Administrator must grant admin consent for the BFF API registration
2. **Dataverse Application User**: After Dataverse environment provisioning, register the BFF API app as an Application User with an appropriate security role
3. **Known Client Applications**: After PCF/Code Page production client registrations are created, add their client IDs to `knownClientApplications` on the BFF API app
4. **SPE Container Type Registration**: Run `Register-BffApi-WithCertificate.ps1` (modified for prod) to register the BFF API with the production SPE container type

---

## Production Custom Domain & SSL

> ⚠️ **Historical: this no longer exists.** The shared production stack (`rg-spaarke-platform-prod`, `spaarke-bff-prod`,
> `sprk-platform-prod-kv`, `api.spaarke.com`) was deleted on 2026-08-31
> ([record](../assessments/azure-prod-stack-decommission-2026-08-31.md)). Customer APIs use
> `https://sprk-{customerId}-prod-api.azurewebsites.net`. Do not run the commands in this section.

> **Configured by**: `scripts/Configure-CustomDomain.ps1`
> **Verified by**: `scripts/Test-CustomDomain.ps1`

### Custom Domain Configuration

| Property | Value |
|----------|-------|
| **Custom Domain** | `api.spaarke.com` |
| **App Service** | `spaarke-bff-prod` |
| **Default Hostname** | `spaarke-bff-prod.azurewebsites.net` |
| **Resource Group** | `rg-spaarke-platform-prod` |
| **SSL Certificate** | Azure-managed (auto-renewal) |
| **HTTPS-Only** | Enabled (HTTP -> HTTPS redirect) |

### DNS Records Required

| Type | Name | Value | TTL |
|------|------|-------|-----|
| CNAME | `api` | `spaarke-bff-prod.azurewebsites.net` | 3600 |

**Alternative** (if CNAME not supported at apex):
- A record: `api` -> App Service IP
- TXT record: `asuid.api` -> domain verification ID

### SSL Certificate Details

- **Type**: Azure-managed free certificate
- **Auto-Renewal**: Yes (Azure handles renewal automatically)
- **Binding**: SNI SSL
- **Coverage**: `api.spaarke.com`

### CORS Configuration

CORS origins are added per customer as they onboard:

```bash
# Add origin for a new customer's Dataverse environment
az webapp cors add \
  --name spaarke-bff-prod \
  --resource-group rg-spaarke-platform-prod \
  --allowed-origins "https://spaarke-{customer}.crm.dynamics.com"
```

### Endpoints

| URL | Purpose |
|-----|---------|
| `https://api.spaarke.com/healthz` | Health check endpoint |
| `https://api.spaarke.com/ping` | Lightweight ping |
| `https://api.spaarke.com/api/*` | BFF API endpoints |

### Verification

```powershell
# Full verification suite
.\Test-CustomDomain.ps1

# Quick manual checks
curl https://api.spaarke.com/healthz
nslookup api.spaarke.com
```

---

## Related Articles

- [sdap-auth-patterns.md](sdap-auth-patterns.md) - Auth flow implementation
- [auth-security-boundaries.md](auth-security-boundaries.md) - Security zones
- [auth-performance-monitoring.md](auth-performance-monitoring.md) - Monitoring

---

*Extracted from AUTHENTICATION-ARCHITECTURE.md resource inventory and GUID reference*
