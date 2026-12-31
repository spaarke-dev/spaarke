# Spaarke MCP connector runbook (Microsoft 365 Copilot and Cowork)

> **Last Updated**: 2026-12-02 (Status: the next real setup is the test, #3509). 2026-12-01: reviewed against the dev-tenant registration rules R1–R8 and the accelerator-r1, specialist-legal-agents-r1 and mcp-r2 findings: shared OAuth registration, plugin upload and update rules, package guard, Cowork source switch, Word.
> **Purpose**: Register, verify, rotate and roll back the "Spaarke MCP" Copilot connector, its Entra client app and the "Spaarke" plugin package, so a second admin can reproduce the dev registration.
> **Audience**: A Global Administrator (runs every portal step) and the engineer or agent who prepares and verifies.
> **Status**: Written from the dev registration of 2026-11-08 to 2026-11-24 (`projects/spaarkeai-mcp-bff-api-r1/notes/phase0-registration-facts.md`). It has not yet been followed from scratch. **The next real tenant setup that follows this guide is its test** (owner decision, 2026-12-02; tracked as #3509): whoever runs it notes every step that was wrong, missing or unclear, fixes this guide in the same change, and closes #3509 with a link to that change.

---

## Prerequisites

- [ ] The BFF with the MCP server is deployed to the target environment and `Mcp__Enabled` is `true` there (see [Kill switch and rollback](#kill-switch-and-rollback)). Dev: `https://spaarke-bff-dev.azurewebsites.net`.
- [ ] The Host/Origin check is configured on the same App Service. Each change below needs the owner's go, and dev changes go through the release coordinator session (`docs/procedures/release-coordination.md`).
  - `Mcp__OriginCheck__AllowedHosts__0` is the BFF's App Service host name. Add `__1`, `__2` and so on for each custom domain the connector URL could use. Every entry needs its index.
  - `Mcp__OriginCheck__Mode` is `Enforce`. In a new environment, run one session of Chat and Cowork traffic with it unset (LogOnly) first, then turn it on. See [Verification](#verification) 7.
  - `Mcp__OriginCheck__AllowedOrigins__*` stays unset: Copilot sends no `Origin`.
- [ ] You hold the Global Administrator role in the Spaarke tenant. The same person creates the Teams Developer Portal registration and the connector, and holds the AI Administrator role (the research notes rank "same admin for both" as a precaution, `notes/phase0-results.md` and `notes/phase0-registration-facts.md` (c)).
- [ ] Every user who will use the connector has a **Microsoft 365 Copilot licence** (see [Users](#users)).
- [ ] Node 20 or later, only to build the plugin package. Python 3 to run the package guard (Step 5).
- [ ] **Dev tenant only:** the Copilot registration rules R1–R8 apply ([`.claude/constraints/copilot-tenant.md`](../../.claude/constraints/copilot-tenant.md)). Every artifact below already has a row in the register, `projects/spaarke-ai-platform-consolidation-r1/coordination/tenant-inventory.md`: C1 the connector, C3 the plugin package, A1 the Developer Portal OAuth registration, A2 the Entra app. A new or replaced artifact gets its row there **before** it is created or uploaded (R4). The rules are a development-process rule and do not go into customer tenants.

**Who runs what.** The Global Admin runs every portal step (Entra, Teams Developer Portal, Microsoft 365 admin center). The agent prepares the values, runs read-only checks (Azure CLI reads, App Insights queries, HTTP probes) and records results. The agent never sees a secret value and never enters one anywhere. Creating or rotating the client secret needs the owner's confirmation in the session first (root `CLAUDE.md` §9).

## Quick Reference

Values below are the dev environment. Tenant ids and application ids are not secrets and may be written down.

| Item | Value |
|---|---|
| Spaarke tenant | `a221a95e-6abc-4434-aecc-e48338a1b2f2` |
| BFF app (the resource) | `SDAP-BFF-SPE-API`, `1e40baad-e065-4aea-a8d4-4b7ab273458c`, object id `c2aab303-50f8-4279-9934-503ab3a4b357` |
| Scope | `api://1e40baad-e065-4aea-a8d4-4b7ab273458c/user_impersonation` |
| Connector client app | `Spaarke Copilot Connector – dev` (en dash, U+2013), application id `04f37fe4-5714-46f9-8796-5363a7a52244`, object id `5975f073-159b-4b15-a6e1-2c188d408849` |
| Redirect URI (Web platform) | `https://teams.microsoft.com/api/platform/v1.0/oAuthRedirect` |
| Authorize endpoint | `https://login.microsoftonline.com/a221a95e-6abc-4434-aecc-e48338a1b2f2/oauth2/v2.0/authorize` |
| Token and refresh endpoint | `https://login.microsoftonline.com/a221a95e-6abc-4434-aecc-e48338a1b2f2/oauth2/v2.0/token` |
| MCP URL (dev) | `https://spaarke-bff-dev.azurewebsites.net/mcp/legal-operations` |
| Connector display name | `Spaarke MCP` (Copilot shows its tools as `SpaarkeMCP_…`) |
| Host/Origin check (dev) | `Mcp__OriginCheck__AllowedHosts__0=spaarke-bff-dev.azurewebsites.net` (since 2026-11-30 14:14Z); `Mcp__OriginCheck__Mode=Enforce` (since 2026-11-30 14:29Z); no `AllowedOrigins` |
| Plugin package | display name `Spaarke`, slug `spaarke`, manifest 1.30, package version: `version` in `appPackage/manifest.json`, app id `68427ffa-ce23-4bed-9cdf-f1d6ed16eec4` (keep it; updates are version bumps), built from `src/solutions/CopilotPlugins/spaarke/`, output `dist/spaarke-plugin.zip` |
| Current dev client secret | description `Teams Dev Portal OAuth – dev 2`, keyId `3f36b679-8141-4858-ac05-8b11fd1985cc`, **expires 2028-11-09** |
| Where the secret lives | Only in the Teams Developer Portal OAuth registration. Never in chat, a file, the repo or Key Vault. |

**Why these shapes.** ADR-028 Amendment A10 (`.claude/adr/ADR-028-spaarke-auth-architecture.md`) requires OAuth 2.0 with an authority pinned to the Spaarke tenant, a dedicated single-tenant connector client pre-authorized on the BFF app, and forbids the connector's Entra SSO option. The connector client is **confidential**, not the public client with PKCE that A10 prefers, because the Developer Portal will not save a registration without a client secret (found 2026-11-08, recorded in `projects/spaarkeai-mcp-bff-api-r1/notes/decisions.md`). The architecture is in [`SPAARKE-MCP-SERVER-ARCHITECTURE.md`](../architecture/SPAARKE-MCP-SERVER-ARCHITECTURE.md).

## Procedure

Run the steps in order. Each ends with a check.

### Step 1: Entra app "Spaarke Copilot Connector – dev" (Global Admin)

1. Entra admin center › App registrations › New registration.
   - Name `Spaarke Copilot Connector – dev`; supported account types: **this organizational directory only**; redirect URI: leave empty.
   - Record the **Application (client) ID**.
2. Authentication:
   - Add the platform **Web** and the redirect URI `https://teams.microsoft.com/api/platform/v1.0/oAuthRedirect`. Add no SPA or Mobile and desktop redirect. Leave both implicit-grant boxes off.
   - **Allow public client flows = No** (confidential client).
   - Command-line alternative: `az ad app update --id <connector app id> --web-redirect-uris "https://teams.microsoft.com/api/platform/v1.0/oAuthRedirect"`.
3. API permissions › Add a permission › My APIs › `SDAP-BFF-SPE-API` › Delegated › `user_impersonation` (permission id `18afc847-a660-40b2-8925-747aed613f36`). Then **Grant admin consent for Spaarke**. Admin consent is consent type `AllPrincipals`.
4. Pre-authorize the client on the BFF app: `SDAP-BFF-SPE-API` › Expose an API › Authorized client applications › Add the connector's client id with the `user_impersonation` scope.
   - Dev: this took `api.preAuthorizedApplications` from 10 to 11 entries and left the 10 existing entries, the scopes, `requestedAccessTokenVersion` (2) and `knownClientApplications` unchanged.
   - Do not change the shared BFF app any other way.
5. Do **not** create a secret yet.

**Check (agent, read-only):** `az ad app show --id <connector app id>` reports `signInAudience` `AzureADMyOrg`, `isFallbackPublicClient` false, one Web redirect, and `requiredResourceAccess` naming only the BFF `user_impersonation`. `az ad app show --id 1e40baad-e065-4aea-a8d4-4b7ab273458c --query api.preAuthorizedApplications` lists the connector's client id.

### Step 2: Client secret (Global Admin; owner confirms in-session first)

1. Entra › the connector app › Certificates & secrets › **New client secret**.
   - Description `Teams Dev Portal OAuth – dev` (add a number on later ones, for example `… dev 2`).
   - Expiry: dev may be up to 24 months (ADR-028 A10, resolution Path A, recorded in `notes/decisions.md` 2026-11-08). **Customer stamps stay at 180 days at most, and each customer stamp has its own connector client.**
2. Copy the **Value** (not the Secret ID). It is shown once.
3. Paste it straight into the Developer Portal in Step 3. Do not paste it into a chat, file, screenshot, the repo or Key Vault. (The first dev secret had to be deleted because its value appeared in a screenshot.)

**Check (agent, read-only):** `az ad app credential list --id <connector app id>` shows exactly one password with the expected `displayName`, `keyId` and end date. It never shows a value. Record the keyId and end date; never the value.

### Step 3: Teams Developer Portal OAuth client registration (Global Admin)

Open <https://dev.teams.microsoft.com> › Tools › **OAuth client registration** › Register client, and fill in:

| Field | Value |
|---|---|
| Name | `Spaarke Copilot Connector – dev` |
| Base URL | the **full MCP URL**: `https://spaarke-bff-dev.azurewebsites.net/mcp/legal-operations` |
| Restrict usage by org | My organization only (home tenant) |
| Restrict usage by app | Any Teams app |
| Client ID | the connector's application id |
| Client secret | the Value from Step 2 |
| Authorization endpoint | the authorize endpoint in the Quick Reference |
| Token endpoint | the token endpoint in the Quick Reference |
| Refresh endpoint | the same token endpoint |
| Scope | `api://1e40baad-e065-4aea-a8d4-4b7ab273458c/user_impersonation offline_access` |
| PKCE | on, if the portal offers it |

Save, then copy the **OAuth client registration ID** with the portal's copy button (it is base64 of `{tenantId}##{registration guid}`). No trailing spaces in the Client ID or the secret. The portal shows no redirect URI; the fixed one in the Quick Reference is already on the Entra app.

> **Do not use a host-only Base URL.** The first dev registration (Base URL `https://spaarke-bff-dev.azurewebsites.net`) made the admin center answer "The requested resource does not exist" when the connector was authorized, and no request reached the BFF. Deleting the registration and re-creating it with the full MCP URL fixed it (2026-11-10).

If a later sign-in fails with `AADSTS50011`, the error names the redirect actually sent: add that exact value to the Web platform of the Entra app.

**This registration is shared.** Besides the connector (Step 4), a declarative agent with its own private MCP action on the same URL uses this same registration ID as its OAuth reference (rule R1′; the specialist-legal-agents-r1 test agents do). Editing, re-creating or deleting the registration affects those agents too. Before you change it, look up in the register which agents reference A1.

### Step 4: The Copilot connector "Spaarke MCP" (Global Admin)

1. Microsoft 365 admin center › Copilot › Connectors › Gallery › Created by your org › **Connect to MCP server**.
2. Fill in:
   - Display name `Spaarke MCP`.
   - URL: the MCP URL.
   - Authentication type: **OAuth 2.0**, with the registration ID from Step 3 as the Reference ID. **Never choose Entra SSO**: A10 forbids it, because it issues tokens from the user's home directory, which match no Spaarke `systemuser` and cannot be exchanged on-behalf-of into Spaarke Dataverse.
   - Description: one short sentence.
3. Authorize, and record the date.

The tenant registers the server **once**, as this connector. Do not also add an `agentConnectors` entry for `/mcp/legal-operations` to a plugin package: with both registered Copilot saw two copies of each tool and one prompt ran the same tool twice (`notes/phase0-results.md` T2). This is rule R1.

- **Allowed (R1′, owner 2026-11-30):** a declarative agent may carry its own private MCP action on the same URL, with the same OAuth registration (Step 3). An agent cannot see the tenant connector, so this is how an agent reaches the tools. Inside the agent the model sees one copy; outside it, none.
- Each such agent asks each user to sign in once more, the first time it is used, even though it shares the registration.
- The rules, the register and the removal runbook are owned by the AI coordination project, spaarke-ai-platform-consolidation-r1 ([`.claude/constraints/copilot-tenant.md`](../../.claude/constraints/copilot-tenant.md)).

### Step 5: The plugin package "Spaarke" (agent builds; Global Admin uploads)

The package carries **skills only** (one folder each under `src/solutions/CopilotPlugins/spaarke/skills/`) and no connector. A packaged skill calls the single "Spaarke MCP" connector (`notes/phase0-results.md` T10).

1. Build (agent):

   ```bash
   cd src/solutions/CopilotPlugins/spaarke
   npm run build
   ```

   `npm run build` runs `scripts/validate-plugin.mjs` first and refuses to build an invalid package, then writes `dist/spaarke-plugin.zip` (manifest and icons at the zip root, the `skills/` folders beside them). `npm test` runs the gate's own tests. `dist/` is git-ignored.
2. The build then runs the Copilot package guard on that zip as a product package (`py -3` on Windows, `python3` elsewhere). The last line must say the zip `passes`. If the guard fails, or Python cannot be found, the build deletes the zip and exits 1, so there is nothing to upload. The guard checks R1–R4: no package connector for a Spaarke MCP URL, the `spaarke-…` names, product naming, and that the app id is in the register. To run it on its own, from the repository root:

   ```bash
   python scripts/quality/check-copilot-packages.py --package src/solutions/CopilotPlugins/spaarke/dist/spaarke-plugin.zip --product
   ```
3. Upload (Global Admin): Microsoft 365 admin center › Agents › Tools › **Registry** › upload `spaarke-plugin.zip`. Approve it there.
   - **Install scope.** Dev records the owner and the test user (register row C3). A wider scope is the owner's choice and goes in that row. After upload, check the **Users** tab.
   - **Never upload this package through Cowork › Customize › Plugins.** After a Cowork upload, the admin center refuses that app id for good, even once the Cowork upload is removed. Its only message is "We couldn't validate this manifest file" (accelerator-r1, 2026-11-27). Test through the admin center, or give a Cowork test build a different app id.
4. Wait. The plugin appeared under Browse plugins 10 to 30 minutes after the first spike upload (2026-11-23).
5. Cowork users turn it on once: Cowork › Customize › Spaarke. After the first turn-on the skill can fail for a few minutes while its content syncs; retry in a new task (T10, first run).
   - In Cowork, the skill reaches the tools only while the **Spaarke MCP** source is switched on for the task (specialist-legal-agents-r1, 2026-11-28).

**Check:** in Cowork, `/` lists each of the package's skills, for example `/spaarke-decisions`, with the badge "Spaarke", and the task's Plugins panel shows "Spaarke (decisions)" beside "Spaarke MCP".

**Updating the package.** Keep the app id and raise `version` in `appPackage/manifest.json`. Then build (the build runs the guard) and upload in the same Registry; the admin center shows it as a new version of the existing plugin. An update can take about 40 minutes to reach users, so test about 45 minutes after the upload, not minutes after (registration rules, R1 packaging note). Uploading again within that time most likely restarts the delay.

## Users

- Each user needs a **Microsoft 365 Copilot licence**. Microsoft's federated-connector overview lists it as a condition for seeing a connector; an unlicensed Copilot Chat ("Basic") user does not see "Spaarke MCP". Dev test account: Microsoft 365 Business Standard with Copilot plus the Copilot Business add-on.
- Each user signs in to the connector **themselves**, once: Copilot › Settings › Sources › Spaarke MCP › Connect (OAuth sign-in). There is no Entra SSO and no admin pre-connect. The admin's own account is a pre-check only; test as a licensed non-admin.
- The signed-in user must be a licensed Spaarke core user with a Dataverse `systemuser`. Any other caller gets the `UserContextRequired` refusal (A10).
- In Chat, select Spaarke MCP as a source in the chat, or Copilot may search another connected MCP server (for example Dataverse) instead.

## Verification

Run after Step 4, after Step 5 and after any BFF deploy.

1. **Anonymous request is refused.** `POST` to the MCP URL with no token, `Accept: application/json, text/event-stream` and an `initialize` body:
   - expected: `401` with `WWW-Authenticate: Bearer`, whatever `Mcp__Enabled` is (authorization runs before the kill switch).
   - `GET` on `/healthz` returns `200`.
2. **Sign-in works.** A licensed non-admin connects Spaarke MCP. Query dev Application Insights (`spe-insights-dev-67e2xz`) for requests to `/mcp/legal-operations`: an authenticated `initialize` 200, `notifications/initialized` 202, `tools/list` 200 from client `CopilotConnector`. A `GET` answered 405 is expected (the server is stateless, no SSE stream). Application Insights samples some rows (25 to 33 percent seen), so a missing row is not proof a call did not happen; the chat result is the primary evidence.
3. **The tool list is the pinned set.** `tools/list` returns exactly the tools pinned in `RealBffHost_ToolsList_WhenEnabledWithAValidToken_IsExactlyThePinnedTools` (`tests/integration/contract/Api/Mcp/McpHostContractTests.cs`, which runs the same assertion in CI), and no spike tools: the decision, Ask, record, intake, rules and agreement tools; that test holds the list. The admin center connector page lists the tools the server returned. Of the decision tools, Copilot shows the model only `spaarke_show_decisions`; the other four are app-only.
4. **The widget renders.** As the licensed user, in Copilot Chat (Spaarke MCP selected) ask "what decisions are waiting for me in Spaarke?", and in Cowork run `/spaarke-decisions`. Expect the decisions widget with the lane counts and a Start review button that opens the Decision wizard. `resources/read` for `ui://spaarke/decisions.html` returns `text/html;profile=mcp-app`.
5. **Identity is the user's.** The first live proof was `spike_whoami` (T5, 2026-11-12): `aud` the BFF app, `scp` containing `user_impersonation`, `tid` the Spaarke tenant, and the `oid` equal to the user's Entra object id.
6. **Duplicates.** Ask Copilot to list the Spaarke tools it has: one copy of each, none twice, no spike tools.
   - **Test builds on dev.** Dev is often deployed from master plus test branches (the specialist-legal-agents-r1 spike, the mcp-r2 file probe). Such a build adds `spike_…` or probe tools to `tools/list`; on 2026-12-01 dev listed 10. That is expected for that build, and the next master-only deploy removes them. On a master build, and in any customer environment, there must be none.
7. **Host/Origin check.** Run after any change to `Mcp__OriginCheck__*`, any new host name, and any BFF deploy.
   - **Before Enforce (LogOnly).** Run Verification 4 in Chat and in Cowork, including Show items, Start review and an Assign to search, then cancel the wizard. Query `traces | where message startswith '[MCP-ORIGIN]'`. Every line must show `originPresent=False`, the expected `host` and `wouldReject=False`. A line with `wouldReject=True` means a host is missing from `AllowedHosts` (or Copilot started sending `Origin`): fix it before turning on Enforce. Dev, 2026-11-30: every line had no `Origin` and host `spaarke-bff-dev.azurewebsites.net`.
   - **After Enforce.** Run Verification 4 again in Chat and in Cowork. MCP requests answer `200`, and there is no `[MCP-ORIGIN] refused` Warning from Copilot traffic.
   - **Probes.** These match the dev probes of 2026-11-30.
     - A signed-in `initialize` with `Origin: https://not-allowed.example` returns `403`, `errorCode` `mcp.origin_not_allowed`.
     - The same call with no token returns `401`; the check runs after authentication.
     - A signed-in call with no `Origin` returns `200`.
   - **Startup.** No `[MCP-ORIGIN]` Warning appears after a restart. A Warning names a setting with a wrong mode, no allowed host, or a list without an index.

Word and Outlook are not wizard surfaces in v1. What has been seen there:
- **Outlook** does not offer the connector (`notes/phase0-results.md` T1).
- **Word for Windows**: in T1, Word ran the tool without the widget, after an approval card. Later checks found that Word loads instructions-only plugin skills and calls Spaarke MCP tools from them (accelerator-r1, 2026-11-25 to 27). In an agent check on 2026-11-24 it made one call and the widget rendered (registration rules, R1′).
- **Word for the web** lists the plugin but did not run its skills.
- **Skills with scripts:** Word does not load a skill that ships Python.
- **Routing:** with the connector installed, a Word prompt containing "Spaarke" was once sent to the connector instead of a skill (2026-11-25, one case).

## Secret rotation

The current dev secret expires **2028-11-09**. Rotate it at least 30 days before (by 2028-10-10), or at once if a value is ever exposed. ADR-028 A10 needs a named owner (the project owner), an expiry within policy and a human confirming the rotation. Customer stamps rotate within 180 days.

1. **Owner confirms in-session** that the rotation may start (root `CLAUDE.md` §9).
2. **Create the new secret first.** Entra › connector app › Certificates & secrets › New client secret, description `Teams Dev Portal OAuth – dev {n+1}`, expiry per the rule above. Copy the Value once. Two secrets can exist at the same time, so nothing breaks yet.
3. **Update the Developer Portal registration.** Developer Portal › Tools › OAuth client registration › open the registration › replace the client secret with the new Value › Save. Do not paste the value anywhere else.
   - Not yet verified: whether editing keeps the registration ID. After Save, compare the ID with the one the connector holds. If the ID changed, update the connector's Reference ID (Step 4) before verifying. If the portal will not edit the secret in place, create a new registration as in Step 3, update the connector, and delete the old registration.
   - A changed ID also breaks every agent whose private action references the registration (Step 3, "This registration is shared"). Their packages need the new ID and a version bump. Record the change in the register (A1 row).
4. **Verify with a fresh sign-in.** In a new InPrivate window, a licensed non-admin disconnects and reconnects Spaarke MCP, then runs the widget prompt (Verification 4). Also check one account that was already connected before the change still works, and one agent that uses the registration. App Insights shows authenticated `/mcp/` requests after the change time.
5. **Delete the old secret** only after step 4 passes: Entra › Certificates & secrets › delete the old keyId.
6. **Check (agent, read-only):** `az ad app credential list --id <connector app id>` shows exactly one password, the new keyId and end date.
7. **Record** the new keyId and end date in the Quick Reference of this file, in the same change. Never the value.

If step 4 fails, put the old secret back in the Developer Portal (it still exists until step 5). That is why the old secret is deleted last.

## Kill switch and rollback

| Action | How | Effect |
|---|---|---|
| **Kill switch** | Unset or set `false` the App Service setting `Mcp__Enabled` and restart the app. Dev: `spaarke-bff-dev`. | The route stays mapped. Authenticated callers get `503` ProblemDetails with `errorCode` `mcp.disabled` and no tool runs. Anonymous callers still get `401`. The setting is read once at startup, so a restart is needed. |
| Host/Origin check back to log-only | Delete the App Service setting `Mcp__OriginCheck__Mode` (or set it to `LogOnly`). The app restarts. | Nothing is refused; one `[MCP-ORIGIN]` Information line per request again. Use it if Copilot calls start getting `403` `mcp.*_not_allowed`, then fix the host list and turn Enforce back on. |
| Previous BFF build | Redeploy the previous SHA with the `bff-deploy` skill (only the release coordinator session deploys dev, `docs/procedures/release-coordination.md`). | Back to the earlier code. |
| Stop Copilot reaching it | Microsoft 365 admin center › remove or turn off the "Spaarke MCP" connector; remove "Spaarke" from Agents › Tools › Registry. Agents with their own action on the URL (R1′) keep calling until they are removed too; the register lists them, and `projects/spaarke-ai-platform-consolidation-r1/coordination/removal-runbook.md` has the steps. Record each removal in the register. | Copilot and Cowork stop calling. The Chat **Sources** switch is not an off switch: it does not stop tool calls. |
| Cut sign-in for everyone | Delete the client secret in Entra, or remove the connector app from the BFF app's authorized client applications. | New and refreshed sign-ins fail. The pre-change `preAuthorizedApplications` list is the 10 entries without the connector (dev, 2026-11-08). |

Turning the switch on in a new environment is a per-environment owner decision. Dev was switched on first, 2026-11-24.

## Troubleshooting

| Symptom | Cause | Fix |
|---|---|---|
| Admin center: "The requested resource does not exist" at Authorize | Developer Portal registration with a host-only Base URL | Re-create the registration with the full MCP URL (Step 3). |
| Developer Portal will not save the registration | No client secret | Create one (Step 2); the connector client is confidential. |
| Sign-in fails, `AADSTS50011` | Redirect URI mismatch | Add the redirect the error names to the Entra app's Web platform. |
| Anonymous probe returns `503` | Probe was sent with a valid token, or a proxy changed the answer | An anonymous caller must get `401`. A signed-in `503` means `Mcp__Enabled` is off. |
| Signed in but `401` `mcp.token_not_accepted` | A10 refused the token: not Spaarke tenant, not the exact v2 issuer, not the BFF audience, an app-only token, or no `user_impersonation` | Check the connector was not set to Entra SSO; check the scope on the registration. The BFF logs only the deny reason. |
| The user cannot see "Spaarke MCP" | No Microsoft 365 Copilot licence | Assign one (Prerequisites). |
| Copilot answers it cannot call the tool | The chat searched another MCP server | Select Spaarke MCP as a source in the chat. |
| Cowork: tools not available | The Spaarke plugin is listed but turned off, or the Spaarke MCP source is off for the task | Cowork › Customize, switch the plugin on; switch the Spaarke MCP source on in the task. |
| Admin center: "We couldn't validate this manifest file" on upload | The app id was once uploaded through Cowork › Customize › Plugins; the admin center refuses it for good | Upload under an app id never used in Cowork (Step 5). A version bump does not help. |
| An updated plugin or agent does not work minutes after upload | The catalog update takes about 40 minutes to reach users | Test about 45 minutes after the upload; do not upload again in between. |
| An agent asks the user to sign in to Spaarke MCP again | Each agent's private action has its own per-user sign-in, even on the shared registration (R1′) | Expected once per agent per user. |
| The skill "failed" right after the plugin was turned on | Skill content still syncing | Retry in a new task after a few minutes. |
| Every tool runs twice | The server is registered twice (connector plus a package `agentConnectors`) | Keep one registration (Step 4). |
| Widget does not render but text answer works | Host does not support MCP Apps (Word, Outlook) | Use Chat or Cowork. |
| Copilot says the connector failed; App Insights shows `403` on `/mcp/` and `[MCP-ORIGIN] refused (mcp.host_not_allowed)` | The connector URL uses a host name not in `Mcp__OriginCheck__AllowedHosts__*` (for example a new custom domain) | Add the host as the next indexed entry. Or set the check back to log-only first (Kill switch and rollback), then add it. |
| `403` with `[MCP-ORIGIN] refused (mcp.origin_not_allowed)` from Copilot traffic | Copilot started sending an `Origin` header | Set the check back to log-only, record the observed origin, and decide with the owner whether to add it to `AllowedOrigins`. |
| Startup Warning `[MCP-ORIGIN] … is set as a single value` | A list setting without an index, such as `Mcp__OriginCheck__AllowedHosts` | Rename it to `Mcp__OriginCheck__AllowedHosts__0`. |
| Startup Warning `[MCP-ORIGIN] … Enforce but no allowed host is configured` | Enforce with no host list | Set `Mcp__OriginCheck__AllowedHosts__0`; until then only `Origin` is checked. |

## Related

- [`SPAARKE-MCP-SERVER-ARCHITECTURE.md`](../architecture/SPAARKE-MCP-SERVER-ARCHITECTURE.md): the server, its auth flow and its tools.
- [`HOW-TO-ADD-AN-MCP-TOOL.md`](HOW-TO-ADD-AN-MCP-TOOL.md): add a tool or an area.
- [`.claude/constraints/copilot-tenant.md`](../../.claude/constraints/copilot-tenant.md): the dev-tenant registration rules R1–R8, the package guard and the register (`projects/spaarke-ai-platform-consolidation-r1/coordination/tenant-inventory.md`).
- [`.claude/adr/ADR-028-spaarke-auth-architecture.md`](../../.claude/adr/ADR-028-spaarke-auth-architecture.md), Amendment A10.
- The earlier declarative agent "Spaarke AI" and its deployment guide were retired 2026-11-25 (spaarkeai-mcp-bff-api-r2).
- `src/solutions/CopilotPlugins/spaarke/`: the plugin package source.
