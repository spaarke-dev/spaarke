# Task 030: Azure alert codes, read call and permission

A proposal for FR-26. Nothing was changed in Azure. Task 031 builds it and updates `spec.md`.

## 1. Alert rules in the repository

Paths are under `infrastructure/bicep/`. Severity is the template's default. `*` is a prefix or environment set at deployment.

| Rule name | File:line | Azure | Proposed code |
|---|---|---|---|
| `*-ai-failure-rate` | `modules/alerts.bicep:31` | Sev1 | `azure:ai-failure-rate` |
| `*-circuit-breaker-open` | `modules/alerts.bicep:74` | Sev1 | `azure:circuit-breaker-open` |
| `*-rag-high-latency` | `modules/alerts.bicep:113` | Sev2 | `azure:search-slow` |
| `*-tool-failures` | `modules/alerts.bicep:152` | Sev2 | `azure:tool-failures` |
| `*-cache-miss-spike` | `modules/alerts.bicep:195` | Sev2 | `azure:cache-miss-spike` |
| `*-high-token-usage` | `modules/alerts.bicep:238` | Sev2 | `azure:token-usage-high` |
| `*-ontology-writer-failures` | `modules/alerts.bicep:294` | Sev1 | `azure:ontology-writer-failures` |
| `*-ontology-evaluator-stalled` | `modules/alerts.bicep:348` | Sev1 | `azure:ontology-evaluator-stalled` |
| `redis-cache-hit-rate-low-*` | `alerts.bicep:116` | Sev2 | `azure:redis-hit-rate-low` |
| `redis-cache-p95-latency-high-*` | `alerts.bicep:156` | Sev2 | `azure:redis-slow` |
| `redis-cache-memory-high-*` | `alerts.bicep:196` | Sev2 | `azure:redis-memory-high` |
| `notification-playbook-total-failure-*` | `notification-playbook-alerts.bicep:68` | Sev1 | `azure:notification-total-failure` |
| `notification-playbook-every-user-skipped-*` | `notification-playbook-alerts.bicep:121` | Sev2 | `azure:notification-all-skipped` |

Elsewhere (`infrastructure/`, `scripts/`): only `modules/ci-runner-alerts.bicep` (VM heartbeat line 48, cost budget line 87). No code: build alerts are out of scope.

## 2. Alert codes

Form of `SystemAlertCodes.cs`: area `Azure`, subject `None`, no link. Key `azure:kind`. Sev1 becomes Critical, Sev2 becomes Warning.

"What to do" is the first step below, then: "Open Azure Monitor alerts for this environment for details. The alert closes by itself when Azure reports it resolved."

| Code (`azure:`) | Severity | Title | First step |
|---|---|---|---|
| `ai-failure-rate` | Critical | AI requests are failing often | Check the AI service and the application log. |
| `circuit-breaker-open` | Critical | A connected service is being skipped after errors | Find the failing service in the application log. |
| `search-slow` | Warning | Document search is slow | Check the load on the search service. |
| `tool-failures` | Warning | AI tool runs have changed sharply | Check the application log for failed tool runs. |
| `cache-miss-spike` | Warning | The cache is missing more than usual | Check for a recent release or cache restart. |
| `token-usage-high` | Warning | AI token use is unusually high | Check recent AI activity and cost. |
| `ontology-writer-failures` | Critical | Signals or decision records could not be written | Check the application log for the writer's reason. |
| `ontology-evaluator-stalled` | Critical | No successful signal check in 24 hours | Check the signal re-evaluation job. |
| `redis-hit-rate-low` | Warning | The cache hit rate is low | Check cache key versions and lifetimes. |
| `redis-slow` | Warning | Cache calls are slow | Check the cache size and network. |
| `redis-memory-high` | Warning | The cache is running out of memory | Consider the next cache size. |
| `notification-total-failure` | Critical | A notification failed for every user | Check the application log for the failing playbook. |
| `notification-all-skipped` | Warning | A notification was skipped for every user | Check the role and the query the playbook needs. |
| `other` (unknown rule) | Warning | Azure reported an alert | See which rule fired. |

Critical codes also send the FR-25 e-mail, in addition to the Azure e-mail.

### Matching and row life

- Rule name: the text after the last `/` of `essentials.alertRule`, case ignored. Match the fixed part (ends with, or starts with). No match: `azure:other`.
- One row per code, however many alerts or resources. `affected` = number now firing. Correlation id = the GUID of the newest one. No rule name, description or context goes into a row or a log (NFR-01).
- Each sweep, per code: any alert with `monitorCondition` = `Fired` raises. Alerts returned and none `Fired` resolves. None returned changes nothing, so a filtered or empty answer closes nothing.
- A failed read, including a later page, changes no row.
- As for any repeat, "times seen" counts sweeps while firing. A row closed by a person opens again at the next sweep.
- An alert that fires and resolves between two sweeps gets no row. All 13 rules have `autoMitigate: true`.

## 3. The read call

```
GET https://management.azure.com/subscriptions/{subscriptionId}/resourceGroups/{resourceGroup}
    /providers/Microsoft.AlertsManagement/alerts?api-version=2019-03-01&timeRange=30d&pageCount=250&includeContext=false
```

Operation [`Alerts_GetAll`](https://github.com/Azure/azure-rest-api-specs/blob/main/specification/alertsmanagement/resource-manager/Microsoft.AlertsManagement/AlertsManagement/stable/2019-03-01/AlertsManagement.json) on `/{scope}/...`, latest stable version; follow `nextLink`. ([Learn: alert APIs](https://learn.microsoft.com/azure/azure-monitor/fundamentals/azure-monitor-rest-api-index))

The group is the one holding the monitored resources (Application Insights, Redis). One new setting per environment holds the scope; empty means no read.

### Smallest permission

| Option | Actions | What else it allows |
|---|---|---|
| **Custom role "Spaarke Alert Reader" (recommended)** | [`Microsoft.AlertsManagement/alerts/read`](https://learn.microsoft.com/azure/role-based-access-control/permissions/monitor#microsoftalertsmanagement) | Nothing |
| [Reader](https://learn.microsoft.com/azure/role-based-access-control/built-in-roles/general#reader), the smallest built-in role | `*/read` | Settings of every resource in the group, and [log queries](https://learn.microsoft.com/azure/azure-monitor/logs/manage-access#azure-rbac) on them |
| [Monitoring Reader](https://learn.microsoft.com/azure/role-based-access-control/built-in-roles/monitor#monitoring-reader) | `*/read`, `Microsoft.OperationalInsights/workspaces/search/action`, `Microsoft.Support/*` | All of Reader, plus log search and support tickets |

No built-in role is limited to reading alerts, hence the custom role. Microsoft documents [the same one-action role](https://learn.microsoft.com/azure/azure-impact-reporting/create-azure-monitor-connector#create-the-azure-alerts-reader-role).

To check on dev first:

- Learn says alert access also [needs read on the target resource](https://learn.microsoft.com/azure/azure-monitor/fundamentals/roles-permissions-security#monitor-permissions-and-azure-custom-roles). If the call returns nothing for a known alert, add only `Microsoft.Insights/components/read` and `Microsoft.Cache/redisEnterprise/read` (resource settings, no log queries).
- That the call accepts a resource group as `{scope}` (the published example uses a subscription).

## 4. Package

None. A named `HttpClient` and the BFF's existing `TokenCredential` singleton (`Program.cs:53`, managed identity), with scope `https://management.azure.com/.default`. The same pattern is in `Services/Ai/ContentUnderstanding/ContentUnderstandingClient.cs:459`.

## 5. What the owner is asked, once per environment

> For environment ___: may the custom role "Spaarke Alert Reader" (read alerts; plus read of the two monitored resource types only if the check shows it is needed) be created and given to the BFF's managed identity, on the resource group that holds the monitored resources and nowhere else?
