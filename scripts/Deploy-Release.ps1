#!/usr/bin/env pwsh
<#
.SYNOPSIS
    Master release orchestrator — deploys the full Spaarke platform to one or more environments.

.DESCRIPTION
    Orchestrates the complete production release pipeline:

      Phase 0: Pre-flight checks (git clean, branch, auth, BFF URL validation)
      Phase 1: Build all client components (calls Build-AllClientComponents.ps1)
      Per-environment loop (sequential):
        Phase 2: BFF API deployment (calls Deploy-BffApi.ps1)
        Phase 2b: Ontology configuration — applies, then verifies, the worklist grid configuration
                 (calls Apply-WorklistGridConfiguration.ps1; ontology task 164, D-185) and then the
                 external record Documents grid configuration (calls
                 Apply-ExternalRecordDocumentsGridConfiguration.ps1; D-28 / #2963: without its row every
                 external record's Documents section shows a load error and no Upload) and then the
                 external record Invoices grid configuration (calls
                 Apply-ExternalRecordInvoicesGridConfiguration.ps1; D-25 / #2960: without its row the
                 Invoices section of a Project or Matter shows a load error), the external record Events grid
                 configuration (Apply-ExternalRecordEventsGridConfiguration.ps1; D-25 / #2960: without its row
                 the Events section shows a load error) and the external invoice Files grid configuration
                 (Apply-ExternalInvoiceFilesGridConfiguration.ps1; D-25 / #2960: without its row an invoice's
                 Files section shows a load error). Each is applied,
                 then verified with -Verify -RequireRow; the Documents step runs only after the worklist
                 step succeeded, the Invoices step only after the Documents step, the Events step only after the Invoices step and the Files step only after the Events step. The worklist step must land
                 after the BFF and BEFORE Phase 3: the SpaarkeMaster import carries the role change
                 that removes policy Read. It does not run if Phase 2 failed (the old BFF cannot read the
                 new configuration); a skipped Phase 2 (-SkipPhase BffApi) is an explicit operator
                 choice and still runs it. If Phase 2 failed, or this phase fails, for an
                 environment, Phase 3 does not run for that environment (even without -StopOnFailure).
        Phase 3: SpaarkeMaster import — the CI-published package, typed per environment
                 (config/environments.json solutionPackageType; calls
                 solution-authoring/Import-SpaarkeMasterPackage.ps1; T218f)
        Phase 4: Web resource deployment — customerId-driven (Gap 2 / FR-28)
                 Target env resolved from sprk_dataverseenvironment registry keyed
                 on -CustomerId (NOT from -EnvironmentUrl loop iterand). Calls
                 Deploy-AllWebResources.ps1 against the resolved customer env.
        Phase 5: Post-deploy validation (calls Validate-DeployedEnvironment.ps1)
      Phase 6: Tag release in git

    Each phase delegates to the existing deployment scripts — this script does NOT
    reimplement any deployment logic. Environments are processed sequentially; if
    one environment fails and -StopOnFailure is set (default), remaining environments
    are skipped.

    Environment configuration is read from config/environments.json.

    Phase 4 hardening (Gap 2 / FR-28 / §4D I1): -CustomerId is Mandatory. Phase 4
    resolves its target Dataverse environment via the sprk_dataverseenvironment
    registry (customer lookup on sprk_customerid; platform rows by sprk_name / sprk_envaccountdomain). No hardcoded
    default tenant or environment is permitted in this script. Missing -CustomerId
    fails fast with a mandatory-parameter diagnostic before any deployment side-effect.

.PARAMETER EnvironmentUrl
    One or more Dataverse environment URLs or environment names from config/environments.json.
    Drives Phases 1/2/3/5 (build, BFF API, solutions, validation). Phase 4 target is
    resolved separately via -CustomerId + registry lookup (Gap 2 / FR-28).
    Examples: "https://{tenant}.crm.dynamics.com", "dev"

.PARAMETER CustomerId
    Customer identifier — the customerId standard ^[a-z][a-z0-9]{2,7}$ (T237). MANDATORY.
    Drives Phase 4 (Web Resources) target env resolution: the sprk_dataverseenvironment
    registry is queried for the row whose sprk_customerid eq '{CustomerId}'; platform rows
    with no customerId (e.g. 'Dev') fall back to sprk_name / sprk_envaccountdomain. The
    row's sprk_dataverseurl becomes the Phase 4 deployment target. Per §4D I1 / FR-28: NO hardcoded default; missing
    -CustomerId errors immediately.

.PARAMETER AdminEnvironmentUrl
    Dataverse URL of the platform admin environment hosting the sprk_dataverseenvironment
    registry. Defaults to $env:SPAARKE_ADMIN_DATAVERSE_URL. When neither is set, falls
    back to the first entry in config/environments.json marked isPlatformAdmin:true,
    otherwise the first non-template entry (with a warning).

.PARAMETER Version
    Release version tag in v{major}.{minor}.{patch} format (e.g., v1.2.0).
    If omitted, auto-suggests based on the latest git tag.

.PARAMETER SkipPhase
    Array of phase names to skip. Valid values: Build, BffApi, OntologyConfig, Solutions, WebResources, Validation.
    OntologyConfig is Phase 2b (the worklist and the external record Documents, Invoices, Events and invoice Files grid configurations); skipping it does NOT block Phase 3, so it may run
    without the configuration in place (D-185). A FAILED BFF or a failed Phase 2b blocks Phase 3 regardless.

.PARAMETER SkipBuild
    Shortcut for -SkipPhase Build. Skips the client component build phase.

.PARAMETER StopOnFailure
    Stop deploying to remaining environments if a deployment fails.
    Default: $true

.PARAMETER ClientSecret
    IGNORED since T218f (2026-10-08). Phase 3 imports with the operator's own az/pac sign-in (NFR-11) — no service
    principal secret. Kept so existing invocations do not break; passing it prints a warning.

.EXAMPLE
    .\scripts\Deploy-Release.ps1 -EnvironmentUrl dev -CustomerId acme
    # Full release pipeline: Phases 1/2/3/5 target the dev env; Phase 4 (Web
    # Resources) targets whatever env the acme customer registry row points at.

.EXAMPLE
    .\scripts\Deploy-Release.ps1 -EnvironmentUrl dev, https://myenv.crm.dynamics.com -CustomerId acme -Version v2.1.0
    # Phases 1/2/3/5 loop dev then the second environment; Phase 4 targets acme's registry-resolved env
    # (idempotent — same customer env each iteration). Tags as v2.1.0.

.EXAMPLE
    .\scripts\Deploy-Release.ps1 -EnvironmentUrl https://myenv.crm.dynamics.com -CustomerId acme `
        -SkipBuild -SkipPhase BffApi,Solutions,Validation
    # H9 handler invocation pattern: only Phase 4 runs; target env comes from
    # the acme registry lookup; other phases skipped.

.EXAMPLE
    .\scripts\Deploy-Release.ps1 -EnvironmentUrl https://myenv.crm.dynamics.com -CustomerId acme -WhatIf
    # Preview the full release pipeline without executing anything.

.NOTES
    Project: spaarke-production-release-procedure
    Task: PRPR-023
    Phase 4 hardening: customer-provisioning-orchestration-r1 task 013 (Gap 2 / FR-28)
#>

[CmdletBinding(SupportsShouldProcess)]
param(
    [Parameter(Mandatory)]
    [string[]]$EnvironmentUrl,

    # Gap 2 / FR-28 / §4D I1: -CustomerId is Mandatory. NO hardcoded default.
    # Missing value produces PowerShell's built-in mandatory-parameter diagnostic
    # (non-zero exit) BEFORE any deployment side-effect.
    [Parameter(Mandatory)]
    [ValidatePattern('^[a-z][a-z0-9]{2,7}$', Options = 'None')]  # the customerId standard (AZURE-RESOURCE-NAMING-CONVENTION.md; T237)
    [string]$CustomerId,

    [ValidatePattern('^v\d+\.\d+\.\d+$')]
    [string]$Version,

    # OntologyConfig = Phase 2b. Skipping it is an explicit operator choice: Phase 3 is then NOT blocked, and may remove
    # policy Read before the worklist configuration is in place (D-185).
    [ValidateSet('Build', 'BffApi', 'OntologyConfig', 'Solutions', 'WebResources', 'Validation')]
    [string[]]$SkipPhase = @(),

    [switch]$SkipBuild,

    [bool]$StopOnFailure = $true,

    [string]$ClientSecret,

    # Platform admin Dataverse env hosting the sprk_dataverseenvironment registry.
    # Resolution order: explicit param -> $env:SPAARKE_ADMIN_DATAVERSE_URL ->
    # config/environments.json (isPlatformAdmin:true) -> first non-template entry.
    [string]$AdminEnvironmentUrl = $env:SPAARKE_ADMIN_DATAVERSE_URL
)

$ErrorActionPreference = "Stop"
$ScriptStartTime = Get-Date
$ScriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$RepoRoot = Split-Path -Parent $ScriptDir

# ─────────────────────────────────────────────────────────────────────
# Helpers
# ─────────────────────────────────────────────────────────────────────

function Write-Phase {
    param([string]$Phase, [string]$Message)
    Write-Host ""
    Write-Host "━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━" -ForegroundColor Cyan
    Write-Host "  $Phase — $Message" -ForegroundColor Cyan
    Write-Host "━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━━" -ForegroundColor Cyan
}

function Write-Step {
    param([string]$Message)
    Write-Host "  ► $Message" -ForegroundColor White
}

function Write-Ok {
    param([string]$Message)
    Write-Host "  ✓ $Message" -ForegroundColor Green
}

function Write-Warn {
    param([string]$Message)
    Write-Host "  ⚠ $Message" -ForegroundColor Yellow
}

function Write-Fail {
    param([string]$Message)
    Write-Host "  ✗ $Message" -ForegroundColor Red
}

function Get-ElapsedString {
    param([datetime]$Start)
    $elapsed = (Get-Date) - $Start
    if ($elapsed.TotalMinutes -ge 1) {
        return "{0:N0}m {1:N0}s" -f [math]::Floor($elapsed.TotalMinutes), $elapsed.Seconds
    }
    return "{0:N1}s" -f $elapsed.TotalSeconds
}

function Test-PhaseSkipped {
    param([string]$PhaseName)
    return ($SkipPhase -contains $PhaseName)
}

# Phase 2b: apply, then verify, ONE grid configuration row for one environment (the worklist row, ontology task 164, D-185;
# and the external record Documents row, D-28 / #2963). Both scripts take the same parameters (-DataverseUrl, -WhatIf, -Verify,
# -RequireRow) and the same exit-code contract. Returns $true when both calls succeed, $false otherwise (a non-zero exit or an
# exception from either call). Under -WhatIf only the apply runs, in -WhatIf mode, and the verify is skipped (nothing was
# written to verify). The sign-in is the operator's own `az` session, as in Phase 3 (NFR-11); no service principal and no client
# secret. $Label names the row in the log ("Worklist", "External record documents").
function Invoke-GridConfigApplyVerify {
    param(
        [Parameter(Mandatory)][string]$ApplyScript,
        [Parameter(Mandatory)][string]$DataverseUrl,
        [Parameter(Mandatory)][string]$Label,
        [bool]$WhatIfMode
    )
    $scriptName = Split-Path -Leaf $ApplyScript
    if (-not (Test-Path -LiteralPath $ApplyScript)) {
        Write-Fail "$Label configuration script not found: $ApplyScript"
        return $false
    }
    try {
        $global:LASTEXITCODE = 0   # a stale code from an earlier native call must not decide this phase
        Write-Step "Apply the $Label grid configuration$(if ($WhatIfMode) { ' (-WhatIf)' })"
        & $ApplyScript -DataverseUrl $DataverseUrl -WhatIf:$WhatIfMode | Out-Host
        if ($LASTEXITCODE -and $LASTEXITCODE -ne 0) {
            throw "$scriptName exited with code $LASTEXITCODE"
        }
        if (-not $WhatIfMode) {
            Write-Step "Verify the $Label grid configuration row (-Verify -RequireRow)"
            $global:LASTEXITCODE = 0
            & $ApplyScript -DataverseUrl $DataverseUrl -Verify -RequireRow | Out-Host
            if ($LASTEXITCODE -and $LASTEXITCODE -ne 0) {
                throw "$scriptName -Verify -RequireRow exited with code $LASTEXITCODE"
            }
        }
        return $true
    } catch {
        Write-Fail "$Label grid configuration failed: $_"
        return $false
    }
}

# Phase 2b for one environment: the worklist row (ontology task 164, D-185), then, when -DocumentsApplyScript is given, the
# external record Documents row (D-28 / #2963: the external SPA's record Documents list reads it; absent, every record's
# Documents section shows a load error and no Upload), then, when -InvoicesApplyScript is given, the external record Invoices row
# (D-25 / #2960: the record Invoices list of a Project or Matter reads it), then -EventsApplyScript (the external record Events row) and
# -FilesApplyScript (the external invoice Files row; D-25 / #2960). Each step runs only after the one before it succeeded,
# and the phase is $true only when every step succeeded; any failure blocks Phase 3 through the gate. -FailedStep ([ref]) receives
# which step failed: 'worklist' | 'documents' | 'invoices' | 'events' | 'files' (left '' when all succeeded), so the Phase 3 message can name it.
function Invoke-OntologyConfigPhase {
    param(
        [Parameter(Mandatory)][string]$ApplyScript,
        [Parameter(Mandatory)][string]$DataverseUrl,
        [bool]$WhatIfMode,
        [string]$DocumentsApplyScript,
        [string]$InvoicesApplyScript,
        [string]$EventsApplyScript,
        [string]$FilesApplyScript,
        [ref]$FailedStep
    )
    if ($FailedStep) { $FailedStep.Value = '' }
    $ok = [bool](Invoke-GridConfigApplyVerify -ApplyScript $ApplyScript -DataverseUrl $DataverseUrl -Label 'Worklist' -WhatIfMode $WhatIfMode)
    if (-not $ok) {
        if ($FailedStep) { $FailedStep.Value = 'worklist' }
        return $ok
    }
    if ($DocumentsApplyScript) {
        $ok = [bool](Invoke-GridConfigApplyVerify -ApplyScript $DocumentsApplyScript -DataverseUrl $DataverseUrl -Label 'External record documents' -WhatIfMode $WhatIfMode)
        if (-not $ok) {
            if ($FailedStep) { $FailedStep.Value = 'documents' }
            return $ok
        }
    }
    if ($InvoicesApplyScript) {
        $ok = [bool](Invoke-GridConfigApplyVerify -ApplyScript $InvoicesApplyScript -DataverseUrl $DataverseUrl -Label 'External record invoices' -WhatIfMode $WhatIfMode)
        if (-not $ok) {
            if ($FailedStep) { $FailedStep.Value = 'invoices' }
            return $ok
        }
    }
    if ($EventsApplyScript) {
        $ok = [bool](Invoke-GridConfigApplyVerify -ApplyScript $EventsApplyScript -DataverseUrl $DataverseUrl -Label 'External record events' -WhatIfMode $WhatIfMode)
        if (-not $ok) {
            if ($FailedStep) { $FailedStep.Value = 'events' }
            return $ok
        }
    }
    if ($FilesApplyScript) {
        $ok = [bool](Invoke-GridConfigApplyVerify -ApplyScript $FilesApplyScript -DataverseUrl $DataverseUrl -Label 'External invoice files' -WhatIfMode $WhatIfMode)
        if (-not $ok -and $FailedStep) { $FailedStep.Value = 'files' }
    }
    return $ok
}

# Pure gate for Phase 2b / Phase 3 of ONE environment (ontology task 164, D-185). The loop decides from this result alone.
#   RunConfig     - Phase 2b runs: the BFF did not fail and the operator did not skip the phase.
#   Phase3Allowed - the SpaarkeMaster import may run: never after a failed BFF (the old BFF cannot read the new configuration),
#                   never when the configuration did not run or failed; an explicit -SkipPhase OntologyConfig does not block it.
#   Reason        - bff-failed | skipped | config-not-run | config-failed | ok
#   FailedStep    - with Reason config-failed: 'worklist' | 'documents' | 'invoices' | 'events' | 'files' (the step Invoke-OntologyConfigPhase reported; 'unknown'
#                   when none was reported); '' for every other reason. The Phase 3 message names it.
function Get-OntologyGate {
    param(
        [Parameter(Mandatory)][bool]$BffFailed,
        [Parameter(Mandatory)][bool]$SkipConfig,
        [bool]$ConfigRan = $false,
        [bool]$ConfigOk = $false,
        [string]$ConfigFailedStep = ''
    )
    $runConfig = (-not $BffFailed) -and (-not $SkipConfig)
    if ($BffFailed) { $reason = 'bff-failed'; $p3 = $false }
    elseif ($SkipConfig) { $reason = 'skipped'; $p3 = $true }
    elseif (-not $ConfigRan) { $reason = 'config-not-run'; $p3 = $false }
    elseif (-not $ConfigOk) { $reason = 'config-failed'; $p3 = $false }
    else { $reason = 'ok'; $p3 = $true }
    $failedStep = ''
    if ($reason -eq 'config-failed') { $failedStep = if ($ConfigFailedStep) { $ConfigFailedStep } else { 'unknown' } }
    return [pscustomobject]@{ RunConfig = $runConfig; Phase3Allowed = $p3; Reason = $reason; FailedStep = $failedStep }
}

# ─────────────────────────────────────────────────────────────────────
# Environment Resolution
# ─────────────────────────────────────────────────────────────────────

$envConfigPath = Join-Path $RepoRoot "config/environments.json"
if (-not (Test-Path $envConfigPath)) {
    Write-Fail "Environment registry not found: $envConfigPath"
    exit 1
}

$envRegistry = (Get-Content $envConfigPath -Raw | ConvertFrom-Json).environments

function Resolve-Environment {
    param([string]$UrlOrName)

    # Try by name first (case-insensitive)
    $envNames = $envRegistry.PSObject.Properties | Where-Object { $_.Name -ne '_template' } | Select-Object -ExpandProperty Name
    foreach ($name in $envNames) {
        if ($name -ieq $UrlOrName) {
            $cfg = $envRegistry.$name
            return [PSCustomObject]@{
                Name          = $name
                DisplayName   = $cfg.displayName
                DataverseUrl  = $cfg.dataverseUrl.TrimEnd('/')
                BffApiUrl     = $cfg.bffApiUrl.TrimEnd('/')
                AppServiceName = $cfg.appServiceName
                AppServiceSlot = $cfg.appServiceSlot
                ResourceGroup = $cfg.resourceGroup
                KeyVaultName  = $cfg.keyVaultName
                TenantId      = $cfg.tenantId
                SpClientId    = $cfg.servicePrincipal.clientId
                SolutionPackageType = $cfg.solutionPackageType
            }
        }
    }

    # Try by Dataverse URL match
    $normalizedUrl = $UrlOrName.TrimEnd('/')
    foreach ($name in $envNames) {
        $cfg = $envRegistry.$name
        if ($cfg.dataverseUrl.TrimEnd('/') -ieq $normalizedUrl) {
            return [PSCustomObject]@{
                Name          = $name
                DisplayName   = $cfg.displayName
                DataverseUrl  = $cfg.dataverseUrl.TrimEnd('/')
                BffApiUrl     = $cfg.bffApiUrl.TrimEnd('/')
                AppServiceName = $cfg.appServiceName
                AppServiceSlot = $cfg.appServiceSlot
                ResourceGroup = $cfg.resourceGroup
                KeyVaultName  = $cfg.keyVaultName
                TenantId      = $cfg.tenantId
                SpClientId    = $cfg.servicePrincipal.clientId
                SolutionPackageType = $cfg.solutionPackageType
            }
        }
    }

    return $null
}

function Resolve-CustomerEnvironmentFromRegistry {
    <#
    .SYNOPSIS
        Resolves a customer's target Dataverse environment via the sprk_dataverseenvironment
        registry (Gap 2 / FR-28 / §4D I1 — no hardcoded tenant/env in provisioning scripts).
    .DESCRIPTION
        Queries the platform admin Dataverse env for a sprk_dataverseenvironment record
        matching the supplied CustomerId: sprk_customerid first (the id of record — T237 made
        sprk_name the customer's display name), then sprk_name OR sprk_envaccountdomain among
        platform rows only (sprk_customerid eq null).
        Returns the record's sprk_dataverseurl (customer's environment URL) plus metadata.
        Fails fast (throws) if the registry lookup returns zero rows OR the row has an
        empty sprk_dataverseurl. Called by Phase 4 to determine its deployment target.
    #>
    param(
        [Parameter(Mandatory)][string]$CustomerId,
        [Parameter(Mandatory)][string]$AdminEnvUrl
    )

    $normalizedAdminUrl = $AdminEnvUrl.TrimEnd('/')
    Write-Step "Registry lookup: customerId='$CustomerId' via $normalizedAdminUrl"

    $tokenRaw = az account get-access-token --resource $normalizedAdminUrl --query accessToken -o tsv 2>&1
    if ($LASTEXITCODE -ne 0 -or -not $tokenRaw) {
        throw "Registry lookup failed: cannot acquire Dataverse access token for $normalizedAdminUrl (az exit=$LASTEXITCODE). Ensure 'az login' has been run with an account that has access to the admin Dataverse env."
    }

    $escapedId = $CustomerId.Replace("'", "''")
    $select = "sprk_dataverseenvironmentid,sprk_name,sprk_dataverseurl,sprk_environmenttype,sprk_envaccountdomain"
    $encodedSelect = [System.Uri]::EscapeDataString($select)

    $headers = @{
        'Authorization'    = "Bearer $tokenRaw"
        'Accept'           = 'application/json'
        'OData-MaxVersion' = '4.0'
        'OData-Version'    = '4.0'
    }

    # sprk_customerid is the id of record (alternate key). Platform rows (Dev, Demo) carry none and
    # are matched by name / account domain only when no customer row matches. The fallback is limited
    # to rows WITHOUT a customerId: sprk_name now holds a customer's display name, so an unregistered
    # id that equals some customer's display name must not resolve to that customer's environment.
    $response = $null
    foreach ($filter in @(
        "sprk_customerid eq '$escapedId' and statecode eq 0",
        "(sprk_name eq '$escapedId' or sprk_envaccountdomain eq '$escapedId') and sprk_customerid eq null and statecode eq 0"
    )) {
        $encodedFilter = [System.Uri]::EscapeDataString($filter)
        $uri = "$normalizedAdminUrl/api/data/v9.2/sprk_dataverseenvironments?`$filter=$encodedFilter&`$select=$encodedSelect&`$top=1"
        try {
            $response = Invoke-RestMethod -Uri $uri -Headers $headers -Method GET -ErrorAction Stop
        } catch {
            throw "Registry lookup HTTP failure at $normalizedAdminUrl : $_"
        }
        if ($response.value -and $response.value.Count -gt 0) { break }
    }

    if (-not $response.value -or $response.value.Count -eq 0) {
        throw "Registry lookup found NO sprk_dataverseenvironment row for customerId='$CustomerId' in $normalizedAdminUrl. Verify the customer registry record exists with sprk_customerid eq '$CustomerId' (or, for a platform row, sprk_name / sprk_envaccountdomain eq '$CustomerId'). No hardcoded fallback — Gap 2 / FR-28 forbids default env."
    }

    $rec = $response.value[0]
    if ([string]::IsNullOrWhiteSpace($rec.sprk_dataverseurl)) {
        throw "Registry row for customerId='$CustomerId' has empty sprk_dataverseurl (registryId=$($rec.sprk_dataverseenvironmentid)). Cannot resolve Phase 4 target."
    }

    return [PSCustomObject]@{
        CustomerId      = $CustomerId
        RegistryId      = $rec.sprk_dataverseenvironmentid
        RegistryName    = $rec.sprk_name
        DataverseUrl    = $rec.sprk_dataverseurl.TrimEnd('/')
        EnvironmentType = $rec.sprk_environmenttype
        AccountDomain   = $rec.sprk_envaccountdomain
    }
}

# ─────────────────────────────────────────────────────────────────────
# Merge SkipBuild into SkipPhase
# ─────────────────────────────────────────────────────────────────────

if ($SkipBuild -and -not (Test-PhaseSkipped 'Build')) {
    $SkipPhase += 'Build'
}

# ─────────────────────────────────────────────────────────────────────
# Resolve all target environments
# ─────────────────────────────────────────────────────────────────────

$targetEnvironments = @()
foreach ($urlOrName in $EnvironmentUrl) {
    $resolved = Resolve-Environment $urlOrName
    if (-not $resolved) {
        Write-Fail "Cannot resolve environment '$urlOrName' — not found in $envConfigPath"
        Write-Host "  Available environments:" -ForegroundColor Gray
        $envRegistry.PSObject.Properties | Where-Object { $_.Name -ne '_template' } | ForEach-Object {
            Write-Host "    - $($_.Name) ($($_.Value.dataverseUrl))" -ForegroundColor Gray
        }
        exit 1
    }
    $targetEnvironments += $resolved
}

# ─────────────────────────────────────────────────────────────────────
# Phase 0: Pre-flight Checks
# ─────────────────────────────────────────────────────────────────────

Write-Phase "Phase 0" "Pre-flight Checks"
$preflightFailed = $false

# 0a. Git status clean
Write-Step "Checking git working tree..."
$gitStatus = git -C $RepoRoot status --porcelain 2>&1
if ($gitStatus) {
    Write-Fail "Working tree is not clean. Commit or stash changes before releasing."
    $gitStatus | ForEach-Object { Write-Host "    $_" -ForegroundColor Gray }
    $preflightFailed = $true
} else {
    Write-Ok "Working tree is clean"
}

# 0b. On master or release branch
Write-Step "Checking branch..."
$branch = git -C $RepoRoot rev-parse --abbrev-ref HEAD 2>&1
if ($branch -notmatch '^(master|main|release/.*)$') {
    Write-Warn "Current branch '$branch' is not master or a release branch"
    Write-Host "    Expected: master, main, or release/*" -ForegroundColor Gray
    # Warning only — allow force deployment from feature branches during development
} else {
    Write-Ok "On branch: $branch"
}

# 0c. BFF URL validation — no /api suffix
Write-Step "Validating BFF API URLs in environment registry..."
$bffUrlIssues = @()
foreach ($env in $targetEnvironments) {
    if ($env.BffApiUrl -match '/api\s*$') {
        $bffUrlIssues += "$($env.Name): $($env.BffApiUrl) — MUST NOT end with /api"
    }
}
if ($bffUrlIssues.Count -gt 0) {
    Write-Fail "BFF URL validation failed (URLs must be host only, no /api suffix):"
    $bffUrlIssues | ForEach-Object { Write-Host "    $_" -ForegroundColor Red }
    $preflightFailed = $true
} else {
    Write-Ok "All BFF API URLs are host-only (no /api suffix)"
}

# 0d. Azure CLI authenticated
Write-Step "Checking Azure CLI authentication..."
$azAccount = az account show --output json 2>&1
if ($LASTEXITCODE -ne 0) {
    Write-Fail "Azure CLI not authenticated. Run 'az login' first."
    $preflightFailed = $true
} else {
    $accountInfo = $azAccount | ConvertFrom-Json
    Write-Ok "Azure CLI: $($accountInfo.user.name) (tenant: $($accountInfo.tenantId))"
}

# 0e. PAC CLI authenticated
Write-Step "Checking PAC CLI authentication..."
$pacWho = pac org who 2>&1
if ($LASTEXITCODE -ne 0) {
    Write-Fail "PAC CLI not authenticated. Run 'pac auth create' first."
    $preflightFailed = $true
} else {
    Write-Ok "PAC CLI authenticated"
}

if ($preflightFailed) {
    Write-Host ""
    Write-Fail "Pre-flight checks failed. Fix the issues above before releasing."
    exit 1
}

Write-Ok "All pre-flight checks passed"

# ─────────────────────────────────────────────────────────────────────
# Version auto-suggest
# ─────────────────────────────────────────────────────────────────────

if (-not $Version) {
    Write-Step "Auto-suggesting version from latest git tag..."
    $latestTag = git -C $RepoRoot describe --tags --abbrev=0 2>&1
    if ($LASTEXITCODE -eq 0 -and $latestTag -match '^v(\d+)\.(\d+)\.(\d+)$') {
        $major = [int]$Matches[1]
        $minor = [int]$Matches[2]
        $patch = [int]$Matches[3] + 1
        $Version = "v$major.$minor.$patch"
        Write-Ok "Latest tag: $latestTag — suggesting: $Version"
    } else {
        $Version = "v1.0.0"
        Write-Ok "No previous tags found — suggesting: $Version"
    }

    if (-not $WhatIfPreference) {
        Write-Host ""
        $confirm = Read-Host "  Use version $Version? (Y/n)"
        if ($confirm -and $confirm -inotin @('y', 'yes', '')) {
            $Version = Read-Host "  Enter version (v{major}.{minor}.{patch})"
            if ($Version -notmatch '^v\d+\.\d+\.\d+$') {
                Write-Fail "Invalid version format. Expected v{major}.{minor}.{patch}"
                exit 1
            }
        }
    }
}

# ─────────────────────────────────────────────────────────────────────
# Phase 3 identity (T218f): the operator's own sign-in — no service principal secret
# ─────────────────────────────────────────────────────────────────────

if ($ClientSecret) {
    Write-Warn "-ClientSecret is ignored since T218f: Phase 3 imports SpaarkeMaster with your own az/pac sign-in."
}

# ─────────────────────────────────────────────────────────────────────
# Print Release Plan
# ─────────────────────────────────────────────────────────────────────

Write-Host ""
Write-Host "┌─────────────────────────────────────────────────────────────────┐" -ForegroundColor Magenta
Write-Host "│  RELEASE PLAN                                                   │" -ForegroundColor Magenta
Write-Host "├─────────────────────────────────────────────────────────────────┤" -ForegroundColor Magenta
Write-Host "│  Version:      $Version" -ForegroundColor Magenta
Write-Host "│  Environments: $($targetEnvironments.Count)" -ForegroundColor Magenta
foreach ($env in $targetEnvironments) {
    Write-Host "│    • $($env.DisplayName) ($($env.DataverseUrl))" -ForegroundColor Magenta
}
Write-Host "│  Skipped:      $(if ($SkipPhase.Count -eq 0) { 'none' } else { $SkipPhase -join ', ' })" -ForegroundColor Magenta
Write-Host "│  StopOnFail:   $StopOnFailure" -ForegroundColor Magenta
Write-Host "└─────────────────────────────────────────────────────────────────┘" -ForegroundColor Magenta

# ─────────────────────────────────────────────────────────────────────
# Phase 4 target — resolve customer env via sprk_dataverseenvironment registry
# (Gap 2 / FR-28 / §4D I1 — no hardcoded default; customerId-driven).
# Resolved ONCE up front so all loop iterations share the same customer target
# (Phase 4 is idempotent per customer). Skipped only if WebResources is skipped.
# ─────────────────────────────────────────────────────────────────────

$phase4CustomerEnv = $null
if (-not (Test-PhaseSkipped 'WebResources')) {
    $resolvedAdminUrl = $AdminEnvironmentUrl
    if (-not $resolvedAdminUrl) {
        $adminEntry = $envRegistry.PSObject.Properties |
            Where-Object { $_.Name -ne '_template' -and $_.Value.PSObject.Properties['isPlatformAdmin'] -and $_.Value.isPlatformAdmin -eq $true } |
            Select-Object -First 1
        if ($adminEntry) {
            $resolvedAdminUrl = $adminEntry.Value.dataverseUrl
        }
    }
    if (-not $resolvedAdminUrl) {
        $firstEntry = $envRegistry.PSObject.Properties |
            Where-Object { $_.Name -ne '_template' } |
            Select-Object -First 1
        if ($firstEntry) {
            $resolvedAdminUrl = $firstEntry.Value.dataverseUrl
            Write-Warn "AdminEnvironmentUrl not set; falling back to '$($firstEntry.Name)' ($resolvedAdminUrl) as registry lookup source. Set -AdminEnvironmentUrl or `$env:SPAARKE_ADMIN_DATAVERSE_URL for explicit control."
        }
    }
    if (-not $resolvedAdminUrl) {
        Write-Fail "Cannot resolve admin Dataverse env URL for registry lookup. Provide -AdminEnvironmentUrl or set `$env:SPAARKE_ADMIN_DATAVERSE_URL, or add an entry to config/environments.json."
        exit 1
    }

    if ($WhatIfPreference) {
        Write-Phase "Phase 4 Preflight" "Registry lookup (WhatIf) — customerId=$CustomerId adminEnv=$resolvedAdminUrl"
        $phase4CustomerEnv = [PSCustomObject]@{
            CustomerId      = $CustomerId
            RegistryId      = '<whatif>'
            RegistryName    = "<whatif:$CustomerId>"
            DataverseUrl    = "<whatif:resolved-from-registry>"
            EnvironmentType = $null
            AccountDomain   = $CustomerId
        }
        Write-Ok "WhatIf: registry lookup would resolve customerId='$CustomerId'"
    } else {
        Write-Phase "Phase 4 Preflight" "Resolve customer env from registry"
        try {
            $phase4CustomerEnv = Resolve-CustomerEnvironmentFromRegistry `
                -CustomerId $CustomerId `
                -AdminEnvUrl $resolvedAdminUrl
            Write-Ok "Registry resolved: customerId='$CustomerId' -> env=$($phase4CustomerEnv.DataverseUrl) (registryId=$($phase4CustomerEnv.RegistryId))"
        } catch {
            Write-Fail "Phase 4 preflight failed: $_"
            exit 1
        }
    }
}

# ─────────────────────────────────────────────────────────────────────
# Phase 1: Build
# ─────────────────────────────────────────────────────────────────────

if (Test-PhaseSkipped 'Build') {
    Write-Phase "Phase 1" "Build — SKIPPED"
} else {
    Write-Phase "Phase 1" "Build All Client Components"
    $buildStart = Get-Date

    $buildScript = Join-Path $ScriptDir "Build-AllClientComponents.ps1"
    if (-not (Test-Path $buildScript)) {
        Write-Fail "Build script not found: $buildScript"
        exit 1
    }

    if ($PSCmdlet.ShouldProcess("All client components", "Build")) {
        & $buildScript
        if ($LASTEXITCODE -and $LASTEXITCODE -ne 0) {
            Write-Fail "Build failed (exit code: $LASTEXITCODE)"
            exit 1
        }
        Write-Ok "Build completed in $(Get-ElapsedString $buildStart)"
    }
}

# ─────────────────────────────────────────────────────────────────────
# Per-environment deployment loop (Phases 2–5)
# ─────────────────────────────────────────────────────────────────────

$envResults = @()

for ($i = 0; $i -lt $targetEnvironments.Count; $i++) {
    $env = $targetEnvironments[$i]
    $envStart = Get-Date
    $envNum = $i + 1
    $envFailed = $false
    $bffFailed = $false              # Phase 2 FAILED for THIS environment (not skipped, not declined by -WhatIf)
    $configRan = $false              # Phase 2b ran for THIS environment
    $configOk = $false               # ... and succeeded
    $configFailedStep = ''           # ... or which step failed: worklist | documents | invoices | events | files

    Write-Host ""
    Write-Host "╔═════════════════════════════════════════════════════════════════╗" -ForegroundColor Yellow
    Write-Host "║  Environment $envNum/$($targetEnvironments.Count): $($env.DisplayName)" -ForegroundColor Yellow
    Write-Host "║  $($env.DataverseUrl)" -ForegroundColor Yellow
    Write-Host "╚═════════════════════════════════════════════════════════════════╝" -ForegroundColor Yellow

    # ── Phase 2: BFF API ──────────────────────────────────────────

    if (Test-PhaseSkipped 'BffApi') {
        Write-Phase "Phase 2" "BFF API — SKIPPED"
    } else {
        Write-Phase "Phase 2" "BFF API → $($env.AppServiceName)"
        $phaseStart = Get-Date

        $bffScript = Join-Path $ScriptDir "Deploy-BffApi.ps1"
        if (-not (Test-Path $bffScript)) {
            Write-Fail "BFF deploy script not found: $bffScript"
            $envFailed = $true
            $bffFailed = $true
        } else {
            $bffParams = @{
                Environment       = "production"
                ResourceGroupName = $env.ResourceGroup
                AppServiceName    = $env.AppServiceName
                UseSlotDeploy     = $true
                SkipBuild         = $true  # Already built in Phase 1
            }

            if ($PSCmdlet.ShouldProcess("$($env.AppServiceName) (slot: $($env.AppServiceSlot))", "Deploy BFF API")) {
                try {
                    & $bffScript @bffParams
                    if ($LASTEXITCODE -and $LASTEXITCODE -ne 0) {
                        throw "Deploy-BffApi.ps1 exited with code $LASTEXITCODE"
                    }
                    Write-Ok "BFF API deployed in $(Get-ElapsedString $phaseStart)"
                } catch {
                    Write-Fail "BFF API deployment failed: $_"
                    $envFailed = $true
                    $bffFailed = $true
                }
            }
        }
    }

    # ── Phase 2b: Ontology configuration (task 164, D-185) ─────────
    # The worklist grid configuration row must be in place before Phase 3 (the SpaarkeMaster import carries the role change
    # that removes policy Read), and it must follow a SUCCESSFUL BFF: the old BFF cannot read the new configuration (it loses rule
    # names and severity). Get-OntologyGate alone decides both; the loop consults nothing else.

    $gate = Get-OntologyGate -BffFailed $bffFailed -SkipConfig (Test-PhaseSkipped 'OntologyConfig')
    if ($gate.RunConfig) {
        Write-Phase "Phase 2b" "Ontology configuration → $($env.DataverseUrl)"
        $phaseStart = Get-Date
        $applyScript = Join-Path $ScriptDir 'Apply-WorklistGridConfiguration.ps1'
        $documentsApplyScript = Join-Path $ScriptDir 'Apply-ExternalRecordDocumentsGridConfiguration.ps1'
        $configRan = $true
        $invoicesApplyScript = Join-Path $ScriptDir 'Apply-ExternalRecordInvoicesGridConfiguration.ps1'
        $eventsApplyScript = Join-Path $ScriptDir 'Apply-ExternalRecordEventsGridConfiguration.ps1'
        $filesApplyScript = Join-Path $ScriptDir 'Apply-ExternalInvoiceFilesGridConfiguration.ps1'
        $configOk = [bool](Invoke-OntologyConfigPhase -ApplyScript $applyScript -DocumentsApplyScript $documentsApplyScript -InvoicesApplyScript $invoicesApplyScript -EventsApplyScript $eventsApplyScript -FilesApplyScript $filesApplyScript -DataverseUrl $env.DataverseUrl -WhatIfMode $WhatIfPreference -FailedStep ([ref]$configFailedStep))
        if ($configOk) {
            Write-Ok "Ontology configuration phase done in $(Get-ElapsedString $phaseStart)"
        } else {
            $envFailed = $true
        }
    } elseif ($gate.Reason -eq 'bff-failed') {
        Write-Phase "Phase 2b" "Ontology configuration — SKIPPED (BFF failed)"
    } else {
        Write-Phase "Phase 2b" "Ontology configuration — SKIPPED"
        Write-Warn "-SkipPhase OntologyConfig is an explicit choice: it skips the worklist, the external record Documents, Invoices and Events and the external invoice Files grid configuration rows. Phase 3 is NOT blocked and may remove policy Read before the worklist configuration is in place (D-185); without the Documents row every external record's Documents section shows a load error and no Upload (D-28), and without the Invoices, Events or Files row that section shows a load error (D-25)."
    }
    $gate = Get-OntologyGate -BffFailed $bffFailed -SkipConfig (Test-PhaseSkipped 'OntologyConfig') -ConfigRan $configRan -ConfigOk $configOk -ConfigFailedStep $configFailedStep

    # ── Phase 3: Dataverse Solutions ──────────────────────────────

    if (-not $gate.Phase3Allowed) {
        # D-185 fail-closed: independent of -StopOnFailure.
        if ($gate.Reason -eq 'bff-failed') {
            Write-Phase "Phase 3" "Dataverse Solutions — SKIPPED (BFF failed)"
            Write-Fail "Phase 3 did not run for $($env.DisplayName): the BFF (Phase 2) failed, so the worklist configuration was not applied, and the SpaarkeMaster import carries the D-185 role change that needs it first (gate: $($gate.Reason))."
        } else {
            Write-Phase "Phase 3" "Dataverse Solutions — SKIPPED (ontology configuration $(if ($gate.Reason -eq 'config-failed') { 'failed' } else { 'did not run' }))"
            $stepName = switch ($gate.FailedStep) {
                'documents' { 'the external record Documents grid configuration (apply or -Verify -RequireRow) failed' }
                'invoices' { 'the external record Invoices grid configuration (apply or -Verify -RequireRow) failed' }
                'events' { 'the external record Events grid configuration (apply or -Verify -RequireRow) failed' }
                'files' { 'the external invoice Files grid configuration (apply or -Verify -RequireRow) failed' }
                'worklist' { 'the worklist grid configuration (apply or -Verify -RequireRow) failed' }
                default { 'the ontology configuration did not complete' }
            }
            $needs = if ($gate.FailedStep -eq 'documents') { 'Phase 3 stays blocked (conservative) until the Documents row is applied and in sync' } elseif ($gate.FailedStep -eq 'invoices') { 'Phase 3 stays blocked (conservative) until the Invoices row is applied and in sync' } elseif ($gate.FailedStep -eq 'events') { 'Phase 3 stays blocked (conservative) until the Events row is applied and in sync' } elseif ($gate.FailedStep -eq 'files') { 'Phase 3 stays blocked (conservative) until the Files row is applied and in sync' } else { 'the SpaarkeMaster import carries the D-185 role change and needs the worklist configuration first' }
            Write-Fail "Phase 3 did not run for $($env.DisplayName): $stepName; $needs (gate: $($gate.Reason), step: $(if ($gate.FailedStep) { $gate.FailedStep } else { 'none' }))."
        }
    } elseif ($envFailed -and $StopOnFailure) {
        Write-Phase "Phase 3" "Dataverse Solutions — SKIPPED (previous phase failed)"
    } elseif (Test-PhaseSkipped 'Solutions') {
        Write-Phase "Phase 3" "Dataverse Solutions — SKIPPED"
    } else {
        # T218f: the CI-published SpaarkeMaster, typed per environment (config/environments.json
        # solutionPackageType: managed | unmanaged | none). 'none' = never imported here (the authoring env).
        $packageType = $env.SolutionPackageType
        if ($packageType -eq 'none') {
            Write-Phase "Phase 3" "SpaarkeMaster — SKIPPED ($($env.Name) is the authoring environment: solutionPackageType none)"
        } elseif ($packageType -notin @('managed', 'unmanaged')) {
            Write-Phase "Phase 3" "SpaarkeMaster → $($env.DataverseUrl)"
            Write-Fail "config/environments.json gives $($env.Name) no solutionPackageType (managed | unmanaged | none) — Phase 3 refuses to guess."
            $envFailed = $true
        } else {
            Write-Phase "Phase 3" "SpaarkeMaster ($packageType) → $($env.DataverseUrl)"
            $phaseStart = Get-Date
            $importScript = Join-Path $ScriptDir 'solution-authoring/Import-SpaarkeMasterPackage.ps1'
            try {
                # The import script plans first (H6's rules) and honours -WhatIf itself, printing the plan.
                & $importScript -EnvironmentUrl $env.DataverseUrl -PackageType $packageType -WhatIf:$WhatIfPreference
                Write-Ok "SpaarkeMaster phase done in $(Get-ElapsedString $phaseStart)"
            } catch {
                Write-Fail "SpaarkeMaster import failed: $_"
                $envFailed = $true
            }
        }
    }

    # ── Phase 4: Web Resources (Gap 2 / FR-28 — customerId-driven) ──
    # Target env comes from the sprk_dataverseenvironment registry (resolved
    # up front as $phase4CustomerEnv), NOT from $env.DataverseUrl. -CustomerId
    # is mandatory; no hardcoded default env is permitted (§4D I1).

    if ($envFailed -and $StopOnFailure) {
        Write-Phase "Phase 4" "Web Resources — SKIPPED (previous phase failed)"
    } elseif (Test-PhaseSkipped 'WebResources') {
        Write-Phase "Phase 4" "Web Resources — SKIPPED"
    } else {
        # $phase4CustomerEnv is guaranteed non-null here (resolved before the loop;
        # failure would have exited already).
        $phase4TargetUrl = $phase4CustomerEnv.DataverseUrl
        Write-Phase "Phase 4" "Web Resources -> $phase4TargetUrl"
        Write-Host "  Phase 4 target: customerId=$CustomerId env=$phase4TargetUrl" -ForegroundColor Gray
        $phaseStart = Get-Date

        $wrScript = Join-Path $ScriptDir "Deploy-AllWebResources.ps1"
        if (-not (Test-Path $wrScript)) {
            Write-Fail "Web resources deploy script not found: $wrScript"
            $envFailed = $true
        } else {
            $wrParams = @{
                DataverseUrl = $phase4TargetUrl
            }

            if ($PSCmdlet.ShouldProcess($phase4TargetUrl, "Deploy web resources (customerId=$CustomerId)")) {
                try {
                    & $wrScript @wrParams
                    if ($LASTEXITCODE -and $LASTEXITCODE -ne 0) {
                        throw "Deploy-AllWebResources.ps1 exited with code $LASTEXITCODE"
                    }
                    Write-Ok "Web resources deployed in $(Get-ElapsedString $phaseStart)"
                } catch {
                    Write-Fail "Web resource deployment failed: $_"
                    $envFailed = $true
                }
            }
        }
    }

    # ── Phase 5: Validation ───────────────────────────────────────

    if ($envFailed -and $StopOnFailure) {
        Write-Phase "Phase 5" "Validation — SKIPPED (previous phase failed)"
    } elseif (Test-PhaseSkipped 'Validation') {
        Write-Phase "Phase 5" "Validation — SKIPPED"
    } else {
        Write-Phase "Phase 5" "Validate → $($env.DisplayName)"
        $phaseStart = Get-Date

        $valScript = Join-Path $ScriptDir "Validate-DeployedEnvironment.ps1"
        if (-not (Test-Path $valScript)) {
            Write-Fail "Validation script not found: $valScript"
            $envFailed = $true
        } else {
            $valParams = @{
                DataverseUrl = $env.DataverseUrl
                BffApiUrl    = $env.BffApiUrl
            }

            if ($PSCmdlet.ShouldProcess("$($env.DisplayName)", "Validate deployed environment")) {
                try {
                    & $valScript @valParams
                    if ($LASTEXITCODE -and $LASTEXITCODE -ne 0) {
                        throw "Validate-DeployedEnvironment.ps1 exited with code $LASTEXITCODE"
                    }
                    Write-Ok "Validation passed in $(Get-ElapsedString $phaseStart)"
                } catch {
                    Write-Fail "Validation failed: $_"
                    $envFailed = $true
                }
            }
        }
    }

    # ── Record result ─────────────────────────────────────────────

    $envResults += [PSCustomObject]@{
        Environment = $env.DisplayName
        Url         = $env.DataverseUrl
        Status      = if ($envFailed) { "FAILED" } else { "OK" }
        Duration    = Get-ElapsedString $envStart
    }

    if ($envFailed -and $StopOnFailure -and ($i -lt $targetEnvironments.Count - 1)) {
        Write-Host ""
        Write-Warn "Stopping — StopOnFailure is enabled and $($env.DisplayName) failed."
        Write-Warn "Remaining environments will not be deployed."
        # Mark remaining environments as skipped
        for ($j = $i + 1; $j -lt $targetEnvironments.Count; $j++) {
            $envResults += [PSCustomObject]@{
                Environment = $targetEnvironments[$j].DisplayName
                Url         = $targetEnvironments[$j].DataverseUrl
                Status      = "SKIPPED"
                Duration    = "-"
            }
        }
        break
    }
}

# ─────────────────────────────────────────────────────────────────────
# Phase 6: Tag Release
# ─────────────────────────────────────────────────────────────────────

$anyFailed = $envResults | Where-Object { $_.Status -eq 'FAILED' }

if ($anyFailed) {
    Write-Phase "Phase 6" "Tag Release — SKIPPED (deployment failures detected)"
} else {
    Write-Phase "Phase 6" "Tag Release: $Version"

    if ($PSCmdlet.ShouldProcess("$Version", "Create and push git tag")) {
        try {
            git -C $RepoRoot tag -a $Version -m "Release $Version"
            if ($LASTEXITCODE -ne 0) { throw "git tag failed (exit code: $LASTEXITCODE)" }
            Write-Ok "Created tag: $Version"

            git -C $RepoRoot push origin $Version
            if ($LASTEXITCODE -ne 0) { throw "git push tag failed (exit code: $LASTEXITCODE)" }
            Write-Ok "Pushed tag to origin"
        } catch {
            Write-Fail "Tag creation failed: $_"
        }
    }
}

# ─────────────────────────────────────────────────────────────────────
# Summary Report
# ─────────────────────────────────────────────────────────────────────

$totalElapsed = Get-ElapsedString $ScriptStartTime

Write-Host ""
Write-Host "┌─────────────────────────────────────────────────────────────────┐" -ForegroundColor Cyan
Write-Host "│  RELEASE SUMMARY                                                │" -ForegroundColor Cyan
Write-Host "├─────────────────────────────────────────────────────────────────┤" -ForegroundColor Cyan
Write-Host "│  Version: $Version                                              " -ForegroundColor Cyan
Write-Host "│  Total:   $totalElapsed                                         " -ForegroundColor Cyan
Write-Host "├─────────────────────────────────────────────────────────────────┤" -ForegroundColor Cyan

foreach ($result in $envResults) {
    $statusColor = switch ($result.Status) {
        "OK"      { "Green" }
        "FAILED"  { "Red" }
        "SKIPPED" { "Yellow" }
    }
    $statusIcon = switch ($result.Status) {
        "OK"      { "✓" }
        "FAILED"  { "✗" }
        "SKIPPED" { "○" }
    }
    Write-Host "│  $statusIcon $($result.Environment.PadRight(20)) $($result.Status.PadRight(10)) $($result.Duration)" -ForegroundColor $statusColor
}

Write-Host "└─────────────────────────────────────────────────────────────────┘" -ForegroundColor Cyan

if ($anyFailed) {
    Write-Host ""
    Write-Fail "Release completed with failures. Review the output above."
    exit 1
} else {
    Write-Host ""
    Write-Ok "Release $Version completed successfully!"
    exit 0
}
