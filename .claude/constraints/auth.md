# Authentication & Authorization Constraints

> **Domain**: OAuth, OBO, Token Management, Access Control, Server Hardening
> **Source ADRs**: **ADR-028 (canonical — Spaarke Auth v2)**, ADR-003 (server seams), ADR-004 (OBO), ADR-008 (filters), ADR-009 (Redis caching)
> **Last Updated**: 2026-10-11 (Model 1 workforce identity / home-tenant section added at the owner's request; earlier: 2026-08-24 ADR-028 **A4** applied, exception **E-3 CLOSED**)
> **Last Reviewed**: 2026-08-24
> **Status**: Verified · v2-aligned · A4-complete
>
> <!-- Why this metadata block is itself a control, not bookkeeping (task 033):
>      Until 2026-08-24 this header read "Last Updated: 2026-05-19" even though lines 109-112 had been
>      materially corrected on 2026-08-17. A reader checking whether this file was current would have been
>      told it had not changed since May. Stale review metadata on THIS file is part of how one false
>      sentence ("OAuth spec requires confidential client + secret") survived three separate audits.
>      If you change a rule below, change the date above in the same commit. -->

>
> **Architecture**: [ADR-028 Spaarke Auth Architecture](../adr/ADR-028-spaarke-auth-architecture.md)
> **Client-side MSAL invariants**: [`spaarke-sso-binding.md`](../patterns/auth/spaarke-sso-binding.md) (INV-1..INV-8)
> **New-env setup**: [`docs/guides/auth-deployment-setup.md`](../../docs/guides/auth-deployment-setup.md)
> **External Workspace SPA (B2B portal) is OUT OF SCOPE** for the internal contract — see [`docs/architecture/external-access-spa-architecture.md`](../../docs/architecture/external-access-spa-architecture.md). The External SPA legitimately uses `sessionStorage` (per-tab, multi-tenant guest isolation) and is allowed one D-AUTH-7 raw Bearer exception site.

---

## When to Load This File

Load when:
- Implementing OAuth/OBO token flows
- Configuring MSAL (client or server)
- Implementing authorization logic
- Creating new IAuthorizationRule implementations
- Working with UAC (User Access Control) data
- Modifying access to SpeFileStore operations

---

## MUST Rules

### OAuth/OBO Flow (server-side; ADR-004, ADR-009)

- ✅ **MUST** use `.default` scope for OBO token exchange (not individual scopes)
- ✅ **MUST** use scope format `api://{APP_ID}/user_impersonation` for BFF API
- ✅ **MUST** cache OBO tokens with 55-minute TTL (5-minute buffer before expiry)
- ✅ **MUST** hash user tokens (SHA256) before using as cache keys

### Client-side function-based contract (Spaarke Auth v2 — ADR-028)

- ✅ **MUST** use `useAuth()` (React) or `authenticatedFetch` (non-React) from `@spaarke/auth` — NEVER snapshot the token in component state
- ✅ **MUST** call `getAccessToken()` per-request (NOT once) when a raw token is needed (SSE/XHR D-AUTH-7 exception sites only) — fresh acquisition routes through MSAL's own cache
- ✅ **MUST** preserve INV-1..INV-8 MSAL configuration invariants — see [`spaarke-sso-binding.md`](../patterns/auth/spaarke-sso-binding.md)
- ✅ **MUST** resolve tenant via `sprk_TenantId` env var (primary) → Xrm frame-walk (fallback); prefer omitting `authority` so `@spaarke/auth` builds it from the tenant
- ✅ **MUST** rebuild AND redeploy every consumer of `@spaarke/auth` when the library version changes — INV-8 (Bundling Reality). A missed consumer is the popup-firing component.
- ✅ **MUST** when adding a NEW consumer with a local `authInit.ts` that exports an async `getTenantId`, use import alias on the runtimeConfig import (`getTenantId as getRuntimeTenantId`) to avoid silent runtime name collision. See memory `feedback-name-collision-in-consumer-authinit`.

### Authorization Architecture (ADR-003)

- ✅ **MAY** implement new auth logic as an `IAuthorizationRule` **or** as an evaluator term (ADR-003 Amendment A1, 2026-09-04 — the rule shape is no longer mandated)
- ✅ **MUST** call authorization before `SpeFileStore` operations
- ✅ **MUST** key any cached access **data** by caller identity **and** credential mode (SP vs OBO); a short explicit cross-request TTL is permitted (A1 retired "per-request only")
- ✅ **MUST** fail closed on every error path — and **MUST NOT** cache a fault-derived result as if it were an answer (session 26 C12 / task 132)
- ✅ **MUST** include machine-readable deny codes (e.g., `sdap.access.deny.team_mismatch`)

### Model 1 workforce identity — the customer's home directory (owner request 2026-10-11; R3; ADR-028 A8 + A9)

Terms: **Spaarke tenant** = Spaarke's Entra directory; **customer's home directory** = the customer's own Entra directory. Never write a bare "tenant" for the second.

- ✅ **MUST** treat a Model 1 **licensed core user** as a **B2B guest in the Spaarke tenant** who authenticates in their customer's home directory: the stamp token carries `tid` = Spaarke, `acct = 1`, `idp` = home-directory issuer (ADR-028 A8).
- ✅ **MUST** sign a Model 1 **workforce contact** in to the browser SPA and the Teams host with their company account, through one multitenant Spaarke SPA client at their customer's home directory. The BFF accepts the token only when `iss` exactly matches `https://login.microsoftonline.com/{tid}/v2.0`, `tid` is in that stamp's `WorkforceIdentity:CustomerTenantIds`, `aud` is that stamp's BFF app, it is a user token and `acct` = 0. Identity is keyed on (`tid`, `oid`). Workforce contacts are **not** B2B guests (ADR-028 A9).
- ✅ **MUST** resolve a licensed core user who opens the browser SPA with their company account to their `systemuser` only through the stored link home (`tid`, `oid`) → `systemuserid` — never by email or UPN (A9).
- ✅ **MUST** key workforce membership on the customer's home directory id(s) in `WorkforceIdentity:CustomerTenantIds` — **never** on `AzureAd:TenantId` (= Spaarke on Model 1), an email domain or a `#EXT#` UPN.
  - **Scope (owner 2026-10-13, §6.5 path B; word-add-in-r1 task 126):** this governs what the BFF accepts or binds from a sign-in token, as ADR-028 A9 states it (validated `iss`/`tid`).
  - It does not cover the operator's reviewed data step `scripts/Set-ExternalFlagForB2BGuests.ps1 -CustomerTenantIds`, which sets `systemuser.sprk_isexternal` on licensed B2B guests. That step:
    - may use a guest's email domain only as the input to a Graph directory lookup;
    - compares directory ids;
    - is reviewed as a dry run;
    - never writes a guest it cannot place.
  - Workforce contacts never reach it. They are contacts, not systemusers, and their plane is `contact.sprk_identityplane`, written at sign-in.
- ❌ **MUST NOT** use a multitenant / `common` / `organizations` authority for Model 1 licensed-user sign-in to model-driven apps or the Office add-ins — the guest lands in the home directory with a different `oid` (A8). The **only** exception is the A9 multitenant SPA client, used by the browser SPA and the Teams host for both populations. Licensed users there resolve through the stored link.
- ✅ **MUST** register a Microsoft 365 Copilot / Cowork connector (MCP, `/mcp/*`) with **OAuth 2.0 at the Spaarke-tenant authority**, scope `api://{bffAppId}/user_impersonation`, through a dedicated connector client; tools run as the caller (OBO), for `systemuser` callers only. ❌ **MUST NOT** use the connector's Entra SSO option for Model 1, or accept CIAM or A9 home-directory tokens on `/mcp/*` (ADR-028 A10).
- Full explanation and where each value lives: [`SPAARKE-CUSTOMER-DEPLOYMENT-GUIDE.md` §6.5.2 "Model 1: why a customer has a home tenant at all"](../../docs/guides/SPAARKE-CUSTOMER-DEPLOYMENT-GUIDE.md). Code: `WorkforceIdentityOptions.cs` `WorkforceMembershipTest`.

### SPE File Access — broker-only byte identity (binding — task 171, 2026-10-06; supersedes Pattern 4's writer-identity rule)

- ✅ **MUST** read and write SPE bytes app-only, behind a Dataverse decision and the document-pointer check, whenever a `sprk_document` (or record) stands behind them (task 171, owner rounds 69/70).
- ✅ **MUST NOT** add a new caller of a user-identity byte member (`*AsUserAsync`). `SpeBrokerOnlyByteIdentityGuardTests` pins the allowed list (only record-less paths, such as staging and Compose items with no row).
- ✅ **MUST** grant users SPE container roles only through `SpeContainerMembershipService.GrantMarkedWriterAsync` (guarded by `OnlyThreeTypesCreateContainerPermissions`).
- ✅ **MAY** queue indexing with `IPostUploadIndexingEnqueuer.EnqueueAppOnlyIfApplicableAsync(request, ct)` (Service Bus, read app-only by `RagIndexingJobHandler`) when either holds:
  - the request names the `sprk_document` behind the file, whoever wrote the bytes (user upload, Office Add-in finalize, Email-to-Document, re-index of existing documents). The handler reads app-only only after the document-pointer check passes (`FileIndexingService.IndexFileAppOnlyAsync`); or
  - the BFF wrote the file itself app-only, so the server built the pointer.

  Who wrote the file no longer decides whether the job can read it (task 171 replaced the writer-identity rule).
- ❌ **MUST NOT** queue an app-only job for a drive item that no Dataverse record stands behind and that the BFF did not write. There, SPE's answer for the caller is the decision, so the read stays OBO in the request scope (`EnqueueIfApplicableAsync` with the `HttpContext`; `IndexFileAsync` reads OBO only when no document is named).
- ❌ **MUST NOT** wire new post-upload pipelines through `JobSubmissionService.SubmitJobAsync(RagIndexingJobPayload)` from request-scoped endpoints. Go through `IPostUploadIndexingEnqueuer`, which applies the skip rules and the idempotency key.

> History: [`docs/architecture/sdap-auth-patterns.md` § Pattern 4](../../docs/architecture/sdap-auth-patterns.md#pattern-4-obo-for-ai-file-access-incl-post-upload-rag-indexing) keeps the superseded writer-identity rule (2026-06-08) for context.

### External document narrowing — D7 (binding — task 188, owner rounds 110/111, 2026-10-21; CLAUDE.md §6.5 path B)

- ✅ **MUST** treat a child document's Access Permission as able to NARROW partner visibility, never widen it. A caller who is not a resolved internal systemuser sees a document only when ALL of these hold: the root rule allows it; its own value is not Restricted; no `sprk_parentdocument` ancestor within 3 hops is Restricted; and its communication passes the task 065 rule. The communication is the document's own link, else its parent's, else its grandparent's; the first link found decides. Cycles, a 4th hop and any unreadable value hide the document. Limited does NOT hide (owner round 111).
- ✅ **MUST** apply the ONE predicate, `ExternalDocumentNarrowing`, on every surface that returns document rows or content to such a caller: the external plane, the AI tools and retrieval trim, `DocumentAuthorizationFilter` (with the routes that delegate to it), the bulk download, and the document list routes. A failed externality lookup counts as external.
- ✅ **MUST** run the predicate's own reads app-only on every surface. **Path B amendment:** the AI tools' User-OBO-only rule (`IDataverseUserClient`) has exactly one exception, the injected `AppOnlyDocumentNarrowing` / `InternalRouteDocumentNarrowing`. These re-read documents by id and return ONLY a hide decision: never rows, never a widening.
- ❌ **MUST NOT** add a second copy of the rule, or return rows or content from a new external document surface without classifying it in the guard.
- ✅ **MUST** hold the same visibility inside Dataverse for a systemuser whose stored `sprk_isexternal` is true (task 191, #2179; owner round 113). Such a user sits in the External Collaborators business unit, which owns no rows, with only the Basic-depth Spaarke External Collaborator role. They read a lineage row only through the External team's Read + AppendTo share, and that share exists only while `ExternalVisibility` shows the row. The access markers are field-locked to internal units' teams and the BFF, and an Office edit gives them a one-file permission, never a container role. Windows: placement and out-of-product marker changes are followed within 2 min plus the job run (no plugins, ADR-002); a change made through the BFF applies inline. Open defect #3836: a per-user share to a flagged user made outside the product on an unchanged hidden row waits for the hourly sweep.
- ❌ **MUST NOT** grant or widen a share on a lineage row to the External team or to a flagged user without asking `ExternalVisibility`, give the External Collaborator role Share, Assign, Delete or more than Basic depth, or give a flagged caller an SPE container role.
- Enforced by: the required `ExternalMarker` on `SecureChildLineage.Table` (type); `ExternalTeamShareGuardTests` (every caller that grants or widens a share); `ExternalCollaboratorRoleGuardTests` with `Set-ExternalCollaboratorRole.ps1 -Verify`; `Set-AccessMarkerFieldSecurity.ps1 -Verify`; `SecureRecordIsolationCensusJob` (CRITICAL per placement drift); the `OfficeEditAccessService` tests; the live gate in the deployment guide.
- Deleting a communication, or a parent document that still has child documents, must not un-hide them (owner round 111, (a) Restrict). It is enforced by the `Restrict` cascade on `sprk_relatedcommunication` and `sprk_parentdocument` and by the BFF refusing such a delete (task 188 slice D). Until slice D ships, a delete un-links and un-hides those documents.
- Enforced by: `ExternalDocumentNarrowingGuardTests` (every surface reaches the predicate; the core decision is called only from the app-only seams), plus task 188's route, handler and trim tests.

---

## MUST NOT Rules

### OAuth/OBO Flow (server-side; ADR-004)

- ❌ **MUST NOT** use individual Graph scopes in OBO (use `.default` only)
- ❌ **MUST NOT** store user tokens in plaintext (always hash)
- ❌ **MUST NOT** skip MSAL initialization step in MSAL v3+
- ❌ **MUST NOT** use friendly scope names (use `api://{GUID}/scope` format)

### Client-side (Spaarke Auth v2 — ADR-028)

- ❌ **MUST NOT** add `accessToken: string` or `token: string` props/fields anywhere in Spaarke code — the root-cause snapshot pattern v2 eliminates. Exception: third-party SDK contracts (Power BI `IReportEmbedConfiguration`, MSAL result objects) — these are NOT Spaarke BFF tokens. See memory `feedback-third-party-sdk-accesstoken-is-ok`.
- ❌ **MUST NOT** use `useState`/`useEffect` to snapshot a token in React state — the 401-after-refresh bug
- ❌ **MUST NOT** write raw `fetch(url, { headers: { Authorization: \`Bearer ${...}\` } })` template literals. Use `authenticatedFetch`. Limited D-AUTH-7 exceptions: SSE (EventSource), XHR uploads, Dataverse Web API direct calls (BFF-scoped wrapper would route wrong host), External SPA, and the classic form-script helper `Spaarke.BffAuth.authenticatedFetch` (`sprk_/scripts/bff_auth.js`, built from `@spaarke/auth`, which returns non-OK responses to framework-free callers that read their status and body — ADR-028 A7; only with its BFF-origin check). Each MUST carry `// Auth v2 (D-AUTH-7):` justification comment.
- ❌ **MUST NOT** reference removed symbols: `BridgeStrategy`, `XrmStrategy`, `window.__SPAARKE_BFF_TOKEN__`, `tokenBridge.ts`, `publishToken`, `bffAuthProvider` — all deleted in v2
- ❌ **MUST NOT** use `sessionStorage` for the MSAL cache on internal surfaces (INV-1 violation; popup every new tab)
- ❌ **MUST NOT** set `storeAuthStateInCookie: false` on msal-browser 3.x/4.x (INV-2 violation); 5.x has no such option, so leave it out there
- ❌ **MUST NOT** use `/organizations` or `/common` as the MSAL authority on internal surfaces (INV-3 violation)
- ❌ **MUST NOT** instantiate `PublicClientApplication` directly outside `@spaarke/auth` — every component must reuse `getAuthProvider()` (INV-7)

### Authorization Architecture (ADR-003)

- ❌ **MUST NOT** create a new auth service layer **unless it is the evaluator or an evaluator term**, and then only with root CLAUDE.md §11's three-question justification (ADR-003 A1)
- ❌ **MUST NOT** make direct Graph/SPE calls outside `SpeFileStore`
- ❌ **MUST NOT** cache authorization **decisions** (cache data only — unchanged by A1)

### @spaarke/auth Shared Library

- ✅ **MUST** use `@spaarke/auth` (`useAuth`, `authenticatedFetch`, `initAuth`, `resolveRuntimeConfig`, `buildBffApiUrl`) for all Code Pages + PCFs + React components that call BFF endpoints
- ✅ **MUST** call `initAuth()` once before rendering the React app (typically in `main.tsx` / `App.tsx`)
- ✅ **MUST** use lazy functions (not module-level constants) for any value derived from runtime config
- ✅ **MUST** when a consumer's `authInit.ts` re-exports an async `getTenantId`, use import alias on runtimeConfig (`getTenantId as getRuntimeTenantId`) — see memory `feedback-name-collision-in-consumer-authinit`
- ❌ **MUST NOT** use module-level `const X = getMsalClientId()` or `const X = getBffBaseUrl()` — these throw before bootstrap
- ❌ **MUST NOT** import auth helpers from legacy `bffAuthProvider.ts` (deleted in v2 task 031)
- ❌ **MUST NOT** add `@spaarke/auth` bootstrap to Code Pages that only use `Xrm.WebApi` (unnecessary overhead)
- ❌ **MUST NOT** create new `msalConfig.ts` files with module-level MSAL configuration constants

> See: [`.claude/patterns/auth/spaarke-sso-binding.md`](../patterns/auth/spaarke-sso-binding.md), [`xrm-webapi-vs-bff-auth.md`](../patterns/auth/xrm-webapi-vs-bff-auth.md)

### Server hardening (Spaarke Auth v2 Phase C — ADR-028)

- ✅ **MUST** use `Microsoft.Identity.Web`'s `AddMicrosoftIdentityWebApi` for inbound JWT validation (BFF + any new .NET API service)
- ✅ **MUST** use `DefaultAzureCredential` (managed identity) for all server **app-only** outbound auth — Graph app-only, Dataverse service identity, Cosmos, Key Vault, AI Search, Service Bus. Exceptions: per-tenant SpeAdmin container-type ops (per-customer secrets from Key Vault, ADR-028 **E-1**) + Azure OpenAI data plane (**E-2**).
- ✅ **MUST** authenticate **confidential clients acting as the BFF identity** (OBO / delegated exchanges, and MSAL app-only clients) with a **secret-free confidential credential** — **MI-as-Federated-Identity-Credential (default)** or a **Key Vault certificate** where MI-FIC's same-tenant rule doesn't hold. Obtain it from the shared credential provider; **cache the CCA at singleton scope**. See **ADR-028 Amendment A4**.
  > ⚠️ **Corrected 2026-08-17 (A4).** This line previously read *"OBO flow (OAuth spec requires confidential client + secret)."* **That was wrong** — OAuth requires a confidential **credential**; a secret is only one of three ways to satisfy it (secret / certificate / federated client assertion). That clause foreclosed the question in every prior auth audit. MI-as-FIC has been **GA since 2025-05-08**, and Microsoft ranks client secrets *"Development and testing only."*
- ❌ **MUST NOT** call `.WithClientSecret(...)` for any client authenticating as the BFF identity.
  > ✅ **Exception E-3 is CLOSED (2026-08-24, `spaarke-auth-v4-dataverse-MI` task 033).** It was transitional
  > and covered the pre-existing sites only. There are now **zero** secret-bearing BFF-identity sites: the
  > four secret app settings and both Key Vault copies (`BFF-API-ClientSecret`, `bff-api-client-secret`) are
  > deleted, and the live credential order is `[ManagedIdentityFederated]` with **nothing beneath it**.
  > The only sanctioned secret-bearing credentials remaining are **E-1** (per-customer SPE owning apps) and
  > `PowerBi:ClientSecret` (task 042, deferred). Enforced by `tests/Spaarke.ArchTests/CredentialGuardTests.cs`
  > (build fails on a new site) + `CredentialCensusTests` (asserts the construction-site count).
- ✅ **MUST** keep a secret out of the credential **order**, not merely out of the config file. A secret listed
  *beneath* MI-FIC is worse than no migration: a broken federated credential falls through to it silently and
  every health signal stays green. Set `Graph:Credentials:RequireSecretFreeIdentity=true` outside Development —
  it refuses startup if `ClientSecret` is still in the order. **Asserting the order is strictly stronger than
  observing one resolution**: observing says the secret was not used *this time*; the order says it *cannot* be.

### FIC provisioning shape (get these four things right or it fails silently)

The rules above say how the BFF *uses* the credential. This is how you *create* one — the repo's only
automation is `scripts/Register-EntraAppRegistrations.ps1 -CreateFederatedCredential` (task 030).

| Field | Value | Failure if wrong |
|---|---|---|
| **subject** | the managed identity's **`principalId`** (object id) | 🔴 **The FR-B4 silent failure.** Using its `clientId` — the intuitive choice, and both are GUIDs on the same resource — yields **`AADSTS700213`**. Nothing validates this at creation time |
| **issuer** | `https://login.microsoftonline.com/{tenantId}/v2.0` | wrong/missing `/v2.0` → the assertion is rejected |
| **audience** | exactly `api://AzureADTokenExchange` | any deviation → rejected |
| **tenancy** | the managed identity and the app registration **must be in the same tenant** | MI-FIC cannot cross tenants. Where it must (some Model 2 topologies), use a **Key Vault certificate** instead — that is what the A4 "or certificate" clause is for |

Two operational notes that have cost real time here:
- **Propagation flaps.** A newly created FIC returns **`AADSTS70025`** and keeps flapping for **~2 minutes**.
  A single green check inside that window proves nothing; re-test after it settles.
- **Resolve managed identities by resource ID, never by name.** The dev subscription holds five UAMIs, and
  `spaarke-bff-identity` is named like the BFF's but is **not** attached to it.
- ❌ **MUST NOT** treat `DefaultAzureCredential` as a substitute on OBO paths — it yields app-only tokens and cannot perform an OBO exchange.
- ✅ **MUST** validate inbound webhooks via HMAC-SHA256 — fail-closed if signing key is null/empty (Communication + Email Service Endpoint webhooks)
- ✅ **MUST** route admin + bulk API key endpoints through named `AuthenticationHandler<>` schemes (`AuthSchemes.BuilderAdminApiKey`, `AuthSchemes.RagApiKey`); use `CryptographicOperations.FixedTimeEquals` for compare
- ✅ **MUST** guard `PostConfigure<JwtBearerOptions>` with `Interlocked.CompareExchange<int>` (or equivalent) to prevent double-application + handler stacking
- ✅ **MUST** enrich every authenticated server log with `oid`, `appid`, `obo`, `tenantId`, `correlationId` via `ILogger.BeginScope` — see `AuditEnrichmentMiddleware`
- ✅ **MUST** apply rate-limit policies to anonymous + API-key endpoints — webhook-graph (sliding 600/min IP-keyed), api-key-* (auth_scheme-keyed)
- ❌ **MUST NOT** add `/debug/*` endpoints on the BFF — all 11 removed in Phase C task 043
- ❌ **MUST NOT** add plaintext secrets to `appsettings*.json` — Key Vault references only in production; dev OK with plain values (per project's risk tier)
- ❌ **MUST NOT** use `TenantId: "common"` in appsettings — always tenant-specific; templates use `#{TENANT_ID}#` placeholder for CI/CD substitution

### BFF Base URL Convention (CRITICAL — Use `buildBffApiUrl()` Helper)

**Rule**: All BFF API URL construction MUST go through the `buildBffApiUrl()` helper.
Template literal concatenation (`${bffBaseUrl}/api/...`) is banned as of 2026-04-05.

- ✅ **MUST** use `buildBffApiUrl(baseUrl, path)` from `@spaarke/auth` (Code Pages / PCF / workspaces) or from `../shared/utils/environmentVariables` (PCF shared utils)
- ✅ **MUST** get the base URL from `getApiBaseUrl()` (PCF) or `resolveRuntimeConfig()` (Code Pages) — both return HOST ONLY
- ✅ **MUST** pass the endpoint path with or without leading `/api/` — the helper is idempotent
- ❌ **MUST NOT** construct URLs as `` `${bffBaseUrl}/api/ai/search` `` or `` `${bffBaseUrl}/ai/search` `` — use the helper
- ❌ **MUST NOT** add your own `/api`-stripping normalization in service constructors — the source functions already handle it
- ❌ **MUST NOT** read `sprk_BffApiBaseUrl` directly from Dataverse and pass it to services — always go through `getApiBaseUrl()` or `resolveRuntimeConfig()`

**Why this rule exists**: The Dataverse env var `sprk_BffApiBaseUrl` stores `https://host/api` (with `/api`). The resolution functions strip it so all consumer code works with HOST ONLY, and then every caller must add `/api/` back when building request URLs. Manual concatenation has caused multiple production bugs — URLs missing `/api/` (404s) or duplicated `/api/api/` (also 404s). The `buildBffApiUrl()` helper makes this impossible by normalizing both sides.

**Correct usage**:
```typescript
// Code Page
import { buildBffApiUrl, authenticatedFetch } from '@spaarke/auth';
const config = await resolveRuntimeConfig();
const url = buildBffApiUrl(config.bffBaseUrl, '/ai/visualization/related/123');
const response = await authenticatedFetch(url);

// PCF Control
import { getApiBaseUrl, buildBffApiUrl } from '../../shared/utils/environmentVariables';
const base = await getApiBaseUrl(context.webAPI);
const url = buildBffApiUrl(base, '/ai/chat/sessions');

// Relative path (authenticatedFetch auto-resolves + adds /api/)
await authenticatedFetch('/ai/chat/sessions'); // resolveUrl() routes through buildBffApiUrl()
```

**Additional safety net**: `authenticatedFetch()` internally routes relative URLs through `buildBffApiUrl()`, so passing a relative path (with or without `/api/`) will always produce the correct URL.

> See: [`docs/architecture/AUTH-AND-BFF-URL-PATTERN.md`](../../docs/architecture/AUTH-AND-BFF-URL-PATTERN.md) for the full reference
> See: [`.claude/patterns/auth/bff-url-normalization.md`](../patterns/auth/bff-url-normalization.md) for the helper pattern

---

## Quick Reference Patterns

### Authorization Flow

```csharp
// 1. Resolve authorization before storage operations
var decision = await _authService.AuthorizeAsync(userId, resourceId, Operation.Read);

if (!decision.IsAuthorized)
    return Results.Problem(statusCode: 403, extensions: new {
        errorCode = decision.DenyCode  // e.g., "sdap.access.deny.team_mismatch"
    });

// 2. Proceed with storage
var file = await _speFileStore.GetFileAsync(resourceId);
```

**See**: [Auth Patterns](../patterns/auth/INDEX.md)

### Authorization Check Pattern

```csharp
// Use operations from OperationAccessPolicy (not generic "read" or "write")
var authContext = new AuthorizationContext
{
    UserId = userId,                    // Azure AD OID (from 'oid' claim)
    ResourceId = documentId.ToString(), // Dataverse record ID
    Operation = "read_metadata",        // Must exist in OperationAccessPolicy
    CorrelationId = httpContext.TraceIdentifier
};

var result = await _authorizationService.AuthorizeAsync(authContext);

if (!result.IsAllowed)
{
    return ProblemDetailsHelper.Forbidden(result.ReasonCode);
}
```

**Note**: Single rule model (`OperationAccessRule`).

> ⚠️ **Corrected 2026-08-20** (`unified-access-control-r2` investigation). The previous text claimed
> `RetrievePrincipalAccess` is used in app-only contexts. **It is not — it has zero call sites in the
> repository.** Both modes run the same direct query `GET sprk_documents({id})` and grant at most
> `AccessRights.Read` (`Spaarke.Dataverse/DataverseAccessDataSource.cs:323,368-372`).
>
> > 🔴 **SUPERSEDED 2026-09-21** (`spaarkeai-word-add-in-r1` task 063). **Both sentences above are now
> > false, and code written against them will be wrong.** They were **accurate when written on 2026-08-20**
> > and went stale two days later — this is drift, not an error by the investigation that wrote them.
> >
> > | Claim above | Status today | Evidence |
> > |---|---|---|
> > | "zero call sites" | **FALSE** — `RetrievePrincipalAccess` appears in **dozens** of files under `src/server` (22 on 2026-09-21, 23 on 2026-09-29) | `grep -rl RetrievePrincipalAccess --include=*.cs src/server \| wc -l` |
> > | "grant at most `AccessRights.Read`" | **FALSE** — the probe returns the caller's actual rights, `Write` included, and `send-to-index` now gates on `AccessRights.Write` | `Api/Ai/RagEndpoints.cs` (task 063) |
> >
> > **What changed**: `Infrastructure/ExternalAccess/CallerRecordAccessProbe.cs` was **added 2026-08-22**
> > (`7270a3ba0`, external-access task 008) — *two days after* the note above. It calls
> > `RetrievePrincipalAccess` **OBO, as the caller**, and is now the shared per-record access primitive
> > behind `QuickCreateSourceAccessFilter`, `EntityAccessFilter`, `RecordRouteAccessAuthorizationFilter`,
> > `ContainerDocumentAuthorizationFilter`, `DelegationRuleFilter` and `TodoSourceAccessFilter` (task 064).
> > It fails closed: every failure mode yields `AccessRights.None`.
> >
> > **The paragraph below about `AuthorizationService` passing `userAccessToken: null` was NOT re-verified
> > by this correction** — it was left explicitly open rather than assumed.
> >
> > ✅ **CLOSED 2026-09-29 by `unified-access-control-r2` task 006** (their finding **A-4**, spec FR-05),
> > verified after their merge landed on master. `Api/PermissionsEndpoints.cs` no longer calls
> > `GetUserAccessAsync` with `userAccessToken: null` — which had reported what the **application** could
> > do to any authenticated caller. Note *why* their fix is durable, because it is the interesting part:
> > they identified that the defect was never a missing null check but the **`= null` default** on
> > `IAccessDataSource.GetUserAccessAsync`, which let any new direct caller inherit app-only evaluation
> > simply by not thinking about it. The replacement method takes the token as a **mandatory positional
> > parameter with no default**, so it cannot be called without stating intent. The `= null` defaults that
> > remain on the lower-level `IAccessDataSource` signature are the original shape, now fenced by that
> > forcing function rather than relied upon.
> >
> > Left in place rather than deleted, for the same reason the rest of this block is stacked: a reader
> > needs to see that the gap was named, carried openly, and then closed by someone else — not that it
> > silently disappeared.
> >
> > **Why the correction is stacked rather than rewritten**: the 08-20 finding is a true record of the
> > repository at that date, and a project reading this file needs to know the claim existed, was right,
> > and was overtaken — not merely that today's text says something different.
>
> Further, `Spaarke.Core/Auth/AuthorizationService.cs:48-52` always passes `userAccessToken: null`, so on
> that path the probe runs **as the application, not as the caller** — it answers "can the app see this
> record", not "can this user see it". Do not rely on `AuthorizationService` for caller-scoped access
> decisions until this is remediated (UAC-r2 Phase 0). The genuinely caller-scoped paths today are
> `AiAuthorizationService` (real OBO) and the impersonated read seam
> (`DataverseWebApiService.RetrieveMultipleImpersonatedAsync`, `MSCRMCallerID`).

**See**: [UAC Access Control Pattern](../patterns/auth/uac-access-control.md)

### Two Seams Only

| Seam | Purpose | Interface |
|------|---------|-----------|
| UAC Data | User access control snapshots | `IAccessDataSource` |
| Storage | File operations | `SpeFileStore` |

### Deny Code Format

Pattern: `{domain}.{area}.{action}.{reason}`

Examples:
- `sdap.access.deny.team_mismatch`
- `sdap.access.deny.role_insufficient`
- `sdap.access.deny.resource_locked`

---

## Pattern Files (Complete Examples)

- [Spaarke SSO Binding](../patterns/auth/spaarke-sso-binding.md) - **Canonical** — MSAL invariants (INV-1..INV-8) + v2 token acquisition model
- [OAuth Scopes](../patterns/auth/oauth-scopes.md) - Scope format and configuration
- [OBO Flow](../patterns/auth/obo-flow.md) - On-Behalf-Of token exchange
- [Token Caching](../patterns/auth/token-caching.md) - Server-side Redis OBO cache (client-side cascade retired in v2)
- [Xrm WebApi vs BFF Auth](../patterns/auth/xrm-webapi-vs-bff-auth.md) - Decision matrix
- [auth-deployment-setup.md](../../docs/guides/auth-deployment-setup.md) - Operator runbook for new-environment setup

---

## Source ADRs (Full Context)

| ADR | Focus | When to Load |
|-----|-------|--------------|
| [ADR-003](../adr/ADR-003-authorization-seams.md) | Authorization seams | Architecture review, new rule design |
| [ADR-028](../adr/ADR-028-spaarke-auth-architecture.md) | OAuth/OBO flow | Token exchange decisions |
| [ADR-008](../adr/ADR-008-endpoint-filters.md) | Endpoint authorization | Auth filter implementation |
| [ADR-009](../adr/ADR-009-redis-caching.md) | Token caching | Caching strategy decisions |

---

**Lines**: ~140
**Purpose**: Single-file reference for all authentication and authorization constraints
**Last Updated**: 2026-03-09

