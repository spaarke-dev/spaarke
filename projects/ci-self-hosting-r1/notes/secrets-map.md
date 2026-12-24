# Secrets map: who reads each GitHub secret, and where it should live

> Task 023 · spec FR-11 · design section 3 · read on 2026-12-23. Names only; no value belongs in this file.
> **No secret has been moved.** Section 4 is the owner's step list. Task 040 step 1 checks its result.

**Rule:** a deploy secret is an environment secret, and only a job that declares that `environment:` reads it. The CI tiers receive no secret.

## 1. The 11 repository secrets

All 11 are at repository level today. No environment holds a secret, and there are no Dependabot secrets.

| Secret | Read by (workflow: job) | Job's environment | Target |
|---|---|---|---|
| `AZURE_CLIENT_ID` | Section 2 | Section 2 | Repository level (recommended; section 3) |
| `AZURE_TENANT_ID` | Section 2, and `deploy-external-spa.yml`: `build_and_deploy` (prod steps) | Section 2; `external-spa-prod` | Repository level (recommended; section 3) |
| `AZURE_SUBSCRIPTION_ID` | Section 2 | Section 2 | Repository level (recommended; section 3) |
| `AZURE_STATIC_WEB_APPS_API_TOKEN` | `deploy-office-addins.yml`: `build_and_deploy` | **None. Must declare `dev` first** (section 4, step 2) | `dev` |
| `AZURE_SWA_TOKEN_EXTERNAL_SPA_DEV` | `deploy-external-spa.yml`: `build_and_deploy` (dev step) | `external-spa-dev` | `external-spa-dev` |
| `DEV_APP_NAME` | `deploy-promote.yml`: `deploy-dev` | `dev` | `dev` |
| `STAGING_APP_NAME` | `deploy-promote.yml`: `deploy-staging` | `staging` | `staging` |
| `PROD_APP_NAME` | `deploy-promote.yml`: `deploy-prod` | `production` | `production` |
| `GH_TOKEN_PROJECT` | No workflow | — | Delete |
| `CRITICAL_ALERTS_EMAIL` | No workflow; the runner deployment asks for the same address (task 034) | — | Keep until the runners are deployed |
| `PERFORMANCE_ALERTS_EMAIL` | No workflow | — | Delete |

Names that workflows read but that do not exist, so they are empty today:

- `SPAARKE_DATAVERSE_PROD_URL` (`deploy-spaarke-ai.yml`: `deploy-production`). Do not create it yet: `prod-window-owner-steps.md` section 5. If it is ever created, it goes in `production`.
- `NIGHTLY_GRAPH_READER_CLIENT_ID`, `NIGHTLY_AZURE_TENANT_ID`, `NIGHTLY_SUBSCRIPTION_ID`, `NIGHTLY_UAMI_SP_OBJECT_ID` (`nightly-health.yml`: `graph-app-role-parity`). The job skips itself with a notice. Its comment says to create them as repository secrets; they are identifiers, so the exception of section 3 can cover them.

`GITHUB_TOKEN` is not in the table: GitHub creates it for each job.

## 2. Readers of the three `AZURE_*` identifiers

| Workflow | Job | Environment |
|---|---|---|
| `build-intake-engine-image.yml` | `build-scan-push` (sign-in skipped on pull requests) | None |
| `build-provisioning-sidecar.yml` | `build-scan-push` (sign-in skipped on pull requests) | None |
| `publish-bff-artifact.yml` | `build-and-publish` (sign-in only when publishing) | None |
| `publish-dataverse-solutions-manifest.yml` | `pack-and-publish` (sign-in only when publishing) | None |
| `publish-provisioning-arm-artifacts.yml` | `compile-and-publish` | None |
| `deploy-spaarke-ai.yml` | `deploy-dev` / `deploy-production` | `dev` / `production` |
| `deploy-bff-api.yml` | `deploy-staging`, `swap-production`, `rollback` | `production` |
| `deploy-promote.yml` | `deploy-dev` / `deploy-staging` / `deploy-prod`, through the workflow-level `env:` block | `dev` / `staging` / `production` |

In the `production` jobs, `PROD_DEPLOY_CLIENT_ID` and `PROD_DEPLOY_SUBSCRIPTION_ID` replace two of the three once task 026's variables are set.

### Why the CI tiers need none

- No expression in `ci-router.yml`, `ci-tier1-blocking.yml` or `ci-tier2-advisory.yml` uses the `secrets` context (dotted, indexed or whole), at workflow, job or step level. They call no other workflow and no local composite action. The one local action, `quality-alert`, is used elsewhere and takes only `github.token`.
- Live evidence from before this change: a run started by Dependabot gets no Actions secrets, and the Router was green on such runs (36466610855, 37287933996), with Tier 1 and Tier 2 jobs executed. Their diffs skipped the unit tests, lint and smoke jobs, so for those only the first point applies.
- If a tier job ever needs a secret, declare it under `on.workflow_call.secrets` with `required: true`. An undeclared name is an empty string without an error, and a check that treats "empty" as "skip" would then pass without checking.

## 3. Owner decision: the three `AZURE_*` identifiers

They identify an app, a tenant and a subscription. They let nobody sign in: Azure also needs a token from GitHub whose subject it trusts.

| Option | What it takes |
|---|---|
| **A. Keep them at repository level (recommended)** | Nothing. Record the choice in `decisions.md`; task 040 accepts it as the exception |
| B. Move them too | A new environment for the five build and publish jobs, a federated credential for `environment:<name>`, and an `environment:` key on those jobs. Four of the five also run on pull requests, so each would first have to be split into a build job and a publish job. Also copies in `dev`, `staging`, `production` and (tenant only) `external-spa-prod`, and `deploy-promote.yml` reading them in its jobs instead of its workflow-level `env:` |

## 4. Owner steps, in order

Run in PowerShell 7, signed in with `gh auth login` and `az login`. Do one secret at a time. If a check fails, stop: the repository copy is still there until step 6, so deploys keep working.

These workflows have no dry run. Steps 5 and 6 are real deploys **to dev**, so ask the release coordinator to run them. Never start a production or staging run to test a name.

### Step 1: merge the CI change

Merge this task's pull request. Check: `Router` is green on that pull request with Tier 1 and Tier 2 executed.

### Step 2: the Office add-ins job declares its environment

In `deploy-office-addins.yml`, under `jobs.build_and_deploy`, below `name:`, add `environment: dev`. It is a workflow change for a pull request, not a setting. It is safe before the secret moves, because the job still finds the repository copy.

Check: the deploy that the merge starts is green, and its run page shows the environment `dev`. Older branches without this line cannot deploy the add-ins after step 6; they merge master first.

### Step 3: the environments' own rules

An environment that holds a token admits only the refs that deploy to it. The settings are in the task 023 hand-over. Do them before step 4.

### Step 4: add the environment copies

The two tokens go from Azure to GitHub without being shown:

```powershell
function Copy-SwaToken($Site, $Group, $Secret, $Environment) {
  $token = az staticwebapp secrets list -n $Site -g $Group --query properties.apiKey -o tsv
  if (-not $token) { throw "No token read for $Site" }   # never store an empty secret
  $token | gh secret set $Secret --env $Environment
}
Copy-SwaToken swa-spaarke-external-spa-dev rg-spaarke-dev             AZURE_SWA_TOKEN_EXTERNAL_SPA_DEV external-spa-dev
Copy-SwaToken spaarke-office-addins        spe-infrastructure-westus2 AZURE_STATIC_WEB_APPS_API_TOKEN  dev
```

The three names: each command asks for the value. GitHub does not show the stored one, so take the App Service name from Azure (`az webapp list --query "[].name" -o tsv`). `.github/ENVIRONMENTS.md` still names an old dev app.

```powershell
gh secret set DEV_APP_NAME     --env dev
gh secret set STAGING_APP_NAME --env staging
gh secret set PROD_APP_NAME    --env production
```

If `deploy-promote.yml` is no longer used for dev and staging (`prod-window-owner-steps.md` step 9), skip those two names here and only delete them in step 6.

Check: each name is listed.

```powershell
'dev','external-spa-dev','staging','production' | ForEach-Object { "== $_"; gh secret list --env $_ }
```

### Step 5: prove that the environment copies work

An environment secret takes precedence over a repository secret of the same name, so a green deploy now used the environment copy.

```powershell
gh workflow run deploy-office-addins.yml --ref master
gh workflow run deploy-external-spa.yml  --ref external-spa-dev-<sha> -f environment=dev   # the tag of the build now on dev
```

Check: both runs are green, and both dev sites open. For the three names the check is step 4's list: `deploy-promote.yml` cannot be tried without a deploy, and an empty name stops it at the deploy step.

### Step 6: delete the repository copies

```powershell
gh secret delete AZURE_SWA_TOKEN_EXTERNAL_SPA_DEV
gh secret delete AZURE_STATIC_WEB_APPS_API_TOKEN
gh secret delete DEV_APP_NAME
gh secret delete STAGING_APP_NAME
gh secret delete PROD_APP_NAME
```

Check: run step 5 again; both green. To undo one, run its step 4 command without `--env` (for a token: without `--env $Environment`).

### Step 7: new keys for the two dev sites

Afterwards only the environment copies work. Between the two commands a deploy of that site fails; nothing else is affected.

```powershell
az staticwebapp secrets reset-api-key -n swa-spaarke-external-spa-dev -g rg-spaarke-dev -o none
Copy-SwaToken swa-spaarke-external-spa-dev rg-spaarke-dev AZURE_SWA_TOKEN_EXTERNAL_SPA_DEV external-spa-dev
az staticwebapp secrets reset-api-key -n spaarke-office-addins -g spe-infrastructure-westus2 -o none
Copy-SwaToken spaarke-office-addins spe-infrastructure-westus2 AZURE_STATIC_WEB_APPS_API_TOKEN dev
```

Check: run step 5 again; both green. A deploy from a local machine reads the new key first.

### Step 8: delete the two secrets nobody reads

First confirm that nothing outside this repository's workflows depends on them. For `GH_TOKEN_PROJECT`, also revoke the token where it was issued: deleting the GitHub secret does not end the token.

```powershell
gh secret delete GH_TOKEN_PROJECT
gh secret delete PERFORMANCE_ALERTS_EMAIL
```

Check: the next scheduled and master runs are as green as before.

### Step 9: read back

```powershell
gh api repos/spaarke-dev/spaarke/actions/secrets --jq '.secrets[].name'
```

Expected with option A: exactly `AZURE_CLIENT_ID`, `AZURE_SUBSCRIPTION_ID`, `AZURE_TENANT_ID` and, for now, `CRITICAL_ALERTS_EMAIL`. Record option A or B in `decisions.md`.

## 5. Negative proof (needs a push; not run)

On a scratch branch, add this job to `ci-tier1-blocking.yml`, open a **ready** pull request, read the log, then close the pull request and delete the branch. It prints no value.

```yaml
  secret-probe:
    runs-on: ubuntu-latest
    steps:
      - env:
          PROBE: ${{ secrets.AZURE_CLIENT_ID }}
        run: if [ -n "$PROBE" ]; then echo "::error::a deploy secret reached CI"; exit 1; else echo "empty, as expected"; fi
```

Run it while `AZURE_CLIENT_ID` is still a repository secret; otherwise an empty value proves nothing.

## 6. Text for `docs/guides/GITHUB-ACTIONS-AZURE-OIDC-SETUP.md`

To add after section 2.1:

```markdown
### 2.2 Where each secret lives

- **A deploy secret is an environment secret.** Add it with `gh secret set NAME --env ENVIRONMENT`, never at repository level. Only a job that declares that `environment:` can read it; in any other job it is an empty string, without an error.
- **The CI tiers receive no secret.** `ci-router.yml` passes none to `ci-tier1-blocking.yml` and `ci-tier2-advisory.yml`. If a tier job ever needs one, pass it by name and declare it in the tier with `required: true`.
- **Exception:** `AZURE_CLIENT_ID`, `AZURE_TENANT_ID` and `AZURE_SUBSCRIPTION_ID` stay at repository level. They are identifiers, not credentials, and the build and publish workflows that sign in with the `master` subject declare no environment.

Which workflow reads which secret: `projects/ci-self-hosting-r1/notes/secrets-map.md`.
```

Use the exception only if the owner chooses option A (section 3).
