# Production deploy window: owner steps

> Task 026 · design section 4.2, option A · written 2026-12-23. **Nothing here has been run.** Each step is the owner's.
> No secret value belongs in this file. Production resource names are placeholders because the repository is still public.
> A **private list** of further steps exists. It is in the task 026 hand-over to the owner, not in this repository. **Do it first (step 0). The gate is not complete without it.**

## 1. What each production job writes to (to confirm)

| Workflow, job | Writes to | Operation | Gate after these steps |
|---|---|---|---|
| `deploy-bff-api.yml` `deploy-staging` | The production App Service, staging slot | One app setting, zip deploy | Window: `Website Contributor` |
| `deploy-bff-api.yml` `swap-production`, `rollback` | The production App Service | Slot swap | Window: `Website Contributor` |
| `deploy-promote.yml` `deploy-prod` | The App Service named in `PROD_APP_NAME` | Zip deploy | Window: `Website Contributor` |
| `deploy-spaarke-ai.yml` `deploy-production` | A production Dataverse environment (web resource) | Dataverse Web API, **no Azure role involved** | **Not covered** (section 5) |
| `deploy-external-spa.yml`, `environment=prod` | The production Static Web App | Upload with a deployment token | Window: `Key Vault Secrets User` on that one secret |
| `deploy-teams-app.yml`, `environment=prod` | Nothing: it stores a package as a run artifact | — | None needed; not changed |

`deploy-bff-api.yml` names resource group `rg-spaarke-platform-prod`. A read-only check on 2026-12-23 found no group of that name in any subscription the owner's account can see. The workflow cannot deploy until its target names are corrected. Confirm the right target before step 1.

## 2. Order

- Merging the workflow changes is safe at any time. The three App Service and Dataverse workflows use the new identity only once the variable `PROD_DEPLOY_CLIENT_ID` exists in the `production` environment (step 6). Until then they sign in as before.
- While the repository is public, `deploy-staging` and `rollback` in `deploy-bff-api.yml` now also wait for the reviewer and the 5-minute timer. Both waits end when the repository goes private.
- `deploy-promote.yml` to production now needs the input `artifact_sha`, the commit whose build is deployed, from the day of the merge.
- `deploy-promote.yml` can put back a build that is at most 30 days old: GitHub deletes the stored package after that. With an older `artifact_sha` the run stops at the download, before it signs in, and nothing is deployed.
- `deploy-external-spa.yml` for production needs steps 2, 5 and 6 before its first run. It cannot run today either: neither its token nor its variables exist.
- Do step 0 first, then steps 1 to 7 and the proof (section 4), all **before** the repository goes private. Steps 8 to 10 are part of the gate: do them before the switch, or in the same hour.

## 3. Steps

Run in PowerShell 7, signed in with `az login` and `gh auth login`.

### Step 0 — the private list

Do it before everything else. It is short, and it does not depend on the steps below.

### Step 1 — identity for `production` (3 commands)

```powershell
$app = az ad app create --display-name 'github-actions-prod-deploy' --sign-in-audience AzureADMyOrg --query appId -o tsv
az ad sp create --id $app
'{"name":"gh-environment-production","issuer":"https://token.actions.githubusercontent.com","subject":"repo:spaarke-dev/spaarke:environment:production","audiences":["api://AzureADTokenExchange"]}' | Set-Content fic.json
az ad app federated-credential create --id $app --parameters '@fic.json'
```

Create **no** client secret and **no** certificate, and assign **no** role. The window script refuses the identity if the app registration or its service principal has a stored credential, or if it trusts any other subject.

### Step 2 — identity for `external-spa-prod` (3 commands)

The same three commands with display name `github-actions-external-spa-prod-deploy`, credential name `gh-environment-external-spa-prod` and subject `repo:spaarke-dev/spaarke:environment:external-spa-prod`.

### Step 3 — new keys for both production Static Web Apps (2 commands)

A deployment token does not expire, so a gate that starts now should start with new ones. Reset both, the external SPA and the Office add-ins, so that only tokens read from now on work.

```powershell
az staticwebapp secrets reset-api-key -n <production external SPA site>    -g <group> --subscription <sub> -o none
az staticwebapp secrets reset-api-key -n <production Office add-ins site> -g <group> --subscription <sub> -o none
```

No GitHub workflow uses either token today, so no workflow stops working. A local copy does: read the add-ins token again when you next deploy that site by hand (`office-addins-deploy` skill).

### Step 4 — no user name and password on the production web apps (6 commands)

An App Service can accept publishing credentials: a user name and a password that work without any Azure role and do not expire. A window cannot open or close that, so make sure they are off for each production web app and each of its slots. FTP first:

```powershell
$targets = @(
  @{ sub = '<sub>'; group = '<group>'; parent = 'sites/<first production app>' }
  @{ sub = '<sub>'; group = '<group>'; parent = 'sites/<second production app>' }
  @{ sub = '<sub>'; group = '<group>'; parent = 'sites/<second production app>/slots/staging' }
)
foreach ($t in $targets) { foreach ($kind in 'ftp', 'scm') {
  az resource update --subscription $t.sub -g $t.group --namespace Microsoft.Web --resource-type basicPublishingCredentialsPolicies `
    --parent $t.parent --name $kind --set properties.allow=false --query properties.allow
} }   # six times: false
```

A slot added later has its own two switches.

**No current deploy path needs them** (checked in the code on 2026-12-23, not by a deploy):

| Path | Signs in with |
|---|---|
| `scripts/Deploy-BffApi.ps1` | `az webapp deploy` (Azure CLI 2.48.1 or later uses an Entra token when these are off) and Kudu calls with an Entra token |
| `deploy-bff-api.yml` | `az webapp deploy`, as above |
| `deploy-promote.yml` | `azure/webapps-deploy@v2`: an Entra token first; the password only if that fails |
| The provisioning control plane (`KuduZipDeployer.cs`) | Entra token |

What stops: FTP, local Git, Visual Studio before 17.12, and any publish profile someone saved. To check afterwards, run the next normal deploy; to undo, set `properties.allow=true`.

### Step 5 — the Static Web Apps token in Key Vault (1 command)

First read `.claude/constraints/provisioning.md`, "KV credential lifecycle". This is a new secret for a deploy tool, not a copy of either secret that section protects, and it is not part of a customer stamp, so it stays out of the secret catalog.

```powershell
# The value goes from one service to the other and is not shown.
az keyvault secret set --vault-name <production vault> --name <secret name> -o none --value (az staticwebapp secrets list -n <production site> -g <group> --subscription <sub> --query properties.apiKey -o tsv)
```

Never store this token in GitHub.

### Step 6 — the switch: GitHub environment variables (5 commands)

```powershell
gh variable set PROD_DEPLOY_CLIENT_ID       --env production --body <appId of step 1>
gh variable set PROD_DEPLOY_SUBSCRIPTION_ID --env production --body <production subscription id>
gh variable set PROD_DEPLOY_CLIENT_ID        --env external-spa-prod --body <appId of step 2>
gh variable set PROD_DEPLOY_KEY_VAULT        --env external-spa-prod --body <production vault>
gh variable set PROD_DEPLOY_SWA_TOKEN_SECRET --env external-spa-prod --body <secret name>
```

From here a production run without a window is refused. To go back, delete `PROD_DEPLOY_CLIENT_ID` from `production` (possible only until step 8).

### Step 7 — the production SPA tag: protect it, then admit it (2 commands and 2 checks, when the SPA goes live)

`deploy-external-spa.yml` runs only from a tag `external-spa-prod-<sha>`, but the environment admits only the branch `master`, so GitHub refuses every production run today. The environment looks only at the name of a tag, not at its commit, so first decide who may make a tag of that name. **In this order:**

1. A tag ruleset: only a repository administrator may create, move or delete such a tag.

   ```powershell
   $id = '{"name":"external-spa-prod tags","target":"tag","enforcement":"active","conditions":{"ref_name":{"include":["refs/tags/external-spa-prod-*"],"exclude":[]}},"rules":[{"type":"creation"},{"type":"update"},{"type":"deletion"}],"bypass_actors":[{"actor_id":5,"actor_type":"RepositoryRole","bypass_mode":"always"}]}' |
     gh api -X POST repos/spaarke-dev/spaarke/rulesets --input - --jq .id
   ```

2. Read it back. Go on only if it prints exactly `active refs/tags/external-spa-prod-* creation,deletion,update bypass:RepositoryRole/5`.

   ```powershell
   gh api "repos/spaarke-dev/spaarke/rulesets/$id" --jq '[.enforcement, (.conditions.ref_name.include | join(",")), (.rules | map(.type) | sort | join(",")), "bypass:" + (.bypass_actors | map("\(.actor_type)/\(.actor_id)") | join(","))] | join(" ")'
   ```

3. Admit the tag to the environment.

   ```powershell
   gh api -X POST repos/spaarke-dev/spaarke/environments/external-spa-prod/deployment-branch-policies -f name='external-spa-prod-*' -f type=tag
   ```

4. Read it back: `gh api repos/spaarke-dev/spaarke/environments/external-spa-prod/deployment-branch-policies --jq '.branch_policies[] | [.type, .name] | join(" ")'` prints `branch master` and `tag external-spa-prod-*`, and nothing else.

Repeat check 2 on the day the repository goes private. What the ruleset does not cover: section 5.

### Step 8 — the shared app stops being a production identity (1 command)

On cutover day, after the proof (task 040 owns the timing):

```powershell
az ad app federated-credential list --id <shared app> --query "[].{name:name, subject:subject}" -o table
az ad app federated-credential delete --id <shared app> --federated-credential-id <the environment:production entry>
```

This alone does not close the gate, because the app stays trusted for other subjects. Steps 0 and 9 are needed as well.

### Step 9 — the shared app keeps only what its workflows need (3 commands)

Its publishing workflows write to one storage account and one container registry. It already has the storage role.

Use the **service principal object id**, which is not the application id and not the object id of the app registration.

```powershell
$sp = az ad sp show --id <shared app client id> --query id -o tsv   # service principal object id
az role assignment create --assignee-object-id $sp --assignee-principal-type ServicePrincipal --role AcrPush --scope <registry resource id>
az role assignment create --assignee-object-id $sp --assignee-principal-type ServicePrincipal --role Reader  --scope <resource group of the registry>
az role assignment delete --assignee $sp --role Contributor --scope /subscriptions/<development subscription>
```

- **Keeps working:** `publish-bff-artifact`, `publish-provisioning-arm-artifacts`, `publish-dataverse-solutions-manifest`, `build-provisioning-sidecar`, `build-intake-engine-image`, and `deploy-spaarke-ai` to dev (it uses a Dataverse role, not an Azure role). Run one publishing workflow and one image build afterwards to confirm.
- **Stops working:** `deploy-promote.yml` with target `dev` or `staging`. Dev is deployed with `scripts/Deploy-BffApi.ps1`; the last run of that workflow that succeeded was in July 2026. If it must keep working, see the options in the hand-over. Do not just grant a role back.

### Step 10 — read back

This lists **every** app registration and managed identity that GitHub Actions can sign in as, not only the ones this file names, with its service principal object id, its roles (inherited ones and those that come from a group included) and the number of its Microsoft Graph and other application permissions. It takes several minutes and changes nothing.

```powershell
$issuer = 'https://token.actions.githubusercontent.com'
$subs = az account list --query '[].id' -o tsv
$trusted = @(foreach ($app in az ad app list --all --query '[].{id:appId, name:displayName}' -o json | ConvertFrom-Json) {
  $fic = az ad app federated-credential list --id $app.id -o json | ConvertFrom-Json | Where-Object issuer -eq $issuer
  if ($fic) { [pscustomobject]@{ Name = $app.name; Trusts = $fic.subject -join ', '; ObjectId = az ad sp show --id $app.id --query id -o tsv } }
})
$trusted += @(foreach ($sub in $subs) { foreach ($mi in az identity list --subscription $sub -o json | ConvertFrom-Json) {
  $fic = az identity federated-credential list --identity-name $mi.name -g $mi.resourceGroup --subscription $sub -o json | ConvertFrom-Json | Where-Object issuer -eq $issuer
  if ($fic) { [pscustomobject]@{ Name = $mi.name; Trusts = $fic.subject -join ', '; ObjectId = $mi.principalId } }
} })
$trusted | Format-List
foreach ($t in $trusted) {
  "== $($t.Name)"
  foreach ($sub in $subs) { az role assignment list --all --include-inherited --include-groups --assignee-object-id $t.ObjectId --subscription $sub --query '[].[roleDefinitionName, scope]' -o tsv }
  $permissions = (az rest --method get --url "https://graph.microsoft.com/v1.0/servicePrincipals/$($t.ObjectId)/appRoleAssignments" -o json | ConvertFrom-Json).value
  "application permissions: $(@($permissions).Count)"
}
gh secret list; gh secret list --env production; gh secret list --env external-spa-prod   # no production token
```

Expected:

- Exactly three identities trust GitHub: the two of steps 1 and 2, each with its one subject, and the shared app, without a production subject. Any other one is a way in that this file does not know: stop and find out what it is.
- The two new identities have no role and no application permission.
- The shared app has only its storage, registry and Reader roles in the development subscription, and no application permission.
- The list covers the subscriptions your account can see. `az account list` must include every production subscription.

## 4. The proof (needs the owner's approval first)

What it creates: resource group `rg-spaarke-window-proof` in the development subscription (empty, no cost), one app registration `github-actions-window-proof` with one federated credential, one branch, and the GitHub environment `prod-window-proof`. The write is an empty ARM deployment, which `Website Contributor`, the real production role, is allowed to make.

1. `az group create -n rg-spaarke-window-proof -l eastus`. Create the app as in step 1, with subject `repo:spaarke-dev/spaarke:environment:prod-window-proof`.
2. Push this file as `.github/workflows/prod-window-proof.yml` on branch `proof/prod-window`, with the ids filled in:

   ```yaml
   name: Prod window proof
   on:
     push:
       branches: [proof/prod-window]
   permissions:
     contents: read
     id-token: write
   jobs:
     proof:
       runs-on: ubuntu-latest
       environment: prod-window-proof
       steps:
         - uses: azure/login@v2
           with:
             client-id: <proof app id>
             tenant-id: ${{ secrets.AZURE_TENANT_ID }}
             allow-no-subscriptions: true
         - name: First write
           run: >
             az rest --method put
             --url "https://management.azure.com/subscriptions/<dev sub>/resourceGroups/rg-spaarke-window-proof/providers/Microsoft.Resources/deployments/window-proof?api-version=2021-04-01"
             --body '{"properties":{"mode":"Incremental","template":{"$schema":"https://schema.management.azure.com/schemas/2019-04-01/deploymentTemplate.json#","contentVersion":"1.0.0.0","resources":[]}}}'
   ```

3. **Without a window:** the push starts the run. Expect the sign-in to pass and "First write" to fail with `AuthorizationFailed`.
4. **With a window**, in your own terminal:

   ```powershell
   ./scripts/deploy/Open-ProdDeployWindow.ps1 -GitHubEnvironment prod-window-proof -ClientId <proof app id> `
     -Scope /subscriptions/<dev sub>/resourceGroups/rg-spaarke-window-proof -Role 'Website Contributor' `
     -Workflow prod-window-proof.yml -Commit <full sha of the branch> -LogPath <any existing folder>/proof-log.md
   ```

   When it says the window is open, wait about two minutes, then run `gh run rerun <run id>`. Expect a green run, `The window is CLOSED`, and exit code 0. (Use `-Workflow` and `-Commit`, not `-RunId`: a finished run cannot be watched.)
5. Within a minute of the end: `az role assignment list --all --assignee-object-id <proof object id> --subscription <dev sub>` returns `[]`.
6. Open it once more and press Ctrl+C a few times, also while it closes. Expect the same empty list. While that window is open, start the same command in a second terminal: it must refuse with `Another window may be open` and leave the role alone.
7. Clean up: delete the resource group, the app, the branch and the GitHub environment.

## 5. What the window does not do

- **It opens a time, not a run.** While it is open, any job that names the same GitHub environment can use the identity. Start no other production run during a window.
- **A dead machine leaves the role in place.** Azure role assignments do not expire. After power loss, a closed terminal or a killed process, run the script with `-CloseOnly` at once. The daily check (task 034) is the backstop. A machine that sleeps while the window is open keeps the role until it wakes, and then removes it first; one that sleeps during the wait opens nothing if it wakes more than 2 minutes late. If the tenant has Entra ID P2, a time-bound PIM assignment expires on Azure's side and is the stronger choice; it is not built here.
- **Azure applies changes with a delay** of up to about 10 minutes, for the grant and for the removal.
- **Dataverse is not covered.** A Dataverse environment has its own users and roles. Do not make any GitHub identity an application user of a production environment, and do not set `SPAARKE_DATAVERSE_PROD_URL`, until the window covers Dataverse. One way: the script also enables the service principal when it opens and disables it when it closes, which stops every sign-in, Dataverse included.
- **The Static Web Apps token is long-lived.** The window controls who can read it, not what is done with a copy. After a production SPA deploy, reset the token (`az staticwebapp secrets reset-api-key`) and repeat step 5.
- **Access can outlive a window.** `Website Contributor` lets a run read the app's publishing credentials and its settings, switch the user name and password sign-in of step 4 back on, and leave code behind. Removing the role takes none of that back. After a run you did not expect, or whose content you doubt, close the window and then, for each production app and slot:
  1. Read the two switches of step 4 again, and set them to `false` if they changed.
  2. Reset the publishing credentials: portal, the app, **Reset publish profile**; or `az rest --method post --url "https://management.azure.com<app or slot resource id>/newpassword?api-version=2023-12-01"`.
  3. Deploy a known good build again, and compare the app settings, deployment slots, WebJobs and custom domains with what you expect. The Azure activity log shows what the deploy identity did.
  4. Rotate every secret value that stands in the app settings themselves (Key Vault references show only a name). Follow the Key Vault rule in `.claude/constraints/provisioning.md`.
  5. For an SPA run: reset the Static Web App key (step 3) and store the new one (step 5).
- **Published build artifacts are not covered.** The BFF package, the ARM templates, the Dataverse solutions and the container images are published by the shared app without a window. A later provisioning or release run uses them, and the person who starts that run is the gate: check which commit it uses.
- **The tag ruleset of step 7 looks at the account, not at the person or the commit.** It stops workflows and accounts that are not administrators. It does not stop a session that works with the owner's own GitHub account, because the owner may bypass it, and it does not check that the tagged commit is on `master`: the window script checks that for the commit you confirm.
- **It does not hold back a session on the owner's machine.** Such a session uses the owner's own Azure sign-in. Only the permission prompts in `.claude/settings.json` stand there.
