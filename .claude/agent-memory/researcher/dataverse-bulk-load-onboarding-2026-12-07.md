---
name: dataverse-bulk-load-onboarding-2026-12-07
description: Dataverse bulk load for customer onboarding (1.9M-10M rows) - CreateMultiple/UpsertMultiple guidance, service protection arithmetic, 25,000/24h app-user request pool, alternate-key reserved characters, SPE throttling and SPE migration API, no Ignite 2026 news
metadata:
  type: reference
---

## 2026-12-07: Loading Dataverse at volume for customer onboarding
**Question**: Current Microsoft best practice for a one-off 2M-10M row load into Dataverse standard tables plus SharePoint Embedded documents, with no plug-ins or flows (ADR-002).
**Findings**: Bulk messages at 100-1,000 rows/request (elastic: 100), parallel at `x-ms-dop-hint`, affinity cookie off, honour Retry-After; standard tables roll back the whole request on one bad row, so validate first and fall back to ExecuteMultiple for the failing chunk. The binding limit is execution time (1,200 s per 300 s = 4 server-seconds per second per user per web server); web server count and per-row cost are undocumented, so 2.12M rows in 8 h needs <= ~54 ms/row on one web server and a measured test. Each row in a bulk request counts against the Power Platform request entitlement; application users share one tenant pool of 25,000/24h on Power Apps-only tenants (not documented as enforced for Dataverse calls; Microsoft "reserves the right"). Alternate key values containing `/ < > * % & : \ ? +` break Web API access by key, so key on a URL-safe source id, not IP official numbers. SPE: 3,000 RU/min per container, 12,000 per app per tenant, 2 RU per upload; a SharePoint Embedded migration API exists on Graph v1.0 (throughput undocumented). Elastic tables lack custom alternate keys, cascade, sharing and transactions and count against log capacity. Ignite 2026 had nothing on Dataverse bulk loading.
**Sources**:
- https://learn.microsoft.com/en-us/power-apps/developer/data-platform/bulk-operations
- https://learn.microsoft.com/en-us/power-apps/developer/data-platform/optimize-performance-create-update
- https://learn.microsoft.com/en-us/power-apps/developer/data-platform/send-parallel-requests
- https://learn.microsoft.com/en-us/power-apps/developer/data-platform/api-limits
- https://learn.microsoft.com/en-us/power-platform/admin/api-request-limits-allocations
- https://learn.microsoft.com/en-us/power-apps/developer/data-platform/define-alternate-keys-entity
- https://learn.microsoft.com/en-us/sharepoint/dev/embedded/plan/limits-calling-patterns
- https://learn.microsoft.com/en-us/sharepoint/dev/embedded/build/migrate-content-with-sharepoint-embedded-migration-api
- https://devblogs.microsoft.com/powerplatform/build-your-next-application-on-dataverse-now-with-hyperscale-support-for-any-enterprise-data
**Open questions**: Microsoft's written position on a one-off load against the 25,000 pool; web server count for a new customer environment; per-row server time with upsert and alternate-key lookups; whether the reserved-character restriction applies to SDK KeyAttributes and `@odata.id` in UpsertMultiple; SPE migration API throughput and GA date; search behaviour after a bulk load; whether `knowledge/` should gain a bulk-load topic and a refreshed `sharepoint-embedded/`.

Related: [[dataverse-ingestion-landing-options-2026-09-24]], [[pp-licensing-multiplexing-isv-workforce-partners-2026-10-13]], [[rules-engine-ms-platform-ignite-2026-12-07]].

