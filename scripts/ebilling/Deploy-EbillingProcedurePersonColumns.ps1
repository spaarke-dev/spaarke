<#
.SYNOPSIS
    eBilling R1 #4482 - who published, re-dated or retired a Procedure Version, retired a Procedure or published a rate card, and when.
    -WhatIf is a dry run, a plain run creates the missing columns, -Verify checks.

.DESCRIPTION
    WHY. The BFF writes these rows as the application, so "modified by" names nobody. Each action now records the signed-in person and the time
    in the same write as the change.

    THE COLUMNS (nine; all optional and audited; created unlocked, see ORDER). A person is a lookup to systemuser (delete RemoveLink, no other cascade, no
    entry in the user's Related menu); a time is Date and Time, user local (an instant).
      sprk_procedureversion  sprk_publishedby, sprk_dateschangedby / on, sprk_retiredby / on  (sprk_publishedon exists since DEF-061)
      sprk_procedure         sprk_retiredby / on
      sprk_ratecard          sprk_publishedby / on
    Written only by the BFF; the generic writers are refused them (RecordTableRule.WriterOnlyColumns). Existing rows are not filled: who made an
    earlier change is not known.

    ORDER: columns first, then the locks (Set-EbillingProcedurePeopleFieldSecurity.ps1), then the BFF build. A BFF with #4482 running against an environment without the columns cannot publish, re-date or
    retire (Dataverse refuses the write and nothing is changed). An older BFF ignores the columns.

    MODES (exactly one; a plain run is the writing one).
      -WhatIf       read only: what a plain run would create.
      (no switch)   creates what is absent, switches auditing on for a person column where it is off (Dataverse creates a lookup that comes
                    with its relationship unaudited), and publishes the three tables (entity-scoped, only when this run wrote). A second run
                    writes nothing.
      -Verify       read only, exit 0 = pass, 1 = a gap (each named): the columns, and auditing on the three tables, without which an
                    earlier person is not kept. The locks have their own -Verify.

    IF A RUN STOPS after its last change but before the publish, the next run finds nothing to change and does not publish, and -Verify does not
    notice. Then publish sprk_procedure, sprk_procedureversion and sprk_ratecard by hand.

    A same-name column of another type or target STOPS the script with exit code 2 (nothing is altered). Auth: the operator's own az CLI identity.

.PARAMETER EnvironmentUrl
    Dataverse environment URL. Defaults to $env:DATAVERSE_URL, else the dev environment.

.PARAMETER SolutionUniqueName
    Unmanaged solution the created columns are added to. Default SpaarkeMaster.

.PARAMETER Verify
    Read-only check with a pass / fail exit code. Cannot be combined with -WhatIf.

.EXAMPLE
    pwsh scripts/ebilling/Deploy-EbillingProcedurePersonColumns.ps1 -WhatIf
    pwsh scripts/ebilling/Deploy-EbillingProcedurePersonColumns.ps1
    pwsh scripts/ebilling/Deploy-EbillingProcedurePersonColumns.ps1 -Verify

.NOTES
    Project: ebilling-r1. Pinned against the BFF's column names and the SpaarkeMaster source by ProcedurePersonColumnsAgreementTests.
    Exit codes: 0 = pass / done, 1 = a gap or an error, 2 = escalation (a conflicting column).
#>

using module .\EbillingSchema.psm1

[CmdletBinding(SupportsShouldProcess = $true)]
param(
    [string]$EnvironmentUrl = $(if ($env:DATAVERSE_URL) { $env:DATAVERSE_URL } else { 'https://spaarkedev1.crm.dynamics.com' }),
    [string]$SolutionUniqueName = 'SpaarkeMaster',
    [switch]$Verify
)

$ErrorActionPreference = 'Stop'
$EnvironmentUrl = $EnvironmentUrl.TrimEnd('/')
$DryRun = [bool]$WhatIfPreference
if ($Verify -and $DryRun) { throw '-Verify is its own mode: it cannot be combined with -WhatIf.' }

# Pinned by ProcedurePersonColumnsAgreementTests: one line per column, Table | Column | Schema name | Type | Display name | Description.
$Written = 'Written only by the BFF, in the same write as the change; #4482.'
$Columns = @(
    @{ Table = 'sprk_procedureversion'; Column = 'sprk_publishedby'; Schema = 'sprk_PublishedBy'; Type = 'Lookup'; Display = 'Published By'; Description = "The person who published this version. $Written Empty on a Draft and on a version published before this column existed." }
    @{ Table = 'sprk_procedureversion'; Column = 'sprk_dateschangedby'; Schema = 'sprk_DatesChangedBy'; Type = 'Lookup'; Display = 'Dates Changed By'; Description = "The person who last changed this version's dates. $Written Empty when the dates were never changed after the version was created." }
    @{ Table = 'sprk_procedureversion'; Column = 'sprk_dateschangedon'; Schema = 'sprk_DatesChangedOn'; Type = 'DateTime'; Display = 'Dates Changed On'; Description = "When the dates of this version were last changed (UTC instant). $Written" }
    @{ Table = 'sprk_procedureversion'; Column = 'sprk_retiredby'; Schema = 'sprk_RetiredBy'; Type = 'Lookup'; Display = 'Retired By'; Description = "The person who retired this version. $Written Empty on a version retired before this column existed." }
    @{ Table = 'sprk_procedureversion'; Column = 'sprk_retiredon'; Schema = 'sprk_RetiredOn'; Type = 'DateTime'; Display = 'Retired On'; Description = "When this version was retired (UTC instant). $Written" }
    @{ Table = 'sprk_procedure'; Column = 'sprk_retiredby'; Schema = 'sprk_RetiredBy'; Type = 'Lookup'; Display = 'Retired By'; Description = "The person who retired this Procedure. $Written Empty on a Procedure retired before this column existed." }
    @{ Table = 'sprk_procedure'; Column = 'sprk_retiredon'; Schema = 'sprk_RetiredOn'; Type = 'DateTime'; Display = 'Retired On'; Description = "When this Procedure was retired (UTC instant). $Written" }
    @{ Table = 'sprk_ratecard'; Column = 'sprk_publishedby'; Schema = 'sprk_PublishedBy'; Type = 'Lookup'; Display = 'Published By'; Description = "The person who published this rate card. $Written Empty on a Draft and on a card published before this column existed." }
    @{ Table = 'sprk_ratecard'; Column = 'sprk_publishedon'; Schema = 'sprk_PublishedOn'; Type = 'DateTime'; Display = 'Published On'; Description = "When this rate card was published (UTC instant). $Written" }
)
$Tables = @($Columns | ForEach-Object { $_.Table } | Select-Object -Unique)

$State = Initialize-EbillingSchema -EnvironmentUrl $EnvironmentUrl -SolutionUniqueName $SolutionUniqueName -DryRun:$DryRun -Entity $Tables[0]

# Auditing is off on the table: an earlier person or time is then kept nowhere.
function Get-TableAuditGap([string]$Table) {
    $entity = Get-DvOrNull "EntityDefinitions(LogicalName='$Table')?`$select=LogicalName,IsAuditEnabled" -Retries 2
    if (-not $entity) { return "$Table could not be read" }
    if ($entity.IsAuditEnabled.Value -ne $true) { return "$Table is not audited; an earlier person or time is not kept when a later change replaces it" }
    return $null
}

# Every way one column differs from the specification above; empty when it is as specified.
function Get-PersonColumnGaps($c) {
    $name = "$($c.Table).$($c.Column)"
    $path = "EntityDefinitions(LogicalName='$($c.Table)')/Attributes(LogicalName='$($c.Column)')"
    $gaps = [System.Collections.Generic.List[string]]::new()
    $attr = Get-DvOrNull "$path`?`$select=LogicalName,AttributeType,IsAuditEnabled,RequiredLevel" -Retries 2
    if (-not $attr) { $gaps.Add("$name does not exist"); return , $gaps }
    if ($attr.AttributeType -ne $c.Type) { $gaps.Add("$name is '$($attr.AttributeType)', expected $($c.Type)"); return , $gaps }
    if ($attr.RequiredLevel.Value -ne 'None') { $gaps.Add("$name is required ('$($attr.RequiredLevel.Value)'); it must be optional") }
    if ($attr.IsAuditEnabled.Value -ne $true) { $gaps.Add("$name is not audited; an earlier person would be lost when a later change replaces them") }
    if ($c.Type -eq 'Lookup') {
        $lk = Get-DvOrNull "$path/Microsoft.Dynamics.CRM.LookupAttributeMetadata?`$select=Targets"
        if (@($lk.Targets) -join ',' -ne 'systemuser') { $gaps.Add("$name targets '$(@($lk.Targets) -join ',')', expected systemuser") }
        if ($gap = Get-LookupDeleteGap $c.Table $c.Column 'RemoveLink') { $gaps.Add($gap) }
    } else {
        $dt = Get-DvOrNull "$path/Microsoft.Dynamics.CRM.DateTimeAttributeMetadata?`$select=Format,DateTimeBehavior"
        if ($dt.Format -ne 'DateAndTime' -or $dt.DateTimeBehavior.Value -ne 'UserLocal') {
            $gaps.Add("$name is '$($dt.Format)' / '$($dt.DateTimeBehavior.Value)', expected DateAndTime / UserLocal (an instant)")
        }
    }
    return , $gaps
}

# Dataverse creates a lookup that comes with its relationship without auditing, whatever the create asked for. Switched on afterwards, on every run
# that finds it off. The update sends the column's own definition back with that one value changed. (Set-LookupAudit in Setup-OnboardingBatchSchema.ps1.)
function Set-PersonColumnAudit([string]$Table, [string]$Column) {
    $path = "EntityDefinitions(LogicalName='$Table')/Attributes(LogicalName='$Column')/Microsoft.Dynamics.CRM.LookupAttributeMetadata"
    $attr = Get-DvOrNull $path -Retries $(if ($DryRun) { 0 } else { 4 })
    if (-not $attr -and -not $DryRun) { throw "$Table.$Column was not found, so its auditing could not be checked." }
    if ($attr -and $attr.IsAuditEnabled.Value -eq $true) { return }
    if ($DryRun) {
        $State.Changed.Add("$Table.$Column auditing")
        Write-Host "  WOULD SET auditing on $Table.$Column$(if (-not $attr) { ' (after the create)' })" -ForegroundColor Cyan
        return
    }
    $attr.IsAuditEnabled.Value = $true
    Invoke-Dv -Path $path -Method PUT -Body $attr -ExtraHeaders @{ 'MSCRM.MergeLabels' = 'true' } | Out-Null
    $State.Changed.Add("$Table.$Column auditing")   # before the re-read: the write happened, so this run publishes
    for ($i = 0; $i -lt 12; $i++) {
        if ((Get-DvOrNull "$path`?`$select=IsAuditEnabled").IsAuditEnabled.Value -eq $true) { Write-Host "  CHANGED  $Table.$Column auditing off -> on" -ForegroundColor Green; return }
        Start-Sleep -Seconds 5
    }
    throw "$Table.$Column auditing is still off after the update."
}

Write-Host ''
Write-Host 'eBilling #4482 - who published, re-dated or retired' -ForegroundColor Cyan
Write-Host ("Environment: {0}   Solution: {1}   Mode: {2}" -f $EnvironmentUrl, $SolutionUniqueName, $(if ($Verify) { 'VERIFY (read only)' } elseif ($DryRun) { 'WHATIF (no writes)' } else { 'APPLY' }))
Write-Host ''

try {
    foreach ($t in $Tables) { if (-not (Test-TableKnown $t)) { throw "$t does not exist in $EnvironmentUrl." } }

    if ($Verify) {
        $gaps = @($Tables | ForEach-Object { Get-TableAuditGap $_ } | Where-Object { $_ }) + @($Columns | ForEach-Object { Get-PersonColumnGaps $_ } | ForEach-Object { $_ })
        if ($gaps.Count -eq 0) { Write-Host "PASS: all $($Columns.Count) columns are as specified and the tables are audited. Next: the locks (Set-EbillingProcedurePeopleFieldSecurity.ps1 -Verify)." -ForegroundColor Green; exit 0 }
        Write-Host 'GAPS:' -ForegroundColor Red
        foreach ($g in $gaps) { Write-Host "  $g" -ForegroundColor Red }
        exit 1
    }

    foreach ($c in $Columns) {
        Set-EbEntity $c.Table
        if ($c.Type -eq 'Lookup') {
            Add-Lookup -Column $c.Column -SchemaName $c.Schema -RelSchema "sprk_systemuser_$($c.Table)_$($c.Column.Substring(5))" -Target 'systemuser' `
                -Display $c.Display -Description $c.Description -DeleteBehavior 'RemoveLink' -MenuBehavior 'DoNotDisplay'
        } else {
            Add-Column $c.Column (New-DateTimeDef $c.Schema $c.Display $c.Description) 'DateTime'
        }
    }

    foreach ($c in @($Columns | Where-Object { $_.Type -eq 'Lookup' })) { Set-PersonColumnAudit $c.Table $c.Column }

    if ($DryRun) {
        Write-Host '  WhatIf: publish skipped' -ForegroundColor Cyan
    } elseif ($State.Created.Count -eq 0 -and $State.Changed.Count -eq 0) {
        Write-Host '  nothing created or changed - no publish' -ForegroundColor Yellow
    } else {
        $xml = ($Tables | ForEach-Object { "<entity>$_</entity>" }) -join ''
        Invoke-Dv -Path 'PublishXml' -Method POST -Body @{ ParameterXml = "<importexportxml><entities>$xml</entities></importexportxml>" } | Out-Null
        Write-Host "  published $($Tables -join ', ')" -ForegroundColor Green
    }
}
catch [EscalationException] {
    Write-Host "ESCALATION - STOPPED, nothing further was changed: $($_.Exception.Message)" -ForegroundColor Red
    exit 2
}
catch {
    Write-Host "ERROR: $($_.Exception.Message)" -ForegroundColor Red
    Write-Host 'Columns already created stay (the script is re-runnable).' -ForegroundColor Red
    exit 1
}

Write-Host ''
Write-Host ("created : {0}  {1}" -f $State.Created.Count, ($State.Created -join ', '))
Write-Host ("changed : {0}  {1}" -f $State.Changed.Count, ($State.Changed -join ', '))
Write-Host ("skipped : {0}" -f $State.Skipped.Count)
if ($DryRun) { Write-Host 'WhatIf run: nothing was written.' -ForegroundColor Cyan }
exit 0
