<#
.SYNOPSIS
    Deploy BFF API to Azure App Service with optional staging slot and zero-downtime swap.

.DESCRIPTION
    Multi-environment deployment for the Spaarke BFF API:
    1. Builds the decisions MCP App widget (npm; 3 MB size gate), then the API in Release mode, and verifies the widget is embedded
    2. Creates deployment package (zip)
    3. Deploys to target slot (production direct or staging slot)
    4. Verifies health check on deployed slot
    5. Swaps staging -> production (if using slot deploy)
    6. Verifies health check on production after swap
    7. Rolls back via swap-back if post-swap health check fails

    Supports dev, staging and production environments. Targets the az CLI's current subscription — for an environment in its own subscription run it with AZURE_CONFIG_DIR pointing at a private copy of the az config set to that subscription, rather than `az account set` on the shared context. (The old demo environment was retired 2026-10-14; the demo is now the ACME stamp built by the provisioning control plane, not deployed through this script.)
    Default parameters preserve backward compatibility with existing dev workflow.

.PARAMETER SkipBuild
    Skip the build step (use existing publish folder).

.PARAMETER Environment
    Target environment name (dev, staging, production). Used for display and publish configuration.
    Default: dev

.PARAMETER ResourceGroupName
    Azure resource group containing the App Service.
    Default: rg-spaarke-dev (dev environment, updated 2026-05-27 from migrated spe-infrastructure-westus2)

.PARAMETER AppServiceName
    Azure App Service name to deploy to.
    Default: spaarke-bff-dev (dev environment, updated 2026-05-27 from migrated spe-api-dev-67e2xz)

.PARAMETER UseSlotDeploy
    Deploy to staging slot first, then swap after health check.
    Enables zero-downtime deployment. Required for production.
    Default: $false (direct deploy for dev)

.PARAMETER SlotName
    Name of the deployment slot to use when UseSlotDeploy is enabled.
    Default: staging

.PARAMETER StopFirst
    Direct deploy without any overlap of the old and the new version: stop the app, deploy while it is stopped, compare the
    files on the server with the local build, and only then start it. The app is down for the whole step.
    Refused together with -UseSlotDeploy, and refused while another slot of the app is not stopped (that slot would keep
    another version running beside the new one) or while the platform's container logs cannot be read. Those logs prove that
    the old process has ended: "Stopped" is only the state Azure was told to reach.
    When anything fails after the stop, the app STAYS STOPPED and the script says so; run the same command again after
    fixing the cause. There is no automatic recovery in this mode.
    With -Environment production it asks for confirmation first, like every direct production deploy.

.PARAMETER StopWaitSeconds
    With -StopFirst: seconds to wait after the app reads Stopped, before the platform's logs are asked whether the old
    process has ended. They are asked again for up to 3 minutes more.
    Default: 30

.PARAMETER BeforeStop
    With -StopFirst: path of a .ps1 that runs right before the stop command, after every other check. It may wait (for a
    moment without users or jobs) and it decides: exit 0 stops the app; any other exit code, or an error, ends the deploy
    with nothing stopped or deployed.

.PARAMETER HealthCheckPath
    Path for health check verification (appended to App Service URL).
    Default: /healthz

.PARAMETER RollbackOnFailure
    If post-swap health check fails, automatically swap back to previous version.
    Only applies when UseSlotDeploy is enabled.
    Default: $true

.PARAMETER MaxHealthCheckRetries
    Maximum number of health check retry attempts before declaring failure.
    Default: 12

.PARAMETER HealthCheckIntervalSeconds
    Seconds to wait between health check retries.
    Default: 5

.PARAMETER PublishPath
    Override the publish output directory.
    Default: deploy/api-publish (outside project source tree per deployment constraints)

.EXAMPLE
    .\Deploy-BffApi.ps1
    # Dev deployment: build, deploy directly, verify health check (backward compatible)

.EXAMPLE
    .\Deploy-BffApi.ps1 -SkipBuild
    # Dev deployment using existing build (faster iteration)

.EXAMPLE
    .\Deploy-BffApi.ps1 -Environment production `
        -ResourceGroupName "rg-spaarke-<customerId>-prod" `
        -AppServiceName "sprk-<customerId>-prod-api" `
        -UseSlotDeploy
    # A customer environment, emergencies only (docs/procedures/bff-deploy-emergency.md); normally provisioning step H9 deploys it.
    # Build, deploy to staging slot, health check, swap, verify, rollback on failure

.EXAMPLE
    .\Deploy-BffApi.ps1 -Environment production `
        -ResourceGroupName "rg-spaarke-<customerId>-prod" `
        -AppServiceName "sprk-<customerId>-prod-api" `
        -UseSlotDeploy -SkipBuild
    # Production: deploy existing build to staging slot with zero-downtime swap

.EXAMPLE
    .\Deploy-BffApi.ps1 -StopFirst -SkipBuild
    # Dev: stop, deploy the existing build, check the files, start. For a build that must not run beside the previous one.
#>

param(
    [switch]$SkipBuild,

    [ValidateSet("dev", "staging", "production")]
    [string]$Environment = "dev",

    [string]$ResourceGroupName = "rg-spaarke-dev",

    [string]$AppServiceName = "spaarke-bff-dev",

    [switch]$UseSlotDeploy,

    [string]$SlotName = "staging",

    [switch]$StopFirst,

    [ValidateRange(0, 600)]
    [int]$StopWaitSeconds = 30,

    [string]$BeforeStop,

    [string]$HealthCheckPath = "/healthz",

    [bool]$RollbackOnFailure = $true,

    # Default 24 retries × 5 s = 120 s. Sized for Linux App Service cold start
    # after a stop -> Kudu zipdeploy -> start cycle (the hardened script's
    # auto-recover path), which can take 90-120 s before /healthz responds.
    # Windows direct deploys typically respond in <30 s but pay no penalty
    # for the longer ceiling.
    [int]$MaxHealthCheckRetries = 24,

    [int]$HealthCheckIntervalSeconds = 5,

    [string]$PublishPath
)

$ErrorActionPreference = "Stop"

# The resource-group and app-name defaults are dev's. For any other environment they must be passed
# explicitly, or a "-Environment staging" deploy would silently land on spaarke-bff-dev (T242b review W8).
if ($Environment -ne 'dev' -and -not ($PSBoundParameters.ContainsKey('ResourceGroupName') -and $PSBoundParameters.ContainsKey('AppServiceName'))) {
    Write-Host "ERROR: -Environment $Environment requires explicit -ResourceGroupName and -AppServiceName (the defaults are dev's: rg-spaarke-dev / spaarke-bff-dev)." -ForegroundColor Red
    exit 2
}

if ($StopFirst -and $UseSlotDeploy) {
    Write-Host "ERROR: -StopFirst and -UseSlotDeploy exclude each other: a slot deploy starts the new version beside the old one." -ForegroundColor Red
    exit 2
}

if ($BeforeStop -and -not ($StopFirst -and $BeforeStop -like '*.ps1' -and (Test-Path -LiteralPath $BeforeStop -PathType Leaf))) {
    Write-Host "ERROR: -BeforeStop needs -StopFirst and the path of an existing .ps1 file." -ForegroundColor Red
    exit 2
}

# A bare file name would be looked up as a command (PATH, never the current folder).
if ($BeforeStop) { $BeforeStop = (Resolve-Path -LiteralPath $BeforeStop).ProviderPath }

# --- Configuration ---
$RepoRoot = (Resolve-Path "$PSScriptRoot\..").Path
$ApiProject = "$RepoRoot\src\server\api\Sprk.Bff.Api"

if (-not $PublishPath) {
    $PublishPath = "$RepoRoot\deploy\api-publish"
}
$ZipPath = "$RepoRoot\deploy\api-publish.zip"

# Construct URLs
$BaseUrl = "https://$AppServiceName.azurewebsites.net"
$ProductionHealthCheckUrl = "$BaseUrl$HealthCheckPath"

if ($UseSlotDeploy) {
    $SlotUrl = "https://$AppServiceName-$SlotName.azurewebsites.net"
    $SlotHealthCheckUrl = "$SlotUrl$HealthCheckPath"
}

# --- Display Configuration ---
$totalSteps = if ($UseSlotDeploy) { 7 } elseif ($StopFirst) { 5 } else { 4 }

Write-Host ""
Write-Host "================================================================" -ForegroundColor Cyan
Write-Host "  BFF API Deployment" -ForegroundColor Cyan
Write-Host "================================================================" -ForegroundColor Cyan
Write-Host "  Environment:     $Environment"
Write-Host "  Resource Group:  $ResourceGroupName"
Write-Host "  App Service:     $AppServiceName"
Write-Host "  Deploy Mode:     $(if ($UseSlotDeploy) { "Staging Slot ($SlotName) -> Swap" } elseif ($StopFirst) { "Direct Deploy, stop first (DOWNTIME)" } else { "Direct Deploy" })"
Write-Host "  Health Check:    $HealthCheckPath"
if ($UseSlotDeploy) {
    Write-Host "  Rollback:        $(if ($RollbackOnFailure) { 'Enabled (auto swap-back on failure)' } else { 'Disabled' })"
}
Write-Host "================================================================" -ForegroundColor Cyan
Write-Host ""

# Warn if deploying to production without slot deploy
if ($Environment -eq "production" -and -not $UseSlotDeploy) {
    Write-Host "  WARNING: Production deployment without staging slot!" -ForegroundColor Red
    if ($StopFirst) {
        Write-Host "  -StopFirst: the app will be DOWN for the whole step." -ForegroundColor Red
    } else {
        Write-Host "  This will cause downtime. Use -UseSlotDeploy for zero-downtime." -ForegroundColor Red
    }
    Write-Host ""
    $confirm = Read-Host "  Continue without slot deploy? (y/N)"
    if ($confirm -ne "y") {
        Write-Host "  Deployment cancelled." -ForegroundColor Yellow
        exit 0
    }
}

# --- Helper Functions ---

function Test-HealthCheck {
    param(
        [string]$Url,
        [int]$MaxRetries,
        [int]$IntervalSeconds,
        [string]$Label
    )

    Write-Host "  Checking health: $Url" -ForegroundColor Gray
    $retryCount = 0
    $healthy = $false

    while ($retryCount -lt $MaxRetries -and -not $healthy) {
        try {
            $response = Invoke-RestMethod -Uri $Url -TimeoutSec 10 -ErrorAction Stop
            if ($response -eq "Healthy" -or $response.status -eq "Healthy") {
                $healthy = $true
                Write-Host "  $Label health check passed!" -ForegroundColor Green
            }
        }
        catch { }   # no answer yet: counted below like any answer that is not Healthy
        # Counted here and not in the catch: a 200 that says "Degraded" throws nothing, and used to loop without end.
        if (-not $healthy) {
            $retryCount++
            if ($retryCount -lt $MaxRetries) {
                Write-Host "  Waiting for $Label to respond... (attempt $retryCount/$MaxRetries)" -ForegroundColor Gray
                Start-Sleep -Seconds $IntervalSeconds
            }
        }
    }

    return $healthy
}

function Get-WebAppState {
    # The app's state ("Running", "Stopped"), or $null when it could not be read. Never guesses.
    $ErrorActionPreference = "Continue"
    $state = az webapp show --resource-group $ResourceGroupName --name $AppServiceName --query state -o tsv 2>$null
    if ($LASTEXITCODE -ne 0 -or -not $state) { return $null }
    return "$state".Trim()
}

function Get-InstanceCount {
    # Instances the app runs on; 0 when it is stopped. Throws when that cannot be read.
    $ErrorActionPreference = "Continue"
    $state = Get-WebAppState
    if ($state -eq 'Stopped') { return 0 }
    if (-not $state) { throw "the state of '$AppServiceName' cannot be read" }
    $json = az webapp list-instances --resource-group $ResourceGroupName --name $AppServiceName -o json 2>$null | Out-String
    if ($LASTEXITCODE -ne 0 -or -not $json.Trim()) { throw "the instances of '$AppServiceName' cannot be read" }
    $count = @($json | ConvertFrom-Json | ForEach-Object { $_ }).Count
    if ($count -lt 1) { throw "'$AppServiceName' reads '$state' but shows no instance" }
    return $count
}

function Get-FileMismatch {
    # The files of $Hashes (name -> SHA-256) whose copy on the server differs or cannot be read. Empty = every file matches.
    param([hashtable]$Hashes)

    $token = az account get-access-token --resource https://management.azure.com --query accessToken -o tsv
    if ($LASTEXITCODE -ne 0 -or -not $token) { throw "No access token for the file check" }
    $bad = @()
    foreach ($f in $Hashes.Keys) {
        $tmp = New-TemporaryFile
        try {
            Invoke-WebRequest -Uri "https://$AppServiceName.scm.azurewebsites.net/api/vfs/site/wwwroot/$f" `
                -Headers @{ Authorization = "Bearer $token" } -OutFile $tmp -UseBasicParsing | Out-Null
            if ((Get-FileHash -Algorithm SHA256 -Path $tmp).Hash -ne $Hashes[$f]) { $bad += $f }
        } catch {
            $bad += "$f (fetch failed: $($_.Exception.Message.Split([Environment]::NewLine)[0]))"
        } finally {
            Remove-Item $tmp -Force -ErrorAction SilentlyContinue
        }
    }
    return $bad
}

function Get-ContainerLogState {
    # What the platform's own logs (/home/LogFiles/<date>_<machine>_docker.log) say about the app's containers.
    # Starts and stops are paired per container and not judged by the last line: a restart ends the OLD container after the
    # new one has started, so the log of a RUNNING app ends with "stopped" too.
    # Throws when the logs cannot be read. These logs also hold the start command, so no line of them is ever returned or shown.
    $token = az account get-access-token --resource https://management.azure.com --query accessToken -o tsv
    if ($LASTEXITCODE -ne 0 -or -not $token) { throw "no access token for the container logs" }
    $base = "https://$AppServiceName.scm.azurewebsites.net/api/vfs/LogFiles"
    $tmp = New-TemporaryFile
    $machines = @{}
    try {
        $names = @()
        try {
            Invoke-WebRequest -Uri "$base/" -Headers @{ Authorization = "Bearer $token" } -OutFile $tmp -UseBasicParsing | Out-Null
            # The app's own containers only: not *_default_docker.log (the app's output) and not *_scm_docker.log (the file service).
            $names = @(Get-Content $tmp -Raw | ConvertFrom-Json | ForEach-Object { $_ } | ForEach-Object { "$($_.name)" } |
                Where-Object { $_ -match '^\d{4}_\d{2}_\d{2}_[^_]+_docker\.log$' } | Sort-Object)
            foreach ($name in $names) {
                $machine = $name.Split('_')[3]
                if (-not $machines.ContainsKey($machine)) { $machines[$machine] = @{ Open = @{}; LastStop = ''; Ended = $false } }
                $m = $machines[$machine]
                Invoke-WebRequest -Uri "$base/$name" -Headers @{ Authorization = "Bearer $token" } -OutFile $tmp -UseBasicParsing | Out-Null
                foreach ($line in (Get-Content $tmp)) {
                    if ($line -match '^\S+ Starting container: (\S+?)\.?\s*$') { $m.Open[$Matches[1]] = $true }
                    elseif ($line -match '^(\S+) Stopping container: (\S+?)\.?\s*$') { $m.Open.Remove($Matches[2]); $m.LastStop = $Matches[1]; $m.Ended = $false }
                    elseif ($line -match '^\S+ Site: \S+ stopped\.\s*$') { $m.Ended = $true }
                }
            }
        } catch {
            throw "the container logs cannot be read ($($_.Exception.Message.Split([Environment]::NewLine)[0]))"
        }
    } finally {
        Remove-Item $tmp -Force -ErrorAction SilentlyContinue
    }
    return $machines
}

function Get-RunningContainerDoubt {
    # Why the logs do NOT prove that every container of the app has ended, or $null when they do.
    # $Before is the log state read before the stop and $Instances the number of instances then (0 = the app was stopped already).
    param([hashtable]$Before, [int]$Instances)

    try { $now = Get-ContainerLogState } catch { return $_.Exception.Message }
    foreach ($machine in $now.Keys) {
        if ($now[$machine].Open.Count -gt 0) { return "$($now[$machine].Open.Count) container(s) on $machine started and not ended" }
        if ($now[$machine].LastStop -and -not $now[$machine].Ended) { return "the container on $machine is still ending" }
    }
    $ended = @($now.Keys | Where-Object { $now[$_].Ended })
    if ($ended.Count -eq 0) { return "no log says that the app's container has ended" }
    # A long-running app's start may have left the logs, so "nothing open" alone proves nothing: each instance must show a new end.
    $new = @($ended | Where-Object { -not $Before.ContainsKey($_) -or $Before[$_].LastStop -ne $now[$_].LastStop })
    if ($new.Count -lt $Instances) { return "$($new.Count) of $Instances instance(s) show the end of a container since the stop" }
    return $null
}

function Wait-ContainersEnded {
    param([hashtable]$Before, [int]$Instances)

    for ($try = 1; $try -le 19; $try++) {
        $doubt = Get-RunningContainerDoubt -Before $Before -Instances $Instances
        if (-not $doubt) {
            Write-Host "  The platform's logs say that every container of the app has ended" -ForegroundColor Green
            return
        }
        Write-Host "  Not proven yet that the app has ended: $doubt" -ForegroundColor Gray
        if ($try -lt 19) { Start-Sleep -Seconds 10 }
    }
    throw "the platform's logs do not prove that the app has ended: $doubt"
}

# The MCP App widgets the BFF embeds: ONE list, used by the build loop and by both embed checks below, so a new widget cannot be built
# but left unchecked (#3550). Each name is a src\client\widgets\spaarke-<name> project and a Sprk.Bff.Api.Widgets.<name>.html logical name
# in Sprk.Bff.Api.csproj; publish-bff-artifact.yml checks the same set.
$McpWidgetNames = @("decisions", "briefing", "search-results", "playbook-run", "email-compose", "record-card", "record-create", "submit-request")

function Test-WidgetEmbedded {
    # $Name is one of $McpWidgetNames, e.g. "decisions" or "search-results" (the manifest name is Sprk.Bff.Api.Widgets.<name>.html).
    param([string]$PublishDir, [string]$Name)

    $dll = Join-Path $PublishDir "Sprk.Bff.Api.dll"
    if (-not (Test-Path $dll)) { return $false }
    # Latin1 (code page 28591; the ::Latin1 property is null in Windows PowerShell 5.1) maps every byte to one char, so a byte search for the ASCII/UTF-8 resource name is a plain substring search.
    $text = [System.Text.Encoding]::GetEncoding(28591).GetString([System.IO.File]::ReadAllBytes($dll))
    return $text.Contains("Sprk.Bff.Api.Widgets.$Name.html")
}

# --- Step 1: Build ---
$stepNum = 1

if (-not $SkipBuild) {
    Write-Host "[$stepNum/$totalSteps] Building API in Release mode..." -ForegroundColor Yellow

    # Clean publish directory to avoid stale artifacts
    if (Test-Path $PublishPath) {
        Remove-Item $PublishPath -Recurse -Force
    }

    # spaarkeai-mcp-bff-api-r1 task 030 (FR-12, NFR-03): the Spaarke decisions MCP App widget is ONE html file embedded in the BFF
    # (Sprk.Bff.Api.csproj, EmbeddedResource Condition=Exists). It must be built BEFORE `dotnet publish`, or the deployed BFF answers an
    # error for resources/read of ui://spaarke/decisions.html. `npm run build` type-checks, builds, and runs scripts/check-bundle-size.mjs
    # (fails above 3 MB, or when the page is not self-contained). Same steps as publish-bff-artifact.yml.
    # spaarkeai-mcp-bff-api-r2 task 034 added the Daily Briefing widget (ui://spaarke/briefing.html), built and embedded the same way.
    # Task 035 added the search results widget (ui://spaarke/search-results.html), built and embedded the same way.
    # Task 037c added the playbook run widget (ui://spaarke/playbook-run.html), built and embedded the same way.
    # Task 040 added the email compose widget (ui://spaarke/email-compose.html), built and embedded the same way.
    # spaarkeai-mcp-bff-api-r3 task 013 added the record card widget (ui://spaarke/record-card.html), built and embedded the same way.
    # spaarkeai-mcp-bff-api-r3 task 029 added the create widget (ui://spaarke/record-create.html), built and embedded the same way.
    # spaarke-intake-pipeline-r1 task 044 added the submit card widget (ui://spaarke/submit-request.html), built and embedded the same way.
    foreach ($WidgetName in $McpWidgetNames) {
        $WidgetDir = "$RepoRoot\src\client\widgets\spaarke-$WidgetName"
        Push-Location $WidgetDir
        try {
            # npm writes warnings to stderr; do not let them become terminating errors, judge by the exit code.
            $ErrorActionPreference = "Continue"
            Write-Host "  Building the $WidgetName widget (npm install + build)..." -ForegroundColor Gray
            $npmOutput = & npm install --legacy-peer-deps --no-audit --no-fund 2>&1
            if ($LASTEXITCODE -ne 0) {
                $npmOutput | ForEach-Object { Write-Host "    $_" }
                throw "Widget npm install failed with exit code $LASTEXITCODE ($WidgetName)"
            }
            $npmOutput = & npm run build 2>&1
            if ($LASTEXITCODE -ne 0) {
                $npmOutput | ForEach-Object { Write-Host "    $_" }
                throw "Widget build failed with exit code $LASTEXITCODE (${WidgetName}: type-check, vite build or the 3 MB size gate)"
            }
            $npmOutput | Select-Object -Last 1 | ForEach-Object { Write-Host "  $_" -ForegroundColor Gray }
        }
        finally {
            $ErrorActionPreference = "Stop"
            Pop-Location
        }
    }

    Push-Location $ApiProject
    try {
        # Restore first — required by --no-restore on publish below. Without
        # this, fresh checkouts or clean states fail with exit 1 (2026-06-11
        # incident: master-deploy session hit "Build failed with exit code 1"
        # because the publish skipped restore but nothing else restored).
        dotnet restore --verbosity minimal 2>&1 | Out-Null
        if ($LASTEXITCODE -ne 0) {
            throw "Restore failed with exit code $LASTEXITCODE"
        }
        dotnet publish -c Release -o $PublishPath --no-restore 2>&1 | Out-Null
        if ($LASTEXITCODE -ne 0) {
            throw "Build failed with exit code $LASTEXITCODE"
        }
        Write-Host "  Build successful" -ForegroundColor Green
    }
    finally {
        Pop-Location
    }

    # The csproj embeds the widget only when dist/index.html exists (Condition=Exists), so a skipped or failed-open widget build would
    # publish a BFF that serves an error for ui://spaarke/decisions.html. Fail here instead. The logical name is stored as UTF-8 in the
    # assembly's manifest-resource table, so a byte search of the published dll finds it (same check as publish-bff-artifact.yml).
    foreach ($WidgetName in $McpWidgetNames) {
        if (-not (Test-WidgetEmbedded -PublishDir $PublishPath -Name $WidgetName)) {
            throw "The published Sprk.Bff.Api.dll does not embed the $WidgetName widget (Sprk.Bff.Api.Widgets.$WidgetName.html). The widget build did not produce src\client\widgets\spaarke-$WidgetName\dist\index.html."
        }
        Write-Host "  The $WidgetName widget is embedded" -ForegroundColor Green
    }
} else {
    Write-Host "[$stepNum/$totalSteps] Skipping build (using existing publish)" -ForegroundColor Gray
    if (-not (Test-Path $PublishPath)) {
        throw "Publish folder not found at '$PublishPath'. Run without -SkipBuild first."
    }
    # -SkipBuild keeps its meaning (deploy what is there), so a publish made before the widget existed is a warning, not a failure.
    foreach ($WidgetName in $McpWidgetNames) {
        if (-not (Test-WidgetEmbedded -PublishDir $PublishPath -Name $WidgetName)) {
            Write-Host "  WARNING: the existing publish does not embed the $WidgetName widget; resources/read for ui://spaarke/$WidgetName.html will answer an error. Re-run without -SkipBuild to build it." -ForegroundColor Yellow
        }
    }
}

# --- Step 2: Package ---
$stepNum++
Write-Host "[$stepNum/$totalSteps] Creating deployment package..." -ForegroundColor Yellow

# Ensure deploy directory exists
$deployDir = Split-Path $ZipPath -Parent
if (-not (Test-Path $deployDir)) {
    New-Item -ItemType Directory -Path $deployDir -Force | Out-Null
}

if (Test-Path $ZipPath) {
    Remove-Item $ZipPath -Force
}

# Enable stdout logging in web.config before packaging (per azure-deployment.md)
$webConfigPath = "$PublishPath\web.config"
if (Test-Path $webConfigPath) {
    $webConfig = Get-Content $webConfigPath -Raw
    $webConfig = $webConfig -replace 'stdoutLogEnabled="false"', 'stdoutLogEnabled="true"'
    Set-Content -Path $webConfigPath -Value $webConfig -NoNewline
}

Compress-Archive -Path "$PublishPath\*" -DestinationPath $ZipPath -Force
$zipSize = (Get-Item $ZipPath).Length / 1MB
Write-Host "  Package created: $([math]::Round($zipSize, 2)) MB" -ForegroundColor Green

# Validate zip size per deployment constraints (~37 MB expected on net10, 2026-10-12)
if ($zipSize -gt 100) {
    Write-Host "  WARNING: Package is larger than expected ($([math]::Round($zipSize, 2)) MB > 100 MB)" -ForegroundColor Yellow
    Write-Host "  This may indicate stale publish artifacts. Consider a clean build." -ForegroundColor Yellow
}

# Hashed locally and compared on the server by both direct deploys below.
$criticalFiles = @(
    'Sprk.Bff.Api.dll',
    'Sprk.Bff.Api.exe',
    'Sprk.Bff.Api.deps.json',
    'Spaarke.Core.dll',
    'Spaarke.Dataverse.dll',
    'web.config'
)

# --- Pre-deploy: what -StopFirst refuses, before anything is changed ---
if ($StopFirst) {
    $localHashes = @{}
    foreach ($f in $criticalFiles) {
        $localPath = Join-Path $PublishPath $f
        if (Test-Path $localPath) { $localHashes[$f] = (Get-FileHash -Algorithm SHA256 -Path $localPath).Hash }
    }
    if (-not $localHashes.ContainsKey('Sprk.Bff.Api.dll')) {
        throw "'$PublishPath' holds no Sprk.Bff.Api.dll. Nothing was stopped or changed."
    }

    $ErrorActionPreference = "Continue"
    $slotsJson = az webapp deployment slot list --resource-group $ResourceGroupName --name $AppServiceName -o json 2>$null | Out-String
    $slotsExitCode = $LASTEXITCODE
    $ErrorActionPreference = "Stop"
    if ($slotsExitCode -ne 0 -or -not $slotsJson.Trim()) {
        throw "Could not read the slots of '$AppServiceName', so another running version cannot be ruled out. Nothing was stopped or changed."
    }
    $liveSlots = @($slotsJson | ConvertFrom-Json | ForEach-Object { $_ } | Where-Object { $_.state -ne 'Stopped' } | ForEach-Object { $_.name })
    if ($liveSlots.Count -gt 0) {
        throw "Slot(s) not stopped on '$AppServiceName': $($liveSlots -join ', '). They would run another version beside the new one. Stop them first (az webapp stop -g $ResourceGroupName -n $AppServiceName --slot <slot>). Nothing was stopped or changed."
    }

    try {
        $logs = Get-ContainerLogState
        $running = Get-InstanceCount
    } catch {
        throw "$($_.Exception.Message), so the end of the old version could not be proven. Nothing was stopped or changed."
    }
    # A container that the logs show as started and never ended, on a machine that is gone, would fail the check after the stop.
    $open = ($logs.Values | ForEach-Object { $_.Open.Count } | Measure-Object -Sum).Sum
    if ($open -gt $running) {
        throw "The platform's logs show $open running container(s) for $running instance(s) of '$AppServiceName'. Wait until a restart has finished, or find out why. Nothing was stopped or changed."
    }
    Write-Host "  Can be stopped first: package complete, no other slot runs, container logs readable ($running instance(s))" -ForegroundColor Green
}

# --- Pre-deploy: the SPE admin Spaarke-operator marker (unified-access-control-r2 task 165, owner round 49 item 1) ---
# SpeAdmin__PlatformOperatorEnvironment=true lets the BFF's SPE admin routes that span the whole SharePoint Embedded
# tenant or a whole container type (security alerts / secure score; container-type permissions / consumers / register)
# serve a root-unit admin. It is a DEPLOYMENT setting — never a Dataverse column a customer admin could edit — and it is
# set ONLY for a Spaarke-operated environment: config/environments.json -> environments.<Environment>
# .speAdminPlatformOperatorEnvironment = true (today only 'dev' — owner round 57 item 1; Spaarke's production operator
# environment adds it in the change that stands it up). Declared true: the setting is made true (slot and production — a
# swap carries it). Declared false or absent: a live 'true' FAILS the deploy — a customer environment must never carry it.
# The declaration must be a JSON BOOLEAN: any other type FAILS the deploy (round 57 item 3 — a [bool] cast made the string
# "false" true). The parse lives in scripts/common/SpeAdminOperatorMarker.ps1, which Spaarke.ArchTests runs.
Write-Host ""
Write-Host "[pre-deploy] SPE admin Spaarke-operator marker..." -ForegroundColor Cyan
. (Join-Path $PSScriptRoot "common/SpeAdminOperatorMarker.ps1")
$markerName = "SpeAdmin__PlatformOperatorEnvironment"
$markerConfigPath = Join-Path $RepoRoot "config/environments.json"
try {
    $markerDeclared = Get-SpeAdminOperatorMarkerDeclaration -RegistryPath $markerConfigPath -Environment $Environment
} catch {
    Write-Host ""
    Write-Host "  OPERATOR MARKER DECLARATION INVALID — $($_.Exception.Message)" -ForegroundColor Red
    Write-Host "  Write true only for a Spaarke-operated environment, false (or leave the key out) for every other one." -ForegroundColor Yellow
    exit 1
}

# Round 62 item 1: a declared marker is bound to the App Service its registry entry names. The declaration is read by
# the -Environment LABEL (default 'dev'), so a deploy naming another App Service must not inherit dev's marker.
if ($markerDeclared) {
    try {
        Assert-SpeAdminOperatorMarkerTarget -RegistryPath $markerConfigPath -Environment $Environment `
            -AppServiceName $AppServiceName -ResourceGroupName $ResourceGroupName
    } catch {
        Write-Host ""
        Write-Host "  OPERATOR MARKER TARGET REFUSED — $($_.Exception.Message)" -ForegroundColor Red
        exit 1
    }
}

$markerSlots = @($null)
if ($UseSlotDeploy) { $markerSlots += $SlotName }
foreach ($markerSlot in $markerSlots) {
    $slotArgs = if ($markerSlot) { @('--slot', $markerSlot) } else { @() }
    $slotLabel = if ($markerSlot) { "slot '$markerSlot'" } else { "production slot" }
    $ErrorActionPreference = "Continue"
    $markerJson = az webapp config appsettings list --resource-group $ResourceGroupName --name $AppServiceName @slotArgs -o json 2>$null
    $ErrorActionPreference = "Stop"
    $markerLive = $null
    if ($markerJson) {
        $markerLive = @($markerJson | ConvertFrom-Json | Where-Object { $_.name -eq $markerName } | ForEach-Object { "$($_.value)" }) | Select-Object -First 1
    }

    if ($markerDeclared) {
        if ("$markerLive".Trim() -ne 'true') {
            az webapp config appsettings set --resource-group $ResourceGroupName --name $AppServiceName @slotArgs `
                --settings "$markerName=true" --output none
            if ($LASTEXITCODE -ne 0) {
                Write-Host "  FAILED to set $markerName=true on $slotLabel of '$AppServiceName'." -ForegroundColor Red
                exit 1
            }
            Write-Host "  $markerName set to true on $slotLabel ('$Environment' is declared a Spaarke-operated environment)." -ForegroundColor Green
        } else {
            Write-Host "  $markerName is true on $slotLabel, as declared." -ForegroundColor Green
        }
    } elseif ("$markerLive".Trim() -eq 'true') {
        Write-Host ""
        Write-Host "  OPERATOR MARKER CHECK FAILED — '$AppServiceName' ($slotLabel) carries $markerName=true, but" -ForegroundColor Red
        Write-Host "  '$Environment' is not declared a Spaarke-operated environment in config/environments.json." -ForegroundColor Red
        Write-Host "  A customer environment must never carry it (it opens tenant-wide and type-wide SPE admin routes" -ForegroundColor Yellow
        Write-Host "  to that environment's root admin). Remove it, or declare the environment if it IS Spaarke's own:" -ForegroundColor Yellow
        Write-Host "    az webapp config appsettings delete -g $ResourceGroupName -n $AppServiceName $($slotArgs -join ' ') --setting-names $markerName" -ForegroundColor Gray
        exit 1
    } else {
        Write-Host "  $markerName not set on $slotLabel — '$Environment' is not a Spaarke-operated environment (the routes refuse)." -ForegroundColor Gray
    }
}

# --- Step 3: Deploy ---
$stepNum++


if ($UseSlotDeploy) {
    # Deploy to staging slot
    Write-Host "[$stepNum/$totalSteps] Deploying to staging slot '$SlotName'..." -ForegroundColor Yellow
    Write-Host "  This may take 30-60 seconds..."

    # ADR-036 A1 rule 2: a non-production slot runs no scheduled jobs. Set the guard on the slot and mark it
    # slot-sticky (--slot-settings), so a swap never carries it into production. Idempotent.
    $ErrorActionPreference = "Continue"
    $guardOutput = az webapp config appsettings set `
        --resource-group $ResourceGroupName `
        --name $AppServiceName `
        --slot $SlotName `
        --slot-settings "Scheduling__RunScheduledJobs=false" `
        --output none 2>&1 | Out-String
    $ErrorActionPreference = "Stop"
    if ($LASTEXITCODE -ne 0) {
        Write-Host $guardOutput
        throw "Could not set the scheduled-jobs slot guard on slot '$SlotName'"
    }
    Write-Host "  Slot guard set: Scheduling__RunScheduledJobs=false (slot-sticky)" -ForegroundColor Gray

    $ErrorActionPreference = "Continue"
    $deployOutput = az webapp deploy `
        --resource-group $ResourceGroupName `
        --name $AppServiceName `
        --slot $SlotName `
        --src-path $ZipPath `
        --type zip `
        --async false 2>&1 | Out-String
    $ErrorActionPreference = "Stop"

    if ($LASTEXITCODE -ne 0) {
        Write-Host "  Slot deployment failed:" -ForegroundColor Red
        Write-Host $deployOutput
        throw "Deployment to staging slot failed"
    }
    Write-Host "  Deployed to staging slot '$SlotName'" -ForegroundColor Green

    # --- Step 4: Verify staging slot health ---
    $stepNum++
    Write-Host "[$stepNum/$totalSteps] Verifying staging slot health..." -ForegroundColor Yellow
    Write-Host "  Waiting for staging slot to start..." -ForegroundColor Gray
    Start-Sleep -Seconds 10

    $slotHealthy = Test-HealthCheck `
        -Url $SlotHealthCheckUrl `
        -MaxRetries $MaxHealthCheckRetries `
        -IntervalSeconds $HealthCheckIntervalSeconds `
        -Label "Staging slot"

    if (-not $slotHealthy) {
        Write-Host ""
        Write-Host "  FAILED: Staging slot health check failed after $MaxHealthCheckRetries attempts" -ForegroundColor Red
        Write-Host "  URL: $SlotHealthCheckUrl" -ForegroundColor Yellow
        Write-Host "  Deployment aborted. Production is UNCHANGED." -ForegroundColor Yellow
        Write-Host ""
        Write-Host "  Troubleshooting:" -ForegroundColor Gray
        Write-Host "    az webapp log tail --resource-group $ResourceGroupName --name $AppServiceName --slot $SlotName" -ForegroundColor Gray
        exit 1
    }

    # --- Step 5: Swap slots ---
    $stepNum++
    Write-Host "[$stepNum/$totalSteps] Swapping staging -> production (zero-downtime)..." -ForegroundColor Yellow

    $ErrorActionPreference = "Continue"
    $swapOutput = az webapp deployment slot swap `
        --resource-group $ResourceGroupName `
        --name $AppServiceName `
        --slot $SlotName `
        --target-slot production 2>&1 | Out-String
    $ErrorActionPreference = "Stop"

    if ($LASTEXITCODE -ne 0) {
        Write-Host "  Slot swap failed:" -ForegroundColor Red
        Write-Host $swapOutput
        throw "Slot swap failed. Staging slot still has the new version. Production unchanged."
    }
    Write-Host "  Slot swap complete" -ForegroundColor Green

    # --- Step 6: Verify production health after swap ---
    $stepNum++
    Write-Host "[$stepNum/$totalSteps] Verifying production health after swap..." -ForegroundColor Yellow
    Start-Sleep -Seconds 5

    $prodHealthy = Test-HealthCheck `
        -Url $ProductionHealthCheckUrl `
        -MaxRetries $MaxHealthCheckRetries `
        -IntervalSeconds $HealthCheckIntervalSeconds `
        -Label "Production"

    if (-not $prodHealthy) {
        Write-Host ""
        Write-Host "  FAILED: Production health check failed after swap!" -ForegroundColor Red

        if ($RollbackOnFailure) {
            # --- Step 7: Rollback ---
            $stepNum++
            Write-Host "[$stepNum/$totalSteps] ROLLING BACK: Swapping back to previous version..." -ForegroundColor Red

            $ErrorActionPreference = "Continue"
            $rollbackOutput = az webapp deployment slot swap `
                --resource-group $ResourceGroupName `
                --name $AppServiceName `
                --slot $SlotName `
                --target-slot production 2>&1 | Out-String
            $ErrorActionPreference = "Stop"

            if ($LASTEXITCODE -ne 0) {
                Write-Host "  CRITICAL: Rollback swap failed!" -ForegroundColor Red
                Write-Host $rollbackOutput
                Write-Host ""
                Write-Host "  Manual intervention required:" -ForegroundColor Red
                Write-Host "    az webapp deployment slot swap --resource-group $ResourceGroupName --name $AppServiceName --slot $SlotName --target-slot production" -ForegroundColor Yellow
                exit 2
            }

            # Verify rollback health
            Start-Sleep -Seconds 5
            $rollbackHealthy = Test-HealthCheck `
                -Url $ProductionHealthCheckUrl `
                -MaxRetries $MaxHealthCheckRetries `
                -IntervalSeconds $HealthCheckIntervalSeconds `
                -Label "Production (rollback)"

            if ($rollbackHealthy) {
                Write-Host "  Rollback successful. Previous version restored." -ForegroundColor Yellow
            } else {
                Write-Host "  CRITICAL: Rollback health check also failed!" -ForegroundColor Red
                Write-Host "  Manual investigation required." -ForegroundColor Red
            }

            Write-Host ""
            Write-Host "  Deployment FAILED and was rolled back." -ForegroundColor Red
            Write-Host "  Check staging slot logs for the root cause:" -ForegroundColor Yellow
            Write-Host "    az webapp log tail --resource-group $ResourceGroupName --name $AppServiceName --slot $SlotName" -ForegroundColor Gray
            exit 1
        } else {
            Write-Host "  Rollback disabled. Manual investigation required." -ForegroundColor Yellow
            Write-Host "  To rollback manually:" -ForegroundColor Gray
            Write-Host "    az webapp deployment slot swap --resource-group $ResourceGroupName --name $AppServiceName --slot $SlotName --target-slot production" -ForegroundColor Gray
            exit 1
        }
    }
} elseif ($StopFirst) {
    # Stop-first deploy: the old and the new version never run at the same time. Everything that can be refused is refused
    # BEFORE the stop; after the stop every failure leaves the app stopped, because a half-written folder must never start.
    Write-Host "[$stepNum/$totalSteps] Stop-first deploy to App Service..." -ForegroundColor Yellow

    try {
        $before = Get-ContainerLogState
        $instances = Get-InstanceCount
    } catch {
        throw "$($_.Exception.Message). Nothing was stopped."
    }

    if ($BeforeStop) {
        Write-Host "  Running $BeforeStop, which decides about the stop..." -ForegroundColor Gray
        $global:LASTEXITCODE = 0
        try { & $BeforeStop | Out-Host } catch { throw "-BeforeStop failed: $($_.Exception.Message). Nothing was stopped or deployed." }
        if ($LASTEXITCODE -ne 0) { throw "-BeforeStop said no (exit $LASTEXITCODE). Nothing was stopped or deployed." }
    }

    $downSince = [System.Diagnostics.Stopwatch]::StartNew()
    try {
        Write-Host "  Stopping $AppServiceName..." -ForegroundColor Gray
        az webapp stop --resource-group $ResourceGroupName --name $AppServiceName | Out-Null
        if ($LASTEXITCODE -ne 0) { throw "az webapp stop failed (exit $LASTEXITCODE)" }
        $state = Get-WebAppState
        if ($state -ne 'Stopped') { throw "the app reads '$state' after the stop, not 'Stopped'" }
        Write-Host "  Stopped. Waiting $StopWaitSeconds s, then asking the platform's logs whether the old process has ended..." -ForegroundColor Gray
        Start-Sleep -Seconds $StopWaitSeconds
        Wait-ContainersEnded -Before $before -Instances $instances

        # --track-status false: with tracking on (the default for Linux) the command waits for a start that cannot come while
        # the app is stopped (same reason as Invoke-ProductionZipDeploy in scripts/provisioning/Deploy-ControlPlane.ps1).
        # --restart false: the command restarts the app after a deploy by default, which would start files nobody has checked.
        $ErrorActionPreference = "Continue"
        $deployOutput = az webapp deploy `
            --resource-group $ResourceGroupName `
            --name $AppServiceName `
            --src-path $ZipPath `
            --type zip `
            --track-status false `
            --restart false `
            --async false 2>&1 | Out-String
        $deployExitCode = $LASTEXITCODE
        $ErrorActionPreference = "Stop"
        if ($deployExitCode -ne 0) {
            Write-Host $deployOutput -ForegroundColor Gray
            throw "az webapp deploy failed (exit $deployExitCode)"
        }
        Write-Host "  Deployed after $([int]$downSince.Elapsed.TotalSeconds) s" -ForegroundColor Green

        # The app must still be stopped, or the new version may have started on files that nobody has checked.
        $state = Get-WebAppState
        if ($state -ne 'Stopped') { throw "the app reads '$state' after the deploy, not 'Stopped'" }
        Wait-ContainersEnded -Before $before -Instances $instances

        $stepNum++
        Write-Host "[$stepNum/$totalSteps] Verifying the files on the server while the app is stopped..." -ForegroundColor Yellow
        $mismatches = @(Get-FileMismatch -Hashes $localHashes)
        if ($mismatches.Count -gt 0) { throw "file(s) on the server differ from the local build: $($mismatches -join '; ')" }
        Write-Host "  All $($localHashes.Count) critical files match local build (SHA-256 verified)" -ForegroundColor Green
    } catch {
        $ErrorActionPreference = "Stop"
        $state = Get-WebAppState
        Write-Host ""
        Write-Host "  STOP-FIRST DEPLOY FAILED: $($_.Exception.Message)" -ForegroundColor Red
        if ($state -eq 'Stopped') {
            Write-Host "  '$AppServiceName' is STOPPED and was left that way on purpose: its files may be incomplete." -ForegroundColor Red
        } else {
            Write-Host "  '$AppServiceName' reads '$(if ($state) { $state } else { 'unknown' })', NOT stopped. Look at it now: which version runs is not certain." -ForegroundColor Red
        }
        Write-Host "  Fix the cause and run the same command again. Do not start the app by hand before the files are verified." -ForegroundColor Yellow
        exit 1
    }

    Write-Host "  Starting $AppServiceName..." -ForegroundColor Gray
    az webapp start --resource-group $ResourceGroupName --name $AppServiceName | Out-Null
    if ($LASTEXITCODE -ne 0) {
        Write-Host "  START FAILED (exit $LASTEXITCODE). The files are verified; start it with:" -ForegroundColor Red
        Write-Host "    az webapp start --resource-group $ResourceGroupName --name $AppServiceName" -ForegroundColor Yellow
        exit 1
    }

    $stepNum++
    Write-Host "[$stepNum/$totalSteps] Verifying health endpoint..." -ForegroundColor Yellow
    $healthy = Test-HealthCheck -Url $ProductionHealthCheckUrl -MaxRetries $MaxHealthCheckRetries `
        -IntervalSeconds $HealthCheckIntervalSeconds -Label $Environment
    if (-not $healthy) {
        Write-Host "  Health check failed after $MaxHealthCheckRetries attempts: $ProductionHealthCheckUrl" -ForegroundColor Red
        Write-Host "  The new version is started and its files are verified; nothing was rolled back." -ForegroundColor Yellow
        Write-Host "    az webapp log tail --resource-group $ResourceGroupName --name $AppServiceName" -ForegroundColor Gray
        exit 1
    }
    Write-Host "  Down for $([int]$downSince.Elapsed.TotalSeconds) s, from the stop command to the first healthy answer" -ForegroundColor Green
} else {
    # Direct deploy (dev workflow). The "running process holds DLL file
    # handles" failure mode where `az webapp deploy` reports success but the
    # DLLs on disk are never replaced has been observed (May 2026) on Windows
    # App Service plans. Mitigation: hash the critical files locally BEFORE
    # deploy and re-fetch them via Kudu VFS AFTER deploy; if any hash mismatches,
    # auto-recover by stopping the app, redeploying via Kudu zipdeploy, and
    # starting. Fail loudly if the auto-recover also fails.
    Write-Host "[$stepNum/$totalSteps] Deploying directly to App Service..." -ForegroundColor Yellow
    Write-Host "  This may take 30-60 seconds..."

    # Capture pre-deploy hashes of critical files for post-deploy verification.
    $localHashes = @{}
    foreach ($f in $criticalFiles) {
        $localPath = Join-Path $PublishPath $f
        if (Test-Path $localPath) {
            $localHashes[$f] = (Get-FileHash -Algorithm SHA256 -Path $localPath).Hash
        }
    }
    Write-Host "  Captured pre-deploy hashes for $($localHashes.Count) critical files" -ForegroundColor Gray

    $ErrorActionPreference = "Continue"
    $deployOutput = az webapp deploy `
        --resource-group $ResourceGroupName `
        --name $AppServiceName `
        --src-path $ZipPath `
        --type zip `
        --async false 2>&1 | Out-String
    $deployExitCode = $LASTEXITCODE
    $ErrorActionPreference = "Stop"

    # If `az webapp deploy` itself failed (commonly Linux App Service "rsync exit code
    # 123" file-in-use, or Windows 400 errors), skip straight to the auto-recover
    # path: stop -> Kudu zipdeploy -> start. The hash-verify after-the-fact will
    # confirm the result was correct.
    if ($deployExitCode -ne 0) {
        Write-Host "  Deploy command failed (exit=$deployExitCode). Trying stop -> Kudu zipdeploy -> start..." -ForegroundColor Yellow
        Write-Host $deployOutput -ForegroundColor Gray

        $mgmtToken = az account get-access-token --resource https://management.azure.com --query accessToken -o tsv
        $kuduHeaders = @{ Authorization = "Bearer $mgmtToken" }

        az webapp stop --name $AppServiceName --resource-group $ResourceGroupName | Out-Null
        Start-Sleep -Seconds 15

        $publishUrl = "https://$AppServiceName.scm.azurewebsites.net/api/zipdeploy?isAsync=true"
        Invoke-WebRequest -Uri $publishUrl -Headers $kuduHeaders -Method Post `
            -InFile $ZipPath -ContentType 'application/zip' -UseBasicParsing | Out-Null

        $deployComplete = $false
        for ($i = 0; $i -lt 30; $i++) {
            Start-Sleep -Seconds 10
            try {
                $latest = Invoke-RestMethod -Uri "https://$AppServiceName.scm.azurewebsites.net/api/deployments/latest" -Headers $kuduHeaders
                if ($latest.complete) { $deployComplete = $true; break }
            } catch {}
        }

        az webapp start --name $AppServiceName --resource-group $ResourceGroupName | Out-Null

        if (-not $deployComplete) {
            throw "Kudu zipdeploy fallback did not complete within 5 minutes"
        }
        Write-Host "  Stop -> Kudu zipdeploy -> start completed; will verify hashes" -ForegroundColor Green
    } else {
        Write-Host "  Deployment command returned success" -ForegroundColor Green
    }

    # Wait for app to restart
    Write-Host "  Waiting for app restart..." -ForegroundColor Gray
    Start-Sleep -Seconds 10

    # --- Step 4: Verify file replacement (the bit that az webapp deploy lies about) ---
    $stepNum++
    Write-Host "[$stepNum/$totalSteps] Verifying file replacement on server..." -ForegroundColor Yellow

    $mgmtToken = az account get-access-token --resource https://management.azure.com --query accessToken -o tsv
    $kuduHeaders = @{ Authorization = "Bearer $mgmtToken" }
    $kuduBase = "https://$AppServiceName.scm.azurewebsites.net/api/vfs/site/wwwroot"

    $mismatches = @()
    foreach ($f in $localHashes.Keys) {
        try {
            $tmp = New-TemporaryFile
            Invoke-WebRequest -Uri "$kuduBase/$f" -Headers $kuduHeaders -OutFile $tmp -UseBasicParsing | Out-Null
            $remoteHash = (Get-FileHash -Algorithm SHA256 -Path $tmp).Hash
            Remove-Item $tmp -Force
            if ($remoteHash -ne $localHashes[$f]) {
                $mismatches += $f
            }
        } catch {
            $mismatches += "$f (fetch failed: $($_.Exception.Message.Split([Environment]::NewLine)[0]))"
        }
    }

    if ($mismatches.Count -gt 0) {
        Write-Host ""
        Write-Host "  Deploy reported success BUT $($mismatches.Count) file(s) were not replaced:" -ForegroundColor Red
        foreach ($m in $mismatches) { Write-Host "    - $m" -ForegroundColor Yellow }
        Write-Host ""
        Write-Host "  Auto-recovering: stop -> zipdeploy via Kudu -> start..." -ForegroundColor Yellow

        az webapp stop --name $AppServiceName --resource-group $ResourceGroupName | Out-Null
        Start-Sleep -Seconds 15

        $publishUrl = "https://$AppServiceName.scm.azurewebsites.net/api/zipdeploy?isAsync=true"
        Invoke-WebRequest -Uri $publishUrl -Headers $kuduHeaders -Method Post `
            -InFile $ZipPath -ContentType 'application/zip' -UseBasicParsing | Out-Null

        # Poll Kudu until deployment completes
        $deployEnd = $false
        for ($i = 0; $i -lt 30; $i++) {
            Start-Sleep -Seconds 10
            try {
                $latest = Invoke-RestMethod -Uri "https://$AppServiceName.scm.azurewebsites.net/api/deployments/latest" -Headers $kuduHeaders
                if ($latest.complete) { $deployEnd = $true; break }
            } catch {}
        }

        az webapp start --name $AppServiceName --resource-group $ResourceGroupName | Out-Null

        # Re-verify
        Write-Host "  Re-verifying file hashes after auto-recover..." -ForegroundColor Yellow
        Start-Sleep -Seconds 10
        $stillMismatched = @()
        foreach ($f in $localHashes.Keys) {
            try {
                $tmp = New-TemporaryFile
                Invoke-WebRequest -Uri "$kuduBase/$f" -Headers $kuduHeaders -OutFile $tmp -UseBasicParsing | Out-Null
                $remoteHash = (Get-FileHash -Algorithm SHA256 -Path $tmp).Hash
                Remove-Item $tmp -Force
                if ($remoteHash -ne $localHashes[$f]) { $stillMismatched += $f }
            } catch {
                $stillMismatched += "$f (fetch failed)"
            }
        }

        if ($stillMismatched.Count -gt 0) {
            Write-Host ""
            Write-Host "  CRITICAL: Auto-recover did NOT fix the mismatch:" -ForegroundColor Red
            foreach ($m in $stillMismatched) { Write-Host "    - $m" -ForegroundColor Red }
            Write-Host "  Manual intervention required. See bff-deploy skill troubleshooting." -ForegroundColor Yellow
            exit 1
        }

        Write-Host "  Auto-recover succeeded - all files now match local build" -ForegroundColor Green
    } else {
        Write-Host "  All $($localHashes.Count) critical files match local build (SHA-256 verified)" -ForegroundColor Green
    }

    # --- Step 5: Verify health ---
    $stepNum++
    Write-Host "[$stepNum/$totalSteps] Verifying health endpoint..." -ForegroundColor Yellow

    $healthy = Test-HealthCheck `
        -Url $ProductionHealthCheckUrl `
        -MaxRetries $MaxHealthCheckRetries `
        -IntervalSeconds $HealthCheckIntervalSeconds `
        -Label $Environment

    if (-not $healthy) {
        Write-Host ""
        Write-Host "  Health check failed after $MaxHealthCheckRetries attempts" -ForegroundColor Red
        Write-Host "  Check: $ProductionHealthCheckUrl" -ForegroundColor Yellow
        Write-Host ""
        Write-Host "  Troubleshooting:" -ForegroundColor Gray
        Write-Host "    az webapp log tail --resource-group $ResourceGroupName --name $AppServiceName" -ForegroundColor Gray
        exit 1
    }
}

# ---------------------------------------------------------------------------
# [6/4] CORS origin assertion — the forcing function
# ---------------------------------------------------------------------------
# WHY THIS EXISTS. Commit 66a45cf6a removed the blanket credentialed
# *.azurestaticapps.net CORS rule — correct, since that is an attacker-registrable
# shared domain — and its commit message named a DEPLOYMENT PREREQ: enumerate our own
# SWA origins in Cors__AllowedOrigins__N. Nobody ran it. Nothing failed. The gap
# surfaced only when a human opened the Outlook add-in during UAT and got a preflight
# rejection. Config drift had no gate anywhere in CI or deploy, so this is it.
#
# CONTRACT: every origin declared in config/environments.json requiredCorsOrigins MUST
# be present. Deliberately NOT an equality check — environments legitimately carry extra
# origins (the *.dynamics.com entries are redundant with CorsModule's suffix rules but
# harmless). An exact-match gate would fail on every deploy and be disabled within a
# month, which is how gates die.
Write-Host ""
Write-Host "[6/4] Verifying required CORS origins..." -ForegroundColor Cyan

$envConfigPath = Join-Path $RepoRoot "config/environments.json"
if (-not (Test-Path $envConfigPath)) {
    Write-Host "  SKIPPED — config/environments.json not found." -ForegroundColor Yellow
} else {
    $envConfig = Get-Content $envConfigPath -Raw | ConvertFrom-Json
    $envEntry  = $envConfig.environments.$Environment

    if ($null -eq $envEntry -or $null -eq $envEntry.PSObject.Properties['requiredCorsOrigins']) {
        # Absent key = unaudited, and saying so is the point. Silence here would read as a pass.
        Write-Host "  WARNING: '$Environment' declares no requiredCorsOrigins in config/environments.json." -ForegroundColor Yellow
        Write-Host "           This environment is UNAUDITED for CORS drift — add the key (an empty array" -ForegroundColor Yellow
        Write-Host "           is a valid assertion that it has no SWA front-ends)." -ForegroundColor Yellow
    }
    else {
        $required = @($envEntry.requiredCorsOrigins)
        if ($required.Count -eq 0) {
            Write-Host "  '$Environment' declares no required origins (explicit empty array) — nothing to assert." -ForegroundColor Gray
        }
        else {
            # NOTE: fetch ALL settings and filter in PowerShell rather than using a server-side
            # --query. A JMESPath containing parentheses (e.g. starts_with(...)) is passed through
            # the az.cmd batch shim to cmd.exe, which parses the ')' itself and fails with
            # "].value was unexpected at this time" — the query never reaches Azure and the result
            # is an empty list, i.e. the gate would report every origin missing on every Windows run.
            $settingsJson = az webapp config appsettings list `
                --resource-group $ResourceGroupName --name $AppServiceName -o json
            $liveList = @()
            if ($settingsJson) {
                $liveList = @($settingsJson | ConvertFrom-Json |
                    Where-Object { $_.name -like 'Cors__AllowedOrigins__*' } |
                    ForEach-Object { "$($_.value)".Trim().TrimEnd('/') })
            }

            $missing = @($required | Where-Object { $liveList -notcontains $_.TrimEnd('/') })

            if ($missing.Count -gt 0) {
                Write-Host ""
                Write-Host "  CORS ORIGIN CHECK FAILED — $($missing.Count) declared origin(s) missing from '$AppServiceName':" -ForegroundColor Red
                foreach ($m in $missing) { Write-Host "    MISSING: $m" -ForegroundColor Red }
                Write-Host ""
                Write-Host "  Every browser client on a missing origin will fail CORS preflight — the request" -ForegroundColor Yellow
                Write-Host "  never reaches application auth, so this looks like an auth bug and is not one." -ForegroundColor Yellow
                Write-Host ""
                Write-Host "  Fix (append at the next free index; do NOT overwrite an existing one):" -ForegroundColor Gray
                Write-Host "    az webapp config appsettings set -g $ResourceGroupName -n $AppServiceName --settings 'Cors__AllowedOrigins__<N>=<origin>'" -ForegroundColor Gray
                Write-Host ""
                Write-Host "  Declared in config/environments.json -> environments.$Environment.requiredCorsOrigins" -ForegroundColor Gray
                exit 1
            }

            Write-Host "  All $($required.Count) declared CORS origin(s) present." -ForegroundColor Green
        }
    }
}

# --- Summary ---
Write-Host ""
Write-Host "================================================================" -ForegroundColor Green
Write-Host "  Deployment Complete" -ForegroundColor Green
Write-Host "================================================================" -ForegroundColor Green
Write-Host "  Environment:  $Environment"
Write-Host "  App Service:  $AppServiceName"
Write-Host "  API URL:      $BaseUrl"
Write-Host "  Health:       $ProductionHealthCheckUrl"
if ($UseSlotDeploy) {
    Write-Host "  Deploy Mode:  Staging slot swap (zero-downtime)"
    Write-Host "  Staging URL:  $SlotUrl"
}
Write-Host "================================================================" -ForegroundColor Green
Write-Host ""
Write-Host "Quick test commands:" -ForegroundColor Gray
Write-Host "  curl $ProductionHealthCheckUrl"
Write-Host "  curl $BaseUrl/ping"
Write-Host ""
