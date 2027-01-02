<#
.SYNOPSIS
    Creates sprk_systemalert (admin-monitoring-list-r1 task 001): the "System alerts" table, one row per problem in Spaarke's
    own operation, written by the BFF. DRY RUN by default; -Apply writes; -Verify checks (read-only, exit 0 / 1).

.DESCRIPTION
    Organization-owned table with the columns of spec.md FR-01: the title (primary name), the key the row id is calculated
    from, area / severity / status (choices local to the column), first and last seen, the counters, reason code, correlation
    id, "what to do", link, "handled by" (lookup to systemuser) and note. Data-model doc: docs/data-model/sprk_systemalert.md.

    Auditing (NFR-05): on for the table and for title, key, area, severity, what to do, link, status, first seen, handled by
    and note; off for last seen, times seen, affected, reason code and correlation id, which change on every repeat.

    What it never creates: a plugin, a global choice, an alternate key (the calculated row id makes a row unique), a
    relationship to a business table, a solution ZIP.

    Additive and idempotent: every item is check-then-create; a second -Apply writes nothing. An existing item that conflicts
    (ownership, primary name, type, length, date format, choice values, lookup target or cascade) stops the run with exit 2
    before anything is written. An audit flag that differs from the list above is set, not treated as a conflict,
    and so is the format of two text columns: URL for the link, so that the form shows a link (task 023c), and Text Area for
    "what to do", so that the form shows several lines. Their data does not change.
    Solution (ADR-027): everything is created under -SolutionUniqueName (default SpaarkeMaster).

.PARAMETER EnvironmentUrl
    Dataverse environment URL. Default: $env:DATAVERSE_URL, else the dev environment. -Apply runs on dev only; other
    environments get the table with the SpaarkeMaster package.

.PARAMETER SolutionUniqueName
    Unmanaged solution the components are added to. Default SpaarkeMaster.

.PARAMETER Apply
    Create what is missing, publish, then run the checks.

.PARAMETER Verify
    Read-only check of ownership, every column, every choice value and label, every audit flag, the two formats and solution membership.

.EXAMPLE
    pwsh scripts/Set-SystemAlertSchema.ps1               # dry run
    pwsh scripts/Set-SystemAlertSchema.ps1 -Apply
    pwsh scripts/Set-SystemAlertSchema.ps1 -Verify

.NOTES
    OPERATOR-RUN. Auth: the operator's own `az login` (System Administrator in the environment). No secrets.
    The live apply waits for the owner's yes for that environment.
    Exit codes: 0 = done / nothing to do / dry run / VERIFY PASS; 1 = VERIFY FAIL or an error; 2 = escalation.
#>

using module .\ebilling\EbillingSchema.psm1

[CmdletBinding()]
param(
    [string]$EnvironmentUrl = $(if ($env:DATAVERSE_URL) { $env:DATAVERSE_URL } else { 'https://spaarkedev1.crm.dynamics.com' }),
    [ValidatePattern('^[A-Za-z0-9_]+$')][string]$SolutionUniqueName = 'SpaarkeMaster',
    [switch]$Apply,
    [switch]$Verify
)

$ErrorActionPreference = 'Stop'
if ($Apply -and $Verify) { throw '-Apply and -Verify are separate modes; pass at most one.' }
$EnvironmentUrl = $EnvironmentUrl.TrimEnd('/')
if ($Apply -and ([uri]$EnvironmentUrl).Host -ne 'spaarkedev1.crm.dynamics.com') {
    throw "Refusing -Apply on $EnvironmentUrl : this script writes to the dev environment only. Other environments get the table through the SpaarkeMaster package."
}
$DryRun = -not $Apply
$Table = 'sprk_systemalert'
$PrimaryColumn = 'sprk_name'
$Ownership = 'OrganizationOwned'

# ── Choices (local to the column; values are 100000000 + position, so Critical sorts first) ────────────────────────
$AreaLabels = @('Jobs', 'Queues', 'Rules', 'Communications', 'Documents', 'Azure')
$SeverityLabels = @('Critical', 'Warning', 'Information')
$StatusLabels = @('Open', 'Acknowledged', 'Closed')

# ── Column specification (the one list the dry run, apply and verify read) ─────────────────────────────────────────
# K: Str | Memo | DateTime | Int | Local | Lookup. Audit: the column's audit flag (NFR-05). Format: how the form shows a text column, when it is not one plain line.
function S([string]$N, [string]$S, [string]$D, [int]$Max, [bool]$Audit, [string]$Desc) { @{ K = 'Str'; N = $N; S = $S; D = $D; Max = $Max; Audit = $Audit; Desc = $Desc } }
function Mm([string]$N, [string]$S, [string]$D, [int]$Max, [bool]$Audit, [string]$Desc) { @{ K = 'Memo'; N = $N; S = $S; D = $D; Max = $Max; Audit = $Audit; Desc = $Desc } }
function Dtm([string]$N, [string]$S, [string]$D, [bool]$Audit, [string]$Desc) { @{ K = 'DateTime'; N = $N; S = $S; D = $D; Audit = $Audit; Desc = $Desc } }
function I([string]$N, [string]$S, [string]$D, [bool]$Audit, [string]$Desc) { @{ K = 'Int'; N = $N; S = $S; D = $D; Audit = $Audit; Desc = $Desc } }
function C([string]$N, [string]$S, [string]$D, [string[]]$Labels, [bool]$Audit, [string]$Desc) { @{ K = 'Local'; N = $N; S = $S; D = $D; Labels = $Labels; Audit = $Audit; Desc = $Desc } }
function L([string]$N, [string]$S, [string]$D, [string]$Target, [string]$Rel, [bool]$Audit, [string]$Desc) { @{ K = 'Lookup'; N = $N; S = $S; D = $D; Target = $Target; Rel = $Rel; Audit = $Audit; Desc = $Desc } }

$Columns = @(
    S $PrimaryColumn 'sprk_Name' 'Title' 200 $true 'The problem in one line: fixed text of the alert code. Written by the BFF.'
    S 'sprk_key' 'sprk_Key' 'Key' 200 $true 'area:kind:subject. The row id is calculated from it. Never holds the id of a business record. Written by the BFF.'
    C 'sprk_area' 'sprk_Area' 'Area' $AreaLabels $true 'Which part of the operation the problem is in. Written by the BFF.'
    C 'sprk_severity' 'sprk_Severity' 'Severity' $SeverityLabels $true 'How serious the problem is, from the alert code. Written by the BFF.'
    C 'sprk_alertstatus' 'sprk_AlertStatus' 'Alert Status' $StatusLabels $true 'Open, Acknowledged or Closed. Written by the BFF and by an administrator. The state of the row stays Active.'
    Dtm 'sprk_firstseen' 'sprk_FirstSeen' 'First Seen' $true 'When the problem was first seen in this opening. Written by the BFF.'
    Dtm 'sprk_lastseen' 'sprk_LastSeen' 'Last Seen' $false 'When the problem was last seen. Written by the BFF.'
    I 'sprk_timesseen' 'sprk_TimesSeen' 'Times Seen' $false 'How often the problem was seen in this opening. Written by the BFF.'
    I 'sprk_affected' 'sprk_Affected' 'Affected' $false 'A total only, when the alert has one; may include records you can''t open. Written by the BFF.'
    S 'sprk_reasoncode' 'sprk_ReasonCode' 'Reason Code' 100 $false 'A reason code from a closed list, never free text. Written by the BFF.'
    S 'sprk_correlationid' 'sprk_CorrelationId' 'Correlation Id' 100 $false 'The id to find the log entry or run. Written by the BFF.'
    (S 'sprk_whattodo' 'sprk_WhatToDo' 'What To Do' 1000 $true 'Fixed text of the alert code. Written by the BFF.') + @{ Format = 'TextArea' }
    (S 'sprk_link' 'sprk_Link' 'Link' 400 $true 'The address of a list or view in the app, from a closed list, or empty. Never a link to a business record. Written by the BFF.') + @{ Format = 'Url' }
    L 'sprk_handledby' 'sprk_HandledBy' 'Handled By' 'systemuser' 'sprk_systemuser_sprk_systemalert_handledby' $true 'Who is handling the problem. Filled in by an administrator; the BFF only clears it on a new opening.'
    Mm 'sprk_note' 'sprk_Note' 'Note' 2000 $true 'Administrator''s note. Don''t enter client or matter names. The BFF only clears it on a new opening.'
)

$AttrType = @{ Str = 'String'; Memo = 'Memo'; DateTime = 'DateTime'; Int = 'Integer'; Local = 'Picklist'; Lookup = 'Lookup' }
$Cast = @{ Str = 'StringAttributeMetadata'; Memo = 'MemoAttributeMetadata'; DateTime = 'DateTimeAttributeMetadata'
    Int = 'IntegerAttributeMetadata'; Local = 'PicklistAttributeMetadata'; Lookup = 'LookupAttributeMetadata' }

function Get-ExpectedOptions([string[]]$Labels) { $v = 100000000; foreach ($label in $Labels) { "$v=$label"; $v++ } }
function Format-OnOff($Flag) { if ($Flag) { 'on' } else { 'off' } }
function Format-Column($c) {
    $type = switch ($c.K) {
        'Str' { "text $($c.Max)$(if ($c.Format) { ", format $($c.Format)" })" }
        'Memo' { "multi-line $($c.Max)" }
        'DateTime' { 'date and time' }
        'Int' { 'whole number' }
        'Local' { 'local choice: ' + (@(Get-ExpectedOptions $c.Labels) -join ', ') }
        'Lookup' { "lookup -> $($c.Target), no cascade, relationship $($c.Rel)" }
    }
    return "$($c.N) ($type), audit $(Format-OnOff $c.Audit)"
}

# ── Local definition builder ─────────────────────────────────────────────────────────────────────────────────────
function New-IntDef([string]$Schema, [string]$Display, [string]$Description) {
    @{ '@odata.type' = 'Microsoft.Dynamics.CRM.IntegerAttributeMetadata'; SchemaName = $Schema; DisplayName = New-Label $Display
       Description = New-Label $Description; RequiredLevel = @{ Value = 'None' }; Format = 'None'; MinValue = 0; MaxValue = [int]::MaxValue }
}

# ── Apply helpers ────────────────────────────────────────────────────────────────────────────────────────────────
# Audit and change tracking of the table. The app designer switches change tracking on for a table it adds to an app, so the
# specification says on: every environment then reads the same.
function Set-TableFlags {
    $path = "EntityDefinitions(LogicalName='$Table')"
    $e = Get-DvOrNull $path -Retries 4
    if (-not $e) { throw "$Table was not found." }
    if ($e.IsAuditEnabled.Value -eq $true -and $e.ChangeTrackingEnabled -eq $true) { $State.Skipped.Add("$Table audit and change tracking"); Write-Host "  skipped  audit and change tracking on $Table (already enabled)" -ForegroundColor Yellow; return }
    if ($DryRun) { $State.Changed.Add("$Table audit and change tracking"); Write-Host "  WOULD ENABLE audit and change tracking on $Table" -ForegroundColor Cyan; return }
    $e.IsAuditEnabled.Value = $true
    $e.ChangeTrackingEnabled = $true
    Invoke-WhilePropagating { Invoke-Dv -Path $path -Method PUT -Body $e -ExtraHeaders @{ 'MSCRM.MergeLabels' = 'true' } | Out-Null }
    $State.Changed.Add("$Table audit and change tracking"); Write-Host "  CHANGED  audit and change tracking enabled on $Table" -ForegroundColor Green
}

# What is not a conflict and is set: the audit flag and the format. One line each; nothing when equal.
function Get-SettingDifference($c, $a) {
    if ($a.IsAuditEnabled.Value -ne $c.Audit) { "audit $(Format-OnOff $c.Audit)" }
    if ($c.Format -and $a.FormatName.Value -ne $c.Format) { "format $($c.Format)" }
}

# Brings the settings of an existing column to the specification: read, PUT, read back. Writes nothing when they are equal.
function Set-ColumnSettings($c) {
    $path = "EntityDefinitions(LogicalName='$Table')/Attributes(LogicalName='$($c.N)')/Microsoft.Dynamics.CRM.$($Cast[$c.K])"
    $a = Get-DvOrNull $path -Retries 4
    if (-not $a) { throw "$Table.$($c.N) was not found." }
    $what = @(Get-SettingDifference $c $a) -join ' and '
    if (-not $what) { return }
    if ($DryRun) { $State.Changed.Add("$Table.$($c.N) $what"); Write-Host "  WOULD SET $what on $($c.N)" -ForegroundColor Cyan; return }
    # The PUT sends the whole attribute back: never send a length read before this run shortened it.
    if ($c.K -in 'Str', 'Memo') {
        for ($i = 0; $i -lt 12 -and [int]$a.MaxLength -ne $c.Max; $i++) { Start-Sleep -Seconds 5; $a = Get-DvOrNull $path -Retries 4 }
        if ([int]$a.MaxLength -ne $c.Max) { throw "$Table.$($c.N) max length reads $($a.MaxLength), expected $($c.Max); $what not sent." }
    }
    $a.IsAuditEnabled.Value = $c.Audit
    if ($c.Format) { $a.FormatName = @{ Value = $c.Format }; $a.Format = $c.Format } # Format is the older name of the same setting
    Invoke-WhilePropagating { Invoke-Dv -Path $path -Method PUT -Body $a -ExtraHeaders @{ 'MSCRM.MergeLabels' = 'true' } | Out-Null }
    $now = $null
    for ($i = 0; $i -lt 12; $i++) {
        $now = Get-DvOrNull $path
        if ($now -and @(Get-SettingDifference $c $now).Count -eq 0) { break }
        Start-Sleep -Seconds 5
    }
    if (-not $now -or @(Get-SettingDifference $c $now).Count -gt 0) { throw "$Table.$($c.N) is still not set after the update: $what." }
    $State.Changed.Add("$Table.$($c.N) $what"); Write-Host "  CHANGED  $what on $($c.N)" -ForegroundColor Green
}

function Add-SpecColumn($c) {
    switch ($c.K) {
        'Local' { Add-LocalChoice -Column $c.N -Schema $c.S -Display $c.D -Description $c.Desc -Labels $c.Labels }
        'Lookup' {
            Add-Lookup -Column $c.N -SchemaName $c.S -RelSchema $c.Rel -Target $c.Target -Display $c.D -Description $c.Desc -DeleteBehavior RemoveLink -MenuBehavior DoNotDisplay
        }
        default {
            $definition = switch ($c.K) {
                'Str' { New-StringDef $c.S $c.D $c.Desc $c.Max $(if ($c.Format) { $c.Format } else { 'Text' }) }
                'Memo' { New-MemoDef $c.S $c.D $c.Desc $c.Max }
                'DateTime' { New-DateTimeDef $c.S $c.D $c.Desc }
                'Int' { New-IntDef $c.S $c.D $c.Desc }
            }
            # In the create body, so a column that is not audited is never audited for a moment.
            $definition.IsAuditEnabled = @{ Value = $c.Audit; CanBeChanged = $true; ManagedPropertyLogicalName = 'canmodifyauditsettings' }
            Add-Column $c.N $definition $AttrType[$c.K]
        }
    }
}

# ── Comparison (read only; used by the conflict check before any write and by -Verify) ──────────────────────────────
function Get-ChoiceOptions([string]$Column) {
    $path = "EntityDefinitions(LogicalName='$Table')/Attributes(LogicalName='$Column')/Microsoft.Dynamics.CRM.PicklistAttributeMetadata?`$select=LogicalName&`$expand=OptionSet(`$select=Options,IsGlobal)"
    # The option list of a column created moments ago can read back empty (eventual consistency).
    for ($i = 0; $i -lt 12; $i++) {
        $set = (Get-DvOrNull $path).OptionSet
        $options = @($set.Options | Where-Object { $_ } | ForEach-Object { "$($_.Value)=$($_.Label.UserLocalizedLabel.Label)" } | Sort-Object)
        if ($options.Count -gt 0) { return [pscustomobject]@{ IsGlobal = [bool]$set.IsGlobal; Options = $options } }
        Start-Sleep -Seconds 5
    }
    return [pscustomobject]@{ IsGlobal = $false; Options = @() }
}

# What differs between an existing column and the specification, one line each; nothing when equal. The audit flag is not here.
# -SkipPrimaryLength: Dataverse creates a primary name longer than asked, and the script shortens it, so it is not a conflict.
function Get-ColumnDifference($c, $a, [switch]$SkipPrimaryLength) {
    $name = "$Table.$($c.N)"
    if ("$($a.AttributeType)" -ne $AttrType[$c.K]) { return "$name is $($a.AttributeType), expected $($AttrType[$c.K])" }
    $typed = "EntityDefinitions(LogicalName='$Table')/Attributes(LogicalName='$($c.N)')/Microsoft.Dynamics.CRM.$($Cast[$c.K])"
    switch ($c.K) {
        { $_ -in 'Str', 'Memo' } {
            if ($SkipPrimaryLength -and $c.N -eq $PrimaryColumn) { break }
            $m = Get-DvOrNull "${typed}?`$select=MaxLength" -Retries 2
            if ([int]$m.MaxLength -ne $c.Max) { "$name max length is $($m.MaxLength), expected $($c.Max)" }
        }
        'DateTime' {
            $d = Get-DvOrNull "${typed}?`$select=Format,DateTimeBehavior" -Retries 2
            if ($d.Format -ne 'DateAndTime' -or $d.DateTimeBehavior.Value -ne 'UserLocal') { "$name is $($d.Format) / $($d.DateTimeBehavior.Value), expected DateAndTime / UserLocal" }
        }
        'Local' {
            $have = Get-ChoiceOptions $c.N
            $want = @(Get-ExpectedOptions $c.Labels)
            if ($have.IsGlobal) { "$name is bound to a global choice, expected a choice local to the column" }
            if (($have.Options -join '|') -ne ($want -join '|')) { "$name options are [$($have.Options -join ', ')], expected [$($want -join ', ')]" }
        }
        'Lookup' {
            $lk = Get-DvOrNull "${typed}?`$select=Targets" -Retries 2
            if ((@($lk.Targets) -join ',') -ne $c.Target) { "$name targets [$(@($lk.Targets) -join ',')], expected $($c.Target)" }
            $rel = Get-LookupRelationship $Table $c.N
            if (-not $rel) { "$name relationship could not be read"; break }
            if ($rel.CascadeConfiguration.Delete -ne 'RemoveLink') { "$name delete behaviour is $($rel.CascadeConfiguration.Delete), expected RemoveLink" }
            foreach ($action in 'Assign', 'Merge', 'Reparent', 'Share', 'Unshare') {
                if ($rel.CascadeConfiguration.$action -ne 'NoCascade') { "$name cascade $action is $($rel.CascadeConfiguration.$action), expected NoCascade" }
            }
        }
    }
}

function Get-TableMetadata {
    Get-DvOrNull "EntityDefinitions(LogicalName='$Table')?`$select=MetadataId,LogicalName,OwnershipType,PrimaryNameAttribute,IsAuditEnabled,ChangeTrackingEnabled" -Retries 2
}

function Get-TableDifference($ent) {
    if ($ent.OwnershipType -ne $Ownership) { "$Table is $($ent.OwnershipType), expected $Ownership" }
    if ($ent.PrimaryNameAttribute -ne $PrimaryColumn) { "$Table primary name is $($ent.PrimaryNameAttribute), expected $PrimaryColumn" }
}

# ── Verify ───────────────────────────────────────────────────────────────────────────────────────────────────────
$script:Gaps = [System.Collections.Generic.List[string]]::new()
function Report([string]$Kind, [string]$What) {
    $color = switch ($Kind) { 'OK' { 'Green' } default { 'Red' } }
    Write-Host ("  {0,-8} {1}" -f $Kind, $What) -ForegroundColor $color
    if ($Kind -in 'FAIL', 'MISSING') { $script:Gaps.Add($What) }
}

function Read-Checks($ent) {
    $script:Gaps.Clear()

    Write-Host "  -- table $Table" -ForegroundColor White
    $differences = @(Get-TableDifference $ent)
    foreach ($d in $differences) { Report 'FAIL' $d }
    if ($differences.Count -eq 0) { Report 'OK' "table $Table ($Ownership, primary name $PrimaryColumn)" }
    if ($ent.IsAuditEnabled.Value -ne $true) { Report 'FAIL' "$Table audit is off, expected on" } else { Report 'OK' "$Table audit on" }
    if ($ent.ChangeTrackingEnabled -ne $true) { Report 'FAIL' "$Table change tracking is off, expected on" } else { Report 'OK' "$Table change tracking on" }

    Write-Host '  -- columns, choices and audit flags' -ForegroundColor White
    $found = @()
    foreach ($c in $Columns) {
        $a = Get-Attr $Table $c.N 'LogicalName,AttributeType,MetadataId,IsAuditEnabled'
        if (-not $a) { Report 'MISSING' "$Table.$(Format-Column $c)"; continue }
        $found += $a
        $differences = @(Get-ColumnDifference $c $a)
        # Only a boolean counts: an answer without the flag is neither on nor off.
        if ($a.IsAuditEnabled.Value -isnot [bool]) { $differences += "$Table.$($c.N) audit flag could not be read" }
        elseif ($a.IsAuditEnabled.Value -ne $c.Audit) { $differences += "$Table.$($c.N) audit is $(Format-OnOff $a.IsAuditEnabled.Value), expected $(Format-OnOff $c.Audit)" }
        if ($c.Format) {
            $format = (Get-DvOrNull "EntityDefinitions(LogicalName='$Table')/Attributes(LogicalName='$($c.N)')/Microsoft.Dynamics.CRM.$($Cast[$c.K])?`$select=FormatName" -Retries 2).FormatName.Value
            if ($format -ne $c.Format) { $differences += "$Table.$($c.N) format is '$format', expected $($c.Format)" }
        }
        foreach ($d in $differences) { Report 'FAIL' $d }
        if ($differences.Count -eq 0) { Report 'OK' "$Table.$(Format-Column $c)" }
    }

    $all = @((Get-DvOrNull "EntityDefinitions(LogicalName='$Table')/Attributes?`$select=LogicalName,AttributeOf" -Retries 2).value)
    $known = @($Columns | ForEach-Object { $_.N }) + "${Table}id"
    $extra = @($all | Where-Object { $_.LogicalName -like 'sprk_*' -and -not $_.AttributeOf -and $_.LogicalName -notin $known })
    if ($extra.Count -gt 0) { Report 'FAIL' "$Table has column(s) the specification does not list: $(($extra | ForEach-Object { $_.LogicalName }) -join ', ')" }
    else { Report 'OK' "$Table`: no column outside the specification" }

    Write-Host '  -- solution membership' -ForegroundColor White
    . (Join-Path $PSScriptRoot 'common/DataverseSolutionMembership.ps1')
    $api = "$EnvironmentUrl/api/data/v9.2"
    $headers = @{ Authorization = "Bearer $(Get-DataverseToken)"; Accept = 'application/json'; 'OData-MaxVersion' = '4.0'; 'OData-Version' = '4.0'; Consistency = 'Strong' }
    $sol = Invoke-RestMethod -Uri "$api/solutions?`$select=solutionid&`$filter=uniquename eq '$SolutionUniqueName'" -Headers $headers
    if (@($sol.value).Count -eq 0) { Report 'FAIL' "solution $SolutionUniqueName not found"; return }
    $membership = Get-DvSolutionMembership -Api $api -Headers $headers -SolutionId $sol.value[0].solutionid
    $outside = @()
    if (-not (Test-DvInSolution -Membership $membership -ComponentId $ent.MetadataId)) { $outside += "table $Table" }
    foreach ($a in $found) {
        if (-not (Test-DvInSolution -Membership $membership -ComponentId $a.MetadataId -TableMetadataId $ent.MetadataId)) { $outside += "column $($a.LogicalName)" }
    }
    foreach ($c in @($Columns | Where-Object { $_.K -eq 'Lookup' })) {
        $rels = Get-DvOrNull "EntityDefinitions(LogicalName='$Table')/ManyToOneRelationships?`$filter=ReferencingAttribute eq '$($c.N)'&`$select=SchemaName,MetadataId" -Retries 2
        foreach ($r in @($rels.value | Where-Object { $_ })) {
            if (-not (Test-DvInSolution -Membership $membership -ComponentId $r.MetadataId -TableMetadataId $ent.MetadataId)) { $outside += "relationship $($r.SchemaName)" }
        }
    }
    foreach ($o in $outside) { Report 'FAIL' "$o is not in $SolutionUniqueName" }
    if ($outside.Count -eq 0) { Report 'OK' "$Table, its columns and its lookup relationship are in $SolutionUniqueName" }
}

function Invoke-Checks($ent) {
    Write-Host ''
    Write-Host 'Checks' -ForegroundColor Cyan
    Read-Checks $ent
    if ($script:Gaps.Count -gt 0) { Write-Host "VERIFY FAIL ($($script:Gaps.Count) gap(s))" -ForegroundColor Red; exit 1 }
    Write-Host 'VERIFY PASS' -ForegroundColor Green
    exit 0
}

function Write-Banner {
    $mode = if ($Apply) { 'APPLY' } elseif ($Verify) { 'VERIFY (read-only)' } else { 'DRY RUN (read-only; pass -Apply to write)' }
    Write-Host ''
    Write-Host "Set-SystemAlertSchema  -  $mode" -ForegroundColor White
    Write-Host "Environment: $EnvironmentUrl   Table: $Table   Solution: $SolutionUniqueName"
}

# ── Main ─────────────────────────────────────────────────────────────────────────────────────────────────────────
$State = Initialize-EbillingSchema -EnvironmentUrl $EnvironmentUrl -SolutionUniqueName $SolutionUniqueName -DryRun:$DryRun -UnqualifiedTallies

try {
    if ($Verify) {
        $ent = Get-TableMetadata
        if (-not $ent) { Write-Host "VERIFY FAIL: table $Table does not exist in $EnvironmentUrl." -ForegroundColor Red; exit 1 }
        Write-Banner
        Invoke-Checks $ent
    }

    Write-Banner

    Write-Host ''
    Write-Host '1. Existing items (nothing is written when one conflicts)' -ForegroundColor Cyan
    $ent = Get-TableMetadata
    $conflicts = @()
    if ($ent) {
        $conflicts += @(Get-TableDifference $ent)
        foreach ($c in $Columns) {
            $a = Get-Attr $Table $c.N
            if ($a) { $conflicts += @(Get-ColumnDifference $c $a -SkipPrimaryLength) }
        }
    }
    if ($conflicts.Count -gt 0) {
        throw [EscalationException]::new("existing items differ from the specification and are not changed by script (owner decision needed): $($conflicts -join '; ')")
    }
    Write-Host '  no conflict'

    if ($DryRun -and -not $ent) {
        Write-Host ''
        Write-Host '2. Table and columns' -ForegroundColor Cyan
        $State.Created.Add("table $Table")
        Write-Host "  WOULD CREATE table $Table (organization-owned), audit and change tracking on" -ForegroundColor Cyan
        foreach ($c in $Columns) {
            $State.Created.Add($c.N)
            Write-Host "  WOULD CREATE $(Format-Column $c)$(if ($c.N -eq $PrimaryColumn) { ', primary name' })" -ForegroundColor Cyan
        }
    }
    else {
        Write-Host ''
        Write-Host '2. Table' -ForegroundColor Cyan
        Add-Table -Table $Table -Display 'System Alert' -Plural 'System Alerts' `
            -Description 'One row per problem in the operation of Spaarke, written by the BFF. Fixed texts, codes, technical ids and totals only.' `
            -PrimaryColumn $PrimaryColumn -PrimaryDisplay 'Title' -PrimaryDescription 'The problem in one line: fixed text of the alert code. Written by the BFF.' `
            -PrimaryLength 200 -Ownership $Ownership -PrimarySchema 'sprk_Name'
        Set-PrimaryNameLength -Table $Table -Column $PrimaryColumn -Wanted 200
        Set-PrimaryNameRequired -Table $Table -Column $PrimaryColumn
        Set-TableFlags

        Write-Host ''
        Write-Host '3. Columns' -ForegroundColor Cyan
        Set-EbEntity $Table
        foreach ($c in $Columns) {
            if ($c.N -ne $PrimaryColumn) { Add-SpecColumn $c }
            # A column a dry run only announced has no flag to read yet.
            if (-not $DryRun -or (Get-Attr $Table $c.N)) { Set-ColumnSettings $c }
        }

        if (-not $DryRun) {
            Write-Host ''
            Write-Host '4. Publish' -ForegroundColor Cyan
            if (($State.Created.Count + $State.Changed.Count) -eq 0) { Write-Host '  nothing changed - no publish' -ForegroundColor Yellow }
            else {
                Invoke-Dv -Path 'PublishXml' -Method POST -Body @{ ParameterXml = "<importexportxml><entities><entity>$Table</entity></entities></importexportxml>" } | Out-Null
                Write-Host '  customizations published' -ForegroundColor Green
            }
        }
    }

    Write-Host ''
    Write-Host ("created : {0}, changed : {1}, skipped : {2}{3}" -f $State.Created.Count, $State.Changed.Count, $State.Skipped.Count, $(if ($DryRun) { ', DRY RUN: nothing was written' } else { '' }))
    if ($DryRun) { exit 0 }

    $ent = Get-TableMetadata
    if (-not $ent) { throw "$Table is not readable after the apply." }
    Invoke-Checks $ent
}
catch [EscalationException] {
    Write-Host "ESCALATION: $($_.Exception.Message)" -ForegroundColor Red
    exit 2
}
catch {
    Write-Host "ERROR: $($_.Exception.Message)" -ForegroundColor Red
    exit 1
}
