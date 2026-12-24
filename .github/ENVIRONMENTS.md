# GitHub Environment Configuration

> **Purpose**: Documents the three deployment environments, their protection rules, and required secrets/variables for the environment promotion pipeline (`deploy-promote.yml`).

## Environment Overview

| Environment | Protection Rules | OIDC Auth | Auto-Deploy |
|-------------|-----------------|-----------|-------------|
| **dev** | None | Yes | Yes (on CI success) |
| **staging** | None | Yes | Yes (after dev passes) |
| **production** | The production gate (below) | Yes | No (manual) |

## Promotion Flow

```
deployment-packages (master) ──dispatch──► dev ──auto──► staging ────gate────► production
                                │              │                    │
                                ▼              ▼                    ▼
                           smoke tests    smoke tests +       smoke tests
                                         integration
```

- **dev -> staging**: Automatic. Proceeds immediately after dev smoke tests pass.
- **production**: Manual, behind the **production gate**: the owner's deploy window in Azure, and the required reviewer of the GitHub environment while the repository is public. When each applies, and how to open a window: [`production-release.md`](../docs/procedures/production-release.md#production-deploy-window-github-workflows).

## Setup Instructions

### Step 1: Create Environments

In GitHub: Settings > Environments > New environment

Create three environments: `dev`, `staging`, `production`.

### Step 2: Configure Protection Rules

#### dev

- No protection rules required
- Deployment branch: `master` only

#### staging

- No required reviewers (auto-promoted from dev)
- Deployment branch: `master` only
- Optional: Add wait timer (e.g., 5 minutes) for observation

#### production

- Deployment branch: `master` only
- **Deploy window**: the environment has its own deploy identity, which holds no Azure role outside a window. Setup: `projects/ci-self-hosting-r1/notes/prod-window-owner-steps.md`
- **While the repository is public**: also 1 required reviewer and a 5-minute wait timer. GitHub does not offer these two for a private repository on this plan

### Step 3: Configure OIDC Federated Credentials

Each environment needs an Azure AD app registration with federated credentials for OIDC (no stored secrets).

1. In Azure AD: App registrations > Select the deployment app > Certificates & secrets > Federated credentials
2. Add one credential per environment:

| Environment | Subject Identifier |
|-------------|-------------------|
| dev | `repo:spaarke-dev/spaarke:environment:dev` |
| staging | `repo:spaarke-dev/spaarke:environment:staging` |
| production | `repo:spaarke-dev/spaarke:environment:production` (its own identity: [OIDC guide](../docs/guides/GITHUB-ACTIONS-AZURE-OIDC-SETUP.md) section 2.1) |

Issuer: `https://token.actions.githubusercontent.com`
Audience: `api://AzureADTokenExchange`

### Step 4: Configure Environment Secrets

#### All Environments (Repository-Level)

These secrets are shared across all environments and set at the repository level:

| Secret | Purpose |
|--------|---------|
| `AZURE_CLIENT_ID` | Azure AD app registration client ID (OIDC) |
| `AZURE_SUBSCRIPTION_ID` | Azure subscription ID |
| `AZURE_TENANT_ID` | Azure AD tenant ID |

#### Per-Environment Secrets

Set these in each environment's settings:

| Secret | dev | staging | prod |
|--------|-----|---------|------|
| `DEV_APP_NAME` | `spe-api-dev-67e2xz` | - | - |
| `STAGING_APP_NAME` | - | `spe-api-staging-{id}` | - |
| `PROD_APP_NAME` | - | - | `spe-api-prod-{id}` |

> Replace `{id}` with the actual App Service random suffix after Bicep deployment.

### Step 5: Verify Configuration

Run the promotion workflow manually:

```bash
# Deploy to dev only
gh workflow run deploy-promote.yml -f target_environment=dev

# Deploy to staging only
gh workflow run deploy-promote.yml -f target_environment=staging

# Production only: open the deploy window first (docs/procedures/production-release.md)
gh workflow run deploy-promote.yml --ref master -f target_environment=production -f artifact_sha=<full master commit SHA>
```

## Troubleshooting

| Issue | Solution |
|-------|----------|
| OIDC login fails | Verify federated credential subject matches `repo:{owner}/{repo}:environment:{env}` |
| Azure refuses the production job | No deploy window is open, or Azure has not applied it yet: [`production-release.md`](../docs/procedures/production-release.md#production-deploy-window-github-workflows) |
| Artifact download fails | Verify `ci-standalone-checks.yml` (`release-build` job) produced `deployment-packages` on a master push; the artifact is not uploaded for PR runs |
| Smoke tests fail | Check App Service is running and `/ping`, `/healthz` endpoints are accessible |

## Related Workflows

| Workflow | Purpose |
|----------|---------|
| `ci-standalone-checks.yml` | `release-build` job: Release build + BFF publish, produces the `deployment-packages` artifact on master pushes (replaces the retired `sdap-ci.yml`, 2026-10-14) |
| `deploy-infrastructure.yml` | "Validate Bicep Infrastructure" — lint + compile only; uses no GitHub Environment and deploys nothing (customer stamps are deployed by the L2 control plane, H2a) |
| `deploy-promote.yml` | Environment promotion (this pipeline) |
| `deploy-staging.yml` | Legacy staging deployment (superseded by deploy-promote.yml) |
