---
description: Build and deploy Spaarke Office Add-ins (Outlook, Word) to Azure Static Web Apps via SWA CLI
tags: [deploy, office-addins, static-web-app, swa, outlook, word, manifest]
techStack: [react, typescript, webpack, swa-cli, azure-static-web-apps, m365-admin-center]
appliesTo: ["src/client/office-addins/**", "deploy office add-in", "deploy outlook addin", "deploy word addin", "office add-in deploy", "swa deploy"]
alwaysApply: false
exemplar: scripts/Deploy-OfficeAddins.ps1
last-reviewed: 2026-11-03
---

# Office Add-ins Deploy

> **Category**: Operations (Tier 3)
> **Last Reviewed**: 2026-11-03
> **Reviewed By**: ai-procedure-quality-r1 (Phase 2b Wave 2c — extracted from `azure-deploy` as a focused single-purpose skill)
> **Exemplar rationale**: `scripts/Deploy-OfficeAddins.ps1` IS the canonical operational pattern — it's exercised on every Office Add-in deploy and contains all the SWA-spinner-workaround logic.

---

## Purpose

Deploy Spaarke Office Add-ins (Outlook, Word) to Azure Static Web App via SWA CLI. Add-ins are published by `.github/workflows/deploy-office-addins.yml`: a merge builds, the release coordinator publishes with `gh workflow run deploy-office-addins.yml -f commit_sha=<full SHA on master>`. The direct SWA CLI upload here is only for the release coordinator, as a fallback when the workflow cannot run; everyone else sends the coordinator a request (`docs/procedures/release-coordination.md`).

**Separation of concerns**: This skill is for Office Add-in deploys ONLY. For other Azure work, see `azure-deploy` (Infrastructure + Key Vault), `bff-deploy` (BFF API), `code-page-deploy` (React Code Pages), `pcf-deploy` (PCF controls); the external SPA deploys through `.github/workflows/deploy-external-spa.yml`.

---

## When to Use

- Deploying Office Add-in changes (Outlook, Word)
- Updating taskpane UI or manifest
- The release coordinator's fallback when the workflow cannot run
- User says "deploy office add-in", "deploy outlook addin", "deploy word addin", "swa deploy"

**When NOT to Use**:
- Other Azure resources → `azure-deploy`
- BFF API → `bff-deploy`
- React Code Pages → `code-page-deploy`
- You are not the release coordinator → send the coordinator a request
- The workflow can run → use it

---

## Resource Reference

| Resource | Value |
|----------|-------|
| Static Web App Name | `spaarke-office-addins` |
| Resource Group | `spe-infrastructure-westus2` |
| URL | `https://icy-desert-0bfdbb61e.6.azurestaticapps.net` |
| Source Directory | `src/client/office-addins` |
| Dist Directory | `src/client/office-addins/dist` |
| GitHub Actions Workflow | `.github/workflows/deploy-office-addins.yml` |

---

## Progress Checklist

Copy this into your working notes and tick each item as you go:

```
- [ ] Confirm you are the release coordinator and the workflow cannot run, then run `scripts/Deploy-OfficeAddins.ps1`
- [ ] Verify the deployment (script's cache-busted curl and reported manifest version)
- [ ] Manifest Upload After Deploy (only if a manifest changed: bump the version, upload to M365 Admin Center)
```

## Direct Upload (release coordinator only, fallback)

**Always use the deployment script** — it handles all the complexity (spinner workaround, fresh token, build-or-skip):

```powershell
# Full build and deploy
.\scripts\Deploy-OfficeAddins.ps1

# Skip build (use existing dist)
.\scripts\Deploy-OfficeAddins.ps1 -SkipBuild

# Deploy to preview environment
.\scripts\Deploy-OfficeAddins.ps1 -Environment preview

# Verbose output
.\scripts\Deploy-OfficeAddins.ps1 -Verbose
```

**What the script does:**
1. Builds webpack production bundle (unless `-SkipBuild`)
2. Gets fresh deployment token from Azure (`az staticwebapp secrets list`)
3. Deploys using SWA CLI with the spinner workaround (`Start-Process` + log redirect)
4. Verifies deployment with a cache-busted curl
5. Reports manifest version from the deployed manifest.xml

If verification fails: fix the cause, redeploy, and re-run verification; do not report success until it passes.

---

## Manual Deployment (Alternative — only if script unavailable)

```powershell
# Navigate to office-addins directory
cd src/client/office-addins

# 1. Build production bundle
npx webpack --mode production

# 2. Get fresh deployment token (tokens can expire/rotate)
$token = az staticwebapp secrets list `
  --name spaarke-office-addins `
  --resource-group spe-infrastructure-westus2 `
  --query properties.apiKey -o tsv

# 3. Deploy with output to log file (avoids SWA spinner hanging issue)
Start-Process -FilePath 'powershell.exe' `
  -ArgumentList "-NoProfile","-Command","npx swa deploy ./dist --deployment-token $token --env production *> deploy.log" `
  -NoNewWindow -Wait

# 4. Check deployment result
Get-Content deploy.log

# 5. Verify deployment (use cache-busting param)
curl "https://icy-desert-0bfdbb61e.6.azurestaticapps.net/outlook/manifest.xml?v=$(Get-Date -Format 'HHmmss')"
```

---

## Workflow First

A merge to master builds and packages; it uploads nothing. Publish with `gh workflow run deploy-office-addins.yml -f commit_sha=<full SHA on master>` (release coordinator). Use the direct SWA CLI upload only when the workflow cannot run. Any other session sends the coordinator a request.

---

## Manifest Upload After Deploy

There are two manifest eras (task 078, 2026-09-30) — upload the one that changed:

**XML add-ins (the LIVE registrations for both hosts)**, if an XML manifest changed:

1. Download: Outlook `https://icy-desert-0bfdbb61e.6.azurestaticapps.net/outlook/outlook-manifest.xml`
   (⚠️ NOT `/outlook/manifest.xml` — that path 404s); Word `…/word/manifest.xml`
2. Upload to M365 Admin Center → Integrated Apps → Upload custom app
3. Wait 5-15 minutes for propagation to Outlook clients

**Unified app package (Outlook + Word in ONE app)**, if either host's `manifest.json` or the package changed:

1. Bump `UNIFIED_PACKAGE.VERSION` (3-part) in `webpack.config.js`; the deploy run then produces the artifact
   **`spaarke-addin-unified-package`** (`spaarke-addin-<ver>.zip` + `-TEST.zip`). Locally: `npm run build`, then
   `.\scripts\Package-OfficeAddinUnified.ps1`.
2. Upload to M365 Admin Center → Integrated Apps → Upload custom apps → **App type "Teams app"** → the zip.
   Test with the `-TEST` zip assigned to "Just me" first — it hides nothing, so the working add-ins stay put.
3. Rollout and cutover steps: `projects/spaarkeai-word-add-in-r1/notes/078-manifest-decision.md` §6.

**Note**: Manifest version must be incremented (e.g., 1.0.1.0 → 1.0.2.0) for M365 to accept updates. Same Add-in version with the same manifest version = M365 rejects.

---

## Failure Modes & Recovery

| Failure | Cause | Prevention / Recovery |
|---|---|---|
| SWA CLI spinner hangs forever | `npx swa deploy` spinner blocks stdout/stderr | Use `Start-Process` with log redirect (deployment script does this automatically). Never invoke `swa deploy` directly in a foreground PowerShell. |
| Deployment token rejected | Tokens rotate periodically (Azure refreshes them) | Get a fresh token before every deploy via `az staticwebapp secrets list`. The script does this. NEVER cache the token in env vars. |
| Deployment "succeeds" but content is stale | Azure CDN caching | Verify with cache-busting URL: `?v=$(Get-Date -Format 'HHmmss')`. Wait 1-2 min for CDN purge. Force-refresh in Outlook (close/reopen client). |
| 404 on deployed files | Wrong `dist` path (e.g., `./build` instead of `./dist`) | Verify `src/client/office-addins/dist/` contains expected files (`outlook/manifest.xml`, `outlook/taskpane.html`, etc.) BEFORE deploy. |
| Manifest accepted by SWA but Outlook clients show old version | Manifest version not incremented | M365 rejects manifest uploads with same version. ALWAYS bump version (1.0.1.0 → 1.0.2.0) before re-uploading to M365 Admin Center. |
| Direct upload used although the workflow can run | Confusion about which path to use | Publish through `deploy-office-addins.yml`. The SWA CLI path is the release coordinator's fallback only. |

---

## Related Skills

- `azure-deploy` — Azure infrastructure (Bicep) and Key Vault Secrets (this skill was extracted from azure-deploy 2026-05-17)
- `bff-deploy` — BFF API deployment
- `code-page-deploy` — React Code Pages
- `pcf-deploy` — PCF controls
- `.github/workflows/deploy-external-spa.yml` — the external SPA (Azure Static Web Apps)

---

*For Claude Code: This skill is specifically for Office Add-ins (Outlook, Word) deployment to the Azure Static Web App. For any other Azure work, use `azure-deploy`. This is a focused single-purpose skill extracted from `azure-deploy` in Phase 2b Wave 2c.*
