---
source: https://learn.microsoft.com/en-us/sharepoint/dev/embedded/build/create-container-type
fetched: 2026-12-11
refreshed: 2026-08-26
refreshed-by: sdap-SPE-admin-app-r2 (task 061), per knowledge/REFRESH-PROCEDURE.md
refresh-scope: >
  Added the app-only permission limitation (root cause of a live-tenant defect class), the correct
  v1.0 settings property names (nine total, Graph $metadata-verified), the four container-type
  creation paths including the July-2026 admin-center path, empirically-verified lifecycle
  constraints, and the unresolved create-role documentation conflict (Graph reference page vs
  conceptual doc). Original 2026-05-14 Learn snapshot retained below with inline correction
  callouts at the two points it is now known to be misleading.
note: Supplemental — captured to fill the gap left by the 404 on the containers/ concept URL listed in the directive.
refreshed-2: 2026-12-11
refreshed-2-by: Claude Code (quality-alert triage, #4116), per knowledge/REFRESH-PROCEDURE.md
refresh-2-scope: >
  The upstream Learn snapshot was re-fetched on 2026-12-11 from its new URL and replaced; inline correction callouts were dropped (upstream fixed the permission-type wording); the Spaarke-verified sections after the first horizontal rule were retained unchanged.
---

# Create and configure a container type | Microsoft Learn

> **2026-12-11 re-fetch:** the page moved from `getting-started/containertypes` to `build/create-container-type` (updated 2026-12-02) and the snapshot below was replaced with the live text.
>
> - The upstream text now says creation is **delegated-only** (`FileStorageContainerType.Manage.All` delegated) - Microsoft corrected the sentence this file flagged on 2026-08-26, so the inline correction callout was dropped as obsolete. The "App-only permission is NOT supported" section below still stands.
> - The `/beta`-only caveat is no longer accurate for the *reference page*: `https://learn.microsoft.com/en-us/graph/api/filestorage-post-containertypes?view=graph-rest-1.0` now exists (page updated 2026-12-03). It does **not** prove the v1.0 endpoint behaves as documented - the v1.0 GA status of the operation is still to be verified empirically.
> - The create-role conflict (Graph reference note: SharePoint Embedded admin or Global admin required, on both beta and v1.0 pages; conceptual page: any non-guest owning-tenant user, no admin role) is **still unresolved** as of 2026-12-11.

**Applies to:** Developer

[Install in Visual Studio Code](https://vscode.dev/redirect?url=vscode%3Amcp%2Finstall%3F%7B%22name%22%3A%22spe%22%2C%22type%22%3A%22stdio%22%2C%22command%22%3A%22npx%22%2C%22args%22%3A%5B%22-y%22%2C%22%40microsoft%2Fspe-mcp%22%2C%22start%22%2C%22--install-source%22%2C%22microsoft-learn%22%2C%22--install-content%22%2C%22create-container-type%22%2C%22--install-campaign%22%2C%22docs-install-buttons%22%5D%7D)

Other clients:

- [Install in Visual Studio Code Insiders](https://vscode.dev/redirect?url=vscode-insiders%3Amcp%2Finstall%3F%7B%22name%22%3A%22spe%22%2C%22type%22%3A%22stdio%22%2C%22command%22%3A%22npx%22%2C%22args%22%3A%5B%22-y%22%2C%22%40microsoft%2Fspe-mcp%22%2C%22start%22%2C%22--install-source%22%2C%22microsoft-learn%22%2C%22--install-content%22%2C%22create-container-type%22%2C%22--install-campaign%22%2C%22docs-install-buttons%22%5D%7D)
- [Install in Visual Studio](https://aka.ms/vs/mcp-install?%7B%22name%22%3A%22spe%22%2C%22type%22%3A%22stdio%22%2C%22command%22%3A%22npx%22%2C%22args%22%3A%5B%22-y%22%2C%22%40microsoft%2Fspe-mcp%22%2C%22start%22%2C%22--install-source%22%2C%22microsoft-learn%22%2C%22--install-content%22%2C%22create-container-type%22%2C%22--install-campaign%22%2C%22docs-install-buttons%22%5D%7D)
- [Install in Cursor](https://cursor.com/install-mcp?name=spe&config=eyJjb21tYW5kIjoibnB4IiwiYXJncyI6WyIteSIsIkBtaWNyb3NvZnQvc3BlLW1jcCIsInN0YXJ0IiwiLS1pbnN0YWxsLXNvdXJjZSIsIm1pY3Jvc29mdC1sZWFybiIsIi0taW5zdGFsbC1jb250ZW50IiwiY3JlYXRlLWNvbnRhaW5lci10eXBlIiwiLS1pbnN0YWxsLWNhbXBhaWduIiwiZG9jcy1pbnN0YWxsLWJ1dHRvbnMiXX0=)
- [Configure Claude Code](https://learn.microsoft.com/en-us/sharepoint/dev/embedded/build/sharepoint-embedded-mcp-server#claude-code-and-codex-cli)
- [Configure the Codex CLI](https://learn.microsoft.com/en-us/sharepoint/dev/embedded/build/sharepoint-embedded-mcp-server#claude-code-and-codex-cli)

Install the SharePoint Embedded extension for Visual Studio Code to create a container type, configure the owning app and billing, register the container type, create containers, and load a sample app from a guided view in the editor:

[Get the extension from the Visual Studio Marketplace](https://marketplace.visualstudio.com/items?itemName=SharepointEmbedded.ms-sharepoint-embedded-vscode-extension)

Create a SharePoint Embedded container type for your application to create containers or store files. A container type defines access, billing accountability, and selected behaviors for containers created by your app.

If you're just starting, complete [Quickstart: Build your first app with VS Code](https://learn.microsoft.com/en-us/sharepoint/dev/embedded/build/quickstart-vscode). Then use this article for trial, standard, and pass-through decisions.

To decide between single-tenant and multitenant models first, see [Choose an app model](https://learn.microsoft.com/en-us/sharepoint/dev/embedded/plan/choose-app-model).

## Understand the container type relationship

A container type is strongly coupled with one Microsoft Entra ID application, called the owning application.

SharePoint Embedded requires a one-to-one relationship between one owning application and one container type.

The container type ID is stored on each container as an immutable property.

SharePoint Embedded uses the ID for access authorization, trial exploration, billing, and configurable behaviors.

> **Note**
The Microsoft Graph API — [Create fileStorageContainerType](https://learn.microsoft.com/en-us/graph/api/filestorage-post-containertypes) — is delegated-only and can be called by any non-guest owning-tenant user. The caller doesn't need an administrator role and is automatically assigned as an owner of the new container type.

## Choose trial or production

Choose the container type purpose when you create it.

You can't convert a trial container type to production later.

You can't change a container type from standard billing to pass-through billing later.

| Use case | Container type |
| --- | --- |
| Local proof of concept | Trial container type |
| Developer tenant pays | Container type with standard billing |
| Consuming tenant pays | Container type with pass-through billing |

> **Important**
If you choose the wrong purpose or billing model, you must recreate the container type.

## Prerequisites

Before you create a container type, make sure you have:

- A Microsoft 365 tenant with SharePoint available.
- A Microsoft Entra ID app registration for the owning app.
- A non-guest member account in the owning tenant.
- For standard billing, an Azure subscription and resource group.
- To manage billing for an existing standard container type as a non-administrator, be an [owner of that container type](https://learn.microsoft.com/en-us/sharepoint/dev/embedded/plan/authentication-permissions#container-type-owners). SharePoint Embedded Administrators and Global Administrators can manage any standard-billed container type in the developer tenant.
- For standard billing setup, [Owner](https://learn.microsoft.com/en-us/azure/role-based-access-control/built-in-roles/privileged#owner) or [Contributor](https://learn.microsoft.com/en-us/azure/role-based-access-control/built-in-roles/privileged#contributor) access to the Azure subscription.

> **Note**
- Creating a container type through Microsoft Graph requires only the `FileStorageContainerType.Manage.All` delegated permission. Any non-guest user in the owning tenant can create one and is automatically assigned as an [owner of that container type](https://learn.microsoft.com/en-us/sharepoint/dev/embedded/plan/authentication-permissions#container-type-owners). For tenant-wide administrative operations, see [Create apps with PowerShell](https://learn.microsoft.com/en-us/sharepoint/dev/embedded/admin/create-apps-powershell).

- Users who authenticate into containers must exist in Microsoft Entra ID as members or guests. An Office license isn't required to collaborate on Office documents stored in a container, except for documented exceptional experiences such as mentions.

## Create a trial container type

Use a trial container type for evaluation.

You can create one with the SharePoint Embedded Visual Studio Code extension or Microsoft Graph.

The Visual Studio Code path is fastest for a first app. See [Quickstart: Build your first app with VS Code](https://learn.microsoft.com/en-us/sharepoint/dev/embedded/build/quickstart-vscode).

For Microsoft Graph, create the container type with the `trial` billing classification.

The following restrictions apply to trial container types:

- The tenant can have up to five containers of the container type. This includes active containers and those in the recycle bin.
- Each container has up to 1 GB of storage space.
- The container type expires after 30 days, and access to any existing containers of that container type is then removed.
- The developer must permanently delete all containers of an existing container type in trial status to create a new container type for trial. This includes containers in the deleted container collection.
- The container type is restricted to work in the developer tenant. It can't be deployed in other consuming tenants.

## Create a container type with standard billing

Use standard billing when the developer tenant pays for consumption.

Each tenant can create up to 100 container types in total. One of these can be a free trial container type; the rest are standard (billed) container types. For all limits, see [Understand limits and calling patterns](https://learn.microsoft.com/en-us/sharepoint/dev/embedded/plan/limits-calling-patterns#size-limits).

1. Create or identify the owning Microsoft Entra ID application.
2. Create the container type with the `standard` billing classification.
3. [Manage billing](https://learn.microsoft.com/en-us/sharepoint/dev/embedded/plan/choose-billing-model#manage-standard-billing-as-a-container-type-owner) on the container type. The SharePoint Embedded Visual Studio Code extension and the [SharePoint Embedded Model Context Protocol (MCP) server](https://learn.microsoft.com/en-us/sharepoint/dev/embedded/build/sharepoint-embedded-mcp-server#available-tools) enable billing management for standard-billed container types. SharePoint Embedded Administrators and Global Administrators can also [use PowerShell to manage billing](https://learn.microsoft.com/en-us/sharepoint/dev/embedded/plan/choose-billing-model#manage-standard-billing-as-an-administrator).
4. Record the container type ID.
5. Continue to registration in the consuming tenant.

> **Note**
If billing setup fails with `SubscriptionNotRegistered`, wait several minutes and retry. The `Microsoft.Syntex` resource provider registration can take time.

## Create a pass-through billing container type

Use pass-through billing when the consuming tenant pays for consumption.

1. Create or identify the owning Microsoft Entra ID application.
2. Create the container type with the `directToCustomer` billing classification.
3. Register the container type in the consuming tenant.
4. Have a Billing Administrator or Global Administrator in the consuming tenant activate pay-as-you-go services.

> **Important**
The consuming tenant must complete billing setup before a pass-through application can be used successfully.

A Billing Administrator or Global Administrator in the consuming tenant activates pay-as-you-go services in the Microsoft 365 admin center. In **Setup** > **Billing and licenses**, select **Activate pay-as-you-go services**.

*(image not included in this snapshot: Microsoft 365 admin center Billing and licenses section with the Activate pay-as-you-go services option.)*

Under **Syntex services for**, select **Apps**, then select **SharePoint Embedded** to enable billing for the app.

*(image not included in this snapshot: Microsoft 365 admin center Apps panel with SharePoint Embedded selected to activate pay-as-you-go billing.)*

## Configure the owning Microsoft Entra ID app

Configure the app so it can own exactly one container type.

Request Microsoft Graph permissions for SharePoint Embedded access.

Request Microsoft Graph `FileStorageContainerTypeReg.Selected` application permission for container type registration on consuming tenants.

Use redirect URIs that match your development and production clients.

Use credentials appropriate for delegated or app-only flows.

For auth details, see [Configure authentication and authorization](https://learn.microsoft.com/en-us/sharepoint/dev/embedded/build/configure-authentication-authorization).

## Set basic properties

| Property | Guidance |
| --- | --- |
| Container type name | Use a durable name that maps to your workload. |
| Owning application ID | Use the app registration that owns this type. |
| Application redirect URL | Use the URL where files from this app should redirect. |
| Billing model | Choose trial, standard billing, or pass-through billing at creation time. |

> **Caution**
The container type ID and owning application ID can't be updated later.

## Configure container type behavior

Developers can configure selected behaviors after creation.

Available settings include:

- `urlTemplate`
- `isDiscoverabilityEnabled`
- `isSharingRestricted`

Use the Microsoft Graph [Update fileStorageContainerType](https://learn.microsoft.com/en-us/graph/api/filestoragecontainertype-update) API for supported container type updates. For tenant-wide administrative settings, see [Create apps with PowerShell](https://learn.microsoft.com/en-us/sharepoint/dev/embedded/admin/create-apps-powershell).

> **Important**
Updating settings on a container type can take up to **24 hours** to replicate to all consuming tenants. If a consuming tenant applied setting overrides, those overrides remain in place. Some settings apply only to new content, not to existing content.

## View and update container types

Use Microsoft Graph to list and update container types.

A non-administrator container type owner can update container types they own. They can also [create and manage the standard billing profile](https://learn.microsoft.com/en-us/sharepoint/dev/embedded/plan/choose-billing-model#manage-standard-billing-as-a-container-type-owner).

The owner needs Owner or Contributor access to the Azure subscription for billing changes.

### Manage container types with Microsoft Graph

You can also manage container types with the `fileStorageContainerType` Microsoft Graph APIs.

| Operation | API |
| --- | --- |
| Create a container type | [Create fileStorageContainerType](https://learn.microsoft.com/en-us/graph/api/filestorage-post-containertypes) |
| List container types | [List fileStorageContainerType](https://learn.microsoft.com/en-us/graph/api/filestorage-list-containertypes) |
| Update a container type | [Update fileStorageContainerType](https://learn.microsoft.com/en-us/graph/api/filestoragecontainertype-update) |
| Delete a container type | [Delete fileStorageContainerType](https://learn.microsoft.com/en-us/graph/api/filestorage-delete-containertypes) |

List results are filtered by ownership. Non-administrator users see only the container types they've been granted permission on, while SharePoint Embedded Administrators and Global Administrators see every container type in the tenant. For the settings you can configure, see [fileStorageContainerTypeSettings](https://learn.microsoft.com/en-us/graph/api/resources/filestoragecontainertypesettings).

You can delete only trial container types; deletion of standard container types isn't yet supported. Before you delete a container type, remove every container of that type, including containers in the deleted container collection.

## Understand billing dependency

For standard billing, the developer tenant attaches an Azure subscription and resource group.

For pass-through billing, the consuming tenant activates pay-as-you-go services.

For details, see [SharePoint Embedded meters](https://learn.microsoft.com/en-us/sharepoint/dev/embedded/reference/billing-meters) and [SharePoint Embedded billing management](https://learn.microsoft.com/en-us/sharepoint/dev/embedded/admin/monitor-usage-billing-cost).

## Link to multitenant onboarding

A multitenant app usually has an owning tenant and one or more consuming tenants.

Use this sequence for each consuming tenant:

1. Create the container type in the owning tenant.
2. Ask the consuming tenant admin to grant admin consent.
3. Register container type application permissions.
4. Configure pass-through billing when the consuming tenant pays.
5. Validate container creation and access.

## Next steps

Register permissions in [Register application permissions](https://learn.microsoft.com/en-us/sharepoint/dev/embedded/build/register-application-permissions).

---

## Feedback

 Was this page helpful?
         No

 Need help with this topic?

 Want to try using Ask Learn to clarify or guide you through this topic?

---

-   Last updated on  2026-09-17

---

## 🔴 App-only permission is NOT supported for containerTypes — VERIFIED

**Source (documentation)**: [List containerTypes — Graph v1.0](https://learn.microsoft.com/en-us/graph/api/filestorage-list-containertypes?view=graph-rest-1.0), captured in
`projects/sdap-SPE-admin-app-r2/notes/spe-platform-research-2026-08-20.md` §2.

`GET /storage/fileStorage/containerTypes` (v1.0) permissions table:

| Permission type | Least privileged | Higher privileged |
|---|---|---|
| Delegated (work or school account) | `FileStorageContainerType.Manage.All` | Not available |
| Delegated (personal Microsoft account) | Not supported | Not supported |
| **Application** | **Not supported** | **Not supported** |

**VERIFIED empirically, 2026-08-21**, `sdap-SPE-admin-app-r2` task 010
(`notes/obo-spike-findings.md`, live calls against Spaarke Dev tenant `a221a95e-…`, read-only, no
container type created/modified/deleted). App-only (client-credentials) token, correctly audienced
(`aud = https://graph.microsoft.com`), with `FileStorageContainerType.Manage.All` granted and
admin-consented:

```
GET /v1.0/storage/fileStorage/containerTypes    → 403 accessDenied
GET /beta/storage/fileStorage/containerTypes    → 403 accessDenied
  "Caller does not have required permissions for this API"
```

**This is a root-cause finding, not a theoretical one.** It was the actual reason a live production
admin tool's Container Types screen could not work under any application-permission configuration,
regardless of credential correctness — a delegated (OBO) token is structurally required. If your
application's Container Types surface uses app-only/client-credentials auth, this API will refuse it
regardless of which role or scope you grant the app registration.

## ✅ The real v1.0 settings shape — nine properties, VERIFIED 2026-08-24

**Source**: `GET https://graph.microsoft.com/{v1.0,beta}/$metadata` (the OData CSDL Microsoft publishes)
— a stronger authority than documentation prose, and it needs no token.
`sdap-SPE-admin-app-r2` task 025, `notes/task-025-schema-verification.md`.

`ComplexType Name="fileStorageContainerTypeSettings"` — **exactly nine properties on v1.0**:

| # | Property | Type | v1.0 | beta |
|---|---|---|---|---|
| 1 | `consumingTenantOverridables` | `fileStorageContainerTypeSettingsOverride` (enum flags) | ✅ | ✅ |
| 2 | `isDiscoverabilityEnabled` | `Edm.Boolean` | ✅ | ✅ |
| 3 | `isItemVersioningEnabled` | `Edm.Boolean` | ✅ | ✅ |
| 4 | `isSearchEnabled` | `Edm.Boolean` | ✅ | ✅ |
| 5 | `isSharingRestricted` | `Edm.Boolean` | ✅ | ✅ |
| 6 | `itemMajorVersionLimit` | **`Edm.Int64`** | ✅ | ✅ |
| 7 | `maxStoragePerContainerInBytes` | **`Edm.Int64`** | ✅ | ✅ |
| 8 | `sharingCapability` | `sharingCapabilities` (enum) | ✅ | ✅ |
| 9 | `urlTemplate` | `Edm.String` | ✅ | ✅ |
| — | `isOfficeRestricted` | `Edm.Boolean` | ❌ | ✅ **beta-only, a 10th property, not part of the v1.0 nine** |

**Common naming mistakes to avoid** (confirmed against the SDK and Graph's own metadata, task 023,
`notes/task-023-findings.md`, and task 025):

| Wrong name (does not exist) | Correct v1.0 name | Note |
|---|---|---|
| `majorVersionLimit` | `itemMajorVersionLimit` | A PATCH using the wrong name is a silent no-op — Graph ignores unknown members on a merge-PATCH; it does **not** error. |
| `storageUsedInBytes` | `maxStoragePerContainerInBytes` | Not just a naming error — these are **different concepts on different resources**. `maxStoragePerContainerInBytes` is a quota **ceiling** on the container *type*. `storageUsedInBytes` is a consumption **measurement** on a container *instance* (see `learn-containers.md`). |
| `isVersioningEnabled` | `isItemVersioningEnabled` | Same silent-no-op risk. |
| `agent.chatEmbedAllowedHosts` | **does not exist, on either API version** | Confirmed absent from both CSDL documents, the SDK's generated model, and the live payload of all four Spaarke Dev container types. A prior R2 requirement doc asserted this property existed — it was fictional. If you find this name cited anywhere (including elsewhere in this corpus before this refresh), treat it as wrong. |

**Settings PATCH is a nested object, not top-level properties.** `{ "settings": { "itemMajorVersionLimit": … } }`, never `{ "itemMajorVersionLimit": … }` at the container-type root — the latter is silently ignored by Graph's merge-PATCH semantics (task 023 §2).

**Writability is not empirically established.** Every PATCH against a container type in the Spaarke Dev
tenant has returned `400 invalidRequest` in every shape tested, including a no-op write-back of the
current value (`notes/task-023-findings.md` §6, `notes/live-verification-2026-08-24.md`). Do not assume
a 200 response proves a write took effect — read the value back, and if you can't, say so rather than
inferring success.

## Four container-type creation paths (2026-08-26)

**Source**: `sdap-SPE-admin-app-r2` task 010 correction pass, `notes/spe-platform-research-2026-08-20.md`
§3b; `design.md` §4.2b. The original 2026-05-14 curation captured only the Graph path and the VS Code
extension link; the PowerShell path and the admin-center path (GA July 2026) are new to this corpus.

| Path | Billing classifications | Role required |
|---|---|---|
| **Graph** `POST /storage/fileStorage/containerTypes` (beta only — see above) | `standard`, `trial`, `directToCustomer` (default `standard`) | **Delegated-only.** `FileStorageContainerType.Manage.All`. Per the conceptual doc: **no admin role** — any non-guest owning-tenant user; the caller is auto-assigned as owner. *(Not empirically confirmed — see the conflict below.)* |
| **SharePoint Embedded VS Code extension** | trial + standard | Non-guest owning-tenant member |
| **PowerShell** `New-SPOContainerType` | trial + standard | **SharePoint Embedded Administrator** (tenant-wide operations) — [Create apps with PowerShell](https://learn.microsoft.com/en-us/sharepoint/dev/embedded/admin/create-apps-powershell) |
| **SharePoint admin center → Apps** ([new in July 2026](learn-overview.md#-the-admin-center-apps-experience--ga-early-july-2026-verified)) | standard, with billing type selection | **SharePoint Embedded Administrator**; no Global admin consent needed |

Note the role requirement is **not uniform across paths**: PowerShell and the admin-center path both
require the SharePoint Embedded Administrator role; the Graph path's conceptual documentation claims no
role is needed at all. That inconsistency is the subject of the next section.

## 🔴 The create-role documentation conflict — NOT resolved empirically

**This is a known, deliberately unresolved contradiction. Do not silently pick one side.**

> **Graph API reference page** (boilerplate permissions note, [Create fileStorageContainerType —
> beta](https://learn.microsoft.com/en-us/graph/api/filestorage-post-containertypes?view=graph-rest-beta)):
>
> *"Either the SharePoint Embedded admin role or the Global admin role is required to call this API."*

versus

> **Conceptual doc** ([Create and configure a container
> type](https://learn.microsoft.com/en-us/sharepoint/dev/embedded/build/create-container-type), updated
> 2026-07-27):
>
> *"[Create is] delegated-only and can be called by any non-guest owning-tenant user. The caller doesn't
> need an administrator role."*

**Attempted empirical resolution, and why it failed**: `sdap-SPE-admin-app-r2` task 010 (2026-08-21)
tried to settle this against the live Spaarke Dev tenant and could not — testing CREATE is forbidden by
the project's live-tenant safety rules (creating a container type is not reversible in the way this
task's read-only constraint allowed), and testing LIST as a non-admin delegated user requires an
interactive/device-code sign-in this session could not perform. **Recorded as unresolved and carried
forward** (`notes/obo-spike-findings.md` §"Step 7"); as of task 027 (2026-08-24,
`notes/task-027-findings.md` line 46) it remained open: *"the finding does not exist... still open."*
No later R2 task closed it.

**What IS empirically settled** (same source): **LIST** is confirmed ownership-filtered rather than
admin-gated —

> *"List results are filtered by ownership. Non-administrator users see only the container types they've
> been granted permission on, while SharePoint Embedded Administrators and Global Administrators see
> every container type in the tenant."*
> — [List containerTypes — Graph v1.0](https://learn.microsoft.com/en-us/graph/api/filestorage-list-containertypes?view=graph-rest-1.0)

If you are building against this API and need to know whether CREATE genuinely requires an admin role,
**verify it yourself against your tenant before designing around either claim.**

## Lifecycle constraints — verified against app behaviour (2026-08-23)

**Source**: `sdap-SPE-admin-app-r2` task 030, `notes/task-030-findings.md` §1. Every numeric/behavioral
constraint already captured above (30-day trial expiry, 5-container/1GB trial cap, 25 container types
per tenant, one trial max, only-trial-deletable, bidirectional non-convertibility of billing
classification) was independently re-checked against this file's 2026-05-14 content and **confirmed
accurate** — none of those specific facts had gone stale. Five additional constraints an application
needs but this original page states only implicitly:

- A trial container type **cannot be registered on another consuming tenant** — restricted to the
  developer tenant for its whole life (stated above but easy to miss; a UI that offers a "Register"
  action for a trial type can only fail).
- Deleting a container type requires **first permanently deleting every container of that type**,
  including from the deleted-container collection — not just deactivating them.
- `v1.0` `PATCH` to change `billingClassification` after creation is not offered by the API at all; the
  only lever is delete-and-recreate, and only for trial types (standard/passthrough cannot be deleted).
- **Settings replication delay (up to 24h) is easy to build a UI around incorrectly** — an admin who
  saves a setting and immediately re-reads it may see the *old* value and reasonably conclude the save
  failed. Surface "pending replication" state explicitly rather than treating an unchanged read-back as
  proof of failure.
- `billingClassification` returned by Graph is **not guaranteed to already be lowercase-typed** on every
  SDK version — a live regression traced to a Graph SDK upgrade (`Microsoft.Graph` 5.101.0 → 6.5.0) found
  the field silently null for months where a comment claimed a specific SDK version's typing behavior as
  a permanent fact (`notes/task-030-findings.md` §7). **Any comment that names a specific dependency
  version as the reason for a workaround is a claim with an expiry date** — treat it as suspect on your
  next SDK upgrade, not just here.
