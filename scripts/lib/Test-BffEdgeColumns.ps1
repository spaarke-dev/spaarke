# scripts/lib/Test-BffEdgeColumns.ps1
# ---------------------------------------------------------------------------
# The pre-deploy edge-column probe for Deploy-BffApi.ps1. Dot-source it; it defines functions only.
#
# THE RULE: an edge present in the BFF build being deployed => the edge's column is live on the target environment.
# RecordFamilyEdges.All (Sprk.Bff.Api/Services/Dataverse/RecordFamilyEdges.cs) is the one list of record-family edges, and
# the family reader selects every edge's lookup column, so a build deployed to an environment that lacks one of those columns
# breaks every Decision Record family read there. This probe stops the deploy BEFORE any upload when a column is missing.
#
# WHERE THE COLUMN LIST COMES FROM: the build itself. tools/BffEdgeColumns loads Sprk.Bff.Api.dll from the exact publish
# folder that will be zipped and reflects RecordFamilyEdges.All. There is no committed copy of the list to drift.
#
# WHAT IT TOUCHES: Dataverse metadata, GET only (EntityDefinitions(LogicalName='<table>')/Attributes?$select=LogicalName, one
# call per table). It never writes, and it never prints the token.
#
# FAILS CLOSED: no manifest, no URL, no token, any HTTP status other than 200 or 404, or an unreadable answer THROWS (the
# deploy stops). 404 on a table means the table does not exist: every column of it counts as missing. A missing column makes
# Invoke-BffEdgeColumnProbe return Ok = $false (the deploy stops). There is deliberately no skip switch.
#
# Tested by tests/scripts/Test-BffEdgeColumns.Tests.ps1 (Pester 3.4, injected fakes, no network) and, for the manifest tool,
# by Spaarke.ArchTests BffEdgeColumnsToolTests.
# ---------------------------------------------------------------------------

# The BFF's own config keys for the Dataverse environment URL (scripts/canonical-secret-catalog: both are set to the same value;
# DataverseOptions.EnvironmentUrl, and Dataverse:ServiceUrl read by SpaarkeCore.cs and ExternalAccessModule.cs).
$script:BffDataverseUrlSettingNames = @('Dataverse__ServiceUrl', 'Dataverse__EnvironmentUrl')

$script:DataverseNamePattern = '^[a-z0-9_]+$'

function Get-BffEdgeColumnManifest {
    <#
    .SYNOPSIS
        Runs tools/BffEdgeColumns on a publish folder and returns the (table, column) pairs of the BFF in it.
    .OUTPUTS
        Objects with .table and .column, sorted. Throws when the tool fails (no DLL, no type, no list).
    #>
    param(
        [Parameter(Mandatory)][string]$PublishPath,
        [Parameter(Mandatory)][string]$RepoRoot
    )

    $project = Join-Path $RepoRoot 'tools/BffEdgeColumns/BffEdgeColumns.csproj'
    if (-not (Test-Path -LiteralPath $project)) { throw "The edge-column tool project was not found at '$project'." }
    $work = Join-Path ([System.IO.Path]::GetTempPath()) ('bff-edge-columns-' + [guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Path $work | Out-Null
    $previous = $ErrorActionPreference
    try {
        # Native stderr must not become a terminating error; judge by the exit code.
        $ErrorActionPreference = 'Continue'
        $buildOutput = & dotnet build $project -c Release -o (Join-Path $work 'tool') --nologo -v q 2>&1 | Out-String
        if ($LASTEXITCODE -ne 0) {
            Write-Host $buildOutput
            throw "Building tools/BffEdgeColumns failed (exit $LASTEXITCODE)."
        }
        $jsonPath = Join-Path $work 'columns.json'
        $runOutput = & dotnet (Join-Path $work 'tool/BffEdgeColumns.dll') $PublishPath --out $jsonPath 2>&1 | Out-String
        if ($LASTEXITCODE -ne 0) {
            throw "Reading the edge columns from '$PublishPath' failed (exit $LASTEXITCODE): $($runOutput.Trim())"
        }
        $ErrorActionPreference = $previous
        $parsed = Get-Content -LiteralPath $jsonPath -Raw | ConvertFrom-Json
        $columns = @($parsed.columns)
        if ($columns.Count -eq 0) { throw "The edge-column tool returned no columns for '$PublishPath'." }
        return $columns
    }
    finally {
        $ErrorActionPreference = $previous
        Remove-Item -LiteralPath $work -Recurse -Force -ErrorAction SilentlyContinue
    }
}

function ConvertTo-BffDataverseOrigin {
    # "https://org.crm.dynamics.com/" or ".../api/data/v9.2" => "https://org.crm.dynamics.com". Throws on anything that is not
    # an https URL, and on a Key Vault reference (the App Service setting is not resolved by az: pass -DataverseUrl).
    param([string]$Value, [string]$Source)

    $text = "$Value".Trim()
    if ($text -like '@Microsoft.KeyVault*') {
        throw "$Source is a Key Vault reference, which az does not resolve. Pass -DataverseUrl <https://org.crm.dynamics.com> for this environment."
    }
    $uri = $null
    if (-not [System.Uri]::TryCreate($text, [System.UriKind]::Absolute, [ref]$uri) -or $uri.Scheme -ne 'https') {
        throw "$Source is not an https Dataverse environment URL."
    }
    return "https://$($uri.Host)"
}

function Resolve-BffDataverseUrls {
    <#
    .SYNOPSIS
        The Dataverse environment URL(s) the deployed BFF will use: -DataverseUrl when given, otherwise the App Service app
        setting Dataverse__ServiceUrl (fallback Dataverse__EnvironmentUrl) of each slot the build runs in.
    .DESCRIPTION
        A slot deploy runs the build in the slot and then in production after the swap; both slots are read and every
        distinct URL is probed. Throws when no URL is found (fail closed).
    #>
    param(
        [string]$DataverseUrl,
        [string]$ResourceGroupName,
        [string]$AppServiceName,
        [string[]]$SlotNames = @($null),
        # Reads ONLY the named Dataverse URL settings (a JMESPath filter by name): the other app settings include secret
        # references and are never returned, printed or logged. Only the URL's host is ever printed.
        [scriptblock]$ReadAppSettings = {
            param($ResourceGroupName, $AppServiceName, $SlotName)
            $previous = $ErrorActionPreference
            $ErrorActionPreference = 'Continue'
            try {
                $slotArgs = if ($SlotName) { @('--slot', $SlotName) } else { @() }
                $filter = ($script:BffDataverseUrlSettingNames | ForEach-Object { "name=='$_'" }) -join ' || '
                $json = & az webapp config appsettings list --resource-group $ResourceGroupName --name $AppServiceName @slotArgs `
                    --query "[?$filter].{name:name, value:value}" -o json 2>$null
                if ($LASTEXITCODE -ne 0 -or -not $json) { throw "az webapp config appsettings list failed for '$AppServiceName'." }
                return @($json | Out-String | ConvertFrom-Json)
            }
            finally { $ErrorActionPreference = $previous }
        }
    )

    if ($DataverseUrl) {
        return @(ConvertTo-BffDataverseOrigin -Value $DataverseUrl -Source '-DataverseUrl')
    }
    if (-not $ResourceGroupName -or -not $AppServiceName) {
        throw 'No Dataverse URL: pass -DataverseUrl, or a resource group and App Service name to read it from.'
    }

    $urls = New-Object System.Collections.Generic.List[string]
    foreach ($slot in $SlotNames) {
        $label = if ($slot) { "slot '$slot' of '$AppServiceName'" } else { "'$AppServiceName'" }
        $settings = @(& $ReadAppSettings $ResourceGroupName $AppServiceName $slot)
        $value = $null
        $source = $null
        foreach ($name in $script:BffDataverseUrlSettingNames) {
            $hit = $settings | Where-Object { $_.name -eq $name } | Select-Object -First 1
            if ($hit -and "$($hit.value)".Trim()) { $value = $hit.value; $source = "$name on $label"; break }
        }
        if (-not $value) {
            throw "Neither $($script:BffDataverseUrlSettingNames -join ' nor ') is set on $label. Pass -DataverseUrl."
        }
        $origin = ConvertTo-BffDataverseOrigin -Value $value -Source $source
        if (-not $urls.Contains($origin)) { $urls.Add($origin) }
    }
    return $urls.ToArray()
}

function Get-BffProbeDataverseToken {
    # Default token source: the az CLI's signed-in account. Throws when it cannot give one. The token is never printed.
    param([Parameter(Mandatory)][string]$Url)

    $previous = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    try {
        $token = & az account get-access-token --resource $Url --query accessToken -o tsv 2>$null
        if ($LASTEXITCODE -ne 0 -or -not $token) {
            throw "az account get-access-token --resource $Url returned no token. Sign in (az login) as an account that can read this environment's metadata."
        }
        return ("$token").Trim()
    }
    finally { $ErrorActionPreference = $previous }
}

function Get-BffProbeTableColumns {
    # Default metadata reader: ONE GET per table. Returns @{ Exists = $bool; Columns = [string[]] }. 404 => table absent.
    # Any other failure throws (the probe fails closed). GET only.
    param(
        [Parameter(Mandatory)][string]$Url,
        [Parameter(Mandatory)][string]$Token,
        [Parameter(Mandatory)][string]$Table
    )

    if ($Table -notmatch $script:DataverseNamePattern) { throw "Table name '$Table' is not a Dataverse logical name." }
    $uri = "$Url/api/data/v9.2/EntityDefinitions(LogicalName='$Table')/Attributes?`$select=LogicalName"
    $headers = @{ Authorization = "Bearer $Token"; Accept = 'application/json'; 'OData-MaxVersion' = '4.0'; 'OData-Version' = '4.0' }
    try {
        $response = Invoke-WebRequest -Uri $uri -Headers $headers -Method Get -UseBasicParsing -TimeoutSec 120 -ErrorAction Stop
    }
    catch {
        $status = $null
        if ($_.Exception.Response) { $status = [int]$_.Exception.Response.StatusCode }
        if ($status -eq 404) { return @{ Exists = $false; Columns = @() } }
        $detail = if ($status) { "HTTP $status" } else { $_.Exception.Message }
        throw "Reading the metadata of table '$Table' from $Url failed ($detail)."
    }
    try {
        $body = $response.Content | ConvertFrom-Json
        $names = @($body.value | ForEach-Object { "$($_.LogicalName)" })
    }
    catch { throw "The metadata answer for table '$Table' from $Url was not readable JSON." }
    if ($names.Count -eq 0) { throw "The metadata answer for table '$Table' from $Url listed no attributes." }
    return @{ Exists = $true; Columns = $names }
}

function Test-BffEdgeColumns {
    <#
    .SYNOPSIS
        Checks every (table, column) exists on ONE environment. Returns @{ Ok; Missing } where Missing is a list of
        "table.column" (and "table (table not found)" per column of an absent table). Throws on a fault.
    #>
    param(
        [Parameter(Mandatory)][AllowEmptyCollection()][object[]]$Columns,
        [Parameter(Mandatory)][string]$DataverseUrl,
        [scriptblock]$GetToken ={ param($Url) Get-BffProbeDataverseToken -Url $Url },
        [scriptblock]$GetColumns = { param($Url, $Token, $Table) Get-BffProbeTableColumns -Url $Url -Token $Token -Table $Table }
    )

    if ($Columns.Count -eq 0) { throw 'The column list is empty; an empty list would probe nothing.' }
    $token = & $GetToken $DataverseUrl
    if (-not $token) { throw "No access token for $DataverseUrl." }

    $missing = New-Object System.Collections.Generic.List[string]
    $absentTables = New-Object System.Collections.Generic.List[string]
    foreach ($group in ($Columns | Group-Object -Property table)) {
        $table = $group.Name
        $answer = & $GetColumns $DataverseUrl $token $table
        if ($null -eq $answer -or $null -eq $answer.Exists) { throw "The metadata reader gave no answer for table '$table'." }
        if (-not $answer.Exists) {
            $absentTables.Add($table)
            foreach ($c in $group.Group) { $missing.Add("$table.$($c.column)") }
            continue
        }
        $live = @($answer.Columns | ForEach-Object { "$_".ToLowerInvariant() })
        foreach ($c in $group.Group) {
            if ($live -notcontains "$($c.column)".ToLowerInvariant()) { $missing.Add("$table.$($c.column)") }
        }
    }
    return @{ Ok = ($missing.Count -eq 0); Missing = $missing.ToArray(); AbsentTables = $absentTables.ToArray() }
}

function Invoke-BffEdgeColumnProbe {
    <#
    .SYNOPSIS
        The whole pre-deploy step: read the columns from the build in -PublishPath, find the target Dataverse URL(s), probe each.
    .OUTPUTS
        @{ Ok; Missing; Urls }. Ok = $false when a column is missing (the caller exits non-zero before any upload).
        THROWS on any fault (no tool output, no URL, no token, HTTP error other than 404): the caller stops the deploy too.
    #>
    param(
        [Parameter(Mandatory)][string]$PublishPath,
        [Parameter(Mandatory)][string]$RepoRoot,
        [string]$DataverseUrl,
        [string]$ResourceGroupName,
        [string]$AppServiceName,
        [string[]]$SlotNames = @($null),
        [scriptblock]$ReadManifest = { param($PublishPath, $RepoRoot) Get-BffEdgeColumnManifest -PublishPath $PublishPath -RepoRoot $RepoRoot },
        [scriptblock]$ReadAppSettings,
        [scriptblock]$GetToken,
        [scriptblock]$GetColumns
    )

    $columns = @(& $ReadManifest $PublishPath $RepoRoot)
    if ($columns.Count -eq 0) { throw 'The build lists no edge columns; refusing to continue with nothing to check.' }
    foreach ($c in $columns) {
        if ($c.table -notmatch $script:DataverseNamePattern -or $c.column -notmatch $script:DataverseNamePattern) {
            throw "The build lists a name that is not a Dataverse logical name: '$($c.table).$($c.column)'."
        }
    }
    $tableCount = @($columns | ForEach-Object { $_.table } | Select-Object -Unique).Count
    Write-Host "  The build selects $($columns.Count) edge column(s) on $tableCount table(s) (RecordFamilyEdges in $PublishPath)." -ForegroundColor Gray

    $resolveArgs = @{ DataverseUrl = $DataverseUrl; ResourceGroupName = $ResourceGroupName; AppServiceName = $AppServiceName; SlotNames = $SlotNames }
    if ($ReadAppSettings) { $resolveArgs.ReadAppSettings = $ReadAppSettings }
    $urls = @(Resolve-BffDataverseUrls @resolveArgs)

    $probeArgs = @{ Columns = $columns }
    if ($GetToken) { $probeArgs.GetToken = $GetToken }
    if ($GetColumns) { $probeArgs.GetColumns = $GetColumns }

    $allMissing = New-Object System.Collections.Generic.List[string]
    foreach ($url in $urls) {
        Write-Host "  Probing $url (metadata, read-only)..." -ForegroundColor Gray
        $result = Test-BffEdgeColumns @probeArgs -DataverseUrl $url
        foreach ($m in $result.Missing) { $allMissing.Add("$m  [$url]") }
        foreach ($t in $result.AbsentTables) { Write-Host "    TABLE NOT FOUND: $t" -ForegroundColor Red }
        if ($result.Ok) { Write-Host "    All $($columns.Count) column(s) present." -ForegroundColor Green }
    }

    if ($allMissing.Count -gt 0) {
        Write-Host ''
        Write-Host "  EDGE COLUMN PROBE FAILED - $($allMissing.Count) column(s) the build selects are not on the target:" -ForegroundColor Red
        foreach ($m in $allMissing) { Write-Host "    MISSING: $m" -ForegroundColor Red }
        Write-Host ''
        Write-Host '  The BFF family reader selects every RecordFamilyEdges column, so deploying this build would break every' -ForegroundColor Yellow
        Write-Host '  Decision Record family read there. Create the missing column(s) on the target (the schema scripts under' -ForegroundColor Yellow
        Write-Host '  scripts/), then deploy again. Nothing was uploaded.' -ForegroundColor Yellow
    }
    return @{ Ok = ($allMissing.Count -eq 0); Missing = $allMissing.ToArray(); Urls = $urls }
}
