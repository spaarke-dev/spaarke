# Spaarke Office Add-ins Administrator Guide

> **Version**: 1.4
> **Last Updated**: 2026-12-28 — API, cache and queue names are per customer: replace `{customerId}` and use the customer's own subscription. 2026-10-14 — §7.5 corrected: the add-ins need a base role (Spaarke Basic User or Core User), not "Spaarke Office Add In User". 2026-09-10 — corrected: `manifest-working.xml` does not exist (upload the manifest served by the deployed SWA instead); `npm run build` IS the production build, there is no `build:prod` script
> **Audience**: IT Administrators, System Administrators, DevOps Engineers

---

## Table of Contents

1. [Introduction](#1-introduction)
2. [Architecture Overview](#2-architecture-overview)
3. [Prerequisites](#3-prerequisites)
4. [Azure AD App Registrations](#4-azure-ad-app-registrations)
5. [Deployment via Microsoft 365 Admin Center](#5-deployment-via-microsoft-365-admin-center)
6. [Configuration Reference](#6-configuration-reference)
7. [Security Settings and Permissions](#7-security-settings-and-permissions)
8. [Monitoring and Alerting](#8-monitoring-and-alerting)
9. [Troubleshooting Guide](#9-troubleshooting-guide)
10. [Maintenance Procedures](#10-maintenance-procedures)
11. [Rollback Procedures](#11-rollback-procedures)
12. [Support Escalation](#12-support-escalation)

---

## 1. Introduction

### 1.1 Overview

The Spaarke Office Add-ins enable users to save emails, attachments, and documents directly to the Spaarke Document Management System (DMS) from within Microsoft Outlook and Word. This guide provides IT administrators with comprehensive information for deploying, configuring, monitoring, and maintaining these add-ins.

### 1.2 Add-in Summary

| Add-in | Host Application | Manifest Type | Key Capabilities |
|--------|------------------|---------------|------------------|
| **Spaarke Outlook Add-in** | New Outlook, Outlook Web, Classic Outlook | XML | Save emails, save attachments, share documents, grant external access |
| **Spaarke Word Add-in** | Word Desktop, Word Web | XML | Save documents, version management, share documents, grant external access |

> **Note**: XML manifests are recommended for M365 Admin Center Centralized Deployment. See [Manifest Format Requirements](#manifest-format-requirements) for details.

### 1.3 Supported Platforms

| Platform | Outlook Add-in | Word Add-in |
|----------|----------------|-------------|
| New Outlook (Windows) | Supported | N/A |
| New Outlook (Mac) | Supported | N/A |
| Outlook on the Web | Supported | N/A |
| Classic Outlook (Windows) | Not Supported | N/A |
| Word Desktop (Windows) | N/A | Supported |
| Word Desktop (Mac) | N/A | Supported |
| Word on the Web | N/A | Supported |

### 1.4 Version Information

| Component | Version |
|-----------|---------|
| Outlook Add-in | 1.0.0 |
| Word Add-in | 1.0.0 |
| Required Office.js (Outlook) | Mailbox 1.8+ |
| Required Office.js (Word) | WordApi 1.3+ |
| BFF API Version | 1.0.0 |

---

## 2. Architecture Overview

### 2.1 Component Diagram

```
Users (Outlook/Word)
         |
         | Office Add-in (Task Pane)
         | Dialog API Authentication (V1)
         |
         v
+---------------------------+
|     Spaarke BFF API       |
|   (Azure App Service)     |
|                           |
|  /office/* Endpoints      |
|  - POST /office/save      |
|  - GET /office/search     |
|  - GET /office/jobs       |
+---------------------------+
         |
    +---------+---------+
    |         |         |
    v         v         v
+-------+ +-------+ +--------+
|Dataverse|  |SPE   |  |Azure  |
|(Records)|  |Files |  |OpenAI |
+-------+ +-------+ +--------+
```

### 2.2 Data Flow

1. **Save Flow**: User selects content in Office app -> Add-in collects content -> Sends to BFF API -> API queues job -> Workers process (upload to SPE, create Dataverse records, AI processing)

2. **Search Flow**: User types in entity picker -> Add-in queries BFF API -> API searches Dataverse -> Returns matching entities

3. **Share Flow**: User selects documents to share -> Add-in calls BFF API -> API generates links or attachment packages

### 2.3 Key Azure Resources

| Resource | Purpose | Resource Group |
|----------|---------|----------------|
| `sprk-{customerId}-prod-api` | BFF API hosting (one per customer) | `rg-spaarke-{customerId}-prod` |
| `swa-spaarke-office-addins-prod` — custom domain `https://addins.spaarke.com` (corrected 2026-10-07; the `spe-office-addins-prod` named here before never existed) | Static asset hosting (production, all Model 1 customers) | `rg-spaarke-shared-prod`, subscription "Spaarke Shared Production" |
| `sprk-{customerId}-prod-redis` | Caching, rate limiting | `rg-spaarke-{customerId}-prod` |
| `spaarke-{customerId}-prod-sbus` | Job queue processing | `rg-spaarke-{customerId}-prod` |
| `sprk-{customerId}-prod-insights` | Application monitoring | `rg-spaarke-{customerId}-prod` |

---

## 3. Prerequisites

### 3.1 Infrastructure Prerequisites

Before deploying the add-ins, ensure the following are in place:

- [ ] BFF API deployed to production (App Service running)
- [ ] Static assets deployed to Azure Static Web Apps
- [ ] Azure AD app registrations configured (see Section 4)
- [ ] Redis Cache provisioned and accessible
- [ ] Service Bus namespace and queues created (`office-jobs` queue)
- [ ] Application Insights configured
- [ ] **Dataverse tables created**: `sprk_processingjob`, `sprk_emailartifact`, `sprk_attachmentartifact`
- [ ] **Base Dataverse role**: every add-in user holds Spaarke Basic User or Spaarke Core User (see Section 7.5). "Spaarke Office Add In User" is optional and not needed for the add-ins.

### 3.2 Administrative Access Requirements

| Resource | Required Role |
|----------|---------------|
| Microsoft 365 Admin Center | Global Administrator or Exchange Administrator |
| Azure Portal | Contributor on resource group |
| Azure AD | Application Administrator |
| Dataverse | System Administrator |

### 3.3 Network Requirements

| Endpoint | Protocol | Port | Purpose |
|----------|----------|------|---------|
| `*.azurewebsites.net` | HTTPS | 443 | BFF API |
| `*.azurestaticapps.net` | HTTPS | 443 | Static assets |
| `login.microsoftonline.com` | HTTPS | 443 | Azure AD authentication |
| `*.crm.dynamics.com` | HTTPS | 443 | Dataverse |
| `*.sharepoint.com` | HTTPS | 443 | SharePoint Embedded |

### 3.4 Browser Requirements

For Outlook Web and Word Web:
- Microsoft Edge (Chromium) 79+
- Google Chrome 79+
- Safari 14+ (Mac)
- Firefox 78+

---

## 4. Azure AD App Registrations

### 4.1 Office Add-in App Registration

The Office add-in uses a public client (SPA) registration with Dialog API authentication.

> **V1 Authentication Status (January 2026)**: The add-in uses **Dialog API** for authentication. NAA (Nested App Authentication) is not yet GA and requires dynamic broker redirect URIs that cannot be pre-registered in Azure AD.

| Property | Value |
|----------|-------|
| **App Name** | Spaarke Office Add-in |
| **Client ID** | `c1258e2d-1688-49d2-ac99-a7485ebd9995` |
| **Application Type** | Single-page application (SPA) |
| **Supported Account Types** | Single tenant (organization only) |

#### Redirect URIs

| URI | Purpose |
|-----|---------|
| `brk-multihub://localhost` | Reserved for future NAA support |
| `https://icy-desert-0bfdbb61e.6.azurestaticapps.net/taskpane.html` | Dev SPA redirect |
| `https://icy-desert-0bfdbb61e.6.azurestaticapps.net/auth-dialog.html` | Dev Dialog API authentication |

> **Production uses its own app registration** (corrected 2026-10-07): **Spaarke Office Add-in (Production)**, client ID `1958aec2-0218-495e-8e3c-37133e9b8357`, single tenant, SPA redirects `brk-multihub://addins.spaarke.com` and `https://addins.spaarke.com/auth-callback.html`, Graph `email profile User.Read` admin-consented. It has no API permission of its own: each customer backend pre-authorizes it (customer provisioning, step H3). The app above (`c1258e2d…`) is the **dev** identity only.

> **Note**: When adding new Static Web Apps, ensure their redirect URIs are added to the app registration.

#### API Permissions (Delegated)

| Permission | Type | Admin Consent |
|------------|------|---------------|
| `api://1e40baad-e065-4aea-a8d4-4b7ab273458c/user_impersonation` | Delegated | Required |
| `User.Read` (Microsoft Graph) | Delegated | Not required |

### 4.2 BFF API App Registration

The BFF API uses a confidential client registration for token validation and On-Behalf-Of (OBO) flow.

| Property | Value |
|----------|-------|
| **App Name** | Spaarke BFF API |
| **Client ID** | `1e40baad-e065-4aea-a8d4-4b7ab273458c` |
| **Application Type** | Web API |
| **App ID URI** | `api://1e40baad-e065-4aea-a8d4-4b7ab273458c` |

#### Exposed API Scopes

| Scope | Description |
|-------|-------------|
| `SDAP.Access` | Access SDAP resources |
| `user_impersonation` | Access Spaarke BFF API on behalf of user |

#### Authorized Client Applications (CRITICAL)

> **⚠️ CRITICAL CONFIGURATION**: The Office Add-in **MUST** be registered as an authorized client application in the BFF API's "Expose an API" configuration. Without this, the add-in will receive **401 Unauthorized** errors when calling the BFF API, even if all other permissions are correctly configured.

| Authorized Client | Client ID | Required Scopes |
|-------------------|-----------|-----------------|
| **Spaarke Office Add-in** | `c1258e2d-1688-49d2-ac99-a7485ebd9995` | `SDAP.Access`, `user_impersonation` |
| SDAP-PCF-CLIENT | `170c98e1-d486-4355-bcbe-170454e0207c` | `SDAP.Access`, `user_impersonation` |

**Configuration Steps**:
1. Go to Azure Portal → Azure Active Directory → App registrations
2. Select **SDAP-BFF-SPE-API** (not the Office Add-in app)
3. Navigate to **Expose an API** in the left menu
4. Scroll to **Authorized client applications**
5. Click **+ Add a client application**
6. Enter Client ID: `c1258e2d-1688-49d2-ac99-a7485ebd9995`
7. Check both scopes:
   - ☑️ `api://1e40baad-e065-4aea-a8d4-4b7ab273458c/SDAP.Access`
   - ☑️ `api://1e40baad-e065-4aea-a8d4-4b7ab273458c/user_impersonation`
8. Click **Add application**

**Verification**:
```powershell
# Verify authorized clients via Azure CLI
az ad app show --id 1e40baad-e065-4aea-a8d4-4b7ab273458c --query "api.preAuthorizedApplications"
```

Expected output should include the Office Add-in client ID (`c1258e2d-1688-49d2-ac99-a7485ebd9995`).

#### API Permissions (Delegated, for OBO)

| Permission | Type | Purpose |
|------------|------|---------|
| `Files.ReadWrite.All` (Graph) | Delegated | SharePoint Embedded operations |
| `Sites.ReadWrite.All` (Graph) | Delegated | SharePoint Embedded operations |

### 4.3 Granting Admin Consent

Admin consent is required for the `user_impersonation` scope. To grant:

1. Go to Azure Portal > Azure Active Directory > App registrations
2. Select "Spaarke Office Add-in"
3. Navigate to API permissions
4. Click "Grant admin consent for [Tenant Name]"
5. Confirm the consent

**Verification**:
```powershell
# Verify consent status
az ad app permission list-grants --id c1258e2d-1688-49d2-ac99-a7485ebd9995 --query "[].{Scope:scope,ConsentType:consentType}"
```

---

## 5. Deployment via Microsoft 365 Admin Center

### 5.1 Pre-Deployment Checklist

Complete the [Office Add-ins Deployment Checklist](office-addins-deployment-checklist.md) before proceeding.

### 5.2 Deploy Outlook Add-in (XML Manifest)

#### Step 1: Access M365 Admin Center

1. Navigate to: https://admin.microsoft.com
2. Sign in with Global Admin or Exchange Admin credentials
3. Go to: **Settings** > **Integrated apps**

#### Step 2: Upload Manifest

1. Click **Upload custom apps**
2. Select **Office Add-in**
3. Choose **Upload manifest file (.xml)** (or **Provide link to manifest file** and paste the URL)
4. Point it at the manifest **served by the deployed Static Web App** — e.g. `https://icy-desert-0bfdbb61e.6.azurestaticapps.net/outlook/outlook-manifest.xml` (dev) or the equivalent path on the production SWA host. Do **not** upload a locally built file.
5. Click **Upload**

> **CRITICAL** (corrected 2026-09-10 — no `manifest-working.xml` file exists in the repo): Upload the manifest **served by the SWA**, not a local build artifact. The source file `outlook/outlook-manifest.xml` has no localhost placeholders and is copied to the SWA verbatim, but the Word manifest and the unified JSON manifests DO contain `https://localhost:3000` placeholders that `webpack.config.js` (~lines 52-54, ~199, ~218) substitutes with the SWA host only when built with `NODE_ENV=production` (the CI deploy workflow sets this). A local non-production build (`npm run build:dev`) ships `localhost` URLs and must never be uploaded. See [Manifest Format Requirements](#manifest-format-requirements) for what makes a manifest valid.

#### Step 3: Configure Deployment Scope

| Option | Description | When to Use |
|--------|-------------|-------------|
| **Entire Organization** | All users get add-in | Production rollout |
| **Specific Groups** | Only selected M365 groups | Pilot or phased rollout |
| **Just Me** | Admin testing only | Pre-deployment testing |

#### Step 4: Review and Deploy

1. Review add-in details (name, publisher, permissions)
2. Click **Deploy**
3. Note: Propagation takes 12-24 hours for full organization

### 5.3 Deploy Word Add-in (XML Manifest)

Follow the same process as Outlook:
- Upload the XML manifest **served by the deployed Static Web App** — e.g. `https://icy-desert-0bfdbb61e.6.azurestaticapps.net/word/manifest.xml` (dev) or the equivalent path on the production SWA host. Not a local build (see the CRITICAL note in 5.2).
- Select **Upload manifest file (.xml)** (or provide the link directly)

### Manifest Format Requirements

> **CRITICAL**: These requirements were validated through production testing. Non-compliance causes M365 Admin Center validation failures.

#### Common Requirements (All Add-ins)

| Element | Requirement | Example |
|---------|-------------|---------|
| **Version** | Must be 4-part format | `1.0.0.0` (NOT `1.0.0`) |
| **Icon URLs** | Must return HTTP 200 | All icon sizes must be accessible |
| **DefaultLocale** | Required | `en-US` |
| **SupportUrl** | Recommended | `https://spaarke.com/support` |
| **AppDomains** | Required | List all domains the add-in uses |

#### Outlook-Specific Requirements (MailApp)

| Rule | Reason |
|------|--------|
| **NO FunctionFile** | Causes validation failures in M365 Admin Center |
| **Single VersionOverrides V1.0** | Do NOT nest V1.1 inside V1.0 |
| **RuleCollection Mode="Or"** | Use collection, not single Rule |
| **DisableEntityHighlighting** | Must be present |
| **Use MessageReadCommandSurface** | For reading emails |
| **Use MessageComposeCommandSurface** | For composing emails |

#### Pre-Upload Validation Checklist

Before uploading any manifest to M365 Admin Center:

- [ ] Version is 4-part format: `X.X.X.X`
- [ ] All icon URLs return HTTP 200 (test each URL in browser)
- [ ] AppDomains includes all external domains
- [ ] DefaultLocale is set
- [ ] SupportUrl is valid
- [ ] Outlook: NO FunctionFile element
- [ ] Outlook: Single VersionOverrides V1.0 (not nested)
- [ ] Outlook: RuleCollection (not single Rule)
- [ ] Outlook: DisableEntityHighlighting present
- [ ] All resource IDs (resid) have matching definitions in Resources

For detailed manifest structure, see [Office Add-ins Architecture](../architecture/office-outlook-teams-integration-architecture.md#manifest-format-requirements).

### Manifest Format Strategy (V1 vs V2)

#### Current: XML Manifest (V1 Production)

The Spaarke Office Add-ins use **XML manifests** for production deployment:

| Benefit | Description |
|---------|-------------|
| **Production Proven** | XML format has been stable for years |
| **M365 Admin Support** | Full support in M365 Admin Center |
| **Dialog API Compatible** | Works with current authentication approach |
| **Wide Office Support** | Compatible with all supported Office versions |

#### Future: Unified Manifest (V2)

Microsoft is developing a **Unified Manifest** (JSON format) that will work across Office + Teams:

| Feature | XML Manifest (Current) | Unified Manifest (Future) |
|---------|------------------------|---------------------------|
| Format | XML per Office host | Single JSON file |
| Platforms | Individual Office apps | Office + Teams + Outlook.com |
| Authentication | Dialog API | SSO-first with NAA |
| Distribution | Separate per host | Single package |

**Migration Timing**: Unified Manifest will be considered when:
- NAA becomes GA with stable broker URI format
- Microsoft provides migration tooling
- Production customer testing confirms stability

**No Action Required Now**: Continue using XML manifests for all production deployments.

### 5.4 Pilot Deployment (Recommended)

For initial rollout, deploy to a pilot group first:

1. **Create M365 Security Group**: `Spaarke Office Add-in Pilot`
2. **Add Pilot Users**: 5-10 users from different departments
3. **Deploy to Pilot Group**: Select "Specific Groups" during deployment
4. **Pilot Period**: 1-2 weeks
5. **Collect Feedback**: Monitor Application Insights, gather user feedback
6. **Expand**: After successful pilot, change scope to "Entire Organization"

### 5.5 Verify Deployment

After deployment, verify in M365 Admin Center:

| Check | Expected Result |
|-------|-----------------|
| Outlook add-in status | "Deployed" |
| Word add-in status | "Deployed" |
| User assignment | Correct scope |
| Permissions | Granted |

---

## 6. Configuration Reference

### 6.1 BFF API Configuration

The BFF API is configured via Azure App Service application settings:

#### Authentication Settings

| Setting | Description | Example Value |
|---------|-------------|---------------|
| `TENANT_ID` | Azure AD tenant ID | `a221a95e-6abc-4434-aecc-e48338a1b2f2` |
| `API_APP_ID` | BFF API app registration ID | `1e40baad-e065-4aea-a8d4-4b7ab273458c` |
| `Graph__Credentials__Order__0` | Credential the BFF identity uses. **Replaced `API_CLIENT_SECRET` on 2026-08-24** (ADR-028 A4) — the BFF authenticates with a managed-identity federated credential and holds no secret | `ManagedIdentityFederated` |
| `Graph__Credentials__RequireSecretFreeIdentity` | Refuses startup outside Development if `ClientSecret` returns to the credential order | `true` |

#### Office Integration Settings

| Setting | Description | Default |
|---------|-------------|---------|
| `Office__RateLimiting__SavePerMinute` | Max save requests per user per minute | `10` |
| `Office__RateLimiting__QuickCreatePerMinute` | Max quick create requests | `5` |
| `Office__RateLimiting__SearchPerMinute` | Max search requests | `30` |
| `Office__RateLimiting__JobsPerMinute` | Max job status requests | `60` |
| `Office__RateLimiting__SharePerMinute` | Max share requests | `20` |
| `Office__AttachmentLimits__MaxSingleFileMb` | Max single attachment size | `25` |
| `Office__AttachmentLimits__MaxTotalMb` | Max total attachments | `100` |

#### Feature Flags

| Setting | Description | Default |
|---------|-------------|---------|
| `Office__Features__ProfileSummary` | Enable AI profile summary | `true` |
| `Office__Features__RagIndex` | Enable RAG indexing | `true` |
| `Office__Features__DeepAnalysis` | Enable deep analysis | `false` |

### 6.2 Rate Limiting Configuration

Rate limits are per-user per-minute, enforced via Redis:

| Endpoint | Default Limit | Configurable |
|----------|---------------|--------------|
| `POST /office/save` | 10 | Yes |
| `POST /office/quickcreate/*` | 5 | Yes |
| `GET /office/search/*` | 30 | Yes |
| `GET /office/jobs/*` | 60 | Yes |

**Response when rate limited**:
- HTTP Status: `429 Too Many Requests`
- Header: `Retry-After: {seconds}`

### 6.3 Attachment Size Limits

| Limit | Default | Configurable |
|-------|---------|--------------|
| Single file maximum | 25 MB | Yes |
| Total per email | 100 MB | Yes |

Files exceeding limits will receive error code `OFFICE_004` or `OFFICE_005`.

### 6.4 Blocked File Types

The following file extensions are blocked for security:

```
.exe, .dll, .bat, .cmd, .ps1, .vbs, .js, .jar, .msi, .scr, .com, .pif, .reg
```

Blocked files receive error code `OFFICE_006`.

---

## 7. Security Settings and Permissions

### 7.1 Authentication Architecture

The add-ins use **Dialog API Authentication** (V1), the production-standard approach for Office Add-ins:

1. **Check cached token**: AuthService checks if a valid cached token exists (with 5-minute expiry buffer)
2. **Open dialog if needed**: If no valid token, opens `auth-dialog.html` via `Office.context.ui.displayDialogAsync()`
3. **MSAL.js redirect flow**: Dialog handles OAuth redirect via MSAL.js 3.x
4. **Token returned to parent**: Token + expiration sent via `Office.context.ui.messageParent()`
5. **Token cached in memory**: Token cached with expiration for subsequent requests
6. **OBO for downstream calls**: BFF uses On-Behalf-Of for Graph/SPE calls

**Why Dialog API (Not NAA)**:
| Aspect | NAA | Dialog API (Current) |
|--------|-----|----------------------|
| Azure AD Configuration | Requires dynamic `brk-{GUID}://` URIs | Standard SPA redirect URIs |
| Microsoft GA Status | Not yet GA | Production-ready |
| Cross-host Support | Varies by Office version | Works universally |
| User Experience | Seamless | Popup for initial auth |
| Token Caching | MSAL managed | AuthService managed |

**Same-Session Behavior**: Once authenticated, users won't see the popup again in the same browser session unless the token expires.

### 7.2 Token Security

| Aspect | Implementation |
|--------|----------------|
| Token storage | Memory only (AuthService cache) |
| Token lifetime | 1 hour (access token) |
| Expiry buffer | 5 minutes before expiry triggers re-auth |
| Audience validation | BFF API validates `aud` claim |
| Issuer validation | BFF API validates `iss` claim |

### 7.3 Data Security

| Data Type | Storage Location | Encryption |
|-----------|------------------|------------|
| Documents | SharePoint Embedded | At-rest encryption (Microsoft managed) |
| Metadata | Dataverse | At-rest encryption (Microsoft managed) |
| Tokens | Browser localStorage | N/A (tokens are signed) |
| Secrets | Azure Key Vault | Vault-managed encryption |

### 7.4 Network Security

| Requirement | Implementation |
|-------------|----------------|
| HTTPS only | All endpoints require TLS 1.2+ |
| CORS | BFF API allows specific origins (see below) |
| Content Security Policy | Static hosting headers |
| API authentication | Bearer token required on all `/office/*` endpoints |

#### CORS Configuration (BFF API)

The BFF API must allow CORS requests from Office Add-in hosting domains. The following origins are allowed:

| Origin Pattern | Purpose |
|----------------|---------|
| `*.azurestaticapps.net` | Azure Static Web Apps (Office Add-ins) |
| `*.crm.dynamics.com` | Dataverse / Model-driven apps |
| `https://localhost:*` | Local development |

**CORS is configured in `Program.cs`**:
```csharp
// Allow Azure Static Web Apps origins (*.azurestaticapps.net) - Office Add-ins
if (uri.Host.EndsWith(".azurestaticapps.net", StringComparison.OrdinalIgnoreCase))
    return true;
```

> **Troubleshooting CORS**: If you see "Failed to fetch" errors in the browser console, verify:
> 1. The BFF API is running and accessible
> 2. The add-in's origin matches one of the allowed patterns
> 3. Preflight OPTIONS requests return correct `Access-Control-Allow-Origin` headers

### 7.5 Who Can Use the Add-ins, and Dataverse Security Roles

> **Corrected 2026-10-14.** This section used to say that every add-in user needs the "Spaarke Office Add In User" role. No code checks that role, and the add-ins work without it. It also listed roles that do not exist (Spaarke User, Spaarke Power User, Spaarke Administrator).

Two separate things decide what an add-in user can do:

1. **Who gets the add-in.** This is set in the Microsoft 365 admin center, not in Dataverse: **Settings > Integrated apps**, deployment scope (Section 5.2, Step 3). Assign the add-ins to the group of Power Apps licensed users. The user must also be able to sign in through Entra ID.
2. **What they can reach once signed in.** The BFF checks each record against the user's own Dataverse rights (Read, Append To and the others). It combines every role the user holds, directly or through a team. Saved documents and communications are created by the BFF's service identity, so users need no Create privilege on `sprk_document` or `sprk_communication`.

#### Required: one base role

Every add-in user holds one base role, **Spaarke Basic User** or **Spaarke Core User**. These are alternatives; a user does not need both. Either role carries the Read and Append To rights on matters, projects, documents and communications that the add-ins check. Saving an email or document with no related record is supported under either role.

| Base role | Use for |
|------|--------------|
| **Spaarke Basic User** | Users who file and read documents and communications |
| **Spaarke Core User** | Users who also create and manage matters, projects and documents |

The baseline role model is owned by the unified access control work. See `docs/architecture/uac-access-control.md`.

#### Optional: "Spaarke Office Add In User"

This role is **not required** by the add-ins, and nothing in the code checks for it. It adds rights on top of the base role:

- Create, Read, Write, Append and Append To at **Deep** (the user's business unit and its child units) on matters, projects, events, invoices, memos and work assignments.
- User-level rights on the legacy `sprk_emailartifact`, `sprk_attachmentartifact` and `sprk_processingjob` tables.
- No Share privilege on project, matter or work assignment. Share on those tables lets a user manage access (owner round 89), and the add-ins do not need it.

Assign it only to users who should create and edit those records across their business unit. Do not assign it just to make the add-ins work.

**Check team assignments.** A role assigned to a team applies to every member. If a business unit's default team holds this role, every user in that unit gets its Deep rights.

#### Verification

1. In the M365 admin center, open **Settings > Integrated apps**, select each add-in and confirm the assigned users or groups.
2. In the Power Platform admin center, open **Environment > Settings > Users + permissions > Users**, select a user and choose **Manage security roles**. Confirm the user holds Spaarke Basic User or Spaarke Core User. Then check the roles of the teams the user belongs to.

After configuration, users should be able to:
- Save emails and attachments from Outlook
- Save documents from Word
- View job processing status
- Search and associate documents with entities

### 7.6 Audit Logging

All operations are logged to Application Insights with:
- User identity (from Azure AD token)
- Operation type and timestamp
- Correlation ID for distributed tracing
- Success/failure status
- Associated entity references

---

## 8. Monitoring and Alerting

### 8.1 Application Insights

All add-in telemetry flows to Application Insights:

| Metric Category | Examples |
|-----------------|----------|
| Request metrics | Duration, success rate, error codes |
| Custom metrics | Save counts, search usage, SSE connections |
| Exceptions | Stack traces, error messages |
| Dependencies | SPE, Dataverse, Redis response times |

### 8.2 Key Performance Indicators

| KPI | Target | Alert Threshold |
|-----|--------|-----------------|
| API Availability | > 99.9% | < 99% |
| Save Response Time | < 3 seconds | > 3 seconds (P95) |
| Search Response Time | < 500 ms | > 500 ms (P95) |
| Error Rate | < 1% | > 1% |
| Worker Success Rate | > 95% | < 95% |

### 8.3 Critical Alerts

| Alert | Condition | Severity | Action |
|-------|-----------|----------|--------|
| API Availability Critical | < 99% for 5 min | 0 | Page on-call |
| Save Endpoint Failures | > 10 5xx errors in 5 min | 0 | Page on-call |
| Worker Dead Letter Queue | > 0 messages | 0 | Page on-call |
| Redis Connection Failures | > 0 in 5 min | 0 | Page on-call |

### 8.4 Warning Alerts

| Alert | Condition | Severity | Action |
|-------|-----------|----------|--------|
| Save Latency High | P95 > 3s for 15 min | 2 | Email team |
| Search Latency High | P95 > 500ms for 15 min | 2 | Email team |
| Error Rate Elevated | > 100 4xx in 5 min | 2 | Email team |
| Queue Depth High | > 1000 messages | 2 | Email team |

### 8.5 Dashboard Access

Access the monitoring dashboard:

1. Azure Portal > Dashboards > "SDAP Office Integration"
2. Or directly via Application Insights > Overview

For detailed monitoring procedures, see the [Monitoring Runbook](../../projects/sdap-office-integration/notes/monitoring-runbook.md).

---

## 9. Troubleshooting Guide

### 9.1 Common Issues

#### Add-in Not Visible to Users

| Symptom | Cause | Resolution |
|---------|-------|------------|
| Add-in not in ribbon | Not yet propagated | Wait 12-24 hours after deployment |
| Add-in not visible | User not in deployment scope | Verify user group membership |
| "Add-in not available" | Manifest removed | Re-upload manifest |

#### Authentication Issues

| Symptom | Cause | Resolution |
|---------|-------|------------|
| Sign-in popup blocked | Browser popup blocker | Allow popups for add-in domain |
| Sign-in popup appears every time | Token not caching | Check browser allows sessionStorage |
| "Invalid token" error | Token expired | User signs in again (normal behavior) |
| "Access denied" error | Missing permissions | Verify app registration permissions |
| AADSTS700046 error | NAA broker URI not registered | Expected - add-in uses Dialog API, not NAA |
| **401 Unauthorized on /office/*** | **Office Add-in not authorized in BFF API** | **Add Office Add-in as authorized client in BFF API "Expose an API" (see Section 4.2)** |
| 401 after successful sign-in | Token audience mismatch | Verify scopes in auth-dialog.html match BFF API exposed scopes |

#### Task Pane Issues

| Symptom | Cause | Resolution |
|---------|-------|------------|
| Blank task pane showing "Loading..." | React bundle not deployed | Rebuild and redeploy: `npm run build` then push to GitHub (triggers deployment) |
| Blank task pane | HTTPS certificate issue | Verify static hosting SSL |
| Task pane won't load | URL mismatch | Check manifest URLs match hosting |
| "We couldn't load the add-in" | Network issue | Check firewall/proxy settings |
| Icons not showing | Asset URLs incorrect | Verify icon URLs resolve |
| Add-in added but not in toolbar | Viewing wrong context | For Outlook: add-in only appears when reading/composing based on manifest ExtensionPoints |

#### Save/Processing Issues

| Symptom | Cause | Resolution |
|---------|-------|------------|
| Save returns 401 | Token expired | Re-authenticate |
| Save returns 403 | No permission | Check Dataverse roles |
| Save returns 429 | Rate limited | Wait and retry |
| Job stuck in "Queued" | Workers not running | Check App Service health |
| Job fails | Processing error | Check Application Insights |

### 9.2 Clearing Office Add-in Cache

**Windows**:
```powershell
# Close all Office applications first
Remove-Item "$env:LOCALAPPDATA\Microsoft\Office\16.0\Wef" -Recurse -Force -ErrorAction SilentlyContinue
```

**Mac**:
```bash
# Close all Office applications first
rm -rf ~/Library/Containers/com.microsoft.Outlook/Data/Library/Caches/Microsoft/Office/16.0/Wef
rm -rf ~/Library/Containers/com.microsoft.Word/Data/Library/Caches/Microsoft/Office/16.0/Wef
```

### 9.3 Diagnostic Commands

```powershell
# Check API health
curl https://sprk-{customerId}-prod-api.azurewebsites.net/healthz

# Check Office endpoints (requires token)
curl -H "Authorization: Bearer {token}" https://sprk-{customerId}-prod-api.azurewebsites.net/office/search/matter-types

# Check static assets
curl -I https://addins.spaarke.com/outlook/taskpane.html   # production (after the first production deploy)

# Stream App Service logs
az webapp log tail --name sprk-{customerId}-prod-api --resource-group rg-spaarke-{customerId}-prod
```

### 9.4 Error Code Reference

| Code | Title | Common Cause | Resolution |
|------|-------|--------------|------------|
| OFFICE_001 | Invalid source type | Malformed request | Check request body |
| OFFICE_002 | Invalid association type | Unknown entity type | Use valid entity type |
| OFFICE_003 | Association required | Missing association ID | Select entity before save |
| OFFICE_004 | Attachment too large | File > 25 MB | Save file separately |
| OFFICE_005 | Total size exceeded | Combined > 100 MB | Reduce attachment count |
| OFFICE_006 | Blocked file type | Dangerous extension | Cannot save this file type |
| OFFICE_007 | Association not found | Entity doesn't exist | Verify entity exists |
| OFFICE_008 | Job not found | Invalid job ID | Use valid job ID |
| OFFICE_009 | Access denied | No permission | Check Dataverse roles |
| OFFICE_010 | Cannot create entity | No create permission | Check Quick Create permission |

---

## 10. Maintenance Procedures

### 10.1 Routine Maintenance Tasks

| Task | Frequency | Procedure |
|------|-----------|-----------|
| Check dashboard metrics | Daily | Review SDAP Office Integration dashboard |
| Review alert history | Weekly | Check fired alerts, investigate patterns |
| Certificate renewal | Before expiry | Update SSL certificates if custom domain |
| ~~Secret rotation~~ | **n/a since 2026-08-24** | The BFF identity is secret-free (ADR-028 A4) — a managed-identity federated credential is minted per exchange and has nothing to rotate. See §10.3 |
| Dependency updates | Monthly | Review and update npm/NuGet packages |

### 10.2 Updating the Add-ins

#### Minor Update (Bug fixes, UI changes)

1. Build new version: `npm run build` (this IS the production build — there is no separate `build:prod` script)
2. Deploy static assets to Azure Static Web Apps
3. No manifest change needed if URLs unchanged

#### Major Update (New features, manifest changes)

1. Build new version: `npm run build` (this IS the production build — there is no separate `build:prod` script)
2. Update manifest version number
3. Deploy static assets
4. Upload updated manifest to M365 Admin Center
5. Re-deploy (overwrites existing deployment)

### 10.3 Secret Rotation — **RETIRED 2026-08-24**

**There is no BFF API client secret to rotate.** Per ADR-028 **A4** (`spaarke-auth-v4-dataverse-MI`), the
BFF authenticates as a confidential client using a **federated credential issued to its user-assigned
managed identity**. The assertion is minted per token exchange by the platform; nothing has an expiry date
for an operator to roll. `BFF-API-ClientSecret` and its lowercase duplicate were deleted from Key Vault on
2026-08-24, and the four secret app settings were removed from the App Service.

**Do not re-create the secret.** `Graph__Credentials__RequireSecretFreeIdentity=true` makes the BFF refuse
to start outside Development if `ClientSecret` reappears in the credential order — deliberately, because a
secret sitting *beneath* the federated credential in the order is worse than no migration at all: a broken
MI-FIC would silently fall through to it and every health signal would stay green.

**What to check instead**, if you suspect a credential problem:

```powershell
# 1. The credential the app actually selected (startup log, emitted on cache miss)
#    Expect: "Ordered credential selection active: ManagedIdentityFederated."   <- no "> ClientSecret"
#            "Confidential client for <app-id> built with credential ManagedIdentityFederated."
az webapp log download --name spaarke-bff-dev --resource-group rg-spaarke-dev --log-file logs.zip

# 2. The federated credential still exists and its subject is the UAMI's principalId (NOT its clientId)
az ad app federated-credential list --id 1e40baad-e065-4aea-a8d4-4b7ab273458c -o table

# 3. Health
curl https://spaarke-bff-dev.azurewebsites.net/healthz
```

> A **200 does not prove the credential**. While anything remains beneath MI-FIC in the order, a completely
> broken federated credential still serves every request off the fallback. The startup line is the evidence;
> an order with no fallback is the guarantee.

**What still rotates** (unrelated credentials, out of scope of A4): the SPE **owning-app** secret
(`spe-owning-app-secret`, ADR-028 **E-1** — per-customer owning apps) and `PowerBi__ClientSecret`.

### 10.4 Log Retention

| Log Type | Retention | Location |
|----------|-----------|----------|
| Application Insights | 90 days | Azure |
| App Service logs | 30 days | Azure |
| Dataverse audit logs | 365 days | Dataverse |

---

## 11. Rollback Procedures

### 11.1 Immediate Rollback (Remove Add-in)

**Use when**: Add-in is causing critical issues.

1. Go to M365 Admin Center > Settings > Integrated apps
2. Find Spaarke add-in
3. Click ... > Remove
4. Confirm removal
5. Propagation: 12-24 hours (faster: change scope to "Just Me" first)

### 11.2 Version Rollback (Deploy Previous Version)

**Use when**: New version has bugs, previous version worked.

1. Checkout previous release tag in git
2. Build: `npm run build` (this IS the production build — there is no separate `build:prod` script)
3. Deploy static assets
4. If manifest changed, re-upload old manifest to M365 Admin Center

### 11.3 API Rollback (Slot Swap)

**Use when**: API deployment caused issues.

First follow step 3 of the [BFF emergency procedure](../procedures/bff-deploy-emergency.md#procedure): it needs the owner's approval, and some
builds must not be followed by an older one.

```powershell
# Swap production back to staging (previous version)
az webapp deployment slot swap `
  --resource-group rg-spaarke-{customerId}-prod `
  --name sprk-{customerId}-prod-api `
  --slot staging `
  --target-slot production

# Verify
curl https://sprk-{customerId}-prod-api.azurewebsites.net/healthz
```

### 11.4 Rollback Decision Tree

```
Is add-in causing Office crashes?
|-- YES --> Immediate Rollback (11.1)
|
+-- NO --> Is add-in functionality broken?
           |-- YES --> Is previous version available?
           |           |-- YES --> Version Rollback (11.2)
           |           +-- NO --> Immediate Rollback (11.1)
           |
           +-- NO --> Is API returning errors?
                      |-- YES --> API Rollback (11.3)
                      +-- NO --> Monitor and investigate
```

---

## 12. Support Escalation

### 12.1 Support Tiers

| Tier | Contact | Response Time | Issues |
|------|---------|---------------|--------|
| L1 | IT Help Desk | 4 hours | User-facing issues, password resets |
| L2 | Spaarke Support | 2 hours | Configuration, deployment issues |
| L3 | Development Team | Same day | Code bugs, critical issues |
| Vendor | Microsoft Support | Per SLA | Azure/M365 platform issues |

### 12.2 Escalation Criteria

**Escalate to L2 when**:
- Issue affects multiple users
- Issue persists after basic troubleshooting
- Configuration change required

**Escalate to L3 when**:
- Bug in add-in code suspected
- API returning unexpected errors
- Data integrity concerns

**Escalate to Microsoft when**:
- Azure/M365 platform issues
- Service outages
- Office.js API bugs

### 12.3 Information to Collect for Support

- User's email address and tenant
- Screenshot of error message
- Steps to reproduce
- Browser and Office version
- Correlation ID (from error response)
- Timestamp of occurrence

---

## Appendix A: Quick Reference Card

### Key URLs

| Resource | URL |
|----------|-----|
| M365 Admin Center | https://admin.microsoft.com |
| Azure Portal | https://portal.azure.com |
| BFF API Health | https://sprk-{customerId}-prod-api.azurewebsites.net/healthz |
| Static Assets | https://addins.spaarke.com (production) |

### Key Commands

```powershell
# Check API health
curl https://sprk-{customerId}-prod-api.azurewebsites.net/healthz

# Stream logs
az webapp log tail --name sprk-{customerId}-prod-api --resource-group rg-spaarke-{customerId}-prod

# Restart API
az webapp restart --name sprk-{customerId}-prod-api --resource-group rg-spaarke-{customerId}-prod
```

### Key Contacts

| Role | Contact |
|------|---------|
| On-Call Engineer | PagerDuty rotation |
| Spaarke Support | support@spaarke.com |
| IT Help Desk | helpdesk@organization.com |

---

## Appendix B: Glossary

| Term | Definition |
|------|------------|
| **Dialog API** | Office.js Dialog API - Opens popup window for authentication; current V1 production method |
| **NAA** | Nested App Authentication - Future auth pattern for Office Add-ins; not yet GA as of Jan 2026 |
| **Unified Manifest** | Single JSON manifest format for Office + Teams apps; coming in future versions |
| **SSE** | Server-Sent Events - Real-time updates for job status |
| **SPE** | SharePoint Embedded - Document storage platform |
| **OBO** | On-Behalf-Of flow - Azure AD token exchange |
| **BFF** | Backend for Frontend - API layer serving Office add-ins |
| **DLQ** | Dead Letter Queue - Failed messages in Service Bus |

---

## Document History

| Version | Date | Author | Changes |
|---------|------|--------|---------|
| 1.3 | 2026-09-10 | AI-Assisted | Corrected: no `manifest-working.xml` exists (Section 5 now points to the SWA-served manifest); replaced `npm run build:prod` (nonexistent script) with `npm run build` (the actual production build) in Sections 10-11 |
| 1.2 | January 24, 2026 | AI-Assisted | Added authorized client config section; CORS documentation; dev environment URLs; consolidated manifest file names |
| 1.1 | January 22, 2026 | AI-Assisted | Updated auth to Dialog API; added Unified Manifest section |
| 1.0 | January 2026 | Spaarke Team | Initial release |

---

*For user-facing documentation, see the [Spaarke Office Add-ins User Guide](../product-documentation/office-addins-user-guide.md).*
