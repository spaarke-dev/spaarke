# Incident Response Procedures

> **Last Updated**: 2026-12-28 (the shared production stack this guide described was deleted 2026-08-31; commands now target one customer's environment)
> **Last Reviewed**: 2026-12-28
> **Owner**: Spaarke Operations
> **Scope**: Production Spaarke environments
> **Related**: [Customer Deployment Guide](./SPAARKE-CUSTOMER-DEPLOYMENT-GUIDE.md) | [BFF Emergency Deploy](../procedures/bff-deploy-emergency.md) | [Secret Rotation Procedures](./SECRET-ROTATION-PROCEDURES.md)

---

## Before you start: which environment?

An alert e-mail names it: the alert name starts with `sprk-<customer id>-<environment>-`. What each alert means:
[Customer Environment Alerts](MONITORING-AND-ALERTING-GUIDE.md#customer-environment-alerts).

There is no shared production API. Each customer has its own Azure resources in its own subscription, so first establish
**which customer** is affected, then set these once. Every command below uses them:

```bash
# Git Bash or Cloud Shell
customerId="<customer id, for example acme>"
sub="<the customer's Azure subscription id>"

rg="rg-spaarke-$customerId-prod"
app="sprk-$customerId-prod-api"
kv="sprk-$customerId-prod-kv"
api="https://$app.azurewebsites.net"
```

All names: [Section 8](#8-production-environment-reference). If several customers are affected at once, suspect something
they share: an Azure region, Microsoft 365 or Dataverse, or the last published build.

**Get the owner's approval before a command that changes a customer's environment** (restart, slot swap, setting change).
The commands under "Diagnosis" only read.

---

## 1. Severity Levels

| Level | Name | Response Time | Examples | Escalation |
|-------|------|--------------|----------|------------|
| **SEV-1** | Critical | 15 minutes | Production API down, data loss, security breach | Immediate page to on-call + engineering lead |
| **SEV-2** | High | 30 minutes | Major feature unavailable, AI services degraded, >50% users affected | Page on-call engineer |
| **SEV-3** | Medium | 4 hours | Minor feature broken, performance degradation, single customer affected | Slack notification, next business day if after hours |
| **SEV-4** | Low | 24 hours | Cosmetic issues, non-critical warnings, monitoring noise | Track in issue backlog |

### Severity Decision Tree

```
Is production completely down for all users?
  YES → SEV-1

Is a core workflow blocked (document upload, AI analysis, record creation)?
  YES, for >50% of users → SEV-1
  YES, for a single customer → SEV-2

Are AI services returning errors or timeouts?
  YES, all AI features broken → SEV-2
  YES, intermittent failures → SEV-3

Is performance noticeably degraded?
  YES, >5s response times → SEV-2
  YES, occasional slowness → SEV-3

Everything else → SEV-4
```

---

## 2. Common Failure Scenarios

### 2.1 BFF API Down (SEV-1)

**Symptoms**: `/healthz` returns non-200, users see connection errors, App Insights shows 5xx spike.

**Diagnosis**:
```bash
# 1. Check health endpoint
curl "$api/healthz"

# 2. Check App Service status
az webapp show --subscription "$sub" --resource-group "$rg" --name "$app" --query "state" -o tsv

# 3. Check recent deployments
az webapp deployment list --subscription "$sub" --resource-group "$rg" --name "$app" -o table

# 4. Stream live logs
az webapp log tail --subscription "$sub" --resource-group "$rg" --name "$app"

# 5. Check App Service plan (resource exhaustion)
az appservice plan show --subscription "$sub" --resource-group "$rg" --name "sprk-$customerId-prod-plan" --query "{sku:sku.name,workers:numberOfWorkers,status:status}" -o json
```

**Resolution**:
1. If caused by a bad deployment: see Section 3.1. Check the rollback limits there first
2. If resource exhaustion: Restart the App Service, then investigate root cause
3. If infrastructure issue: Check Azure Status page, open support ticket if needed

```bash
# Restart App Service
az webapp restart --subscription "$sub" --resource-group "$rg" --name "$app"
```

---

### 2.2 Dataverse Unavailable (SEV-1 / SEV-2)

**Symptoms**: BFF API returns 502/504 for record operations, `/healthz/dataverse` reports unhealthy.

**Diagnosis**:
```bash
# 1. Check the BFF and its Dataverse connection
curl "$api/healthz"
curl "$api/healthz/dataverse"

# 2. Check Dataverse directly via PAC CLI. It uses the signed-in profile, which can be another customer or dev:
#    first check that the URL it prints is this customer's (https://spaarke-<customerId>.crm.dynamics.com)
pac org who

# 3. Show the identity the BFF uses for Dataverse (it must be an Application User in the customer's environment)
az identity show --subscription "$sub" --resource-group "$rg" --name "mi-spaarke-$customerId-prod" --query "{clientId:clientId,principalId:principalId}" -o json
```

**Resolution**:
1. Check Microsoft 365 Service Health for Dataverse outages
2. If authentication issue: check the managed identity and its federated credential (step 4); there is no client secret to renew
3. If Dataverse environment-specific: Verify the `Dataverse__ServiceUrl` app setting is correct
4. If token/credential issue: 🔴 **DO NOT re-create a client secret.** This step said to re-create `BFF-API-ClientSecret` and update Key Vault; that secret was **deleted 2026-08-24** (task 033, ADR-028 **A4**) and re-creating it would make the BFF **refuse to start** outside Development (`Graph:Credentials:RequireSecretFreeIdentity=true`). The BFF identity — including the Dataverse service path — now uses a **managed-identity federated credential**. Diagnose instead:
   - **a.** Confirm the credential the app selected — startup log should read `Ordered credential selection active: ManagedIdentityFederated.` and `... built with credential ManagedIdentityFederated.` (emitted on **cache miss only**, so force a restart to see it).
   - **b.** Confirm the FIC still exists and its **subject is the UAMI's `principalId`, not its `clientId`**: `az ad app federated-credential list --id <the customer's BFF app id> -o table` (the app id is the Key Vault secret `BFF-API-ClientId`; dev's is `1e40baad-e065-4aea-a8d4-4b7ab273458c`). A wrong subject yields `AADSTS700213`.
   - **c.** If the FIC was just (re)created, expect `AADSTS70025` to **flap for ~2 minutes** — do not conclude failure inside that window.
   - **d.** Confirm the UAMI is still attached to the App Service and still registered as the Dataverse Application User.
   - **e.** ⚠️ **A 200 does not clear the credential.** While anything sits beneath `ManagedIdentityFederated` in `Graph:Credentials:Order`, a completely broken FIC still serves traffic off the fallback. Check the log line, not the status code.
   - **f.** There is no way back to a client secret. The deleted `BFF-API-ClientSecret` could be recovered in dev only until 2026-11-22; that date has passed. Repair the federated credential instead.

```bash
# Check current Dataverse URL setting
az webapp config appsettings list --subscription "$sub" --resource-group "$rg" --name "$app" --query "[?name=='Dataverse__ServiceUrl'].value" -o tsv
```

---

### 2.3 AI Services Errors (SEV-2 / SEV-3)

**Symptoms**: Document analysis fails, AI summaries return errors, playbook actions time out.

**Affected Services** (one of each per customer):
- Azure OpenAI (`sprk-{customerId}-prod-openai`)
- AI Search (`sprk-{customerId}-prod-search`)
- Document Intelligence (`sprk-{customerId}-prod-docintel`)

**Diagnosis**:
```bash
# 1. Are the endpoints reachable? 401, 403 or 404 means reachable: these services refuse anonymous calls
curl -s -o /dev/null -w "%{http_code}\n" "https://sprk-$customerId-prod-openai.openai.azure.com/"
curl -s -o /dev/null -w "%{http_code}\n" "https://sprk-$customerId-prod-search.search.windows.net/"
curl -s -o /dev/null -w "%{http_code}\n" "https://sprk-$customerId-prod-docintel.cognitiveservices.azure.com/"

# 2. Check OpenAI model deployments
az cognitiveservices account deployment list --subscription "$sub" --resource-group "$rg" --name "sprk-$customerId-prod-openai" -o table

# 3. Check AI quota usage
az cognitiveservices account list-usage --subscription "$sub" --resource-group "$rg" --name "sprk-$customerId-prod-openai" -o table
```

**Resolution**:
1. **Rate limiting (429 errors)**: Wait for quota reset. Consider reducing batch size or adding retry backoff.
2. **Model deployment deleted**: Re-create it as `infrastructure/bicep/modules/openai.bicep` defines it (name, model, version and capacity).
3. **Endpoint unreachable**: Check Azure status page. If regional issue, consider failover region.
4. **Document Intelligence errors**: Check document format support, verify API version compatibility.

---

### 2.4 Redis Unavailable (SEV-2)

**Symptoms**: Increased response times, cache miss spikes in App Insights, BFF logs show Redis connection errors.

**Diagnosis** (the cache is Azure Managed Redis, so the older `az redis` commands do not find it):
```bash
# 1. Check Redis status
az resource show --subscription "$sub" --resource-group "$rg" --name "sprk-$customerId-prod-redis" --resource-type "Microsoft.Cache/redisEnterprise" --query "{provisioningState:properties.provisioningState,resourceState:properties.resourceState}" -o json

# 2. See which Redis metrics exist, then query the ones you need
redisId=$(az resource show --subscription "$sub" --resource-group "$rg" --name "sprk-$customerId-prod-redis" --resource-type "Microsoft.Cache/redisEnterprise" --query id -o tsv)
az monitor metrics list-definitions --resource "$redisId" --query "[].name.value" -o tsv
```

> 🔴 **Never set `Redis__Enabled=false` on a customer environment.** This guide used to recommend it as an emergency
> measure. Outside Development and Testing the BFF **refuses to start** without Redis (`CacheModule.cs`), so that change
> turns a slow API into an API that is down.

**Resolution**:
1. If the state is not healthy: check Azure Status and open a support ticket.
2. If Redis is healthy but the BFF cannot sign in: access keys are disabled, so check that the customer's managed identity (`mi-spaarke-{customerId}-prod`) still has its access policy assignment on the Redis database.
3. If memory pressure: review TTL settings.

---

### 2.5 Service Bus Errors (SEV-2)

**Symptoms**: Document processing jobs not completing, queue messages accumulating, BFF logs show Service Bus connection errors.

**Diagnosis**:
```bash
# 1. Check Service Bus namespace status
az servicebus namespace show --subscription "$sub" --resource-group "$rg" --name "spaarke-$customerId-prod-sbus" --query "{status:status,sku:sku.name}" -o json

# 2. Check waiting and failed (dead-letter) messages of every queue
az servicebus queue list --subscription "$sub" --resource-group "$rg" --namespace-name "spaarke-$customerId-prod-sbus" --query "[].{queue:name,active:countDetails.activeMessageCount,deadLetter:countDetails.deadLetterMessageCount}" -o table
```

**Resolution**:
1. **Dead-letter accumulation**: Investigate failed messages, fix processing errors, replay from dead-letter queue.
2. **Queue not draining**: Check if BFF API background worker is running (`/healthz` should report worker health).
3. **Namespace unreachable**: Check Azure status, verify managed identity has access.

---

### 2.6 Key Vault Access Failures (SEV-1)

**Symptoms**: BFF API fails to start, App Insights shows Key Vault reference resolution errors, secrets return empty.

**Diagnosis**:
```bash
# 1. Check Key Vault status
az keyvault show --subscription "$sub" --name "$kv" --query "{vaultUri:properties.vaultUri,provisioningState:properties.provisioningState}" -o json

# 2. List secrets (verify they exist)
az keyvault secret list --subscription "$sub" --vault-name "$kv" --query "[].{name:name,enabled:attributes.enabled}" -o table

# 3. Verify managed identity has access
az role assignment list --scope "/subscriptions/$sub/resourceGroups/$rg/providers/Microsoft.KeyVault/vaults/$kv" --query "[?principalType=='ServicePrincipal'].{principal:principalName,role:roleDefinitionName}" -o table
```

**Resolution**:
1. **Secret deleted or disabled**: Read `.claude/constraints/provisioning.md` ("KV credential lifecycle") first, then recover it from soft-delete. Never re-create a client secret (Section 2.2).
2. **RBAC changed**: Re-grant "Key Vault Secrets User" role to the customer's managed identity.
3. **Key Vault in recovery mode**: Wait for recovery or contact Azure support.

Both App Service slots use the same user-assigned identity, `mi-spaarke-{customerId}-prod`. If secrets resolve on one slot
only, check `keyVaultReferenceIdentity` on the other
([customer deployment guide](./SPAARKE-CUSTOMER-DEPLOYMENT-GUIDE.md), §12.6).

---

### 2.7 SSL/Domain Issues (SEV-2)

**Symptoms**: Users see certificate warnings, the API host does not resolve, HTTPS handshake failures.

Customer APIs use the Azure host name `sprk-{customerId}-prod-api.azurewebsites.net`, whose certificate and DNS Azure
manages. The former `api.spaarke.com` no longer exists. A client that still calls it has a wrong address: correct the
Dataverse environment variable `sprk_BffApiBaseUrl`.

**Diagnosis**:
```bash
# 1. List the host names bound to the app
az webapp config hostname list --subscription "$sub" --resource-group "$rg" --webapp-name "$app" -o table

# 2. Test DNS resolution
nslookup "$app.azurewebsites.net"

# 3. Test the certificate
curl -vI "$api" 2>&1 | grep -E "SSL|issuer|expire"
```

**Resolution**:
1. **Host does not resolve**: the app was deleted or renamed; check it with Section 2.1.
2. **Certificate or DNS fault on `azurewebsites.net`**: an Azure platform problem; check Azure Status and open a support ticket.

---

### 2.8 SharePoint Embedded (SPE) Errors (SEV-2)

**Symptoms**: Document uploads fail, file listing returns errors, container operations time out.

**Diagnosis**:
```bash
# 1. Check SPE endpoint through BFF
#    NOTE (2026-08-24, auth-v4 task 031): do NOT probe /api/containers.
#    That endpoint returns 403 to EVERY caller, always — it is a collection route
#    guarded by a per-resource policy, so authorization fails before any SPE call
#    is made. A 403 there tells you nothing about SPE health and will send you
#    chasing an auth problem that does not exist.
curl -s -o /dev/null -w "%{http_code}" "$api/healthz"              # liveness
curl -s -o /dev/null -w "%{http_code}" "$api/api/spe/containers"  # real SPE path (expect 401 unauthenticated, not 403)

# 2. Verify BFF API app registration has Graph permissions
#    <app id> = the Key Vault secret BFF-API-ClientId of this customer
az ad app show --id "<app id>" --query "requiredResourceAccess" -o json

# 3. Check BFF logs for Graph API errors
az webapp log tail --subscription "$sub" --resource-group "$rg" --name "$app" | grep -E "Graph|SPE|Container"
```

**Resolution**:
1. **Token acquisition failure**: The BFF signs in with a federated credential, not a client secret: follow Section 2.2, step 4.
2. **Permission changes**: Re-consent Graph API permissions for the BFF API app registration.
3. **SPE service outage**: Check Microsoft 365 Service Health for SharePoint incidents.

---

## 3. Rollback Procedures

### 3.1 BFF API Rollback via Slot Swap

After each deployment the previous version stays in the staging slot, so swapping back restores it in seconds.

🔴 **First follow step 3 of the [BFF emergency procedure](../procedures/bff-deploy-emergency.md#procedure).** It needs the
owner's approval, and some builds must not be followed by an older one once they have stored data. If going back is not
allowed, ship a fix instead. Going back has not been rehearsed on a live customer environment.

```bash
# Swap staging (previous version) back to production
az webapp deployment slot swap --subscription "$sub" --resource-group "$rg" --name "$app" --slot staging --target-slot production

# Verify production health after rollback
curl "$api/healthz"
curl "$api/ping"
```

Then re-check the Key Vault reference identity on both slots
([customer deployment guide](./SPAARKE-CUSTOMER-DEPLOYMENT-GUIDE.md), §12.6) and validate the environment:
```powershell
.\scripts\Validate-DeployedEnvironment.ps1 -DataverseUrl "https://spaarke-<customerId>.crm.dynamics.com"
```

---

### 3.2 Dataverse Solution Rollback

🔴 **Do not uninstall a solution or import an older version in a customer environment.** Uninstalling deletes its tables
**with their data**, and SpaarkeMaster is never downgraded (ADR-027 §3–§4).

Roll forward instead: fix the content in dev, publish a higher version and import it with an upgrade run. Steps:
[production release procedure](../procedures/production-release.md#dataverse-solution-rollback) and
[solution release process](../procedures/SPAARKE-SOLUTION-RELEASE-PROCESS.md).

```bash
# See which versions are installed (reads only). First check that "pac org who" prints this customer's URL
pac org who
pac solution list
```

---

### 3.3 Infrastructure Rollback (Bicep)

Azure resource changes via Bicep are harder to roll back. Prevention is the best strategy.

A customer's resources come from `infrastructure/bicep/customer.bicep`, which the provisioning control plane deploys. Do
not deploy that template by hand during an incident.

**If an infrastructure change causes issues**:
1. Correct the template on `master` and start an upgrade run for the customer (`/provision-environment`).
2. For a single App Service setting: with the owner's approval, use `az webapp config appsettings set` to restore the previous value. If the template or the provisioning run writes that setting, correct it there too, or the next run sets it back. Other settings are kept.
3. For networking changes: May require manual Azure Portal intervention.

---

## 4. Escalation Paths

### Contact Matrix

| Role | Contact | Availability | Escalation Channel |
|------|---------|-------------|-------------------|
| On-call Engineer | (Assigned weekly) | 24/7 | PagerDuty / Phone |
| Engineering Lead | Ralph Schroeder | Business hours + SEV-1 | Slack / Teams / Phone |
| Azure Admin | Ralph Schroeder | Business hours | Slack / Teams |
| Dataverse Admin | Ralph Schroeder | Business hours | Slack / Teams |

### Escalation Timeline

| Time Since Detection | Action |
|---------------------|--------|
| 0 min | On-call engineer acknowledges alert |
| 15 min (SEV-1) | If not resolved, escalate to Engineering Lead |
| 30 min (SEV-1) | If not resolved, begin customer communication |
| 1 hour (SEV-1) | Open Azure support ticket if Azure-related |
| 4 hours (SEV-2) | Escalate to Engineering Lead if no progress |

### External Escalation

| Issue Type | Escalation Target | How |
|-----------|-------------------|-----|
| Azure platform issues | Microsoft Azure Support | [Azure Portal](https://portal.azure.com) > Support + Troubleshooting |
| Dataverse / Power Platform | Microsoft Support | [Power Platform Admin Center](https://admin.powerplatform.microsoft.com) |
| SharePoint Embedded | Microsoft Graph Support | Azure Support ticket (category: Microsoft Graph) |
| DNS / Domain | Domain registrar | Registrar admin portal |

---

## 5. Communication Templates

### 5.1 Initial Incident Notification (Internal)

```
INCIDENT ALERT - SEV-{LEVEL}

Service: {Service Name}
Impact: {Brief description of user impact}
Detected: {Timestamp}
Status: Investigating

Initial observations:
- {What we see}
- {What we've checked so far}

Next steps:
- {What we're doing now}

Incident Commander: {Name}
Updates every: {15 min for SEV-1, 30 min for SEV-2}
```

### 5.2 Customer-Facing Status Update

```
Subject: [Spaarke] Service Disruption - {Brief Description}

We are currently experiencing {brief description of the issue}.

Impact: {What features are affected}
Status: {Investigating / Identified / Monitoring / Resolved}

We are actively working to resolve this and will provide updates every {30 minutes}.

If you have questions, please contact {support channel}.

Last updated: {Timestamp}
```

### 5.3 Incident Resolution Notification

```
Subject: [Spaarke] RESOLVED - {Brief Description}

The issue affecting {service} has been resolved.

Duration: {Start time} to {End time} ({total duration})
Root Cause: {Brief root cause}
Resolution: {What was done to fix it}

We will conduct a post-incident review and share findings.

Apologies for any inconvenience.
```

---

## 6. Diagnostic Tools and Commands

### Quick Health Check

```powershell
# Dataverse settings, API health, CORS and leftover dev values of one customer environment
.\scripts\Validate-DeployedEnvironment.ps1 -DataverseUrl "https://spaarke-<customerId>.crm.dynamics.com"
```

Do not use `Test-Deployment.ps1 -Environment prod`: its production settings still name the deleted shared stack.

### Log Access

```bash
# Stream live BFF API logs
az webapp log tail --subscription "$sub" --resource-group "$rg" --name "$app"

# Stream staging slot logs
az webapp log tail --subscription "$sub" --resource-group "$rg" --name "$app" --slot staging

# Download log files
az webapp log download --subscription "$sub" --resource-group "$rg" --name "$app" --log-file logs.zip
```

### App Insights Queries (KQL)

```kql
// Recent exceptions (last 1 hour)
exceptions
| where timestamp > ago(1h)
| summarize count() by type, outerMessage
| order by count_ desc

// Failed requests by endpoint
requests
| where timestamp > ago(1h) and success == false
| summarize count() by name, resultCode
| order by count_ desc

// Slow requests (>2 seconds)
requests
| where timestamp > ago(1h) and duration > 2000
| summarize avg(duration), count() by name
| order by avg_duration desc

// Dependency failures (external service calls)
dependencies
| where timestamp > ago(1h) and success == false
| summarize count() by type, target, resultCode
| order by count_ desc
```

---

## 7. Post-Incident Review Process

After every SEV-1 or SEV-2 incident, conduct a blameless post-incident review within 48 hours.

### Review Template

```
## Post-Incident Review

**Incident ID**: INC-{YYYY-MM-DD}-{NN}
**Date**: {Date}
**Severity**: SEV-{Level}
**Duration**: {Start} to {End}
**Impact**: {Number of users/customers affected, features degraded}

### Timeline
| Time | Event |
|------|-------|
| {Time} | {What happened} |

### Root Cause
{Detailed root cause analysis}

### Resolution
{What was done to resolve the incident}

### What Went Well
- {Things that worked during response}

### What Could Be Improved
- {Process gaps, missing tooling, slow detection}

### Action Items
| Item | Owner | Due Date | Status |
|------|-------|----------|--------|
| {Action} | {Name} | {Date} | Open |
```

### Review Participants
- Incident Commander
- On-call engineer who responded
- Engineering Lead
- Any engineers involved in resolution
- (Optional) Customer Success if customer-impacting

---

## 8. Production Environment Reference

Customer environments, one per customer (source: `infrastructure/bicep/customer.bicep`; full list:
[naming convention](../architecture/AZURE-RESOURCE-NAMING-CONVENTION.md#per-customer-resources)).

### Resource Quick Reference

| Resource | Name | Example (`acme`) |
|----------|------|------------------|
| Resource group | `rg-spaarke-{customerId}-prod` | `rg-spaarke-acme-prod` |
| App Service | `sprk-{customerId}-prod-api` | `sprk-acme-prod-api` |
| Staging Slot | `sprk-{customerId}-prod-api/staging` | `sprk-acme-prod-api/staging` |
| Key Vault | `sprk-{customerId}-prod-kv` | `sprk-acme-prod-kv` |
| Azure OpenAI | `sprk-{customerId}-prod-openai` | `sprk-acme-prod-openai` |
| AI Search | `sprk-{customerId}-prod-search` | `sprk-acme-prod-search` |
| Document Intelligence | `sprk-{customerId}-prod-docintel` | `sprk-acme-prod-docintel` |
| Redis (Azure Managed Redis) | `sprk-{customerId}-prod-redis` | `sprk-acme-prod-redis` |
| Service Bus | `spaarke-{customerId}-prod-sbus` | `spaarke-acme-prod-sbus` |
| App Insights | `sprk-{customerId}-prod-insights` | `sprk-acme-prod-insights` |
| Managed identity (both slots) | `mi-spaarke-{customerId}-prod` | `mi-spaarke-acme-prod` |

The former shared stack (`rg-spaarke-platform-prod`) was deleted on 2026-08-31:
[decommission record](../assessments/azure-prod-stack-decommission-2026-08-31.md).

### Key URLs

| Service | URL |
|---------|-----|
| Customer API | `https://sprk-{customerId}-prod-api.azurewebsites.net` |
| Health Check | `https://sprk-{customerId}-prod-api.azurewebsites.net/healthz` |
| Staging Slot | `https://sprk-{customerId}-prod-api-staging.azurewebsites.net` |
| Azure Portal | `https://portal.azure.com` |
| App Insights | Azure Portal > `rg-spaarke-{customerId}-prod` > `sprk-{customerId}-prod-insights` |

### Entra ID App Registrations

Each customer has its own BFF app registration. Its app id is the Key Vault secret `BFF-API-ClientId` in the customer's
vault. The BFF signs in with a federated credential issued to the customer's managed identity; there is no client secret.
