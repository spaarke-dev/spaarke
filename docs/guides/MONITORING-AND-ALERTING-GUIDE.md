# Monitoring and Alerting Setup Guide

> **Last Updated**: 2027-01-01 (close records that the renewal check can't use). 2026-12-30 (new alert addresses must be confirmed with a code). 2026-12-29 (alert e-mails of customer environments; commands and list for held inbound e-mails). 2026-12-28 (names now those of a customer environment). 2026-12-27 (System Alerts List added)
>
> **Scope**: Spaarke production environment monitoring via Azure Application Insights, Log Analytics, and Azure Monitor alerts.
>
> **Prerequisite**: A customer environment deployed by the provisioning control plane.

> ⚠️ **What exists today (2026-12-29).** The shared production stack this guide was written for was deleted on 2026-08-31.
> A customer environment gets its own Application Insights and Log Analytics, and with its next deployment or upgrade run the
> [Customer Environment Alerts](#customer-environment-alerts). **An environment that has had no run since then sends no Azure
> e-mail, not even when the whole service is down.** Check it: `az monitor action-group list --subscription <id> -o table`.
> The in-app [System Alerts List](#system-alerts-list) cannot cover that case, because the BFF itself writes it.
> The AI alerts of `alerts.bicep` and the [dashboard](#dashboard-setup) are not deployed to customer environments; those
> parts describe a design.
>
> In the commands below, replace `{customerId}` and run them against the customer's own subscription
> (`--subscription <customer subscription id>`).

---

## Table of Contents

1. [Architecture Overview](#architecture-overview)
2. [Application Insights Configuration](#application-insights-configuration)
3. [Key Metrics by Service](#key-metrics-by-service)
4. [Alert Rules](#alert-rules)
5. [System Alerts List](#system-alerts-list)
6. [Dashboard Setup](#dashboard-setup)
7. [Customer-Scoped Log Queries (KQL)](#customer-scoped-log-queries-kql)
8. [Cost Monitoring](#cost-monitoring)
9. [On-Call Procedures](#on-call-procedures)
10. [Maintenance and Tuning](#maintenance-and-tuning)

---

## Architecture Overview

The Spaarke monitoring stack was designed as the resources below. Customer environments have Application Insights and Log Analytics, deployed by `infrastructure/bicep/modules/monitoring.bicep`:

```
┌──────────────────────────────────────────────────┐
│              Azure Monitor                        │
│  ┌─────────────────────┐  ┌────────────────────┐ │
│  │  Application Insights│  │  Log Analytics     │ │
│  │  (sprk-{customerId}- │  │  (sprk-{customerId}│ │
│  │   prod-insights)     │──│   -prod-logs)      │ │
│  │                      │  │  Retention: 90 days│ │
│  │  - Request telemetry │  │  - Raw log storage │ │
│  │  - Custom metrics    │  │  - KQL queries     │ │
│  │  - Dependency calls  │  │  - Cross-resource  │ │
│  └─────────────────────┘  └────────────────────┘ │
│                                                    │
│  ┌─────────────────────┐  ┌────────────────────┐ │
│  │  Alert Rules         │  │  Azure Dashboard   │ │
│  │  (alerts.bicep)      │  │  (dashboard.bicep) │ │
│  │  7 rules configured  │  │  5 dashboard rows  │ │
│  └─────────────────────┘  └────────────────────┘ │
└──────────────────────────────────────────────────┘
         ▲
         │ Telemetry
         │
┌────────┴──────────┐
│  BFF API           │
│  (sprk-{id}-prod-api)
│                    │
│  Connection string │
│  from app setting  │
│  APPLICATIONINSIGHTS│
│  _CONNECTION_STRING │
└────────────────────┘
```

**Data flow**: BFF API sends telemetry to Application Insights via the connection string in its app settings. Application Insights ingests data into the connected Log Analytics workspace. Alert rules evaluate metrics from Application Insights. The Azure Dashboard visualizes key metrics.

---

## Application Insights Configuration

### Resource Details

| Property | Value |
|----------|-------|
| Resource Name | `sprk-{customerId}-prod-insights` |
| Resource Group | `rg-spaarke-{customerId}-prod` |
| Type | `web` |
| Ingestion Mode | `LogAnalytics` |
| Workspace | `sprk-{customerId}-prod-logs` |
| SKU | `PerGB2018` (pay-per-GB) |
| Retention | 90 days |

### Connection String

`customer.bicep` sets the App Service setting `APPLICATIONINSIGHTS_CONNECTION_STRING` and also stores the value in
the customer's Key Vault (`sprk-{customerId}-prod-kv`) as `AppInsights-ConnectionString`.

### Verifying Telemetry Ingestion

After deployment, confirm telemetry is flowing:

```bash
# Check App Insights for recent requests (last 5 minutes)
az monitor app-insights query \
  --app sprk-{customerId}-prod-insights \
  --resource-group rg-spaarke-{customerId}-prod \
  --analytics-query "requests | where timestamp > ago(5m) | count"
```

If the count is zero after the API has received traffic, check:
1. Connection string is set in App Service configuration
2. App Service can reach the App Insights ingestion endpoint
3. The `APPLICATIONINSIGHTS_CONNECTION_STRING` environment variable is present

---

## Key Metrics by Service

### BFF API (App Service)

| Metric | Source | Description | Healthy Range |
|--------|--------|-------------|---------------|
| `requests/count` | Built-in | Total HTTP requests | Depends on load |
| `requests/duration` | Built-in | Request latency (ms) | P95 < 500ms |
| `requests/failed` | Built-in | Failed requests (5xx) | < 1% of total |
| `dependencies/duration` | Built-in | External call latency | P95 < 2000ms |
| `availabilityResults/availabilityPercentage` | Availability test | Uptime percentage | > 99.5% |
| CPU Percentage | App Service | CPU utilization | < 70% sustained |
| Memory Percentage | App Service | Memory utilization | < 80% sustained |

### AI Features (Custom Metrics)

| Metric | Metric Name | Description | Healthy Range |
|--------|-------------|-------------|---------------|
| AI Requests | `customMetrics/ai.summarize.requests` | Total AI summarize calls | Baseline-dependent |
| AI Successes | `customMetrics/ai.summarize.successes` | Successful AI operations | > 90% of requests |
| AI Failures | `customMetrics/ai.summarize.failures` | Failed AI operations | < 10% of requests |
| AI Tokens | `customMetrics/ai.summarize.tokens` | Token consumption | Dynamic threshold |

### RAG (Retrieval-Augmented Generation)

| Metric | Metric Name | Description | Healthy Range |
|--------|-------------|-------------|---------------|
| RAG Requests | `customMetrics/ai.rag.requests` | RAG search operations | Baseline-dependent |
| RAG Duration | `customMetrics/ai.rag.duration` | End-to-end RAG latency (ms) | P95 < 3000ms |
| Embedding Duration | `customMetrics/ai.rag.embedding_duration` | Embedding generation time (ms) | P95 < 1000ms |
| Search Duration | `customMetrics/ai.rag.search_duration` | AI Search query time (ms) | P95 < 2000ms |

### Tool Execution

| Metric | Metric Name | Description | Healthy Range |
|--------|-------------|-------------|---------------|
| Tool Requests | `customMetrics/ai.tool.requests` | Tool invocations | Baseline-dependent |
| Tool Duration | `customMetrics/ai.tool.duration` | Tool execution latency (ms) | P95 < 5000ms |
| Tool Tokens | `customMetrics/ai.tool.tokens` | Tokens used by tools | Dynamic threshold |

### Resilience and Caching

| Metric | Metric Name | Description | Healthy Range |
|--------|-------------|-------------|---------------|
| Circuit Breaker Opens | `customMetrics/circuit_breaker.open_count` | Open circuit breakers | 0 (any > 0 is critical) |
| Circuit State Transitions | `customMetrics/circuit_breaker.state_transitions` | State changes | Low frequency |
| Cache Hits | `customMetrics/cache.hits` | Successful cache lookups | > 80% hit rate |
| Cache Misses | `customMetrics/cache.misses` | Cache misses | < 20% miss rate |
| Cache Latency | `customMetrics/cache.latency` | Cache operation time (ms) | P95 < 10ms |

---

## Alert Rules

The AI and ontology alerts are defined in `infrastructure/bicep/modules/alerts.bicep` (see [AI-MONITORING-DASHBOARD.md](AI-MONITORING-DASHBOARD.md) for where it is deployed), the Redis alerts in `infrastructure/bicep/alerts.bicep` and the notification playbook alerts in `infrastructure/bicep/notification-playbook-alerts.bicep`. The action group sends email notifications to the configured admin address.

### Customer Environment Alerts

A Model 1 customer environment (in Spaarke's tenant) deployed or upgraded from `infrastructure/bicep/customer.bicep` since
2026-12-29 mails these alerts ([`modules/customer-alerts.bicep`](../../infrastructure/bicep/modules/customer-alerts.bicep)). The
addresses are the default of the template parameter `alertEmailAddresses`; an environment gets a change with its next upgrade run.
A Model 2 environment (in the customer's own tenant) gets no alerts by default. The names start with
`sprk-{customerId}-{environment}-`.

| Alert | Severity | E-mail when | What to do |
|---|---|---|---|
| `api-unreachable` | 0 | More than half of the tests of the last 15 minutes failed, so after about 8 minutes of outage. `GET /healthz` is tested from 5 places in the US, each every 5 minutes; an answer other than 200 or a certificate that expires within 7 days counts as failed | [Incident Response 2.1](INCIDENT-RESPONSE.md#21-bff-api-down-sev-1) |
| `api-unhealthy` | 1 | App Service counts half of the instances or more as unhealthy: 10 failed health checks in a row, so later than `api-unreachable` | [Incident Response 2.1](INCIDENT-RESPONSE.md#21-bff-api-down-sev-1) |
| `api-server-errors` | 1 | More than 20 answers with HTTP 5xx in 15 minutes | Look at the failed requests in Application Insights |
| `messages-failed` | 2 | A queue or topic holds a dead-letter message. One alert per queue; no second e-mail for more messages in that queue until it is empty | [Incident Response 2.5](INCIDENT-RESPONSE.md#25-service-bus-errors-sev-2) |
| `ontology-writer-failures` | 1 | Signals or decision records could not be written | Break the metric `ontology.writer.failures` down by `reason`. `evaluation_refused`: the Signal rules did not run; the job's result (`refusal`) and log event 50373 name what was not proven |
| `ontology-evaluator-stalled` | 1 | No successful nightly signals job in 26 hours | `GET /api/admin/jobs/signal-reevaluation/status` |
| `azure-service-incident` | - | Microsoft reports an incident or security advisory for a service of the subscription | Follow the link in the e-mail |
| `azure-resource-unavailable` | - | Azure reports a resource of the environment unavailable or degraded | Resource Health of the resource in the portal |

- A second e-mail reports the end of a problem, except for the two `azure-` alerts: Azure never reports those as resolved.
- **New environment**: `api-unreachable`, `api-unhealthy` and `ontology-evaluator-stalled` fire until the API is deployed and the first nightly job has run. They resolve by themselves. An update that keeps the API down for more than about 8 minutes also fires.
- **Existing environment that gets the alerts for the first time**: `messages-failed` fires at once for every queue that already holds dead-letter messages, and sends nothing more for that queue until it is empty.
- **New address**: it gets no alert e-mail until it is confirmed; see [Configuring the Action Group](#configuring-the-action-group).
- **Cost**: about 25 USD a month per environment, of which about 22 for the availability test.
- **Test the e-mails** without a fault: Azure portal > the environment's resource group > action group `sprk-{customerId}-{environment}-alerts` > Test.

The alerts in the rest of this section are not deployed to customer environments, except the ontology pair.

### Alert Summary

| # | Alert Name | Severity | Condition | Evaluation | Window |
|---|------------|----------|-----------|------------|--------|
| 1 | AI Failure Rate | **Critical (Sev 1)** | AI failure rate exceeds dynamic threshold | Every 5 min | 15 min |
| 2 | Circuit Breaker Open | **Critical (Sev 1)** | Any circuit breaker opens (count > 0) | Every 1 min | 5 min |
| 3 | RAG High Latency | Warning (Sev 2) | RAG duration average > 3000ms | Every 5 min | 15 min |
| 4 | Tool Execution Failures | Warning (Sev 2) | Tool request count drops (dynamic) | Every 5 min | 15 min |
| 5 | Cache Miss Spike | Warning (Sev 2) | Cache miss rate exceeds dynamic threshold | Every 5 min | 15 min |
| 6 | High Token Usage | Warning (Sev 2) | Token usage exceeds dynamic threshold | Every 1 hr | 6 hr |

### Alert Details

#### 1. AI Failure Rate (Critical)

- **Metric**: `customMetrics/ai.summarize.failures`
- **Threshold type**: Dynamic (Medium sensitivity)
- **Failing periods**: 3 of 4 evaluation periods
- **Auto-mitigate**: Yes
- **Response**: Check Azure OpenAI service health, verify API keys in Key Vault, check BFF API logs for error details.

#### 2. Circuit Breaker Open (Critical)

- **Metric**: `customMetrics/circuit_breaker.open_count`
- **Threshold type**: Static (> 0)
- **Failing periods**: 1 evaluation
- **Auto-mitigate**: Yes
- **Response**: A circuit breaker opening means a downstream service (Azure OpenAI, AI Search, Dataverse) is failing. Check the specific service status and the BFF API logs for the circuit name.

#### 3. RAG High Latency (Warning)

- **Metric**: `customMetrics/ai.rag.duration`
- **Threshold type**: Static (average > 3000ms)
- **Auto-mitigate**: Yes
- **Response**: Check AI Search service health, embedding model availability, and network latency. Review RAG latency breakdown (embedding vs. search duration) on the dashboard.

#### 4. Tool Execution Failures (Warning)

- **Metric**: `customMetrics/ai.tool.requests`
- **Threshold type**: Dynamic (High sensitivity, detects drops)
- **Failing periods**: 3 of 4 evaluation periods
- **Auto-mitigate**: Yes
- **Response**: Check individual tool handler logs. A sudden drop in tool requests may indicate the tool orchestrator is failing.

#### 5. Cache Miss Spike (Warning)

- **Metric**: `customMetrics/cache.misses`
- **Threshold type**: Dynamic (Medium sensitivity)
- **Failing periods**: 3 of 4 evaluation periods
- **Auto-mitigate**: Yes
- **Response**: Check Redis connectivity, memory usage, and eviction policy. A spike in cache misses may indicate Redis is down or keys are expiring unexpectedly.

#### 6. High Token Usage (Warning)

- **Metric**: `customMetrics/ai.summarize.tokens`
- **Threshold type**: Dynamic (Low sensitivity, avoids noise)
- **Evaluation**: Hourly, 6-hour window
- **Auto-mitigate**: Yes
- **Response**: Review token usage by customer and operation type. May indicate a runaway process or unexpected usage spike. Check Azure OpenAI cost dashboard for financial impact.

> The analysis-export metrics (`ai.export.*`) and the "Export Failures" alert were removed (2026-10-04) with the only
> route that emitted them, `POST /api/ai/analysis/{id}/export` (deleted by unified-access-control-r2 task 162: no caller,
> not in any published API description). `infrastructure/bicep/modules/alerts.bicep` no longer creates the alert.

### Configuring the Action Group

Customer environments: change the default of `alertEmailAddresses` in `infrastructure/bicep/customer.bicep`. A change made on the action group itself is overwritten by the next upgrade run.

**Confirm every new address.** Azure sends a new address a code that is valid for 30 minutes. Until the code is entered the address gets no alert or test e-mails ([Microsoft Learn](https://learn.microsoft.com/azure/azure-monitor/alerts/action-groups#notification-types)). One confirmation counts for all action groups in the same Azure tenant.

- **Check it**: `verificationStatus` must be `Verified`. Only the newest API version shows it; `status` says `Enabled` for an unconfirmed address too.

  ```powershell
  az rest --method get --url "https://management.azure.com/subscriptions/{subscription}/resourceGroups/{resource group}/providers/Microsoft.Insights/actionGroups/{action group}?api-version=2026-03-01-preview" --query "properties.emailReceivers[].[emailAddress,verificationStatus]" -o tsv
  ```

- **Code expired**: use Resend on the action group in the Azure portal. If that sends nothing, remove the address from the action group, save, add it again and save. Saving without a change sent no code (seen 2026-12-30).
- **Afterwards** use Test on the action group. An alert that fired before the confirmation is not mailed again.

Elsewhere, for an action group deployed by hand (`{resource group}` and `{action group}` are its own names):

```bash
# Update action group email
az monitor action-group update \
  --name "{action group}" \
  --resource-group "{resource group}" \
  --add-action email "Ops Team" ops@spaarke.com

# Add SMS notification
az monitor action-group update \
  --name "{action group}" \
  --resource-group "{resource group}" \
  --add-action sms "On-Call" 1 5551234567

# Add webhook (e.g., for Slack/Teams)
az monitor action-group update \
  --name "{action group}" \
  --resource-group "{resource group}" \
  --add-action webhook "Slack" "https://hooks.slack.com/services/..."
```

### Adding Custom Alerts

For every customer environment, add the rule to `infrastructure/bicep/modules/customer-alerts.bicep`, regenerate `customer.json` (`az bicep build --file customer.bicep --outfile customer.json`) and let it reach the environments with their next upgrade run. Use only platform metrics or a log rule there: a metric alert cannot be created for a custom metric that has never been sent. An example of the form:

```bicep
resource customAlert 'Microsoft.Insights/metricAlerts@2018-03-01' = {
  name: '${alertNamePrefix}-your-alert-name'
  location: 'global'
  tags: tags
  properties: {
    description: 'Description of what this alert detects'
    severity: 2  // 0=Critical, 1=Error, 2=Warning, 3=Informational, 4=Verbose
    enabled: true
    scopes: [ appInsightsId ]
    evaluationFrequency: 'PT5M'
    windowSize: 'PT15M'
    criteria: {
      'odata.type': 'Microsoft.Azure.Monitor.SingleResourceMultipleMetricCriteria'
      allOf: [
        {
          name: 'YourCriteria'
          criterionType: 'StaticThresholdCriterion'
          metricName: 'customMetrics/your.metric.name'
          metricNamespace: 'microsoft.insights/components'
          operator: 'GreaterThan'
          threshold: 100
          timeAggregation: 'Average'
        }
      ]
    }
    actions: [ { actionGroupId: actionGroupId } ]
    autoMitigate: true
  }
}
```

---

## System Alerts List

"System alerts" is one shared list inside the app for problems in Spaarke's own operation. The BFF writes it to the Dataverse table [`sprk_systemalert`](../data-model/sprk_systemalert.md). It is off by default and is switched on per environment.

It does not replace the [Alert Rules](#alert-rules) above. The BFF writes the list, so when the whole service is down it can write nothing: **the Azure e-mail stays the alarm for "the whole service is down"**.

### What the List Shows

One row per problem, not one per occurrence. A repeat raises "Times Seen" on the same row. Where the list is deployed, open **System alerts** in the ADMIN area of the model-driven app:

| View | Shows |
|---|---|
| Active system alerts (default) | Open and acknowledged alerts, most severe first, then last seen. Single held e-mails are left out |
| Held e-mails | One row for each inbound e-mail that is held now, oldest first |
| All system alerts | Every alert, newest last seen first |

Each row says what to do in one or two sentences. "Correlation Id" finds the matching entry in the application log. An administrator can change three fields: Alert Status, Handled By and Note. Don't enter client or matter names in the note.

Alerts in the code today:

| Code | Severity | Opens or counts one more when | Closes when |
|---|---|---|---|
| `jobs:failed` | Warning | A run of a scheduled job fails after its retries, or a scheduled run could not start | The next run of the job succeeds, scheduled or by hand |
| `queues:failed` | Warning | The job `system-alert-sweep` (every 15 minutes) finds failed messages in the main jobs queue or in one of the two intake engine queues. The communication queue has its own code, below; the queues for Office uploads are not checked. "Affected" is their number, counted up to 100 | The same job finds none. A queue it cannot read keeps its row as it is, and the run of the job fails |
| `communications:held` | Critical | The same job finds inbound e-mails held in the dead-letter queue of the communication queue (`ServiceBus:CommunicationQueueName`). "Affected" is the number of different e-mails, counted up to 100. An e-mail that had left the mailbox before its first delivery (reason `LeftMailbox`) does not count | The same job reads that queue to its end and finds none. When it cannot, because a read fails or because the first 1,000 messages are all of the kind that does not count, the row stays as it is and the run of the job fails |
| `communications:held-email` | Information | The same job finds a held e-mail without an open row: one row per e-mail, in the view "Held e-mails" | The same job reads the queue to its end and the e-mail is no longer in it |
| `rules:run-failed` | Warning | A run of the rules job `rules.evaluate` ended without success and is not tried again: after its last delivery, or at once when a retry cannot help. One row per reason code; "Reason Code" shows it | A person closes it |
| `rules:run-stopped-other` | Warning | The same, for every reason code that is not on the list in `SystemAlertReason`. One row for all of them; the code is in the application log only | A person closes it |
| `rules:renewal-check-not-finished` | Critical | The job `system-alert-sweep` finds that the daily renewal check is late. Asked only while `Rules:IpRenewals:Enabled` is `true`. Late: `Rules:RenewalCheck:Mode` is not `Raise`, or the check's record of its last run cannot be used, or no check ended in the last 26 hours and either the first try since then is older than that, or there was no try within an hour. That hour begins at the first run of the job `rules-renewal-check` after the BFF started, or at `Rules:RenewalCheck:DailyStartUtc` of that day when that run comes before it | The same job finds that a check ended in the last 26 hours, or that the renewals are off. A new try does not close it: the row stays as it is while the first try is 26 hours old or younger, or while that hour runs. When the record cannot be read, the row stays as it is and the run of the job fails |
| `rules:renewal-check-look` | Warning | A complete renewal check in mode `Raise` found something for an administrator. No number; the log line with the correlation id has what was found. For close records: [the steps](#close-records-that-the-renewal-check-cant-use). For finding tasks without an owner: [the steps](#finding-tasks-that-the-renewal-check-cant-make). For rights that it can't check: [the steps](#rights-that-the-renewal-check-cant-check) | A person closes it. The next check opens it again while there is something |
| `rules:renewal-findings-unassigned` | Warning | A complete renewal check in mode `Raise` ends with open tasks "Check the renewals of this IP right" that are assigned to nobody. "Affected" is their number | A complete check finds none, could check every right, and could bring the task of each right up to date. Also when the renewals are off or the mode is not `Raise` |

The code `jobs:failed` covers every job on the scheduler, without code in the job. A skipped or cancelled run changes nothing. A run that is stopped because it took longer than `MaxRunDuration` (2 hours) counts as failed. If two servers finish runs of one job at almost the same moment, the row can show the older result until the job's next run.

#### Held inbound e-mails

The link of `communications:held` opens the view "Held e-mails". Each row says why the e-mail is held ("Reason Code", table below), since when it is on the queue ("First Seen") and how many messages are about it ("Affected"). "Correlation Id" holds the number for the commands below and, when the e-mail is filed, its communication id: `message:1234|communication:{id}`.

- The list is a copy, up to 15 minutes old; the commands read the queue itself. Closing a row settles nothing: the next run opens it again.
- One run opens at most 100 rows and reads at most the first 1,000 messages. With more, the next run goes on, and no row closes until the queue can be read to its end.
- Closed rows stay, one for each different e-mail that was ever held. Look at their number about twice a year: in "All system alerts", filter "Key" on "begins with `communications:held-email:`". Above 10,000 rows, decide with the owner about removing old ones.
- An open `communications:held` row from before the list was deployed gets its link when it next opens.

Three commands show and settle the messages behind `communications:held`. They need the `SystemAdmin` role in the BFF, as `/api/admin/jobs` does.

| Command | What it does |
|---|---|
| `GET /api/admin/communications/held` | Lists the messages, oldest first: sequence number, time, job id, correlation id, reason code and, when known, the communication id. 100 at a time (`top`, at most 200); for the next page pass `nextFromSequenceNumber` as `fromSequenceNumber`. When it is null, the list is complete |
| `POST /api/admin/communications/held/{sequenceNumber}/send-again` | Puts the message back on the queue. If it fails again, it returns to the list with a new sequence number |
| `DELETE /api/admin/communications/held/{sequenceNumber}` | Deletes the message; it cannot be brought back. The e-mail in the mailbox and its record do not change. The application log says who removed which message (search for `Held e-mail removed`). If the command ended with an error, search for `Held e-mail removal started` and read the list again |

`sendAgainRefusal` in the list says that a message cannot be sent again: `HELD_EMAIL_TOO_OLD` (the e-mail is filed, and first came in 14 days ago or more, so another run cannot tell what is missing) or `HELD_EMAIL_NOT_AN_EMAIL_JOB`.

| Reason code | What to do |
|---|---|
| `RecordOwnerUnresolved` | Correct the owner of the record that the e-mail names, then send again. The log line `HELD` with the job id has the refusal code |
| `StorageIncomplete`, `IntakeIncomplete`, `LookupFailed`, `NotStarted`, `NotCreated`, `StateUnknown`, `Other` | Find the cause in the log by the job id, correct it, then send again |
| `LockNotAcquired`, `MaxRetriesExceeded`, `ProcessingError`, `MaxDeliveryCountExceeded`, `TTLExpiredException` | Send again; if that is refused, file the e-mail by hand and remove the message. An e-mail that is already complete is not processed twice |
| `TooOldToResume` | Check the filed e-mail and complete it by hand, then remove |
| `IntakeRefused` | Create or correct the request by hand, then remove |
| `MessageGone`, `InvalidPayload`, `InvalidFormat`, `WrongQueue` | File the e-mail by hand if it is still needed, then remove |
| `LeftMailbox` (`held` is false) | Nothing. Remove it to keep the list short; do not send it again, because it would then most likely come back as a held e-mail (`MessageGone`) |
| `Poisoned`, `Unknown` | A message from before these codes existed, or with a reason that is not on the list: find the cause in the log by the job id |

For an e-mail at an intake mailbox, sending again after 14 days or more only files it: create its request by hand.

#### Failed rules runs

The application log has one line for every `rules.evaluate` run that ended without success, with the exact code, the run id and the job id, whether or not alerts are on. Search it for `no retry will be made` at the times the row shows (event 50503, `RunFailed`). A job whose payload names no run has the job id only. For `rules.release.unavailable`, one name for several causes, the cause is in another line: search for `Rules release` and `is not loadable`, or for an error of the release read.

- A run that will be tried again, one that another delivery completed, and one whose Action was deleted raise no alert.
- Correcting the cause does not close the row, because a later success of another run says nothing about the failed one.
- Not covered: the jobs `rules.recalculate` and `rules.reminder`, which have handlers of their own, and messages that Service Bus moves to the dead-letter queue itself. `queues:failed` counts the failed messages of all of them.

#### Finding tasks that the renewal check can't make

The renewal check makes the task "Check the renewals of this IP right" only when the ownership rules give it an owner. Without one it makes no task and gives it to no other team; a task that is there already stays as it is. The line with the correlation id of the alert says how many there were (`Finding Tasks not made, without an owner`). For each right there is a line with the same id and event 50579 (`FindingTaskNotDone`): `the finding Task of right {right id} was not made: no owner was given ({code})`. Correct what the code says; the next check asks for an owner again and makes the task.

| Code | What to correct |
|---|---|
| `record_owner_parent_unresolved` | The right, or a record it is filed under, doesn't exist or has no owning business unit: correct the owner of that record |
| `record_owner_no_default_team` | The business unit that owns the right has no single default Owner team |
| `record_owner_secure_parent_not_isolated` | The right, or a record it is filed under, is marked as a Secure Record but isn't owned in the Secure Record business unit |
| `record_owner_secure_team_unresolved` | The owner team of the Secure Record business unit is missing, or there is more than one |
| `record_owner_secure_bu_ambiguous` | More than one business unit has the name of the Secure Record business unit |

#### Rights that the renewal check can't check

A right counts when the check could not check it for 3 days: from the first daily check that could not, until one that checked it completely. It counts at once when the check can't read or write what it remembers of the right (the rows of `sprk_renewalcheck`). However many rights there are, it is one alert. A right whose family isn't known has a finding of its own and doesn't count here; the days without the family aren't counted for another cause either. When the log line says "an unknown number are in no row", the Reason Code of the run-state row of `sprk_renewalcheck` holds something other than `renewal_check.memory_unavailable:{number}`: the check keeps that text and counts it as a case until the text is gone.

The log has one line for the check, with the correlation id of the alert and event 50584 (`RightsNotChecked`): `could not check {number} rights, ... The first of them: {right id} ({code}), ...`, at most 50 rights. In the mode `ReportOnly` there is the same line and no alert. Rights that the line counts as "in no row" are named, at most 50 of them, in an earlier line with the same id and event.

What a check leaves out one period at a time is no case of the alert. It is in the log in every mode with event 50585 (`LeftOut`): `left out {number} periods ({reason}={number}, ...): {right id} ({reason}, period {n}), ...`, one line or more for each run of the job, all with the id of the check. The reasons: `renewal_check.task_not_placed` (a Task can't be placed at a right; a person has the finding of that Task), `later_period` and `left_behind` (a kept decision that nobody can change any more, because a later period stands or a reinstatement left the period behind).

**What to do.**

1. Look at how many rights there are and at their codes. Many rights with one code have one central cause: look for that first, not at single rights.
2. Search the log for the right id at the times of the last checks. The line with event 50572 (`NotRead`) or 50574 (`NotRecorded`) has the type of the error.
3. Correct what the code says:

   | Code | What to correct |
   |---|---|
   | `renewal_check.rows_unavailable`, `.tasks_unavailable`, `.attempts_unavailable`, `.runs_unavailable`, `.actions_unavailable`, `.completions_unavailable` | The renewal rows, the Tasks, the Actions or the runs of the right can't be read: the application's permissions in Dataverse, or its availability |
   | `renewal_check.run_incomplete` | A run of the right isn't stored whole: look at its row in `sprk_processingjob` |
   | `renewal_check.facts_unavailable`, `.facts_not_found`, `.facts_not_live` | The facts of the right can't be read, or aren't read from IP in this environment |
   | `renewal_check.links_pending`, `.facts_and_rows_differ` | The links or the renewal rows of the right are still being written, for days: see why that isn't done |
   | `renewal_check.seal_unavailable` | The recorded start of sealing can't be read |
   | `renewal_check.not_recorded`, and every right "in no row" | The application can't read or write its rows in `sprk_renewalcheck`: its permissions on that table, or its availability |

4. For a right with a date soon, look at the right itself until it is checked again.
5. Close the alert. The next complete check opens it again while there is such a right. One complete check of a right sets its days back to zero.

#### Close records that the renewal check can't use

When a person closes a Task and leaves out some of the Tasks that follow from it, a close record keeps which ones: a row of `sprk_processingjob` with the job type "Rules evaluation" and the name `Rules close with list {close id}`. The check knows it by its close id or its document too, whatever its name is. The renewal check uses a close record only when it is as the application wrote it. While there is one that it can't use, it makes no starts that depend on it, and every complete check opens `rules:renewal-check-look`.

The log then has lines with the correlation id of that check and event 50583 (`CloseRecords`), at most 50 records in each: `cannot use 51 close records, part 1 of 2: {record id} (right {right id}), ...`.

- **`(right {id})`**: the record isn't as the application wrote it. The check starts nothing for the right that it names.
- **`(right not readable)`**: the record can't be read. The check starts nothing for any right.
- **`found more close records than the 5000 that one pass reads`**: the check starts nothing for any right. Do the steps below for each record that the log names, and settle closes that are on the administrators' list, as described at the end of this section, until there are fewer; then close the alert (step 8). Never delete a record that only waits for its close to be finished: the application wrote it last, and its error code is `rules.close_list.waiting`.

**What to do, for one record at a time.**

1. Take the correlation id from the alert. Each complete check has its own, so look for the lines of the **newest** one, and read all its parts before you close the alert.
2. Save the whole record into the support case, before anything else is done to it. Sign in with `az login` as a **System Administrator** of the environment: only then does the copy hold the reasons that the person gave.

   ```powershell
   pwsh scripts/rules/Save-CloseRecord.ps1 -EnvironmentUrl https://<org>.crm.dynamics.com -RecordId <record id> -OutputFolder <folder of the support case>
   ```

   Only administrators may be able to read that folder. Never put the file, or what is in it, into git or an issue. The script only reads; `-WhatIf` shows what it would save. When it warns that the row has no reasons, go on only if a System Administrator ran it; otherwise have one save the record to another folder first.
3. Find out which account changed the record last, and why: `_modifiedby_value` and `_modifiedonbehalfby_value` in the file, with `modifiedon`. The application's own account is in `_createdby_value`. Write the record id, the account, the time and the reason into the support case.
4. **If you can't tell, or it wasn't a mistake: stop, delete nothing, and tell security first.** The right stays as it is until they have answered.
5. Open the Task that was closed and the Action that its close recorded. What the record says is a hint only. To find the Task without reading the record's document, take the close id: it is the end of `sprk_name`, and it is in `sprk_correlationid`. Write it with hyphens (8-4-4-4-12 characters) and look for the Event whose `sprk_runid` is that id, or whose `sprk_fieldprovenance` contains it. **If you find no such Task, step 4 applies.** Then ask the person who closed the Task what was meant, and compare it with the Tasks of the Action.
6. Delete that one record. The person who deletes it is not the one whose account changed it.
7. Look again the next day:
   - The next check after the deletion can start what is missing for the right.
   - If the close wasn't finished yet, or its Action not evaluated yet, the Action is recorded now if it isn't there, and **every** Task of it is made, also the ones that the person left out. Close each Task that nobody needs. The close is on the administrators' list, with the reason that its record is gone.
   - If the close was finished and its Action evaluated, nothing more happens: the Action and its Tasks stay as they are.
   - If the close wasn't finished and there is still no Action, record the Action by hand.
8. Close the alert. The next complete check opens it again if there is still a record that it can't use.

**A close record on the administrators' list** also holds the starts of its right for the same type of Action. End that in the same way, but only as long as the closing of a Task takes no list of Tasks to leave out:

- Find the record in `sprk_processingjob`: job type "Rules evaluation", error code `rules.close_list.listed`. The Task on the list carries the record's close id (step 5).
- Begin at step 2. Step 3 only confirms that the application wrote the record last: `_modifiedby_value` is the same as `_createdby_value`, and `_modifiedonbehalfby_value` is empty. Then leave out step 4 and do steps 5 to 7. If another account wrote it last, step 4 applies.

#### Fired Azure alerts

Where `SystemAlerts:AzureResourceGroupId` is set, `system-alert-sweep` also reads the alerts of the last 30 days on the resources of that group from Azure Monitor. A rule's name decides its code (`*` is the prefix or environment set at deployment):

| Alert rule | Code | Severity |
|---|---|---|
| `*-ai-failure-rate` | `azure:ai-failure-rate` | Critical |
| `*-circuit-breaker-open` | `azure:circuit-breaker-open` | Critical |
| `*-rag-high-latency` | `azure:search-slow` | Warning |
| `*-tool-failures` | `azure:tool-failures` | Warning |
| `*-cache-miss-spike` | `azure:cache-miss-spike` | Warning |
| `*-high-token-usage` | `azure:token-usage-high` | Warning |
| `*-ontology-writer-failures` | `azure:ontology-writer-failures` | Critical |
| `*-ontology-evaluator-stalled` | `azure:ontology-evaluator-stalled` | Critical |
| `redis-cache-hit-rate-low-*` | `azure:redis-hit-rate-low` | Warning |
| `redis-cache-p95-latency-high-*` | `azure:redis-slow` | Warning |
| `redis-cache-memory-high-*` | `azure:redis-memory-high` | Warning |
| `notification-playbook-total-failure-*` | `azure:notification-total-failure` | Critical |
| `notification-playbook-every-user-skipped-*` | `azure:notification-all-skipped` | Warning |
| Any other rule | `azure:other` | Warning. The rule's name is in the application log, not on the row |

- **One row per code**, however many alerts or resources. "Affected" is the number of alerts fired now; "Correlation Id" is the id of the newest one.
- **Opens or counts one more** on each run while an alert of the code is fired. A row that a person closed opens again at the next run.
- **Closes** when Azure returns alerts of the code and all are resolved. An answer without an alert of the code leaves the row as it is.
- **A read that is refused, fails or is not complete** changes no Azure row. The queue checks still run, and the run of the job fails.
- An alert that fires and is resolved between two runs gets no row.
- **Azure never reports some alerts as resolved**, such as those of activity log rules. None of the rules in the table is of that kind, but one shown as `azure:other` can be, such as the two `azure-` alerts of a customer environment. Set that row to Acknowledged, or each run opens it again with a new bell. Azure lists the alert for 30 days; close the row after that.

A new alert rule shows as `azure:other` until it has its own entry in `AzureAlertReader` and a code in `SystemAlertCodes.cs`.

### The Three Statuses

| Status | Meaning | Set by |
|---|---|---|
| Open | The problem exists and nobody has taken it on | The BFF |
| Acknowledged | Someone is on it. Repeats still count, but the status stays and no bell follows | An administrator |
| Closed | The cause is gone | The BFF, at the next success. An administrator can also close a row; `rules:run-failed`, `rules:run-stopped-other` and `rules:renewal-check-look` are closed only this way |

A closed problem that comes back opens the same row again: the counter restarts at 1, and "Handled By" and the note are cleared.

### Who Gets the Bell and the E-mail

A bell is a notification in the app with the alert's title, what to do, and a button that opens the row. An alert of severity Critical also goes by e-mail, with the same texts and a link to the row. The Critical codes are `communications:held`, `rules:renewal-check-not-finished`, `azure:ai-failure-rate`, `azure:circuit-breaker-open`, `azure:ontology-writer-failures`, `azure:ontology-evaluator-stalled` and `azure:notification-total-failure`. For the Azure codes this e-mail is in addition to the one Azure sends.

- **Who**: members of the administrator group who, at that moment, are enabled, internal and able to read the list. Nobody else, and there is no replacement recipient. Being in the group gives no access to the list.
- **When**: once per opening, at the first occurrence. A job that runs more often than once a day rings at its second failure in a row. Alerts of severity Information never ring.
- **E-mail**: at the same moment and to the same people as the bell, one e-mail per person, from the BFF's default sender mailbox. The address is the primary e-mail address of the person's user record. A person whose mail domain differs from the domain of the sign-in name gets the bell only; for a guest, the domain of the guest's own organization counts. A mailbox that Spaarke reads (a receive-enabled communication account) gets no mail, and when those accounts cannot be read, nobody gets a mail for that alert. Only the account's own address is compared, not other addresses of the same mailbox. Each of these cases leaves one log line. No copy is kept in Spaarke or in Sent Items. It counts toward the mailbox's daily send limit.
- **Not sent**: a bell or e-mail that could not be sent is not sent again in the same opening. The row stays, so the list is what to rely on.

### Switching It On

The order matters: the table first, the setting last. Changes to a live environment go through the [release procedure](../procedures/release-coordination.md).

1. Create the table, then the views, form and menu entry: [`scripts/Set-SystemAlertSchema.ps1`](../../scripts/Set-SystemAlertSchema.ps1) and [`scripts/Deploy-SystemAlertUi.ps1`](../../scripts/Deploy-SystemAlertUi.ps1). Both only report by default, and `-Verify` checks the result. They write to dev only; other environments get these parts with the SpaarkeMaster solution.
2. Set the rights: [`scripts/Set-SystemAlertRole.ps1`](../../scripts/Set-SystemAlertRole.ps1) (dev only; elsewhere the SpaarkeMaster solution brings them) creates the role "Spaarke System Alert Administrator" and gives the BFF its rights on the table. Then give the role to each administrator: only someone who can read the list gets a bell or an e-mail.
3. Choose the administrator group: a Dataverse Access team that grants nothing. Check it with [`scripts/Test-NoticeGroups.ps1`](../../scripts/Test-NoticeGroups.ps1) `-TeamId <id>`.
4. Set the two App Service settings of the BFF ([Configuration Matrix](CONFIGURATION-MATRIX.md)):

| Setting | App Service name | Value |
|---|---|---|
| `SystemAlerts:AdministratorTeamId` | `SystemAlerts__AdministratorTeamId` | The team's id. Empty: rows are written and nobody gets a bell or an e-mail |
| `SystemAlerts:Enabled` | `SystemAlerts__Enabled` | `true`. Default `false`: the BFF reads and writes nothing |
| `SystemAlerts:AzureResourceGroupId` | `SystemAlerts__AzureResourceGroupId` | Optional. `/subscriptions/{subscription id}/resourceGroups/{name}` of the resource group that holds the monitored resources. Empty: nothing is read from Azure |

Before setting `SystemAlerts__AzureResourceGroupId`, the BFF's managed identity needs the right to read alerts on that resource group (action `Microsoft.AlertsManagement/alerts/read`). A value in another form does not stop the start; each run of `system-alert-sweep` then fails.

To switch the list off, set `SystemAlerts__Enabled` to `false`. Existing rows stay as they are and are not closed.

If no row, bell or e-mail appears, search the log for `System alert`. A failure to write a row or send a message is logged there, and never fails the job that caused it.

### Adding an Alert Code

Alert texts are fixed in code, so a row can never contain a client, matter, person or document name. The code is in `src/server/api/Sprk.Bff.Api/Services/SystemAlerts/`.

1. In `SystemAlertCodes.cs`, add one `Define` line to `SystemAlertCode`: area, kind, severity, kind of subject, title and what to do. `JobsFailed` is the example. A new reason is one line in `SystemAlertReason` (for a code of the rules engine, agree it with the engine's owner and with `unified-access-control-r2` first); a link must be on the list in `SystemAlertLinks`.
2. Get the subject from a factory method of `AlertSubject`: `Job`, `Queue` or `Reason`. A subject is never a business record.
3. Inject `SystemAlertService`. Call `RaiseAsync` when the problem occurs and `ResolveAsync` when its cause is gone; without the second call the row stays open. Neither call throws. A call can take up to 10 seconds, and up to 30 more when a bell or an e-mail is due, so don't make a user wait for it.
4. Add tests. `SystemAlertCodesTests` checks every code on the list by itself; the producer needs a test that it raises and resolves.
5. Add the code to the table in [What the List Shows](#what-the-list-shows).

A scheduled job needs none of this: its failures are covered already.

---

## Dashboard Setup

The dashboard is defined in `infrastructure/bicep/modules/dashboard.bicep` as **SDAP AI Monitoring Dashboard**. It is not deployed to any customer environment yet.

### Dashboard Layout

The dashboard has 4 rows:

| Row | Section | Charts |
|-----|---------|--------|
| 1 | **Overview** | Total AI Requests, Success vs Failure, Open Circuit Breakers, Total Tokens Used |
| 2 | **RAG Performance** | RAG Search Latency, RAG Throughput, RAG Latency Breakdown (Embedding vs Search) |
| 3 | **Tool Execution** | Tool Executions, Tool Execution Latency, Tool Token Usage |
| 4 | **Resilience & Cache** | Circuit Breaker State Transitions, Cache Hit/Miss, Cache Latency |

### Accessing the Dashboard

1. Open the Azure Portal: https://portal.azure.com
2. Navigate to **Dashboard** (top-left hamburger menu)
3. Select **SDAP AI Monitoring Dashboard** from the dropdown
4. Default time range: 24 hours

### Customizing the Dashboard

**Change time range**: Use the time picker at the top-right of the dashboard.

**Add a new chart**:
1. Click **Edit** on the dashboard
2. Click **+ Add** and select **Metrics chart**
3. Select the `sprk-{customerId}-prod-insights` resource
4. Choose the metric namespace and metric name
5. Configure aggregation and time range
6. Save the dashboard

**Pin a log query**:
1. Go to Application Insights > Logs
2. Run a KQL query
3. Click **Pin to dashboard**
4. Select the SDAP AI Monitoring Dashboard

### Creating Custom Dashboard Views

For customer-specific dashboards, clone the existing dashboard and add customer filters:

```bash
# Export current dashboard
az portal dashboard show \
  --name "<dashboard>" \
  --resource-group rg-spaarke-{customerId}-prod \
  --output json > dashboard-template.json

# Modify and re-import with customer filters
az portal dashboard create \
  --name "<dashboard>-{customerId}" \
  --resource-group rg-spaarke-{customerId}-prod \
  --input-path dashboard-template.json
```

---

## Customer-Scoped Log Queries (KQL)

Per **FR-12**, all BFF API logs include a `customerId` dimension. This enables filtering all telemetry by customer.

### Basic Customer Filter

```kql
// All requests for a specific customer in the last 24 hours
requests
| where timestamp > ago(24h)
| where customDimensions.customerId == "demo"
| summarize count(), avg(duration), percentile(duration, 95) by bin(timestamp, 1h)
| order by timestamp desc
```

### Customer Error Analysis

```kql
// Errors for a specific customer
exceptions
| where timestamp > ago(24h)
| where customDimensions.customerId == "demo"
| summarize count() by type, outerMessage
| order by count_ desc
```

### Customer AI Usage

```kql
// AI operations by customer
customMetrics
| where timestamp > ago(7d)
| where name startswith "ai."
| extend customerId = tostring(customDimensions.customerId)
| where customerId == "demo"
| summarize
    totalRequests = sumif(value, name == "ai.summarize.requests"),
    totalTokens = sumif(value, name == "ai.summarize.tokens"),
    avgDuration = avgif(value, name == "ai.summarize.duration")
  by bin(timestamp, 1d)
| order by timestamp desc
```

### Customer RAG Performance

```kql
// RAG latency breakdown by customer
customMetrics
| where timestamp > ago(24h)
| where name in ("ai.rag.duration", "ai.rag.embedding_duration", "ai.rag.search_duration")
| extend customerId = tostring(customDimensions.customerId)
| where customerId == "demo"
| summarize avg(value), percentile(value, 95) by name, bin(timestamp, 1h)
| order by timestamp desc
```

### Cross-Customer Comparison

```kql
// Compare key metrics across all customers (last 7 days)
customMetrics
| where timestamp > ago(7d)
| where name == "ai.summarize.requests"
| extend customerId = tostring(customDimensions.customerId)
| summarize totalRequests = sum(value) by customerId, bin(timestamp, 1d)
| order by timestamp desc, totalRequests desc
```

### Customer Health Summary

```kql
// Health summary for a specific customer
let customerId = "demo";
let timeRange = 24h;
requests
| where timestamp > ago(timeRange)
| where customDimensions.customerId == customerId
| summarize
    totalRequests = count(),
    failedRequests = countif(resultCode startswith "5"),
    avgLatency = avg(duration),
    p95Latency = percentile(duration, 95)
| extend
    errorRate = round(100.0 * failedRequests / totalRequests, 2),
    avgLatencyMs = round(avgLatency, 0),
    p95LatencyMs = round(p95Latency, 0)
| project totalRequests, failedRequests, errorRate, avgLatencyMs, p95LatencyMs
```

### Top Customers by Usage

```kql
// Top 10 customers by request volume (last 7 days)
requests
| where timestamp > ago(7d)
| extend customerId = tostring(customDimensions.customerId)
| where isnotempty(customerId)
| summarize requestCount = count(), avgDuration = avg(duration) by customerId
| top 10 by requestCount desc
```

---

## Cost Monitoring

### Application Insights Data Ingestion

Monitor ingestion volume to control costs:

```kql
// Daily data ingestion volume (GB)
union withsource=tt *
| where timestamp > ago(30d)
| summarize DataGB = sum(_BilledSize) / 1e9 by bin(timestamp, 1d)
| order by timestamp desc
```

```kql
// Ingestion by data type (identify largest contributors)
union withsource=tt *
| where timestamp > ago(7d)
| summarize DataGB = sum(_BilledSize) / 1e9 by tt
| order by DataGB desc
```

### Azure OpenAI Token Costs

```kql
// Daily token usage for cost estimation
customMetrics
| where timestamp > ago(30d)
| where name in ("ai.summarize.tokens", "ai.tool.tokens")
| summarize totalTokens = sum(value) by bin(timestamp, 1d), name
| order by timestamp desc
```

### Setting Up Azure Cost Alerts

```bash
# Create a budget alert for the monitoring resource group
az consumption budget create \
  --budget-name "monitoring-monthly" \
  --resource-group rg-spaarke-{customerId}-prod \
  --amount 100 \
  --category cost \
  --time-grain monthly \
  --start-date 2026-04-01 \
  --end-date 2027-03-31

# Add notification at 80% threshold
az consumption budget create \
  --budget-name "monitoring-monthly" \
  --resource-group rg-spaarke-{customerId}-prod \
  --amount 100 \
  --category cost \
  --time-grain monthly \
  --start-date 2026-04-01 \
  --end-date 2027-03-31 \
  --notifications "{\"Actual_GreaterThan_80_Percent\":{\"enabled\":true,\"operator\":\"GreaterThan\",\"threshold\":80,\"contactEmails\":[\"ops@spaarke.com\"]}}"
```

### Cost Optimization Tips

1. **Log Analytics retention**: Currently set to 90 days. Reduce to 30 days if historical data is not needed (saves storage costs).
2. **Sampling**: Enable adaptive sampling in Application Insights to reduce high-volume telemetry ingestion.
3. **Daily cap**: Set a daily ingestion cap in Application Insights to prevent cost overruns:
   ```bash
   az monitor app-insights component update \
     --app sprk-{customerId}-prod-insights \
     --resource-group rg-spaarke-{customerId}-prod \
     --ingestion-access Enabled \
     --query-access Enabled
   ```
4. **Archive old data**: Export data older than 30 days to a Storage Account for long-term retention at lower cost.

---

## On-Call Procedures

### Alert Response Workflow

```
Alert Fired
  │
  ├─ Severity 1 (Critical): Respond within 15 minutes
  │   ├─ Circuit Breaker Open → Check downstream service status
  │   └─ AI Failure Rate High → Check Azure OpenAI, Key Vault secrets
  │
  └─ Severity 2 (Warning): Respond within 1 hour
      ├─ RAG High Latency → Check AI Search, embedding model
      ├─ Tool Failures → Check tool handler logs
      ├─ Cache Miss Spike → Check Redis health
      └─ High Token Usage → Review customer usage patterns
```

### Initial Triage Steps

For any alert:

1. **Check the BFF API health endpoint**:
   ```bash
   curl -s https://sprk-{customerId}-prod-api.azurewebsites.net/healthz
   curl -s https://sprk-{customerId}-prod-api.azurewebsites.net/healthz/dataverse
   ```

2. **Check App Service status**:
   ```bash
   az webapp show --name sprk-{customerId}-prod-api --resource-group rg-spaarke-{customerId}-prod --query state
   ```

3. **Check recent errors in Application Insights**:
   ```kql
   exceptions
   | where timestamp > ago(1h)
   | summarize count() by type, outerMessage
   | order by count_ desc
   | take 10
   ```

4. **Check dependency health**:
   ```kql
   dependencies
   | where timestamp > ago(1h)
   | where success == false
   | summarize count() by target, type, resultCode
   | order by count_ desc
   ```

### Escalation Matrix

| Severity | Initial Response | Escalation (30 min) | Escalation (1 hr) |
|----------|-----------------|---------------------|-------------------|
| Critical (Sev 1) | On-call engineer | Engineering lead | VP Engineering |
| Warning (Sev 2) | On-call engineer | Engineering lead | — |
| Informational | Review next business day | — | — |

### Common Scenarios and Resolutions

#### Circuit Breaker Open

1. Identify which circuit breaker opened:
   ```kql
   customEvents
   | where timestamp > ago(1h)
   | where name == "CircuitBreakerStateChanged"
   | project timestamp, customDimensions.circuitName, customDimensions.newState
   | order by timestamp desc
   ```
2. Check the target service status (Azure OpenAI, AI Search, Dataverse)
3. If the service is down, wait for recovery (circuit will auto-close after half-open test succeeds)
4. If the service is up, check for network issues or throttling

#### High AI Failure Rate

1. Check Azure OpenAI service health: https://status.azure.com
2. Verify the customer's managed identity (`mi-spaarke-{customerId}-prod`) still has its role on the OpenAI account:
   ```bash
   az role assignment list --scope $(az cognitiveservices account show --name sprk-{customerId}-prod-openai --resource-group rg-spaarke-{customerId}-prod --query id -o tsv) -o table
   ```
3. Check for rate limiting (HTTP 429):
   ```kql
   dependencies
   | where timestamp > ago(1h)
   | where target contains "openai"
   | where resultCode == "429"
   | summarize count() by bin(timestamp, 5m)
   ```
4. If rate-limited, reduce concurrent requests or increase Azure OpenAI quota

#### Cache Miss Spike

1. Check Redis connectivity:
   ```bash
   az resource show --name sprk-{customerId}-prod-redis --resource-group rg-spaarke-{customerId}-prod --resource-type Microsoft.Cache/redisEnterprise --query properties.provisioningState
   ```
2. Check Redis memory usage (should be < 80%)
3. Review eviction policy -- if keys are being evicted, consider increasing Redis size
4. Check if a deployment recently cleared the cache (expected temporary spike)

---

## Maintenance and Tuning

### Weekly Review Checklist

- [ ] Review dashboard for anomalies in the past 7 days
- [ ] Check data ingestion volume (cost control)
- [ ] Review alert firing history -- tune thresholds if too noisy
- [ ] Verify customer-scoped queries return expected data
- [ ] Check Log Analytics retention and archive status

### Monthly Review Checklist

- [ ] Review and update alert thresholds based on baseline data
- [ ] Audit action group recipients (are the right people notified?)
- [ ] Review cost trends and optimize if needed
- [ ] Check for new custom metrics that should be added to the dashboard
- [ ] Export monthly customer usage reports

### Tuning Alert Thresholds

Alerts use two threshold types:

**Static thresholds** (fixed values):
- Circuit Breaker Open: > 0 (should remain at 0)
- RAG High Latency: > 3000ms (adjust based on observed P95)

**Dynamic thresholds** (ML-based baselines):
- AI Failure Rate: Medium sensitivity
- Tool Failures: High sensitivity
- Cache Misses: Medium sensitivity
- Token Usage: Low sensitivity (avoids noise from natural variation)

To change sensitivity, update `alertSensitivity` in `alerts.bicep`:
- `High`: Tight bounds, more alerts (use for critical metrics)
- `Medium`: Balanced (default for most metrics)
- `Low`: Wide bounds, fewer alerts (use for noisy metrics)

### Adding New Custom Metrics

When the BFF API emits a new custom metric:

1. Add the metric to the relevant dashboard section in `dashboard.bicep`
2. If the metric needs alerting, add a rule in `alerts.bicep`
3. Redeploy the platform: `./scripts/Deploy-Platform.ps1 -Environment prod`
4. Update this guide with the new metric details

---

*For incident response procedures, see [INCIDENT-RESPONSE.md](INCIDENT-RESPONSE.md). For secret rotation, see [SECRET-ROTATION-PROCEDURES.md](SECRET-ROTATION-PROCEDURES.md).*
