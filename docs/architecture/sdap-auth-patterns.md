---
> **Auth v2 / [ADR-028](../../.claude/adr/ADR-028-spaarke-auth-architecture.md) status (2026-05-19)**
>
> This document has been updated for Spaarke Auth v2:
> - **OBO flow taxonomy + server-side patterns** (`GraphClientFactory`, endpoint filter inventory, OBO vs app-only decision matrix, CORS preflight) — canonical in v2.
> - **App-only Graph** (Pattern 3, 6) — updated to `DefaultAzureCredential` (managed identity) per ADR-028; `ClientSecretCredential` is local-dev fallback only.
> - **Pattern 7 (token acquisition)** — rewritten to the v2 two-layer model (`InMemoryCache` over pluggable `AuthStrategy`). The retired 6-strategy cascade is documented as "Pre-v2 historical".
> - **Pattern 8 (cross-iframe sharing)** — updated to MSAL `localStorage` (browser SOP) replacing the retired `window.__SPAARKE_BFF_TOKEN__` bridge.
> - **MUST NOT** reference `BridgeStrategy`, `XrmStrategy`, `MsalSilentStrategy`, `MsalRedirectStrategy`, `window.__SPAARKE_BFF_TOKEN__`, `tokenBridge`, `accessToken: string` typed props. Use `useAuth()` + `authenticatedFetch` from `@spaarke/auth`.
>
> See also: [`auth-deployment-setup.md`](../guides/auth-deployment-setup.md) for the operator runbook.
---

# SDAP Authentication Patterns Architecture

> **Last Updated**: 2026-05-14
> **Last Reviewed**: 2026-05-14
> **Reviewed By**: post-SSO-binding sweep (Opus 4.7)
> **Status**: Current (reflects 2026-05-12 SSO binding fix + 2026-05-14 CORS hardening)
> **Purpose**: Nine-pattern authentication taxonomy governing how every component in SDAP acquires tokens and authorizes operations.
>
> ⚠️ **Operational note**: `@spaarke/auth` is bundled at build time into every consumer. Changing the library requires rebuilding and redeploying ~30 consumers individually. See [Library Distribution](#library-distribution--bundling-reality) below and the [consumer rebuild tracker](../../projects/auth-sso-and-email-wizard-2026-05/CONSUMER-REBUILD-STATUS.md).

---

## Overview

SDAP authentication is organized into nine distinct patterns that cover every token acquisition and exchange scenario across the platform — from PCF controls embedded on Dataverse forms, to background job processing with no user context, to standalone React Code Pages bootstrapping MSAL in an iframe.

The key architectural decision is the split between **On-Behalf-Of (OBO)** and **app-only** authentication. SharePoint Embedded (SPE) containers enforce user-level permissions, meaning app-only tokens receive 403 on file operations. This forces OBO for all user-facing file access and drives the design of `GraphClientFactory`, which provides `ForUserAsync()` (OBO, per-request) and `ForApp()` (app-only, cached singleton).

Authorization is enforced at the endpoint level via endpoint filters (ADR-008) — there is no global authorization middleware. Each filter implements `IEndpointFilter` and is attached to specific endpoint groups using extension methods like `.AddDocumentAuthorizationFilter("read")`.

---

## Component Structure

| Component | Path | Responsibility |
|-----------|------|---------------|
| `GraphClientFactory` | `src/server/api/Sprk.Bff.Api/Infrastructure/Graph/GraphClientFactory.cs` | Creates Graph clients via OBO (`ForUserAsync`) or app-only (`ForApp`). OBO tokens cached in Redis. App-only client cached as Lazy singleton. |
| `IGraphClientFactory` | `src/server/api/Sprk.Bff.Api/Infrastructure/Graph/IGraphClientFactory.cs` | Contract: `ForUserAsync(HttpContext, CancellationToken)` and `ForApp()` |
| `SimpleTokenCredential` | `src/server/api/Sprk.Bff.Api/Infrastructure/Graph/SimpleTokenCredential.cs` | Wraps a pre-acquired OBO access token as `TokenCredential` for Graph SDK v6 |
| `GraphTokenCache` | `src/server/api/Sprk.Bff.Api/Services/GraphTokenCache.cs` | Redis cache for OBO tokens. SHA256-hashed keys. 55-min TTL. Graceful degradation on cache failure. |
| `TokenHelper` | `src/server/api/Sprk.Bff.Api/Infrastructure/Auth/TokenHelper.cs` | Extracts bearer token from `Authorization` header. Throws `UnauthorizedAccessException` if missing. |
| `AuthorizationService` | `src/server/shared/Spaarke.Core/Auth/AuthorizationService.cs` | Chain-of-responsibility rule evaluator. Queries Dataverse for access snapshot, evaluates `IAuthorizationRule` chain, fail-closed on error. |
| `DocumentAuthorizationFilter` | `src/server/api/Sprk.Bff.Api/Api/Filters/DocumentAuthorizationFilter.cs` | Endpoint filter for document operations. Extracts user ID from claims, resource ID from route. |
| `AiAuthorizationFilter` | `src/server/api/Sprk.Bff.Api/Api/Filters/AiAuthorizationFilter.cs` | Endpoint filter for AI endpoints. Extracts document IDs from request body, validates via `IAiAuthorizationService`. |
| `EntityAccessFilter` | `src/server/api/Sprk.Bff.Api/Api/Filters/EntityAccessFilter.cs` | Validates user can associate documents with target entity. Runs after `OfficeAuthFilter`. |
| `SpeFileStore` | `src/server/api/Sprk.Bff.Api/Infrastructure/Graph/SpeFileStore.cs` | Facade delegating to `ContainerOperations`, `DriveItemOperations`, `UploadSessionManager`, `UserOperations` |
| `DriveItemOperations` | `src/server/api/Sprk.Bff.Api/Infrastructure/Graph/DriveItemOperations.cs` | File listing, download, delete. Uses `IGraphClientFactory` for both app-only and OBO clients. |

### Endpoint Filter Inventory

| Filter | Applied To | Authorization Model |
|--------|-----------|-------------------|
| `DocumentAuthorizationFilter` | Document CRUD endpoints | Claims-based user ID + route resource ID |
| `AiAuthorizationFilter` | AI analysis endpoints | Claims-based user ID + request body document IDs |
| `AnalysisAuthorizationFilter` | Analysis endpoints | Document-level access |
| `CommunicationAuthorizationFilter` | Email/communication endpoints | Communication permissions |
| `EntityAccessFilter` | Office save endpoints | Entity association permissions |
| `ExternalCallerAuthorizationFilter` | External-facing endpoints | External caller validation |
| `FinanceAuthorizationFilter` | Finance + scorecard endpoints | Per-record caller rights on the exact id each route acts on (task 130) |
| `JobOwnershipFilter` | Background job endpoints | Job ownership verification |
| `OfficeAuthFilter` | Office add-in endpoints | Office token validation |
| `PlaybookAuthorizationFilter` | Playbook endpoints | Playbook access |
| `RecordSearchAuthorizationFilter` | Record search endpoints | Search permissions |
| `SemanticSearchAuthorizationFilter` | Semantic search endpoints | Search access |
| `SpeAdminAuthorizationFilter` | SPE admin endpoints | Admin role verification |
| `TenantAuthorizationFilter` | Tenant-scoped endpoints | Tenant membership |
| `WorkspaceAuthorizationFilter` | Workspace endpoints | Workspace membership |
| `WorkspaceLayoutAuthorizationFilter` | Layout endpoints | Layout permissions |
| `VisualizationAuthorizationFilter` | Visualization endpoints | Visualization access |

---

## Nine-Pattern Taxonomy

| # | Pattern | When to Use | Auth Type |
|---|---------|-------------|-----------|
| 1 | **MSAL.js in PCF** | PCF controls acquiring BFF API tokens via `acquireTokenSilent` | Delegated |
| 2 | **OBO for Graph API** | BFF calling Graph for file operations, send-as-user email — user context required | OBO (delegated) |
| 3 | **ClientSecret for Dataverse** | BFF metadata queries to Dataverse — no per-user context needed | App-only |
| 4 | **OBO for AI file access** | AI analysis downloading SPE files — app-only returns 403; user identity maps to SPE permissions | OBO (delegated) |
| 5 | **OBO for Dataverse authorization** | AI authorization checks — `RetrievePrincipalAccess` does NOT work with OBO tokens; use direct query pattern | OBO (delegated) |
| 6 | **App-only for email processing** | Webhooks and background jobs — no HttpContext, no user context | App-only |
| 7 | **MSAL ssoSilent for Code Pages** | React Code Pages embedded as iframe or opened via `navigateTo` — dual strategy: Xrm platform first, MSAL ssoSilent fallback | Delegated |
| 8 | **MSAL localStorage cache sharing (v2)** | Same-origin tabs/iframes share MSAL's `localStorage` cache via browser SOP — eliminates 500-1300ms MSAL init per context. **Replaces the retired `window.__SPAARKE_BFF_TOKEN__` bridge** (Spaarke Auth v2 / ADR-028). | Cache reuse |
| 9 | **resolveRuntimeConfig + initAuth for wizard code pages** | Standalone dialog code pages under `src/solutions/` — `fetch.bind(window)` returns 401; must use `authenticatedFetch` from `@spaarke/auth` | Delegated |

---

## Data Flow

### OBO Token Exchange (Pattern 2 — Primary Flow)

1. **PCF/Code Page** sends request to BFF API with bearer token (audience: `api://{BFF-AppId}/user_impersonation`)
2. **TokenHelper.ExtractBearerToken** extracts the token from the `Authorization` header
3. **GraphClientFactory.ForUserAsync** receives the HttpContext
4. **GraphTokenCache** computes SHA256 hash of the user token and checks Redis
5. **Cache hit** (~5ms): Returns cached Graph token, wraps in `SimpleTokenCredential`, creates `GraphServiceClient`
6. **Cache miss** (~200ms): MSAL `AcquireTokenOnBehalfOf` exchanges user token for Graph token with scope `https://graph.microsoft.com/.default`
7. **GraphTokenCache** stores the new Graph token in Redis (55-min TTL, keyed by SHA256 hash)
8. **GraphServiceClient** is returned, configured with the OBO token and `IHttpClientFactory`-provided HttpClient (retry, circuit breaker, timeout)

### App-Only Flow (Pattern 3, 6 — Auth v2 / ADR-028 canonical)

1. **GraphClientFactory.ForApp** returns a cached `Lazy<GraphServiceClient>` singleton
2. The singleton uses **`DefaultAzureCredential`** (managed identity) when `Graph__ManagedIdentity__Enabled=true` — canonical per ADR-028. `ClientSecretCredential` is the local-dev fallback only.
3. In Azure environments, the BFF's user-assigned managed identity (`Graph:ManagedIdentity:ClientId`) must have appropriate Graph application permissions granted (see [`SPAARKE-CUSTOMER-DEPLOYMENT-GUIDE.md`](../guides/SPAARKE-CUSTOMER-DEPLOYMENT-GUIDE.md) §7.7). For mailbox-scoped operations (`Mail.*`), Exchange `ApplicationAccessPolicy` must scope the MI to allowed mailboxes (§7).
4. Scope: `https://graph.microsoft.com/.default` via `AzureIdentityAuthenticationProvider`
5. Uses beta endpoint (`https://graph.microsoft.com/beta`) for SPE admin operations

### Endpoint Authorization Flow (ADR-008)

1. Request arrives at endpoint with `.AddEndpointFilter<XxxAuthorizationFilter>()`
2. Filter extracts user identity from JWT claims (`oid` → `objectidentifier` → `NameIdentifier` fallback chain)
3. Filter extracts resource ID from route values or request body
4. Filter calls `AuthorizationService.AuthorizeAsync(context)`
5. `AuthorizationService` fetches access snapshot from Dataverse via `IAccessDataSource`
6. Ordered `IAuthorizationRule` chain evaluates: first non-Continue decision wins
7. **Default-deny**: if no rule decides, authorization is denied (fail-closed)
8. On error: fail-closed with deny + audit log

---

## OBO vs App-Only Decision Matrix

| Use Case | Auth Type | Why |
|---------|-----------|-----|
| AI analysis (Document Profile, Playbooks) | OBO | SPE containers enforce user-level permissions; app-only returns 403 |
| PCF file upload / download | OBO | User is accessing their own files; SPE enforces permissions |
| Email webhook processing | App-only | No user context in webhook delivery |
| Background job file upload | App-only | No HttpContext in job handlers |
| Dataverse metadata queries (BFF) | ClientSecret | No per-user permissions needed |
| Dataverse authorization checks | OBO | Must query as the user to enforce row-level security |
| Container creation / admin | App-only | Platform-level operation, not user-scoped |
| Folder listing (cache-aside) | App-only | `DriveItemOperations` uses `ForApp()` for cached listings |

---

## Pattern Details

### Pattern 2: OBO for Graph — GraphClientFactory

OBO exchanges the user's BFF token for a Graph token. The exchange result is cached in Redis (55-min TTL, keyed by SHA-256 hash of the input token). Cache hit: ~5ms. Cache miss (OBO exchange): ~200ms.

**Scope**: Always use `https://graph.microsoft.com/.default` (not individual Graph scopes). Using individual scopes causes AADSTS70011 errors.

**App-only client**: Cached as `Lazy<GraphServiceClient>` singleton — credential and auth provider are stateless and thread-safe. OBO clients remain per-request since they depend on user tokens.

**API version**: OBO clients use v1.0 endpoint. App-only clients use beta endpoint (for SPE admin operations).

### Pattern 4: OBO for AI File Access (incl. Post-Upload RAG Indexing)

> **Superseded for record-backed files by unified-access-control-r2 task 171 (2026-10-06).** When a `sprk_document` stands behind the bytes, the BFF decides access in Dataverse and then reads or writes SPE app-only, after the document-pointer check. That holds for indexing too: `IFileIndexingService.IndexFileAsync` indexes app-only whenever the request names a document, and a Service Bus job (`RagIndexingJobHandler`) can read user-uploaded files. OBO remains only for drive items that no record stands behind. The binding rule is [`.claude/constraints/auth.md`](../../.claude/constraints/auth.md) "SPE File Access — broker-only byte identity"; the overview is [`SPAARKE-AUTH-ARCHITECTURE.md` §4.9.5](SPAARKE-AUTH-ARCHITECTURE.md). The text below is the 2026-06-08 rule, kept as history.

AI analysis services **must use OBO** (`DownloadFileAsUserAsync(httpContext, ...)`) to download SPE files. App-only tokens do not have SPE container-level permissions. `HttpContext` must be propagated through the entire call chain from endpoint to file access: endpoint handler -> service -> `DriveItemOperations` -> `IGraphClientFactory.ForUserAsync(httpContext)`.

#### Writer-Identity Matching Rule (binding — 2026-06-08, post-Phase-3a UAT incident)

**The identity that READS an SPE file must match the identity that WROTE it**, unless the reader's app id is explicitly registered as a guest app on the SPE container type. Spaarke's MI is intentionally NOT registered (per [`managed-identity-resource-rbac.md`](../../.claude/patterns/auth/managed-identity-resource-rbac.md) — MI grants cover Key Vault, Cognitive Services, Cosmos; **not SPE**). This produces a hard constraint on which dispatch mechanism is allowed for any background SPE operation:

| File written by | Read by (later) | Allowed dispatch | Why |
|---|---|---|---|
| **User (OBO)** via wizard upload, PCF, Code Page | **User (OBO)** — same request scope | **Sync inline only** (`IFileIndexingService.IndexFileAsync(httpContext, ...)`) | User wrote the file; only the same user can read it. Service Bus jobs run later under MI which is NOT on the ACL. |
| **MI (app-only)** via Office Add-in finalize, Email-to-Document, post-analysis re-index | MI (app-only) — background | **Async Service Bus + `RagIndexingJobHandler`** OR sync `IFileIndexingService.IndexFileAppOnlyAsync` | MI is the writer; MI is on the file's ACL. |
| User (OBO) | MI (app-only) — background | **❌ NOT ALLOWED — will 403** *(superseded by task 171 when a `sprk_document` stands behind the file: allowed, after the document-pointer check)* | Writer-identity mismatch. The 2026-06-08 Phase 3a UAT incident proved this empirically. |

**`IPostUploadIndexingEnqueuer` enforced this split** (as of task 171 the split is by whether a record stands behind the file, not by writer; see the note above):
- `EnqueueIfApplicableAsync(request, httpContext, ct)` — in the request scope; `IndexFileAsync` reads app-only when the request names a document, OBO otherwise
- `EnqueueAppOnlyIfApplicableAsync(request, ct)` — async Service Bus enqueue, for record-backed files and files the BFF wrote itself

**Operational consequence (2026-06-08; no longer forced for record-backed files since task 171)**: synchronous OBO indexing means the user-upload request response time includes indexing latency (~5-10 s for typical PDF). This is unavoidable without either (a) registering the MI as a guest app on the SPE container type — an architectural change that deviates from Spaarke's current SPE permission model — or (b) persisting OBO tokens across requests (token TTL makes this fragile). Both alternatives were rejected on 2026-06-08; the sync OBO path is canonical.

### Pattern 5: Dataverse Authorization — Direct Query Pattern

`RetrievePrincipalAccess` does NOT work with OBO (delegated) tokens — returns HTTP 404 (`0x80060888`). Use the direct query pattern instead: `GET /sprk_documents({id})?$select=sprk_documentid` with the OBO token. Success (200) = user has Read access; failure (403/404) = no access. This leverages Dataverse's native row-level security.

**Critical bug that was fixed**: After OBO exchange, the token must be explicitly set on the HttpClient (`_httpClient.DefaultRequestHeaders.Authorization = Bearer {oboToken}`). Forgetting this causes subsequent requests to use the old service principal token and return 401.

### Pattern 7: `SpaarkeAuthProvider` Two-Layer Token Acquisition (Spaarke Auth v2 — ADR-028)

Token acquisition for all internal Spaarke surfaces (PCFs + Code Pages + Office Add-ins) routes through `SpaarkeAuthProvider.getAccessToken()`, which composes a JWT-aware in-memory cache around a pluggable `AuthStrategy`.

| Layer | Component | Behavior |
|-------|-----------|----------|
| 1 | `InMemoryCache` wrapper | Validates JWT `exp` with 5-min buffer; returns cached token if fresh, otherwise delegates. |
| 2 | `AuthStrategy` (pluggable) | `BrowserMsalStrategy` (Dataverse) or `OfficeNaaStrategy` (Office Add-ins). Calls MSAL `acquireTokenSilent` → `ssoSilent` → `acquireTokenPopup` in order. |

Cross-tab/iframe sharing is handled by MSAL's `localStorage` cache (same-origin browser SOP); no separate sharing layer. `BroadcastChannel('spaarke-auth-events')` carries logout/invalidation messages only — never tokens.

> **Pre-v2 historical**: The original 6-strategy cascade (CacheStrategy → SessionStorageStrategy → BridgeStrategy → XrmStrategy → MsalSilentStrategy → MsalPopupStrategy) was deleted in Spaarke Auth v2 (Phase A). `BridgeStrategy` (`window.__SPAARKE_BFF_TOKEN__`) and `SessionStorageStrategy` (`__spaarke_bff_token_cache__`) were retired because MSAL's `localStorage` cache covers their use cases through browser-enforced same-origin policy, without a window-global token transport surface. `XrmStrategy` was retired because Xrm tokens are Dataverse-scoped only and never work for BFF API calls. See [ADR-028](../../.claude/adr/ADR-028-spaarke-auth-architecture.md) §"What was retired".

**Required MSAL config (binding, 2026-05-12)**:
- `cacheLocation: 'localStorage'` — must survive tab close so neighbor tabs don't re-prompt
- `storeAuthStateInCookie: true` on msal-browser 3.x/4.x — required for `ssoSilent` under 3rd-party cookie blocking; the option does not exist in 5.x
- `authority: https://login.microsoftonline.com/{tenantId}` resolved at bootstrap from `Xrm.Utility.getGlobalContext().organizationSettings.tenantId` via frame-walk. **NEVER `/organizations` or `/common`** — AAD can't disambiguate which tenant's session cookie to use inside an iframe, so `ssoSilent` fails.

`@spaarke/auth/src/config.ts` exposes `resolveTenantFromXrm()` and `getDefaultAuthority()` so consumers that omit the `authority` field get the correct value automatically. **Prefer omitting `authority`** over passing it explicitly.

**Client IDs**: Code Pages use `170c98e1-d486-4355-bcbe-170454e0207c` (DSM-SPE Dev 2). PCF controls use `5175798e-f23e-41c3-b09b-7a90b9218189`. Both are in `knownClientApplications` on the BFF app.

**Canonical reference**: [`/.claude/patterns/auth/spaarke-sso-binding.md`](../../.claude/patterns/auth/spaarke-sso-binding.md)

### Pattern 9: Wizard Code Pages — Tenant ID at Bootstrap

`resolveRuntimeConfig().tenantId` is **empty on first page load** — `Xrm.organizationSettings.tenantId` initializes asynchronously. After `initAuth()` completes, call `getAuthProvider().getTenantId()` to get the JWT-sourced tenant ID from `msal.getAllAccounts()[0].tenantId`. This is authoritative.

**`resolveTenantIdSync()` resolution order** (for synchronous click handlers):
1. MSAL authority URL (if tenant-specific authority was provided)
2. `msal.getAllAccounts()[0].tenantId` (JWT-sourced — correct post-auth)
3. `Xrm.organizationSettings.tenantId` (reliable for PCF, unreliable for standalone bootstrap)

---

## Single Canonical Auth Service — Coverage

Every Spaarke-internal browser surface routes through one library: **`@spaarke/auth`** at [`src/client/shared/Spaarke.Auth`](../../src/client/shared/Spaarke.Auth/). This guarantees the MSAL invariants INV-1..INV-8 (localStorage + cookie state + tenant-specific authority + UPN-not-display-name as loginHint + omit authority in initAuth + one PCA via getAuthProvider + bundling reality) are applied uniformly. Direct `PublicClientApplication` use is **forbidden** on internal surfaces (per ADR-028).

| Surface | Components | Auth Source | Status |
|---|---|---|---|
| PCF controls (Dataverse forms) | 7 — see consumer tracker | `@spaarke/auth` via `initAuth()` in React `useEffect` | ✅ Canonical |
| Code Pages (`src/solutions/*`, `src/client/code-pages/*`) | 12 | `@spaarke/auth` via `await initAuth({...})` in `main.tsx` (single call; ADR-028) | ✅ Canonical (v2) |
| Office Add-ins (`src/client/office-addins/`) | Outlook + Word add-ins | `@azure/msal-browser` directly | ⚠️ **Documented exception** — no Xrm available; future work to add an `OfficeStrategy` to `SpaarkeAuthProvider` |
| External Workspace SPA (`src/client/external-spa/`) | B2B portal | Per-tab `sessionStorage` MSAL config | ⚠️ **Intentional exception** — B2B users, different cookie/auth model |
| Dataverse JS webresources (legacy) | `sprk_DocumentOperations.js` etc. | `Xrm.WebApi` only | ✅ No new ones (ADR-006); existing use Xrm not MSAL |
| BFF API server-side | `Sprk.Bff.Api` | MSAL.NET `ConfidentialClientApplication` + OBO | N/A — different runtime, see Pattern 2 |
| ~~Dataverse plugins~~ | — | — | N/A — Spaarke ships no Dataverse plugins (ADR-002, updated 2026-09-25) |

**Rule for new components**: any new browser-side Spaarke surface that calls the BFF MUST consume `@spaarke/auth`. Exceptions require an ADR.

---

## Library Distribution & Bundling Reality

`@spaarke/auth` is a **TypeScript library bundled at build time** into every consumer's `bundle.js` (PCFs) or `index.html` (Code Pages). It is **not** a runtime-loaded Dataverse web resource.

**Implications:**
- Changing the library source does **NOT** auto-update consumers
- Every consumer must be **rebuilt and redeployed individually** to pick up library fixes
- Mixed-version drift is possible across components in the same Dataverse environment
- A single popup-firing consumer with the old `/organizations` authority can confuse a user who has otherwise-rebuilt components

**Operational discipline:**
- When changing `@spaarke/auth`, treat it as a **fan-out release** — track which consumers have been rebuilt
- Always increment the `@spaarke/auth` `package.json` version to make drift detectable
- Maintain the [consumer rebuild tracker](../../projects/auth-sso-and-email-wizard-2026-05/CONSUMER-REBUILD-STATUS.md) until propagation is complete

**Classic form scripts and ribbon commands** (framework-free JS that cannot `import`) consume the library through the web resource `sprk_/scripts/bff_auth.js` (`Spaarke.BffAuth.getToken` / `.authenticatedFetch`). Since #1655 that file is a build output, not hand-written: `npm run build:webresource` in `src/client/shared/Spaarke.Auth` bundles the library and `@azure/msal-browser` (v3, the PCFs' major) from `src/webresource/bffAuth.ts` into both committed copies (`src/solutions/webresources/sprk_bff_auth.js` and the SpaarkeMaster copy); `npm run check:webresource` fails when they drift. It is one more consumer to rebuild and redeploy when the library changes. It runs silent-only (no popup), on the PCFs' client id (`sprk_MsalClientId`), so form scripts and PCFs share one MSAL cache. `authenticatedFetch` attaches the token only to a URL on the BFF's origin (anything else resolves `null`, unsent), and `Spaarke.BffAuth.normalizeBaseUrl` is the one place a script turns `sprk_BffApiBaseUrl` (which holds `https://host/api`) into a base for `/api/...` routes.

**Signed-in user match (#1656, every `@spaarke/auth` consumer)**: MSAL's `localStorage` cache outlives a Dataverse sign-out, so on a shared workstation another user's account can still be cached. Inside a Dataverse host the library reads `systemusers({userSettings.userId})?$select=azureactivedirectoryobjectid` once per page (session cookie, cached for the tab) and uses only the cached account whose `oid` matches, and accepts only a token with that `oid`; if the id cannot be read it uses no cached account (no-hint `ssoSilent`). Outside a Dataverse host the account choice is unchanged.

**Future work**: Convert `@spaarke/auth` to a runtime-loaded Dataverse web resource (`sprk_spaarke_auth.js`) so a single library deploy updates all consumers. Requires versioned API contract and consumer migration. Not scheduled.

---

## CORS Preflight — Required Headers (BFF)

Authenticated browser calls from `*.crm.dynamics.com` to the BFF (`api://{BFF-AppId}`) trigger CORS preflight when telemetry headers are auto-injected by Microsoft client libraries. The BFF's allowed-headers list MUST include the telemetry headers below — they are sent by Application Insights JS SDK and MSAL fetch instrumentation without our control.

| Header | Source | Why |
|---|---|---|
| `Authorization` | Application | Bearer token from `@spaarke/auth` |
| `Content-Type`, `Accept` | Application | Standard JSON/multipart |
| `X-Correlation-Id`, `X-Idempotency-Key`, `X-Requested-With` | Application | Spaarke correlation |
| `request-id` | App Insights JS SDK | Auto-injected by `@microsoft/applicationinsights-web` |
| `client-request-id` | App Insights JS SDK | Auto-injected companion |
| `traceparent` | W3C Trace Context | Auto-injected by modern fetch instrumentation |
| `tracestate` | W3C Trace Context | Auto-injected companion |

**Configured in**: [`src/server/api/Sprk.Bff.Api/Infrastructure/DI/CorsModule.cs`](../../src/server/api/Sprk.Bff.Api/Infrastructure/DI/CorsModule.cs) — hard-coded allowlist (not config-driven). Applied to all endpoints via `AddDefaultPolicy`. **Pipeline ordering**: `UseCors()` runs before `UseAuthentication` / `UseAuthorization` (preflight has no Authorization header).

**Symptom of a missing header**: browser console reports `Request header field {name} is not allowed by Access-Control-Allow-Headers in preflight response.` Actual request is never sent — only OPTIONS preflight. Surface error reads `TypeError: Failed to fetch`.

**Adding a new client telemetry library**: verify what request headers it injects and add them to `CorsModule.cs`. Do NOT switch to `.AllowAnyHeader()` — the strict allowlist is intentional for a credentialed API.

---

## Known Pitfalls

| Pitfall | Symptom | Root Cause | Fix |
|---------|---------|------------|-----|
| Wrong scope URI format | AADSTS500011: Resource principal not found | Using friendly name instead of `api://{guid}/user_impersonation` | Use full URI: `api://{guid}/user_impersonation` |
| Missing Dynamics CRM delegated permission | AADSTS65001: Consent required | BFF app registration lacks `user_impersonation` delegated permission for Dynamics CRM | Add permission in Azure AD portal |
| App-only auth for AI file download | 403 Access Denied from SPE | SPE containers enforce user-level permissions | Use `DownloadFileAsUserAsync(httpContext, ...)` (Pattern 4) |
| OBO token not set on HttpClient after exchange | 401 on Dataverse calls | Code uses old service principal token instead of freshly-exchanged OBO token | Explicitly set `_httpClient.DefaultRequestHeaders.Authorization = Bearer {oboToken}` |
| Calling `RetrievePrincipalAccess` with OBO token | 404 not found (0x80060888) | API does not support delegated tokens | Use direct query pattern (Pattern 5) |
| `authenticatedFetch={fetch.bind(window)}` in wizard | 401 on all BFF calls | Native fetch has no auth headers | Use `authenticatedFetch` from `@spaarke/auth` (Pattern 9) |
| Sync vs async name collisions in consumer authInit.ts | Runtime fails silently with Promise where string expected | Consumer's local `runtimeConfig.ts` exports `getTenantId` (sync) that collide with `initAuth()` param names | Use import aliases: `import { getTenantId as getRuntimeTenantId } from './runtimeConfig'`. See ADR-028 'consumer authInit.ts pattern'. |
| `sprk_TenantId` env var unset in new environment | 401-after-refresh class of bugs | v2 reads `sprk_TenantId` FIRST; Xrm frame-walk is fallback only | Populate `sprk_TenantId` per env (auth-deployment-setup.md §3). Verify console shows authority `https://login.microsoftonline.com/{tenant-guid}/`, not `/common` or `/organizations`. |
| `DefaultContainerId` as raw GUID | Graph API rejects request | SPE requires Drive ID format | Use `b!xxx` Drive ID format |
| No Application User in Dataverse | AADSTS500011 for ServiceClient | Missing app registration in Dataverse | Create via Power Platform Admin Center |
| HttpContext not propagated to file access | 403 on SPE file download in AI pipeline | OBO requires the original HttpContext to extract the user token | Pass `httpContext` through entire call chain to `ForUserAsync()` |
| Individual Graph scopes in OBO | AADSTS70011: Invalid scope | OBO requires `.default` scope, not individual permissions | Use `https://graph.microsoft.com/.default` |
| Stale cached OBO token after permission change | Access persists after revocation | Redis caches tokens for 55 minutes | Token expires naturally; no manual invalidation mechanism |
| Missing CORS header for telemetry | `TypeError: Failed to fetch` on first BFF call; console shows `Request header field {name} is not allowed by Access-Control-Allow-Headers` | App Insights JS SDK / W3C Trace Context auto-inject `request-id`, `traceparent`, `tracestate` — BFF allowlist missed them | Add the header to `CorsModule.cs` `.WithHeaders(...)`. See [CORS Preflight](#cors-preflight--required-headers-bff) |
| Drift between rebuilt and un-rebuilt consumers | Some PCFs work silently, others fire popup on same tab | `@spaarke/auth` is bundled, not runtime-loaded; some consumers still ship the old library | Rebuild + redeploy each consumer. Track in [consumer rebuild tracker](../../projects/auth-sso-and-email-wizard-2026-05/CONSUMER-REBUILD-STATUS.md) |
| New surface uses `@azure/msal-browser` directly | Popup on every tab open for that surface; no token sharing with other Spaarke components | Bypasses `@spaarke/auth` (violates INV-7 "one PCA via getAuthProvider") | Always consume `@spaarke/auth` via `useAuth()` / `authenticatedFetch`. Office Add-ins use `OfficeNaaStrategy` (also exported from `@spaarke/auth`); External SPA is the documented out-of-scope exception (D-AUTH-7). |

---

## Token Scopes Reference

| Token For | Scope | Pattern |
|-----------|-------|---------|
| BFF API (PCF) | `api://1e40baad-.../user_impersonation` | Pattern 1 |
| BFF API (Code Page) | `api://1e40baad-.../user_impersonation` | Pattern 7 or 9 |
| Graph API (user file ops) | `https://graph.microsoft.com/.default` | Pattern 2 (OBO) |
| Graph API (email processing) | `https://graph.microsoft.com/.default` | Pattern 6 (ClientCredentials) |
| Dataverse (metadata) | `https://{org}.crm.dynamics.com/.default` | Pattern 3 (ClientCredentials) |
| Dataverse (authorization) | `https://{org}.crm.dynamics.com/.default` | Pattern 5 (OBO) |

---

## Integration Points

| Direction | Subsystem | Interface | Notes |
|-----------|-----------|-----------|-------|
| Consumed by | SPE File Operations | `IGraphClientFactory.ForUserAsync()` / `ForApp()` | Every file operation flows through GraphClientFactory |
| Consumed by | AI Analysis Pipeline | `DownloadFileAsUserAsync(httpContext)` via OBO | HttpContext must propagate from endpoint to file access |
| Consumed by | Email Processing | `IGraphClientFactory.ForApp()` | Background jobs have no user context |
| Consumed by | Office Add-ins | `OfficeAuthFilter` + `EntityAccessFilter` chain | Filter ordering matters: OfficeAuthFilter sets userId for EntityAccessFilter |
| Depends on | Redis (IDistributedCache) | `GraphTokenCache` | OBO token caching; graceful degradation on failure |
| Depends on | MSAL (ConfidentialClientApplication) | `AcquireTokenOnBehalfOf` | OBO exchange when cache misses |
| Depends on | Dataverse (IAccessDataSource) | `AuthorizationService.AuthorizeAsync` | Fetches access snapshots for rule evaluation |
| Depends on | Azure AD App Registrations | Token validation + OBO consent | BFF app, Code Page app, PCF app must all be in `knownClientApplications` |

---

## Design Decisions

| Decision | Choice | Rationale | ADR |
|----------|--------|-----------|-----|
| Endpoint filters for authorization | Per-endpoint `IEndpointFilter` | Resource-level auth varies by endpoint; global middleware cannot know the resource | ADR-008 |
| Redis-first OBO token caching | SHA256 hash key, 55-min TTL | Reduces Azure AD load by 97%; cache hit ~5ms vs ~200ms for OBO exchange | ADR-009 |
| Fail-closed authorization | Default deny if no rule matches or on error | Security-critical: unauthorized access is worse than a denied request | — |
| App-only client as Lazy singleton | `Lazy<GraphServiceClient>` | Credential and auth provider are stateless/thread-safe; eliminates per-call allocation | PPI-014 |
| OBO clients per-request | New `GraphServiceClient` per `ForUserAsync` call | Each client scoped to a specific user's token | — |
| `.default` scope for OBO | `https://graph.microsoft.com/.default` | Individual scopes cause AADSTS70011; `.default` uses all admin-consented permissions | — |

---

## Constraints

- **MUST** use OBO (`ForUserAsync`) for all user-facing SPE file operations — app-only returns 403
- **MUST** use endpoint filters (ADR-008) for resource authorization — no global middleware
- **MUST** propagate `HttpContext` through the full call chain for OBO operations
- **MUST** use `.default` scope for OBO token exchanges — individual scopes cause errors
- **MUST** cache OBO tokens in Redis (ADR-009) — 55-min TTL, SHA256-hashed keys
- **MUST NOT** inject `GraphServiceClient` directly into endpoints — use `SpeFileStore` facade (ADR-007)
- **MUST NOT** use `RetrievePrincipalAccess` with OBO tokens — use direct query pattern
- **MUST** use tenant-specific authority `https://login.microsoftonline.com/{tenantId}` for internal Spaarke surfaces, resolved at runtime via `resolveTenantFromXrm()` (binding 2026-05-12). NEVER `/organizations` or `/common` — `ssoSilent` can't disambiguate which tenant's session to use inside an iframe and falls back to popup.
- **MUST** use `cacheLocation: 'localStorage'` + (msal-browser 3.x/4.x only; 5.x has no such option) `storeAuthStateInCookie: true` for internal MSAL config — `sessionStorage` wipes on tab close (forces popup per tab) and `false` cookie state breaks `ssoSilent` under 3rd-party cookie blocking.
- **MUST NOT** use `fetch.bind(window)` for authenticated BFF calls in wizard code pages — use `authenticatedFetch` from `@spaarke/auth`
- **MUST** rebuild AND redeploy every consumer of `@spaarke/auth` when the library changes — bundles are NOT auto-updated. ~30 consumers (PCFs + Code Pages). See [`spaarke-sso-binding.md`](../../.claude/patterns/auth/spaarke-sso-binding.md#bundling-reality-critical).

> **External Workspace SPA** (`src/client/external-spa/`) is a B2B portal with intentionally different auth semantics (per-tab sessionStorage, different consumer scope). The internal SSO binding above does NOT apply — see `external-access-spa-architecture.md`.

---

## Related

- [Spaarke SSO Binding](../../.claude/patterns/auth/spaarke-sso-binding.md) — **Canonical reference** for MSAL invariants (INV-1..INV-8) + v2 token acquisition model
- [ADR-028: Spaarke Auth Architecture](../../.claude/adr/ADR-028-spaarke-auth-architecture.md) — **Canonical v2 ADR** (function-based contract, MI for outbound, HMAC webhooks, named API keys)
- [SPAARKE-CUSTOMER-DEPLOYMENT-GUIDE.md](../guides/SPAARKE-CUSTOMER-DEPLOYMENT-GUIDE.md) — new-environment setup: auth §6.5, §7.3, §7.7; Exchange mailbox access §4.2.1, §7.9 (`auth-deployment-setup.md` is a retired stub)
- [Token Caching](../../.claude/patterns/auth/token-caching.md) — Client localStorage + server Redis
- [OBO Flow](../../.claude/patterns/auth/obo-flow.md) — GraphClientFactory code pointers
- [Dataverse OBO](../../.claude/patterns/auth/dataverse-obo.md) — Dataverse-specific OBO
- [Auth Constraints](../../.claude/constraints/auth.md) — MUST/MUST NOT rules
- [Consumer Rebuild Tracker](../../projects/auth-sso-and-email-wizard-2026-05/CONSUMER-REBUILD-STATUS.md) — Live rebuild status across ~30 consumers
- [ADR-007](../../.claude/adr/ADR-007-spefilestore.md) — SpeFileStore facade (no Graph SDK leaks)
- [ADR-008](../../.claude/adr/ADR-008-endpoint-filters.md) — Endpoint filters for auth
- [ADR-009](../../.claude/adr/ADR-009-redis-caching.md) — Redis-first caching
- [auth-azure-resources.md](auth-azure-resources.md) — App registration GUIDs and Azure config
- [sdap-bff-api-patterns.md](sdap-bff-api-patterns.md) — BFF patterns that use these auth patterns
- [communication-intelligence-architecture.md](communication-intelligence-architecture.md) — app-only inbound auth (Pattern 6) in the canonical R4 flow

---

*Last Updated: 2026-05-14 (post-SSO-binding sweep — added Single Canonical Auth Service, Library Distribution, CORS Preflight, and Office Add-ins exception)*
