<#
.SYNOPSIS
    Adds the text column sprk_sourcestandard to sprk_document and sprk_analysis (spaarke-intake-pipeline-r1, task 015,
    owner decision 2026-12-01 item 2; NFR-09).

.DESCRIPTION
    One plain text column, the same on both EXISTING tables (no new table):

      sprk_sourcestandard  string, max length 200. The name and version of the standard a record was produced against, as
                           "<standard name> v<version>" (for example "Spaarke NDA - Mutual v1.2"). Written by the BFF when an
                           intake harness files its outputs (task 015: the NDA redline, external redline and clean copy on
                           sprk_document; the NDA review on sprk_analysis). Empty on every other record.

    Not column-secured: nothing keys a security decision on it, and the BFF writes it only at create. A user editing it
    changes a label, not access.

    PRECONDITIONS (checked in every mode; a real run refuses unless all pass, writing nothing):
      (p1) both tables exist;
      (p2) both tables are in -SolutionUniqueName (the columns are added to that solution);
      (p3) where the column already exists it is a String of MaxLength 200 (a conflict is an escalation: exit 2, nothing
           changed; this script never alters an existing column).

    STEPS: create what is missing (check first, skip what exists) -> entity-scoped publish of both tables -> read-back.

    MODES
      -WhatIf   read-only metadata calls only; prints what a real run would create; writes nothing.
      (none)    real run. Idempotent: a second run reports both columns "unchanged" and writes nothing but the publish.
      -Verify   read-only pass/fail check (exit 0 = pass, 1 = a gap, each one named).
    Exit codes: 0 = done / pass, 1 = a gap or an error, 2 = escalation (a conflicting column; nothing changed).

    Requires Azure CLI authentication (az login). Auth is the operator's own identity (System Administrator).

.PARAMETER EnvironmentUrl
    Dataverse environment URL. Required: the script has no default environment.

.PARAMETER SolutionUniqueName
    The unmanaged solution the columns are added to (default SpaarkeMaster). It must contain both tables.

.PARAMETER Verify
    Read-only check with a pass/fail exit code. Cannot be combined with -WhatIf.

.EXAMPLE
    pwsh scripts/Add-IntakeSourceStandardColumns.ps1 -EnvironmentUrl https://<org>.crm.dynamics.com -WhatIf

.EXAMPLE
    pwsh scripts/Add-IntakeSourceStandardColumns.ps1 -EnvironmentUrl https://<org>.crm.dynamics.com

.EXAMPLE
    pwsh scripts/Add-IntakeSourceStandardColumns.ps1 -EnvironmentUrl https://<org>.crm.dynamics.com -Verify

.NOTES
    Project: spaarke-intake-pipeline-r1, task 015. Structure copied from Add-ServiceRequestIntakeColumns.ps1 (task 010).
    NOT RUN by task 015: a real run needs the owner's explicit OK. Until it runs, the BFF's create of an NDA output document
    or analysis fails on the unknown column (the run retries and then holds; nothing is half-filed under a wrong name).
    This script never edits the SpaarkeMaster source files; a solution export sync is a separate step.
#>

[CmdletBinding(SupportsShouldProcess = $true)]
param(
    [Parameter(Mandatory)][string]$EnvironmentUrl,
    [string]$SolutionUniqueName = 'SpaarkeMaster',
    [switch]$Verify
)

$ErrorActionPreference = 'Stop'
$EnvironmentUrl = $EnvironmentUrl.TrimEnd('/')
$DryRun = [bool]$WhatIfPreference
if ($DryRun -and $Verify) { throw '-WhatIf and -Verify are separate modes.' }

$Api = "$EnvironmentUrl/api/data/v9.2"
$Tables = @('sprk_document', 'sprk_analysis')
$Column = 'sprk_sourcestandard'
$MaxLength = 200

# ── Dataverse plumbing ─────────────────────────────────────────────────────────────────────────────────────────────────────
$token = az account get-access-token --resource $EnvironmentUrl --query accessToken -o tsv 2>$null
if (-not $token) { throw "No Dataverse token for $EnvironmentUrl. Run 'az login' and retry." }
$Headers = @{
    Authorization      = "Bearer $token"
    Accept             = 'application/json'
    'OData-MaxVersion' = '4.0'
    'OData-Version'    = '4.0'
    'Content-Type'     = 'application/json; charset=utf-8'
    Consistency        = 'Strong'
}

function Invoke-Dv {
    param([string]$Path, [string]$Method = 'GET', $Body = $null, [hashtable]$Extra = @{})
    $h = $Headers.Clone(); foreach ($k in $Extra.Keys) { $h[$k] = $Extra[$k] }
    $p = @{ Uri = "$Api/$Path"; Method = $Method; Headers = $h }
    if ($null -ne $Body) { $p.Body = ($Body | ConvertTo-Json -Depth 20 -Compress) }
    try { return Invoke-RestMethod @p }
    catch {
        $status = $null
        if ($_.Exception.Response) { $status = [int]$_.Exception.Response.StatusCode }
        $detail = $_.Exception.Message
        if ($_.ErrorDetails.Message) {
            $j = $_.ErrorDetails.Message | ConvertFrom-Json -ErrorAction SilentlyContinue
            if ($j.error.message) { $detail = $j.error.message }
        }
        $ex = [System.Exception]::new("API Error ($Method $Path): $detail")
        $ex.Data['StatusCode'] = $status
        throw $ex
    }
}

# Returns $null only on a 404; any other failure (expired token, 5xx) stops the run instead of reading as "missing".
function Get-DvOrNull([string]$Path, [int]$Retries = 0) {
    for ($i = 0; ; $i++) {
        try { return Invoke-Dv $Path }
        catch {
            if ($_.Exception.Data['StatusCode'] -ne 404) { throw }
            if ($i -ge $Retries) { return $null }
            Start-Sleep -Seconds 3
        }
    }
}

function New-Label([string]$Text) {
    return @{
        '@odata.type'   = 'Microsoft.Dynamics.CRM.Label'
        LocalizedLabels = @(@{ '@odata.type' = 'Microsoft.Dynamics.CRM.LocalizedLabel'; Label = $Text; LanguageCode = 1033 })
    }
}

class EscalationException : System.Exception {
    EscalationException([string]$Message) : base($Message) {}
}

. (Join-Path $PSScriptRoot 'common/DataverseSolutionMembership.ps1')

$gaps = [System.Collections.Generic.List[string]]::new()
$created = [System.Collections.Generic.List[string]]::new()
$unchanged = [System.Collections.Generic.List[string]]::new()
function Report([string]$State, [string]$What) {
    $color = switch ($State) { 'OK' { 'Green' } 'MISSING' { 'Yellow' } 'WOULD' { 'Cyan' } 'DONE' { 'Green' } 'INFO' { 'Gray' } default { 'Red' } }
    Write-Host ('  {0,-8} {1}' -f $State, $What) -ForegroundColor $color
    if ($State -in 'MISSING', 'FAIL') { $gaps.Add($What) }
}

$ColumnDef = @{
    '@odata.type'  = 'Microsoft.Dynamics.CRM.StringAttributeMetadata'
    SchemaName     = 'sprk_SourceStandard'
    RequiredLevel  = @{ Value = 'None' }
    MaxLength      = $MaxLength
    FormatName     = @{ Value = 'Text' }
    DisplayName    = New-Label 'Source Standard'
    Description    = New-Label 'The name and version of the standard this record was produced against, as "<name> v<version>". Written by the BFF when an intake harness files its outputs; empty otherwise.'
}

# Every way the column differs from the specification on one table; empty when it is as specified.
function Get-ColumnGaps([string]$Table) {
    $out = [System.Collections.Generic.List[string]]::new()
    $base = "EntityDefinitions(LogicalName='$Table')/Attributes(LogicalName='$Column')"
    $a = Get-DvOrNull "${base}?`$select=LogicalName,AttributeType"
    if (-not $a) { $out.Add("$Table.$Column does not exist"); return $out.ToArray() }
    if ($a.AttributeType -ne 'String') { $out.Add("$Table.$Column is '$($a.AttributeType)', not String"); return $out.ToArray() }
    $s = Get-DvOrNull "$base/Microsoft.Dynamics.CRM.StringAttributeMetadata?`$select=MaxLength"
    if ([int]$s.MaxLength -ne $MaxLength) { $out.Add("$Table.$Column has MaxLength $($s.MaxLength), expected $MaxLength") }
    return $out.ToArray()
}

# ── Header ─────────────────────────────────────────────────────────────────────────────────────────────────────────────────
$org = (Invoke-Dv 'organizations?$select=name').value[0].name
Write-Host ''
Write-Host "Add $Column to $($Tables -join ' and ') (spaarke-intake-pipeline-r1, task 015)" -ForegroundColor Cyan
Write-Host "Environment : $EnvironmentUrl (org '$org')   Solution: $SolutionUniqueName"
Write-Host ('Mode        : {0}' -f $(if ($Verify) { 'VERIFY (read-only)' } elseif ($DryRun) { 'WHATIF (read-only; nothing is created or published)' } else { 'APPLY' }))

try {
    # ── Preconditions ──────────────────────────────────────────────────────────────────────────────────────────────────────
    Write-Host "`nPreconditions"
    $tableMeta = @{}
    foreach ($t in $Tables) {
        $m = Get-DvOrNull "EntityDefinitions(LogicalName='$t')?`$select=LogicalName,MetadataId" 2
        if (-not $m) { throw "(p1) $t does not exist on $EnvironmentUrl." }
        $tableMeta[$t] = $m.MetadataId
    }
    Report 'OK' "(p1) $($Tables -join ' and ') exist"

    $solution = @((Invoke-Dv "solutions?`$select=solutionid,ismanaged&`$filter=uniquename eq '$SolutionUniqueName'").value) | Select-Object -First 1
    if (-not $solution) { Report 'FAIL' "(p2) solution '$SolutionUniqueName' not found" }
    elseif ($solution.ismanaged) { Report 'FAIL' "(p2) solution '$SolutionUniqueName' is managed; columns can only be added to an unmanaged solution" }
    else {
        $membership = Get-DvSolutionMembership -Api $Api -Headers $Headers -SolutionId $solution.solutionid
        foreach ($t in $Tables) {
            if (Test-DvInSolution -Membership $membership -ComponentId $tableMeta[$t]) { Report 'OK' "(p2) $t is in $SolutionUniqueName" }
            else { Report 'FAIL' "(p2) $t is not in $SolutionUniqueName; owner decision needed on which solution carries the column" }
        }
    }

    # (p3) a conflicting existing column is an escalation, never altered.
    $conflicts = [System.Collections.Generic.List[string]]::new()
    foreach ($t in $Tables) {
        if (Get-DvOrNull "EntityDefinitions(LogicalName='$t')/Attributes(LogicalName='$Column')?`$select=LogicalName") {
            foreach ($g in (Get-ColumnGaps $t)) { $conflicts.Add($g) }
        }
    }
    if ($conflicts.Count -gt 0) {
        throw [EscalationException]::new("(p3) $Column exists but is not as specified: $($conflicts -join '; '). Owner decision needed (this script does not alter an existing column).")
    }
    Report 'OK' "(p3) $Column does not exist in a conflicting shape"

    if (-not $DryRun -and -not $Verify -and $gaps.Count -gt 0) {
        Write-Host "`nREFUSED: a real run needs every precondition to pass ($($gaps.Count) gap(s)). Nothing was written." -ForegroundColor Red
        $gaps | ForEach-Object { Write-Host "  - $_" -ForegroundColor Red }
        exit 1
    }

    # ── Verify mode ────────────────────────────────────────────────────────────────────────────────────────────────────────
    if ($Verify) {
        Write-Host "`nColumns"
        foreach ($t in $Tables) {
            $g = @(Get-ColumnGaps $t)
            if ($g.Count -eq 0) { Report 'OK' "$t.$Column is as specified" } else { $g | ForEach-Object { Report 'MISSING' $_ } }
        }
        if ($gaps.Count -eq 0) { Write-Host "`nPASS: $Column exists as specified on $($Tables -join ' and ')." -ForegroundColor Green; exit 0 }
        Write-Host "`nFAIL ($($gaps.Count)):" -ForegroundColor Red
        $gaps | ForEach-Object { Write-Host "  - $_" -ForegroundColor Red }
        exit 1
    }

    # ── Create the columns ─────────────────────────────────────────────────────────────────────────────────────────────────
    Write-Host "`nColumns"
    $createHeaders = @{ 'MSCRM.SolutionUniqueName' = $SolutionUniqueName }
    foreach ($t in $Tables) {
        if (Get-DvOrNull "EntityDefinitions(LogicalName='$t')/Attributes(LogicalName='$Column')?`$select=LogicalName") {
            Report 'OK' "unchanged: $t.$Column exists as specified"; $unchanged.Add("$t.$Column"); continue
        }
        if ($PSCmdlet.ShouldProcess("$t.$Column", "Create String($MaxLength) column in solution $SolutionUniqueName")) {
            Invoke-Dv "EntityDefinitions(LogicalName='$t')/Attributes" 'POST' $ColumnDef $createHeaders | Out-Null
            Report 'DONE' "created $t.$Column (String, max $MaxLength)"; $created.Add("$t.$Column")
        }
        else { Report 'WOULD' "create $t.$Column (String, max $MaxLength) in solution $SolutionUniqueName"; $created.Add("$t.$Column (would)") }
    }

    # ── Publish and read back ──────────────────────────────────────────────────────────────────────────────────────────────
    Write-Host "`nPublish"
    if ($PSCmdlet.ShouldProcess(($Tables -join ', '), 'Publish customizations (entity-scoped)')) {
        # Also on a re-run that wrote nothing: an earlier run's publish may not have finished. PublishXml is idempotent.
        $entities = ($Tables | ForEach-Object { "<entity>$_</entity>" }) -join ''
        Invoke-Dv 'PublishXml' 'POST' @{ ParameterXml = "<importexportxml><entities>$entities</entities></importexportxml>" } | Out-Null
        Report 'DONE' "published $($Tables -join ', ')"
        Write-Host "`nRead-back"
        foreach ($t in $Tables) {
            $g = @(Get-ColumnGaps $t)
            if ($g.Count -eq 0) { Report 'OK' "$t.$Column is as specified" } else { $g | ForEach-Object { Report 'FAIL' $_ } }
        }
    }
    else { Report 'WOULD' 'publish (entity-scoped)' }
}
catch [EscalationException] {
    Write-Host "`nESCALATION - STOPPED, nothing further was changed: $($_.Exception.Message)" -ForegroundColor Red
    exit 2
}
catch {
    Write-Host "`nERROR: $($_.Exception.Message)" -ForegroundColor Red
    Write-Host 'A column, if created, stays (the script is re-runnable).' -ForegroundColor Red
    exit 1
}

Write-Host "`n================ Summary ================" -ForegroundColor Cyan
Write-Host ('created   : {0}  {1}' -f $created.Count, ($created -join ', '))
Write-Host ('unchanged : {0}  {1}' -f $unchanged.Count, ($unchanged -join ', '))
Write-Host ('gaps      : {0}' -f $gaps.Count)
if ($DryRun) { Write-Host 'WhatIf run: nothing was written.' -ForegroundColor Cyan }
if ($gaps.Count -gt 0 -and -not $DryRun) { $gaps | ForEach-Object { Write-Host "  - $_" -ForegroundColor Red }; exit 1 }
exit 0
