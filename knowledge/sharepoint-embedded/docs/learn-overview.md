---
source: https://learn.microsoft.com/en-us/sharepoint/dev/embedded/overview
fetched: 2026-12-11
refreshed: 2026-08-26
refreshed-by: sdap-SPE-admin-app-r2 (task 061), per knowledge/REFRESH-PROCEDURE.md
refresh-scope: >
  Added the SharePoint admin center "Apps" experience (GA early July 2026 — postdates the 2026-05-14
  curation entirely) and the Purview compliance boundary (SPE compliance is delivered through Purview,
  not through container-level app APIs — a decision-relevant finding for anyone considering building
  hold/retention/eDiscovery UI on top of SPE). Original 2026-05-14 overview snapshot retained below
  unchanged.
refreshed-2: 2026-12-11
refreshed-2-by: Claude Code (quality-alert triage, #4116), per knowledge/REFRESH-PROCEDURE.md
refresh-2-scope: >
  The upstream Learn snapshot was re-fetched on 2026-12-11 and replaced; the 2026-08-26 sections that follow the snapshot were retained unchanged.
---

# SharePoint Embedded overview | Microsoft Learn

> **2026-12-11 re-fetch:** the Learn snapshot below was replaced with the live page (updated 2026-11-19). The dated, Spaarke-verified sections after the first horizontal rule (admin-center Apps experience, Purview compliance boundary) were retained unchanged.

**Applies to:** All

Microsoft SharePoint Embedded is a cloud-based, API-only file and document management system you can use in any application. It lets app developers harness the Microsoft 365 file and document storage platform, and is suitable for enterprises building line-of-business applications and independent software vendors (ISVs) building multitenant applications.

SharePoint Embedded has no standalone end-user interface and doesn't offer a no-code option. You access it programmatically through Microsoft Graph, so using SharePoint Embedded always involves building or deploying an application.

SharePoint Embedded brings advanced Microsoft 365 capabilities into your app, including Office collaboration, Microsoft Purview security and compliance, and Copilot.

## Is SharePoint Embedded right for you?

SharePoint Embedded fits when you're trying to do any of these tasks:

- **[Store files for a multitenant SaaS app](https://learn.microsoft.com/en-us/sharepoint/dev/embedded/scenarios-and-use-cases#scenario-store-files-for-a-multitenant-saas-app)** so each customer's content stays in their own Microsoft 365 tenant.
- **[Add Office co-authoring](https://learn.microsoft.com/en-us/sharepoint/dev/embedded/plan/office-collaboration-instead-of-building)** to your app instead of building it.
- **[Ground an AI agent](https://learn.microsoft.com/en-us/sharepoint/dev/embedded/plan/ground-ai-without-a-vector-db)** on enterprise content without an external vector database.
- **[Run a compliant, API-only document store](https://learn.microsoft.com/en-us/sharepoint/dev/embedded/scenarios-and-use-cases#scenario-run-a-compliant-api-only-document-store)** with recycle bin, restore, and search.

For a full comparison with alternatives, see [When to choose SharePoint Embedded](https://learn.microsoft.com/en-us/sharepoint/dev/embedded/plan/when-to-choose-sharepoint-embedded).

> **Note**
SharePoint Embedded isn't the same as SharePoint Online sites or document libraries, the SharePoint Framework (SPFx), OneDrive APIs, or blob storage. It's an API-only storage platform whose content lives in the customer's Microsoft 365 tenant.

> **Important**
Help us shape the future of SharePoint Embedded! Take our [quick survey](https://forms.cloud.microsoft/r/y3pWeZn0q2) and share your thoughts.

## Choose your path

This page is a router. Pick the row that matches what you're trying to do.

> **Tip**
**Not sure which path?** Ask one question: *do you write code, or manage a tenant?* **Developers** write and deploy applications that call SharePoint Embedded APIs — start with **Build an app**. **Administrators** install, consent to, and manage SharePoint Embedded apps inside a Microsoft 365 tenant — start with **Install or manage apps**.

| I want to… | Start here |
| --- | --- |
| **Understand SharePoint Embedded and decide if it fits** | [Scenarios and use cases](https://learn.microsoft.com/en-us/sharepoint/dev/embedded/scenarios-and-use-cases) · [When to choose SharePoint Embedded](https://learn.microsoft.com/en-us/sharepoint/dev/embedded/plan/when-to-choose-sharepoint-embedded) |
| **Plan a solution** (architect, IT decision maker) | [Plan a SharePoint Embedded solution](https://learn.microsoft.com/en-us/sharepoint/dev/embedded/plan/app-tenant-architecture) |
| **Build an app** (developer) | [Build a SharePoint Embedded app end to end](https://learn.microsoft.com/en-us/sharepoint/dev/embedded/build/build-app-end-to-end) |
| **Ship my app to customers** (ISV / developer) | [Publish and onboard customers](https://learn.microsoft.com/en-us/sharepoint/dev/embedded/publish/prepare-customer-installation) |
| **Install or manage apps in my tenant** (admin) | [Install and manage apps](https://learn.microsoft.com/en-us/sharepoint/dev/embedded/admin/admin-overview) |
| **Govern and secure content** (compliance admin) | [Apply security and compliance controls](https://learn.microsoft.com/en-us/sharepoint/dev/embedded/admin/apply-security-compliance-controls) |
| **Look something up** | [Reference](https://learn.microsoft.com/en-us/sharepoint/dev/embedded/reference/glossary) · [Graph API](https://learn.microsoft.com/en-us/graph/api/resources/filestoragecontainer) |

## Key concepts in 60 seconds

### App documents stay in the customer's Microsoft 365 tenant

When a customer uses a SharePoint Embedded application, SharePoint Embedded creates a dedicated storage partition inside that customer's Microsoft 365 tenant. The partition has no user experience of its own — its documents are reachable only through Microsoft Graph APIs. Content is accessible to the developer's application, but it physically resides in the customer's tenant.

### File Storage Containers

SharePoint Embedded apps store files in an entity called a **File Storage Container** (or *container*). Think of a container as an API-only document library. Your app can create many containers in each tenant that uses it, and each container can be permissioned separately and hold terabytes of content. Containers are dedicated to — and accessible only by — your app, keeping your data isolated within the tenant boundary.

To learn how containers and container types relate, see [Understand container types and containers](https://learn.microsoft.com/en-us/sharepoint/dev/embedded/plan/container-types-containers).

### App-managed content experiences

By default, content stored by a SharePoint Embedded app is accessible only through that owning app, which also provides the user experience for it. You can light up rich Microsoft 365 capabilities, including:

- Core content management — any file type, folders, search, sharing, versioning, recycle bin.
- Office collaboration — view, edit, and co-author Word, Excel, and PowerPoint on the web and desktop.
- AI and agent grounding — make content discoverable to Microsoft 365 Copilot through the container type's content-discoverability setting, and search it with the Microsoft Search API scoped to your app's content.
- Low-code integration — the [SharePoint Embedded connector](https://learn.microsoft.com/en-us/connectors/sharepointembedded/) for [Power Platform](https://learn.microsoft.com/en-us/power-platform/) (generally available February 2026).

SharePoint Embedded is used by Microsoft products (such as Loop and Designer), by ISVs embedding content management in their apps, and by enterprises storing content outside their regular Microsoft 365 entitlements.

### Compliance and billing follow the tenant

Because content lives in the customer's Microsoft 365 tenant, it's subject to that tenant's settings — including Microsoft Purview compliance (eDiscovery, auditing, DLP, retention, sensitivity labels, conditional access). The SharePoint Embedded partition doesn't count against Microsoft 365 storage entitlements; it's billed separately through an Azure subscription on a pay-as-you-go, metered model based on storage and API usage. See [Choose a billing model](https://learn.microsoft.com/en-us/sharepoint/dev/embedded/plan/choose-billing-model) and [Billing meters](https://learn.microsoft.com/en-us/sharepoint/dev/embedded/reference/billing-meters).

### Availability

SharePoint Embedded is available in the Microsoft 365 commercial cloud, in [Microsoft 365 GCC](https://learn.microsoft.com/en-us/office365/servicedescriptions/office-365-platform-service-description/office-365-us-government/gcc) and in [Microsoft 365 operated by 21Vianet](https://learn.microsoft.com/en-us/office365/servicedescriptions/office-365-platform-service-description/microsoft-365-operated-by-21vianet) for customers in China. It is not yet available in Government Community Cloud High (GCC High) or Department of Defense (DoD). See [Microsoft Graph national cloud deployments](https://learn.microsoft.com/en-us/graph/deployments).

## Next steps

- New to SharePoint Embedded? Read [Scenarios and use cases](https://learn.microsoft.com/en-us/sharepoint/dev/embedded/scenarios-and-use-cases), then [Plan a solution](https://learn.microsoft.com/en-us/sharepoint/dev/embedded/plan/app-tenant-architecture).
- Ready to build? Follow the [end-to-end app build sequence](https://learn.microsoft.com/en-us/sharepoint/dev/embedded/build/build-app-end-to-end), or use the [VS Code quickstart](https://learn.microsoft.com/en-us/sharepoint/dev/embedded/build/quickstart-vscode).
- Administering a tenant? Start at the [Admin overview](https://learn.microsoft.com/en-us/sharepoint/dev/embedded/admin/admin-overview).
- See [What's new](https://learn.microsoft.com/en-us/sharepoint/dev/embedded/whats-new) for the latest releases.

---

## Feedback

 Was this page helpful?
         No

 Need help with this topic?

 Want to try using Ask Learn to clarify or guide you through this topic?

---

-   Last updated on  2026-08-24

---

## 🔵 The admin-center Apps experience — GA early July 2026 — VERIFIED

**Source**: [MC1290827 — Create a line-of-business SharePoint Embedded app in SharePoint admin
center](https://mc.merill.net/message/MC1290827); `sdap-SPE-admin-app-r2`
`notes/spe-platform-research-2026-08-20.md` §4, `design.md` §4.2.

Microsoft shipped a unified SharePoint Embedded **Apps** page inside the SharePoint admin center — rolled
out end of June 2026, complete early July 2026. This entirely postdates the 2026-05-14 curation of this
corpus and is the single most consequential platform addition since then for anyone building an
SPE admin surface.

What it provides, directly in the Microsoft admin UI (no code):

- Create and install SPE apps **without Global admin consent**
- "Installed apps" (deployed in the org) vs "Owned apps" (created by the org) — two distinct views
- Create a new Entra app registration or attach an existing one, during app creation
- Assign up to **three owners** for app settings and billing
- Select a **permanent** billing type — "User org" or "Owner org" — at creation (not changeable after,
  consistent with the container-type billing-classification permanence documented in
  `learn-containertypes.md`)

**Decision-relevant framing for anyone building a custom SPE admin tool** (`sdap-SPE-admin-app-r2`
design.md §4.2, §4.2b): this experience directly overlaps container-type creation and registration
screens — the same functional area a custom admin app would otherwise need to build from scratch. It is
a credible alternative for container-type *lifecycle management specifically*. It does **not** cover
container-level operations (file browse, per-container permissions, columns, custom properties, quota) —
those remain squarely outside Microsoft's own admin surface and are where a custom app still adds real
value. Before scoping a "recreate this in our own admin app" project, check whether the admin-center
Apps page already covers the specific screen you're about to build.

## The Purview compliance boundary — do NOT build compliance features into an SPE app

**Source**: [Plan security, compliance, and
governance](https://learn.microsoft.com/en-us/sharepoint/dev/embedded/plan/security-compliance-governance);
[Create eDiscovery holds](https://learn.microsoft.com/en-us/purview/ediscovery-create-holds); [Retention
for SharePoint and OneDrive](https://learn.microsoft.com/en-us/purview/retention-policies-sharepoint);
`sdap-SPE-admin-app-r2` `notes/spe-platform-research-2026-08-20.md` §3c, `design.md` §4.2c.

**Finding: SharePoint Embedded compliance is delivered through Microsoft Purview, not through
container-level app APIs.**

- Retention policies scoped to **all SharePoint sites** apply to all SPE containers automatically.
- Purview **eDiscovery** can search, hold, and export SPE content. Tenant-wide, this needs no
  SPE-specific configuration (configure eDiscovery Search for all SharePoint sites). Scoped to specific
  containers, an admin chooses sites under the SharePoint sites workload and supplies the **container
  URL** — see `learn-containers.md` for how to obtain it, since this is the one piece of information an
  SPE app genuinely needs to surface for this workflow.
- **Legal holds** preserve copies into a hidden Recoverable Items folder — the same mechanism used for
  SharePoint/OneDrive; no SPE-specific hold API exists or is needed.
- **Retention labels** are supported on SPE content; Microsoft's own guidance favors retention
  policies/labels over eDiscovery holds for long-term retention unrelated to an active investigation.
- Container content inherits the **full compliance posture of the host tenant** — same DLP, same
  conditional access, same audit logging as any other SharePoint/OneDrive content.

**Practical implication for anyone building an SPE admin application**: resist building hold, retention,
or eDiscovery management screens on top of SPE APIs. It duplicates an existing, audited compliance
surface with a narrower, harder-to-audit one, and Microsoft is not asking application developers to
re-implement this — Purview already governs it uniformly across SharePoint, OneDrive, and SPE.
`sdap-SPE-admin-app-r2` explicitly evaluated and rejected building this
(`design.md` §4.2c: *"do NOT build hold/retention management into SPE Admin... it fails [Spaarke's
reuse-over-new-component rule] outright"*), and instead limited its own scope to: (1) in-app guidance
routing admins to the Purview compliance portal, and (2) surfacing the container's **URL**, which is the
one value Purview's own eDiscovery scoping UI actually needs and which SPE's container APIs do not
otherwise expose (see `learn-containers.md`).

**Not verified by any Spaarke project as of this refresh**: whether per-container hold/retention *state*
is queryable back from Graph for a read-only status column (e.g., "this container is under an active
legal hold"). If you need that, spike it — don't assume either way.
