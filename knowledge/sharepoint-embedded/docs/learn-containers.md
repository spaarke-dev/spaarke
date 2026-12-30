---
source: https://learn.microsoft.com/en-us/sharepoint/dev/embedded/plan/app-tenant-architecture
fetched: 2026-12-11
refreshed: 2026-08-26
refreshed-by: sdap-SPE-admin-app-r2 (task 061), per knowledge/REFRESH-PROCEDURE.md
refresh-scope: >
  Added container archival (GA Feb 2026, documentation-only — not yet implemented or live-verified by
  any Spaarke project as of this refresh), the per-container item recycle bin (GA v1.0, distinct from
  the deleted-*containers* collection this corpus already covered), the container URL field (Graph's own
  documented shape does not hold up under test — record below), and what R2 established empirically
  about storage consumption reporting. Original 2026-05-14 app-architecture snapshot retained below
  unchanged — it was not found stale.
note: Original URL 404'd; captured equivalent app-architecture page that documents container, container type, and owning-application concepts, plus the containertypes creation page (see learn-containertypes.md).
fallback_url: https://learn.microsoft.com/en-us/sharepoint/dev/embedded/plan/app-tenant-architecture
refreshed-2: 2026-12-11
refreshed-2-by: Claude Code (quality-alert triage, #4116), per knowledge/REFRESH-PROCEDURE.md
refresh-2-scope: >
  The upstream stand-in page moved to plan/app-tenant-architecture; the snapshot was re-fetched and replaced on 2026-12-11; the Spaarke-verified 2026-08 sections that follow the snapshot were retained unchanged.
---

# Understand app and tenant architecture | Microsoft Learn

> **2026-12-11 re-fetch:** the original 2026-05-14 snapshot came from `development/app-architecture` (an equivalent-concept stand-in for a 404'd `containers/` URL). That page is now `plan/app-tenant-architecture` ("Understand app and tenant architecture", updated 2026-07-27) and is the new source. The container, container type and owning-application concepts are covered there; the dated container archival, item recycle bin, container URL and storage-reporting sections after the first horizontal rule were retained unchanged.

**Applies to:** Architect

Use this article to map the core SharePoint Embedded architecture before you choose an app model or create a container type.

SharePoint Embedded is API-only storage built on Microsoft 365. Your application provides the user experience. Files and documents are stored in containers and accessed through Microsoft Graph.

## Architecture at a glance

SharePoint Embedded separates three concepts:

- The application that calls Microsoft Graph.
- The container type that defines application access, behavior, and billing accountability.
- The containers and files that live inside a Microsoft 365 tenant boundary.

SharePoint Embedded stores all files and documents in containers.

Applications create containers and container content within a Microsoft 365 tenant.

Applications create, manage, and interact with containers and container content through Microsoft Graph.

*(image not included in this snapshot: Diagram of the SharePoint Embedded architecture. A SharePoint Embedded application calls Microsoft Graph, which connects to storage inside a Microsoft 365 tenant. Inside the tenant, a container type groups a stack of containers, and each container holds files and documents.)*

*Figure 1: The application calls Microsoft Graph, and Graph reads and writes files in containers that live inside the Microsoft 365 tenant boundary.*

## Developer tenant and consuming tenant

SharePoint Embedded uses two tenant roles.

| Tenant role | Meaning | Typical responsibility |
| --- | --- | --- |
| Developer tenant | The Microsoft Entra ID tenant where a container type is created. | Own the Microsoft Entra ID app registration and manage the container type. |
| Consuming tenant | The Microsoft Entra ID tenant where a container type is used. | Host containers and content for users of the application. |

The same Microsoft Entra ID tenant can be both the developer tenant and the consuming tenant for a given container type.

For example, an enterprise line-of-business (LOB) app can be owned by the enterprise tenant and used in that same tenant.

An independent software vendor (ISV) app can be owned by the ISV tenant and used in many different customer tenants.

> **Important**
Containers and content are stored in the consuming tenant. They don't move into the developer tenant just because the app is owned there.

## App ownership

A SharePoint Embedded application is a Microsoft Entra ID application registration.

As an owning or guest application to a container type, the app has access to containers of that container type.

SharePoint Embedded requires a 1:1 relationship between an owning application and a container type.

This means:

- One owning app owns only one container type.
- A container type is owned by exactly one app.
- The owning app developer is responsible for creating and managing that container type.
- The owning app defines the access controls for guest apps to containers of that type.

> **Note**
Other applications can be granted access to the same container type, but the container type still has only one owning application.

## Container types

A container type is a SharePoint Embedded resource.

It defines the relationship, access privileges, and billing accountability between an application and a set of containers.

It also defines selected behaviors for all containers of that type.

Each container includes its container type as an immutable property.

Use a container type to answer these architecture questions:

- Which app owns this family of containers?
- Which tenant is accountable for billing?
- Which behavior settings apply to all containers of this type?

For more detail, see [Understand container types and containers](https://learn.microsoft.com/en-us/sharepoint/dev/embedded/plan/container-types-containers).

## Container type registration resource

A container type registration is also a SharePoint Embedded resource.

It represents the installation of a container type in a specific consuming tenant. It also defines selected behaviors for all containers of that type in that specific consuming tenant.

Use a container type registration to answer these architecture questions:

- Which apps can access containers of this type in a consuming tenant?
- Which tenant can create containers of this type?
- Which behavior settings apply to all containers of this type in a consuming tenant?

For more detail, see [Understand container types and containers](https://learn.microsoft.com/en-us/sharepoint/dev/embedded/plan/container-types-containers).

## Containers

A container is the basic storage unit in SharePoint Embedded.

A container also defines a security and compliance boundary.

Applications can create many containers for a container type inside each consuming tenant.

Each container provides a place to store files. You can think of it as similar to an API-only document library in SharePoint Online, with differences specific to SharePoint Embedded.

Containers can store many files and multiple terabytes of content, subject to SharePoint Embedded limits.

For current limits, see [Understand limits and calling patterns](https://learn.microsoft.com/en-us/sharepoint/dev/embedded/plan/limits-calling-patterns).

## Where files live

When a consuming tenant uses a SharePoint Embedded app, SharePoint Embedded creates a storage partition in that Microsoft 365 tenant.

The partition doesn't have a SharePoint Online user experience.

Documents in the partition are accessible through APIs and through app-provided content experiences.

Files remain inside the consumer's Microsoft 365 tenant boundary.

The consuming tenant's Microsoft 365 settings apply to app documents, including supported Microsoft Purview security and compliance policies.

For governance planning, see [Plan security, compliance, and governance](https://learn.microsoft.com/en-us/sharepoint/dev/embedded/plan/security-compliance-governance).

## Container type registrations

An owning app can't interact with containers in a consuming tenant until the container type is registered in that consuming tenant.

The owning application performs container type registration.

The registration specifies the permissions that the owning app and guest apps have on containers of that container type in the consuming tenant.

For full registration requirements, see [Register file storage container type application permissions](https://learn.microsoft.com/en-us/sharepoint/dev/embedded/build/register-application-permissions).

## Access relationships

An application's access to containers and content is determined by permissions configured during container type registration.

The owning application receives permissions for its container type when the container type is created. However, it can only interact with containers of its container type after registration in a consuming tenant.

The following diagram shows the dedicated pattern. Three applications are deployed in one tenant: two independent software vendor (ISV) apps (App 1 and App 2) and one line-of-business (LOB) app (App 3). Each app owns a separate container type and can access only the stack of containers for the container type it owns.

*(image not included in this snapshot: Diagram of the dedicated access pattern. Three applications (App 1, App 2, and App 3) each own a separate container type, and each app can access only its own stack of containers. No app can reach another app's containers.)*

*Figure 2: Dedicated access. Each application owns one container type and reaches only its own containers.*

SharePoint Embedded also allows applications to access containers of container types they don't own when those permissions are granted in the container type registration.

The next diagram shows the shared pattern. App 1 and App 2 both have access to the same container type, so both apps can access the same stack of containers.

*(image not included in this snapshot: Diagram of the shared access pattern. App 1 and App 2 both connect to a single container type and its stack of containers. App 1 owns the container type, and App 2 is granted guest access to the same container type.)*

*Figure 3: Shared access. One app owns the container type, and another app is granted access to the same containers.*

Plan the access model with both application permissions and user container permissions.

For full details, see [Plan authentication and permissions](https://learn.microsoft.com/en-us/sharepoint/dev/embedded/plan/authentication-permissions).

## Common architecture patterns

### Enterprise LOB app

In an enterprise LOB app:

- The enterprise tenant usually owns the app registration.
- The enterprise tenant creates the container type.
- The same enterprise tenant consumes the app.
- Containers and files are stored in the enterprise tenant.
- Enterprise admins manage billing, compliance, and tenant settings.

Use this model when the app is built for internal use in one organization.

### ISV multitenant app

In an ISV app:

- The ISV tenant owns the app registration.
- The ISV tenant creates the container type.
- Customer tenants consume the app.
- Containers and files are stored in each customer tenant.
- Customer tenant settings apply to that customer's content.

Use this model when one app is used by multiple customer tenants.

The following diagram shows a worked example. Contoso is an ISV that built a human-resources app on SharePoint Embedded and deployed it into Fabrikam, an auditing firm. Fabrikam also built its own LOB auditing app. Each app has its own container type: Contoso owns the HR app and its container type, and Fabrikam owns the auditing app and its container type. Fabrikam is the consuming tenant for both apps, so both stacks of containers are stored in Fabrikam's Microsoft 365 tenant. Fabrikam owns all the data stored in its Microsoft 365 tenant, including the HR App data.

*(image not included in this snapshot: Diagram of a worked ISV example. Contoso's HR application and its container type sit in the Contoso owning tenant. Both Contoso's HR app and Fabrikam's LOB auditing app operate in the Fabrikam consuming tenant, where each app's container stack is stored separately.)*

*Figure 4: An ISV app (Contoso) and an LOB app (Fabrikam) each own a container type, and both store their containers in the same consuming tenant (Fabrikam).*

For model selection, see [Choose an app model: single-tenant or multitenant](https://learn.microsoft.com/en-us/sharepoint/dev/embedded/plan/choose-app-model).

## Planning checklist

- Identify the developer tenant.
- Identify each consuming tenant.
- Confirm where the Microsoft Entra ID app registration lives.
- Confirm which app registration owns the container type.
- Decide whether other guest apps need access.
- Decide where containers are created.
- Confirm that content must remain in the consuming tenant.
- Plan container type registration for each consuming tenant.
- Plan billing for the container type.
- Plan authentication and admin consent.
- Plan security and compliance responsibilities.

## Next steps

Choose the app model that matches your tenant and customer relationship: [Choose an app model: single-tenant or multitenant](https://learn.microsoft.com/en-us/sharepoint/dev/embedded/plan/choose-app-model).

---

## Feedback

 Was this page helpful?
         No

 Need help with this topic?

 Want to try using Ask Learn to clarify or guide you through this topic?

---

-   Last updated on  2026-07-15

---

## Container archival — GA February 2026 (documentation-only)

**Source**: [MC1215074 — SharePoint Embedded container archival](https://mc.merill.net/message/MC1215074);
[What's new in SharePoint Embedded](https://learn.microsoft.com/en-us/sharepoint/dev/embedded/whats-new);
`sdap-SPE-admin-app-r2` `notes/spe-platform-research-2026-08-20.md` §5.1, `design.md` §4.3.

> ⚠️ **Not empirically verified by any Spaarke project as of this refresh (2026-08-26).** No container has
> been archived or restored against a live tenant, and no code implements this. This section is a
> documentation summary only — treat it as a starting point for implementation, not as confirmed
> behavior.

Archival reduces storage cost by **up to 75%** and improves Copilot result relevance by de-prioritizing
inactive content. Admins opt in **per container type** via PowerShell — a container-*type*-level toggle,
not a per-container one.

> 🔴 **Corrected 2026-08-27 (`sdap-SPE-admin-app-r2` task 050).** This section previously named
> **`Set-SPOContainerType -IsArchiveEnabled`**. **That parameter does not exist on that cmdlet in any
> module version** — verified by reflecting the cmdlet types out of the module assembly.
> `Set-SPOContainerType` takes only `ContainerTypeId, ContainerTypeName, AzureSubscriptionId,
> ResourceGroup, ApplicationRedirectUrl`. The same wrong cmdlet had propagated into
> `sdap-SPE-admin-app-r2` spec FR-E01, `design.md` §4.3, and its task-050 POML; all corrected together.

```powershell
Set-SPOContainerTypeConfiguration -ContainerTypeId <guid> -IsArchiveEnabled $true
```

`IsArchiveEnabled` is `Nullable<bool>`, **not** a `SwitchParameter` — `$true` is required; a bare
`-IsArchiveEnabled` will not bind. It also exists on `New-SPOContainerType` for set-at-creation.

⚠️ **Requires SPO module ≥ 16.0.27515.12000.** The widely-installed 16.0.26413.0 exposes no archive
parameter on **any** cmdlet, so an admin on that version gets "a parameter cannot be found" even with
the correct cmdlet name.

Once enabled, individual containers are archived and restored via the Graph **beta** actions
`POST /beta/storage/fileStorage/containers/{id}/archive` and `.../unarchive`, plus SharePoint admin
centre options. **Both actions are absent from the v1.0 CSDL** — "GA February 2026" refers to the
capability, not to Graph v1.0. Archive state reads from the beta-only `archivalDetails.archiveStatus`
(`recentlyArchived` / `fullyArchived` / `reactivating`); there is no `notArchived` member, so a
non-archived container simply omits the property. `Get-SPOContainer -ArchiveStatus` reads the same
state outside Graph.

**Why this is flagged as the highest-value new capability for a legal-operations platform** (R2's
framing, `design.md` §4.3): containers provisioned per project/matter go cold on a predictable lifecycle
(matter closes → container becomes inactive but is rarely deleted for retention reasons). This is a
direct, recurring, and currently un-levered cost line for any tenant using a container-per-matter model.
`sdap-SPE-admin-app-r2` scoped this as FR-E01 (task 050, not yet started as of this refresh) — check
`projects/sdap-SPE-admin-app-r2/tasks/TASK-INDEX.md` for current status before assuming it shipped.

## Per-container item recycle bin — entity types on v1.0, **actions on BETA ONLY**

**Source**: Graph **CSDL**, both versions, read 2026-08-27 (`curl https://graph.microsoft.com/{v1.0,beta}/$metadata`,
no token required) + live measurement on throwaway containers;
`sdap-SPE-admin-app-r2` `notes/task-052-findings.md` §1–§2.

`GET /storage/fileStorage/containers/{containerId}/recycleBin/items` — with restore and permanent delete.

> 🔴 **CORRECTED 2026-08-27 (task 052).** This section previously read *"GA v1.0"* and cited the
> `view=graph-rest-1.0` Learn page. **That is wrong**, and the error is the same shape task 050 had to
> correct for archival ("GA in the admin centre ⇒ available on Graph v1.0" — it does not follow).
>
> | | v1.0 | beta |
> |---|---|---|
> | `recycleBin` / `recycleBinItem` entity types | ✅ | ✅ |
> | `restore` action (bound to `Collection(recycleBinItem)`, param `ids`) | ❌ **absent** | ✅ |
> | `delete` action (bound to the collection, param `ids`) | ❌ **absent** | ✅ |
>
> The entity types are on v1.0; **the two actions that make the feature usable are not**. Building
> against v1.0 on the strength of the old claim yields a 404 on every restore and every purge. No ADR
> conflict — the SPE container surface is already beta-pinned by task 020.

⚠️ **`recycleBinItem` is `OpenType="true"`**, so the wire shape is wider than the CSDL declares.
`deletedBy` (an identitySet — *who deleted it*, the most operationally useful field) and `title` are
**not in the CSDL** and arrive as untyped extras. A response projection or reader written from the
declared schema alone will silently drop them.

**🔴 This is a different Graph resource from `/storage/fileStorage/deletedContainers`, which this corpus
already documents elsewhere and which the SPE Admin app's "Recycle Bin" screen currently implements.**
Deleted-*containers* and deleted-*items-within-a-container* are two distinct features that happen to
share the word "recycle bin" in casual conversation:

| Feature | Graph resource | What it recovers |
|---|---|---|
| Deleted containers | `/storage/fileStorage/deletedContainers` | An entire soft-deleted **container** |
| Per-container item recycle bin | `/storage/fileStorage/containers/{id}/recycleBin/items` | An individual **file/item** deleted from within a still-live container |

`sdap-SPE-admin-app-r2` spec FR-E03 identifies the item recycle bin as "the likelier admin intent behind
a screen called 'Recycle Bin'" — an admin who deletes a file expects to find it here, not by restoring
the whole container. **Shipped 2026-08-27 (task 052)** as a *Recycle Bin* tab on the container detail
pane; the deleted-containers screen (task 022, live-verified 2026-08-24) is retained alongside it, not
replaced.

### 🔴 `207` is only half the story — restore and delete fail in OPPOSITE ways

Measured live on throwaway containers, 2026-08-27 (task 052 §2):

| | all ids valid | any id invalid | body |
|---|---|---|---|
| **`restore`** | **207** | **400 — nothing restored, ATOMIC** | `value` = the ids that **SUCCEEDED** |
| **`delete`** (purge) | **204** | **204 — and it purges the valid ids anyway, NON-ATOMIC** | **none** |

- **Restore's 207 carries no per-item error object.** Partial failure is expressed by **absence**:
  `requested − returned`. Treating 207 as success hides every item that did not come back.
- **Permanent delete has no 207 and no per-item reporting at all.** It answers `204` whether it purged
  everything, some, or nothing. For an **irreversible** operation this is the worst reporting shape in
  the SPE surface. The only way to know what happened is to **re-list the bin and diff** — and to diff
  against a *before* list too, or an id that was never in the bin reads as "purged".
- ⚠️ **Graph's error `code` for a rejected restore is not stable** — the same condition returned
  `badArgument` and `invalidRequest` hours apart on 2026-08-27. Key any detector on the **400 status**,
  not the code string.

## 🔴 The container URL field — VERIFIED 2026-08-24, and Graph's documented shape does not hold up

**Source**: `sdap-SPE-admin-app-r2` task 028, `notes/task-028-findings.md`. Measured live against
Spaarke Dev, 2026-08-24, app-only as the owning app. Read via Graph's own CSDL
(`https://graph.microsoft.com/{v1.0,beta}/$metadata`, no token required) plus live calls.

**There is no URL property directly on `fileStorageContainer`, on either API version.**

| Version | `fileStorageContainer` properties |
|---|---|
| **v1.0** | `assignedSensitivityLabel`, `containerTypeId`, `createdDateTime`, `customProperties`, `description`, `displayName`, `lockState`, `settings`, `status`, `viewpoint` |
| **beta** | the above **+** `archivalDetails`, `dataLocationCode`, `externalGroupId`, `informationBarrier`, `owners`, `ownershipType`, `storageUsedInBytes` |

`?$select=id,webUrl` fails honestly: `400 BadRequest — Could not find a property named 'webUrl' on type
'microsoft.graph.fileStorageContainer'`. The URL lives one level down, on the `drive` navigation
property (`drive` derives from `baseItem`, which carries `webUrl` on both API versions).

**🔴 On the containers COLLECTION (LIST), `$expand=drive` is accepted, returns `200`, and silently omits
the data anyway** — verified across six request variants, all `200`, none returning a populated `drive`:

```
GET .../containers?$select=id,displayName&$expand=drive($select=webUrl)
→ 200 · @odata.context echoes "…containers(id,displayName,drive(webUrl))" · no `drive` on any row
```

Same result on both v1.0 and beta. **Graph's own `@odata.context` header asserts the field is included,
and then omits it** — this is not a client-side bug to debug against; it is the platform's behavior on
the collection endpoint specifically.

**GET-single (one container by ID) DOES return it correctly** — `GET
/containers/{id}?$expand=drive($select=webUrl)` on either version returns `200` with `drive.webUrl`
populated. So: **if you need a container's URL, resolve it per-container via GET-single. Do not attempt
to bulk-populate it via a LIST `$expand` — Graph will appear to accept the request and give you nothing.**

**Do not assemble a URL from the container ID.** The container ID (`b!...`) base64url-decodes to three
GUIDs, one of which is the SharePoint site GUID that does appear verbatim in the real URL — so a URL
*could* be synthesized without a Graph call. **Don't.** The tenant hostname
(`{tenant}.sharepoint.com`) is not encoded in the ID at all, so any assembled URL would hard-code a guess
that fails silently in a multi-tenant deployment.

## ✅ Storage consumption reporting — VERIFIED 2026-08-23 through 2026-08-24

**Source**: `sdap-SPE-admin-app-r2` tasks 020 and 024, `notes/beta-vs-v1-surface-verification.md`,
`notes/storage-consumption-spike.md`. Live-verified against Spaarke Dev.

`storageUsedInBytes` on a container instance (**consumption**, not the `maxStoragePerContainerInBytes`
**ceiling** documented in `learn-containertypes.md`) is real, live data — but its availability is
**partitioned by operation, not by container or by API version alone**:

| Surface | Reports `storageUsedInBytes`? |
|---|---|
| `GET /beta/…/containers` (**LIST**) | ✅ **yes** |
| `GET /beta/…/containers/{id}` (**GET-single**) | ❌ **no** — omitted even on beta, even with an explicit `$select` |
| `GET /v1.0/…/containers` (either LIST or GET) | ❌ **not in the v1.0 schema at all** — `$select=storageUsedInBytes` returns `400`, not merely an omitted-by-default value |

So a per-container consumption figure can only be sourced from a **beta LIST** call. This is a genuine
reason to keep a client on `/beta` for this one property even after other surfaces migrate to v1.0 —
migrating this specific call to v1.0 does not modernize it, it **deletes the feature**.

**Live-verified figures** (2026-08-24, app-only token, Spaarke Dev, 5 containers, all reporting):

```
GET /beta/storage/fileStorage/containers?$filter=containerTypeId eq {id}
    &$select=id,displayName,createdDateTime,storageUsedInBytes
→ 200, 5 of 5 containers reporting, total 902,616,643 bytes (≈ 860.8 MB)
```

**The property is untyped** (present only in the `beta` OData schema, so Kiota-based SDKs surface it
through an untyped `AdditionalData` bag, not a typed member) — its runtime CLR type varies (`long`,
`int`, `double`, `decimal`, `string`, `JsonElement` have all been observed or are plausible depending on
magnitude). A byte count crosses the int32/int64 boundary in realistic use (2,147,483,647 bytes ≈ 2 GB;
one Spaarke Dev container was already 40% of the way there at time of measurement) — a reader that only
handles one numeric shape will silently drop values once a container grows past whatever boundary it
assumed. **Absent and zero are different states and must not be collapsed**: `null`/absent means "Graph
did not report a figure" (e.g., because you called GET-single, or v1.0); `0` means a genuinely empty
container. Treating a partial or absent result as zero produces a dashboard that confidently reports "0
B" for a tenant holding real data — the exact failure this finding corrects.
