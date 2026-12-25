# GitHub Actions → Azure OIDC Setup

> **Created**: 2026-08-27 · **Last updated**: 2026-12-23 (production identities, section 2.1; where secrets live, section 2.2)
> **Applies to**: every workflow in `.github/workflows/` that calls `azure/login@v2`
> **Symptom this fixes**: `AADSTS700213: No matching federated identity record found for presented assertion subject 'repo:spaarke-dev/spaarke:...'`

---

## 1. What the error means

Spaarke's deploy workflows store **no Azure password**. Instead, GitHub mints a short-lived signed token that asserts:

> *"I am the repository `spaarke-dev/spaarke`, running on branch `master`."*

Azure accepts that token only if the **exact sentence** has been pre-registered on the app registration as a **federated identity credential** (FIC). The subject string in the error is the sentence GitHub presented; `AADSTS700213` means Azure had no matching entry.

**Nothing is broken or expired when you see this.** The entry was never created. This is first-time setup.

> **Verified 2026-08-27**: no workflow in this repository had ever successfully authenticated to Azure via OIDC. `deploy-infrastructure` showed 4/4 green runs, but its `azure/login` steps sit in jobs that are skipped on push — only "Validate Bicep" actually ran. Do not read a green deploy workflow as evidence that OIDC works.
>
> *(Since task 249, 2026-10-02, `deploy-infrastructure.yml` — now "Validate Bicep Infrastructure" — has no `azure/login` step at all: it only lints and compiles Bicep. It no longer needs any federated credential.)*

---

## 2. The four subjects you need

GitHub's assertion changes depending on **how the job runs**. A job that declares `environment:` asserts `environment:NAME` — *not* the branch. So one credential is not enough.

| Subject | Needed by |
|---|---|
| `repo:spaarke-dev/spaarke:ref:refs/heads/master` | `publish-provisioning-arm-artifacts`, `build-provisioning-sidecar`, `publish-dataverse-solutions-manifest` |
| `repo:spaarke-dev/spaarke:environment:dev` | `deploy-spaarke-ai` |
| `repo:spaarke-dev/spaarke:environment:staging` | `deploy-promote` (target `staging`) |
| `repo:spaarke-dev/spaarke:environment:production` | `deploy-bff-api`, `deploy-promote` (target `production`), `deploy-spaarke-ai` (production). **Moves to its own identity: section 2.1** |

Only the first unblocks the currently-red workflow. **The rest will fail identically the first time they actually run** — create all four now rather than rediscovering this three more times.

> **Never add `repo:spaarke-dev/spaarke:pull_request` (removed 2026-10-08, #1446).** No workflow signs in to Azure on a pull request (`build-provisioning-sidecar`, `publish-dataverse-solutions-manifest` skip `azure/login` there). With that subject trusted, any same-repo pull request could edit a workflow and sign in as this app with all of its Azure roles before review. Credential `gh-pull_request` was deleted from the app on 2026-10-08.

### 2.1 Production signs in with its own identities (deploy window)

Added 2026-12-23 (`ci-self-hosting-r1` task 026). GitHub's required reviewer and wait timer are not available for a private repository on a personal account, so the production gate moves to Azure:

| GitHub environment | Its only trusted subject | Role, only while a window is open | Environment variables |
|---|---|---|---|
| `production` | `repo:spaarke-dev/spaarke:environment:production` | `Website Contributor` on the production resource group | `PROD_DEPLOY_CLIENT_ID`, `PROD_DEPLOY_SUBSCRIPTION_ID` |
| `external-spa-prod` | `repo:spaarke-dev/spaarke:environment:external-spa-prod` | `Key Vault Secrets User` on the one secret that holds the Static Web Apps token | `PROD_DEPLOY_CLIENT_ID`, `PROD_DEPLOY_KEY_VAULT`, `PROD_DEPLOY_SWA_TOKEN_SECRET` |

Rules for both identities:

- One federated credential each. No client secret and no certificate, on the app registration or on its service principal, and no standing role. The window script refuses to run if it finds another trusted subject or a stored credential.
- Only `scripts/deploy/Open-ProdDeployWindow.ps1` grants the role, and it removes it again. Use: [`production-release.md`](../procedures/production-release.md#production-deploy-window-github-workflows).
- `PROD_DEPLOY_CLIENT_ID` in the `production` environment is the switch. While it is unset, the production jobs sign in with the shared app as before.
- Any job that writes to a production resource declares `environment: production`, a staging slot of a production App Service and a rollback included. A job with no `environment:` presents the `master` subject and signs in as the shared app.
- The gate holds only while the shared app, and every other identity that trusts this repository, has no way to write to production. When you add a role or a federated credential anywhere, check that first.

Setup steps: `projects/ci-self-hosting-r1/notes/prod-window-owner-steps.md`.

### 2.2 Where each secret lives

- **A deploy secret is an environment secret.** Add it with `gh secret set NAME --env ENVIRONMENT`, never at repository level. Only a job that declares that `environment:` can read it; in any other job it is an empty string, without an error.
- **The CI tiers receive no secret.** `ci-router.yml` passes none to `ci-tier1-blocking.yml` and `ci-tier2-advisory.yml`. If a tier job ever needs one, pass it by name and declare it in the tier with `required: true`.
- **Exception:** `AZURE_CLIENT_ID`, `AZURE_TENANT_ID` and `AZURE_SUBSCRIPTION_ID` stay at repository level. They are identifiers, not credentials, and the build and publish workflows that sign in with the `master` subject declare no environment.

Which workflow reads which secret: `projects/ci-self-hosting-r1/notes/secrets-map.md`.

---

## 3. Step 1 — identify the app registration

`AZURE_CLIENT_ID` is a write-only GitHub secret; it cannot be read back from the UI or the API.

**As of 2026-08-27 the app is `github-actions-spe-infrastructure`, appId `8c85a481-f3a0-46de-b84e-3ede8a4d60c3`** — verified via the sign-in-log method below, and corroborated by it already holding the three `environment:*` credentials and `Contributor` on subscription `484bc857-3802-427f-9ea5-ca47b43db0f0`.

> **Correction (2026-08-27)**: this section previously said to look for an app "named `spaarke-*`". That is wrong and actively misleading — the deployment app's name does **not** begin with `spaarke`, so an `az ad app list --filter "startswith(displayName,'spaarke')"` sweep returns 14 apps and silently excludes the right one.

### Identify it empirically (do not eyeball the list)

The failed exchange is recorded in the Entra sign-in logs, which name the app that presented the assertion. This is evidence, not inference:

```bash
az rest --method GET --url \
  "https://graph.microsoft.com/beta/auditLogs/signIns?\$filter=signInEventTypes/any(t:%20t%20eq%20'servicePrincipal')&\$top=20" \
  -o json | grep -iE "appDisplayName|appId|errorCode"
```

Look for the entry with `"errorCode": 700213` whose timestamp matches the failed workflow run. Its `appId` is the value in `AZURE_CLIENT_ID`.

Corroborate before writing — the right app should already have `Contributor` (or equivalent) on the target subscription:

```bash
az role assignment list --assignee "$APP_ID" --all -o table
```

If you cannot confirm the match, do not guess — adding credentials to the wrong app leaves the original error unchanged and adds a misleading entry to a second app.

---

## 4. Step 2 — create the credentials

> **Check what already exists first (added 2026-08-27).** Three of the subjects were already present when this guide was first written, so the loop below as originally published would attempt to recreate them and error partway:
>
> ```bash
> az ad app federated-credential list --id "$APP_ID" --query "[].subject" -o tsv
> ```
>
> As of 2026-08-27 the app holds `environment:dev`, `environment:staging`, `environment:production`, and is missing **only** `ref:refs/heads/master` (the cause of the live `AADSTS700213`). The loop below skips subjects that already exist, so it is safe to run whole.

### Option A — Azure CLI (idempotent; skips existing)

```bash
APP_ID="<Application (client) ID from Step 1>"

EXISTING=$(az ad app federated-credential list --id "$APP_ID" --query "[].subject" -o tsv)

for SUB in "ref:refs/heads/master" \
           "environment:dev" "environment:staging" "environment:production"; do
  if grep -qx "repo:spaarke-dev/spaarke:$SUB" <<<"$EXISTING"; then
    echo "skip (exists): $SUB"; continue
  fi
  NAME="gh-$(echo "$SUB" | tr ':/' '--')"
  az ad app federated-credential create --id "$APP_ID" --parameters "{
    \"name\": \"$NAME\",
    \"issuer\": \"https://token.actions.githubusercontent.com\",
    \"subject\": \"repo:spaarke-dev/spaarke:$SUB\",
    \"audiences\": [\"api://AzureADTokenExchange\"]
  }"
done
```

`issuer` and `audiences` are fixed protocol values. **Do not change them** — a mismatch produces the same `AADSTS700213` with no additional diagnostic.

### Option B — Portal

App registration → **Certificates & secrets** → **Federated credentials** → **Add credential** → scenario **GitHub Actions deploying Azure resources**.

- Organization: `spaarke-dev`
- Repository: `spaarke`
- Entity type: **Branch** (`master`), then repeat for **Environment** (`dev`, `staging`, `production`)

---

## 5. Step 3 — verify

```bash
az ad app federated-credential list --id "$APP_ID" -o table
```

Then re-run the failed workflow: **Actions → Publish Provisioning ARM Artifacts → Run workflow**. The `Azure login (OIDC)` step should now succeed.

---

## 6. Authentication is not authorization

The FIC lets the workflow **prove who it is**. It grants **no permissions**. Each workflow also needs an RBAC role on whatever it touches:

| Workflow | Needs |
|---|---|
| `publish-provisioning-arm-artifacts` | `Storage Blob Data Contributor` on the account in `PROVISIONING_ARTIFACTS_STORAGE_ACCOUNT` |
| `publish-dataverse-solutions-manifest` | same storage account |
| `build-provisioning-sidecar` | `AcrPush` on the registry in `SIDECAR_ACR_LOGIN_SERVER` |
| `deploy-bff-api`, `deploy-promote` (production) | `Website Contributor` on the target resource group, granted by the deploy window only (section 2.1) |
| `deploy-spaarke-ai` | No Azure role on a target: it needs an application user in the target Dataverse environment |

A production job without an open deploy window fails at the login itself, with `No subscriptions found`: its identity has no role anywhere (section 2.1). That is the gate working, not a broken credential.

**If login succeeds and the next step returns 403, that is the RBAC gap — not a regression in this setup.** The two failure modes look similar in the log and are commonly conflated.

---

## 7. Related

- Tenant-isolation invariant **I1** (`spec.md` FR-28 / `design.md` §4D): never hardcode a tenant ID. These credentials are tenant-scoped by construction — the app registration lives in exactly one tenant.
- [`ADR-028`](../../.claude/adr/ADR-028-spaarke-auth-architecture.md) — Spaarke auth architecture.
- [`SPAARKE-CUSTOMER-DEPLOYMENT-GUIDE.md`](SPAARKE-CUSTOMER-DEPLOYMENT-GUIDE.md) — the authoritative operator guide for standing up a customer environment.
- Azure docs: [Workload identity federation](https://learn.microsoft.com/entra/workload-id/workload-identity-federation)
