---
name: azure-alerts-read-api-and-least-role
description: Reading fired Azure Monitor alerts - REST operation, API version, smallest role (custom alerts/read vs Reader), what is unverified
metadata:
  type: reference
---

Investigated 2026-12-28 for admin-monitoring-list-r1 task 030 (note: `projects/admin-monitoring-list-r1/notes/030-azure-alerts.md`).

- `Alerts_GetAll`: `GET /{scope}/providers/Microsoft.AlertsManagement/alerts`, latest stable api-version `2019-03-01` (spec in Azure/azure-rest-api-specs, folder `AlertsManagement/stable`). timeRange max 30d, pageCount max 250. The Learn REST reference page returned 404 on fetch. Only `alertsSummary` is deprecated (2026-09-30), not Get All.
- No built-in role is limited to reading alerts. Of 511 built-in role definitions (MicrosoftDocs/azure-docs `built-in-roles/*.md`), 20 grant `Microsoft.AlertsManagement/alerts/read`; all but Foundry Owner do it through `*` or `*/read`. `Reader` (`*/read` only) is smaller than `Monitoring Reader` (adds workspace search and support tickets). `Reader` also allows log queries.
- Learn documents a one-action custom "Azure Alerts Reader" role (azure-impact-reporting/create-azure-monitor-connector).
- Unverified (needs a live check): whether alerts/read alone returns alerts without read on the target resource (Learn roles-permissions-security says target read is needed); whether a resource group id works as `{scope}`; the exact format of `essentials.alertRule` (name or full id).
