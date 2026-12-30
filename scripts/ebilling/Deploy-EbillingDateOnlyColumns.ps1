<#
.SYNOPSIS
    eBilling R1 #3859 - changes sprk_invoice.sprk_invoicedate and sprk_billingevent.sprk_eventdate from User Local to Date Only.

.DESCRIPTION
    Both columns show a date without a time but were stored as an instant (midnight UTC), so a user west of UTC saw the previous day.
    THE CHANGE IS ONE-WAY: Dataverse never lets a Date Only column go back. Deploy the BFF and the client code first. Procedure, readers and
    writers: docs/data-model/sprk_invoice-date-columns.md.

    WITHOUT a switch this is a DRY RUN: it only reads Dataverse. It reads every stored value of both columns, classifies it, and writes the
    result to -ValuesFile (the before-state of record: once the column is Date Only the time of day can no longer be read):
      UtcMidnight   00:00:00Z: a date written by the server or an API. The day is the UTC date.
      FormEntry     local midnight in the time zone of the creator, the last modifier or the owner: typed on a form. The day is that local date.
      Unclassified  anything else.
    It STOPS (exit 2) on an Unclassified value, and on a FormEntry whose UTC date is another day (a user east of UTC), because the change
    keeps the UTC date. Such a row needs a line in -CorrectionsFile with the day that is meant. It also stops when the caller cannot be shown
    to read every row, and on a pending (unpublished) form or view of the two tables that would go live with the publish (D-83).

    -Apply does the same read and the same stops for BOTH tables before it writes anything. Then per table:
      1. PUT of the column with DateTimeBehavior DateOnly, and a re-read,
      2. PublishXml for that table only,
      3. conversion of the stored values (ConvertDateAndTimeBehavior, SpecificTimeZone, UTC) when at least one has a time of day,
      4. the corrections, one PATCH each,
      5. a re-read of every value, compared with the day it should be.
    ConvertDateAndTimeBehavior is an Organization Service message; the Web API does not have it. This script calls it through Microsoft's
    client library (-DataverseClientFolder), which it loads before the first write.

    A second run changes nothing. A run that stopped half way is continued by the same command with the SAME -ValuesFile.

    -Verify is read-only: both columns are Date Only and every stored value answers yyyy-MM-dd. With -ValuesFile it also compares every value
    with the day in that file (a row that somebody edited afterwards is reported as different).

.PARAMETER EnvironmentUrl
    Dataverse environment URL. Defaults to $env:DATAVERSE_URL, else the dev environment. -Apply requires it to be named.
.PARAMETER ValuesFile
    JSON file for the values read (row ids, user ids, dates; no names). Required except with -Verify. Keep it outside the repository, and keep
    it with the environment's deployment record.
.PARAMETER CorrectionsFile
    CSV with the header "table,id,date": the day that is meant (yyyy-MM-dd) for a row the script stops on.
.PARAMETER DataverseClientFolder
    Folder with Microsoft.PowerPlatform.Dataverse.Client.dll and what it needs. To make one:
      dotnet publish src/server/shared/Spaarke.Dataverse -c Release -o <folder outside the repository>
    Needed with -Apply when a stored value has a time of day. The pwsh in use must run on the .NET version of that build (pwsh 7.6 = .NET 10).
.PARAMETER Apply
    Make the change. System Administrator (the conversion requires it). Only with the owner's OK for that environment.
.PARAMETER Verify
    Read-only check. Exit 0 when all is as it should be, 1 when not.
.PARAMETER AllowPendingCollateral
    Go on although pending forms or views of the two tables would be published too. Only after the owner of those changes agrees.

.EXAMPLE
    pwsh scripts/ebilling/Deploy-EbillingDateOnlyColumns.ps1 -EnvironmentUrl https://spaarkedev1.crm.dynamics.com -ValuesFile C:\records\dev-dates.json
    pwsh scripts/ebilling/Deploy-EbillingDateOnlyColumns.ps1 -EnvironmentUrl https://spaarkedev1.crm.dynamics.com -ValuesFile C:\records\dev-dates.json -DataverseClientFolder C:\records\client -Apply
    pwsh scripts/ebilling/Deploy-EbillingDateOnlyColumns.ps1 -EnvironmentUrl https://spaarkedev1.crm.dynamics.com -ValuesFile C:\records\dev-dates.json -Verify

.NOTES
    Project: ebilling-r1, #3859. Exit codes: 0 = done / nothing to do / dry run without a stop, 1 = error or -Verify found a gap,
    2 = stopped before any write; a decision is needed.
#>

using module .\EbillingSchema.psm1

[CmdletBinding()]
param(
    [string]$EnvironmentUrl = $(if ($env:DATAVERSE_URL) { $env:DATAVERSE_URL } else { 'https://spaarkedev1.crm.dynamics.com' }),
    [string]$ValuesFile,
    [string]$CorrectionsFile,
    [string]$DataverseClientFolder,
    [switch]$Apply,
    [switch]$Verify,
    [switch]$AllowPendingCollateral
)

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot '..' 'lib' 'Publish-SolutionComponents.ps1')

$Targets = @(
    @{ Table = 'sprk_invoice'; EntitySet = 'sprk_invoices'; Id = 'sprk_invoiceid'; Column = 'sprk_invoicedate' }
    @{ Table = 'sprk_billingevent'; EntitySet = 'sprk_billingevents'; Id = 'sprk_billingeventid'; Column = 'sprk_eventdate' }
)
$UtcTimeZoneCode = 92   # confirmed in the target before the first write
$IsoDate = '^\d{4}-\d{2}-\d{2}$'

# ---------------------------------------------------------------------------------------------------------------
# Reading and classifying
# ---------------------------------------------------------------------------------------------------------------

# PowerShell turns a timestamp in a JSON answer into a DateTime and leaves a bare date a string. One text form for both.
function ConvertTo-DateText($Value) {
    if ($Value -is [datetime]) { return $Value.ToUniversalTime().ToString('yyyy-MM-ddTHH:mm:ssZ', [cultureinfo]::InvariantCulture) }
    return [string]$Value
}

function Get-DateColumn($Target) {
    $path = "EntityDefinitions(LogicalName='$($Target.Table)')/Attributes(LogicalName='$($Target.Column)')/Microsoft.Dynamics.CRM.DateTimeAttributeMetadata"
    $a = Get-DvOrNull $path -Retries 4
    if (-not $a) { throw "$($Target.Table).$($Target.Column) was not found." }
    return $a
}

# Every row with a value, over all pages. The table must be shown to be readable in full first: a short read is silent.
function Read-DateRows($Target) {
    $gap = Get-ReadAllRowsGap $Target.Table
    if ($gap) { throw [EscalationException]::new($gap) }
    $next = "$($Target.EntitySet)?`$select=$($Target.Id),$($Target.Column),_createdby_value,_modifiedby_value,_ownerid_value&`$filter=$($Target.Column) ne null"
    while ($next) {
        $page = Invoke-Dv $next
        foreach ($r in @($page.value)) {
            if ($null -eq $r) { continue }
            [pscustomobject]@{ Id = ([string]$r.($Target.Id)).ToLowerInvariant(); Raw = (ConvertTo-DateText $r.($Target.Column)); CreatedBy = [string]$r._createdby_value; ModifiedBy = [string]$r._modifiedby_value; Owner = [string]$r._ownerid_value }
        }
        $next = $page.'@odata.nextLink'
    }
}

# The user's time zone, or $null (no settings row, as for a team; a zone this machine does not know). Dataverse names zones with Windows ids.
$script:Zones = @{}
function Get-UserZone([string]$UserId) {
    if (-not $UserId) { return $null }
    if (-not $script:Zones.ContainsKey($UserId)) {
        $zone = $null
        $code = (Get-DvOrNull "usersettingscollection($UserId)?`$select=timezonecode").timezonecode
        if ($null -ne $code) {
            $name = [string]@((Invoke-Dv "timezonedefinitions?`$select=standardname&`$filter=timezonecode eq $code").value)[0].standardname
            if ($name -eq 'Coordinated Universal Time') { $name = 'UTC' }
            $found = $null
            if ($name -and [TimeZoneInfo]::TryFindSystemTimeZoneById($name, [ref]$found)) { $zone = $found }
        }
        $script:Zones[$UserId] = $zone
    }
    return $script:Zones[$UserId]
}

# Pure. What one stored value is, and the day that was meant ($null when that cannot be told).
function Get-DateClass([string]$Raw, [TimeZoneInfo[]]$Zones) {
    $utc = [datetime]::MinValue
    $styles = [Globalization.DateTimeStyles]'AssumeUniversal, AdjustToUniversal'
    if (-not [datetime]::TryParseExact($Raw, [string[]]@("yyyy-MM-dd'T'HH:mm:ss'Z'", "yyyy-MM-dd'T'HH:mm:ss.FFFFFFF'Z'"), [cultureinfo]::InvariantCulture, $styles, [ref]$utc)) {
        throw "'$Raw' is not a UTC timestamp, although the column reads as User Local. Wait a minute and run again; nothing was changed."
    }
    $utcDate = $utc.ToString('yyyy-MM-dd', [cultureinfo]::InvariantCulture)
    if ($utc.TimeOfDay.Ticks -eq 0) { return @{ Population = 'UtcMidnight'; Zone = ''; UtcDate = $utcDate; Picked = $utcDate } }
    $hits = @(foreach ($z in @($Zones | Where-Object { $_ })) {
            $local = [TimeZoneInfo]::ConvertTimeFromUtc($utc, $z)
            if ($local.TimeOfDay.Ticks -eq 0) { @{ Population = 'FormEntry'; Zone = $z.Id; UtcDate = $utcDate; Picked = $local.ToString('yyyy-MM-dd', [cultureinfo]::InvariantCulture) } }
        })
    if ($hits.Count -gt 0 -and @($hits | ForEach-Object { $_.Picked } | Select-Object -Unique).Count -eq 1) { return $hits[0] }
    return @{ Population = 'Unclassified'; Zone = ''; UtcDate = $utcDate; Picked = $null }
}

function Get-ClassifiedRows($Target) {
    return @(foreach ($r in @(Read-DateRows $Target)) {
            $c = Get-DateClass $r.Raw @(@($r.CreatedBy, $r.ModifiedBy, $r.Owner) | Select-Object -Unique | ForEach-Object { Get-UserZone $_ })
            [ordered]@{ id = $r.Id; raw = $r.Raw; population = $c.Population; zone = $c.Zone; utcDate = $c.UtcDate; picked = $c.Picked; createdBy = $r.CreatedBy; modifiedBy = $r.ModifiedBy; owner = $r.Owner }
        })
}

# ---------------------------------------------------------------------------------------------------------------
# The two local files
# ---------------------------------------------------------------------------------------------------------------

function Read-ValuesFile([string]$Path, [string]$Environment) {
    if (-not $Path -or -not (Test-Path -LiteralPath $Path)) { return @{ environment = $Environment; tables = @{} } }
    $f = Get-Content -LiteralPath $Path -Raw | ConvertFrom-Json -AsHashtable
    if (-not $f -or -not $f.ContainsKey('tables')) { throw [EscalationException]::new("$Path is not a values file of this script. Name another file.") }
    if ($f.environment -ne $Environment) { throw [EscalationException]::new("$Path holds the values of $($f.environment), not of $Environment. Name another file.") }
    foreach ($t in $f.tables.Values) { foreach ($r in $t.rows) { $r.raw = ConvertTo-DateText $r.raw } }
    return $f
}

# Written beside the target and moved over it, so an interrupted write cannot leave half a before-state.
function Save-ValuesFile([string]$Path, $Values) {
    $Values | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath "$Path.new" -Encoding utf8NoBOM
    Move-Item -LiteralPath "$Path.new" -Destination $Path -Force
}

function Read-Corrections([string]$Path) {
    $map = @{}
    if (-not $Path) { return $map }
    foreach ($line in @(Import-Csv -LiteralPath $Path)) {
        $id = [guid]::Empty; $day = [datetime]::MinValue
        $ok = ($Targets.Table -contains $line.table) -and [guid]::TryParse([string]$line.id, [ref]$id) -and
            [datetime]::TryParseExact([string]$line.date, 'yyyy-MM-dd', [cultureinfo]::InvariantCulture, 'None', [ref]$day)
        if (-not $ok) { throw [EscalationException]::new("Corrections file: '$($line.table),$($line.id),$($line.date)' is not table,id,yyyy-MM-dd.") }
        $key = "$($line.table)|$id"
        if ($map.ContainsKey($key)) { throw [EscalationException]::new("Corrections file: $($line.table) $id is listed twice.") }
        $map[$key] = [string]$line.date
    }
    return $map
}

# The day the row must have after the change: the correction, else the day that was picked.
function Get-WantedDate([string]$Table, $Row, [hashtable]$Corrections) {
    $key = "$Table|$($Row.id)"
    return $(if ($Corrections.ContainsKey($key)) { $Corrections[$key] } else { $Row.picked })
}

# Pure. Why this table must not be changed yet, one line per row; empty when it may.
function Get-StopReasons([string]$Table, $Rows, [hashtable]$Corrections) {
    foreach ($r in @($Rows)) {
        if ($Corrections.ContainsKey("$Table|$($r.id)")) { continue }
        if (-not $r.picked) { "$Table $($r.id): $($r.raw) fits no known way of writing it (no local midnight of its creator, last modifier or owner)" }
        elseif ($r.picked -ne $r.utcDate) { "$Table $($r.id): $($r.raw) was picked as $($r.picked) ($($r.zone)), but the change would keep $($r.utcDate)" }
    }
}

# ---------------------------------------------------------------------------------------------------------------
# Writing
# ---------------------------------------------------------------------------------------------------------------

# Loads Microsoft's client library. Called before the first write, so a missing or unusable library stops the run with nothing changed.
function Import-DataverseClient([string]$Folder) {
    $how = 'Make the folder with "dotnet publish src/server/shared/Spaarke.Dataverse -c Release -o <folder>" and pass it as -DataverseClientFolder. Nothing was changed.'
    if (-not $Folder) { throw [EscalationException]::new("A stored value has a time of day, so the conversion (ConvertDateAndTimeBehavior) is needed, and the Web API does not have it. $how") }
    try {
        foreach ($dll in 'Microsoft.Xrm.Sdk.dll', 'Microsoft.PowerPlatform.Dataverse.Client.dll') { Add-Type -Path (Join-Path (Resolve-Path -LiteralPath $Folder).Path $dll) }
        # The client asks for its token on a thread without a PowerShell runspace, so a script block cannot answer.
        if (-not ('EbillingFixedToken' -as [type])) {
            Add-Type -TypeDefinition 'public static class EbillingFixedToken { public static System.Func<string, System.Threading.Tasks.Task<string>> For(string token) { return _ => System.Threading.Tasks.Task.FromResult(token); } }'
        }
        New-ConvertRequest 'sprk_invoice' 'sprk_invoicedate' | Out-Null
    }
    catch { throw [EscalationException]::new("The Dataverse client library could not be loaded from ${Folder}: $($_.Exception.Message) $how") }
}

function New-ConvertRequest([string]$Table, [string]$Column) {
    $columns = New-Object 'System.Collections.Specialized.StringCollection'
    [void]$columns.Add($Column)
    $attributes = New-Object 'Microsoft.Xrm.Sdk.EntityAttributeCollection'
    $attributes.Add((New-Object 'System.Collections.Generic.KeyValuePair[string,System.Collections.Specialized.StringCollection]' -ArgumentList $Table, $columns))
    $request = New-Object 'Microsoft.Xrm.Sdk.Messages.ConvertDateAndTimeBehaviorRequest'
    $request.Attributes = $attributes
    $request.ConversionRule = 'SpecificTimeZone'
    $request.TimeZoneCode = $UtcTimeZoneCode
    $request.AutoConvert = $false
    return $request
}

# Starts the conversion job and returns its id. The one call that does not go through the Web API.
function Start-DateConversion([string]$Environment, [string]$Table, [string]$Column) {
    $token = ('EbillingFixedToken' -as [type])::For((Get-DataverseToken))
    $service = New-Object 'Microsoft.PowerPlatform.Dataverse.Client.ServiceClient' -ArgumentList ([uri]$Environment), $token, $true, $null
    try {
        if (-not $service.IsReady) { throw "The Dataverse client is not ready: $($service.LastError)" }
        return [string]$service.Execute((New-ConvertRequest $Table $Column)).JobId
    }
    finally { $service.Dispose() }
}

# Waits for the job. Its own message counts the rows it could not convert.
function Wait-DateConversion([string]$JobId, [int]$MaxPolls = 180) {
    for ($i = 0; $i -lt $MaxPolls; $i++) {
        $job = Invoke-Dv "asyncoperations($JobId)?`$select=statecode,statuscode,message"
        if ($job.statecode -eq 3) {
            if ($job.statuscode -ne 30 -or $job.message -match '(?i)not converted\D*[1-9]') { throw "Conversion job $JobId ended with status $($job.statuscode): $($job.message)" }
            Write-Host "  converted (job $JobId)" -ForegroundColor Green
            return
        }
        Start-Sleep -Seconds 10
    }
    throw "Conversion job $JobId is still running. Run the same command again later with the same -ValuesFile; it waits for this job."
}

function Set-DateOnlyBehavior($Target) {
    $a = Get-DateColumn $Target
    if ($a.DateTimeBehavior.Value -eq 'DateOnly') { return }
    $a.DateTimeBehavior.Value = 'DateOnly'
    $path = "EntityDefinitions(LogicalName='$($Target.Table)')/Attributes(LogicalName='$($Target.Column)')/Microsoft.Dynamics.CRM.DateTimeAttributeMetadata"
    Invoke-Dv -Path $path -Method PUT -Body $a -ExtraHeaders @{ 'MSCRM.MergeLabels' = 'true' } | Out-Null
    for ($i = 0; $i -lt 12; $i++) {
        if ((Get-DateColumn $Target).DateTimeBehavior.Value -eq 'DateOnly') { Write-Host "  CHANGED  $($Target.Table).$($Target.Column) User Local -> Date Only" -ForegroundColor Green; return }
        Start-Sleep -Seconds 5
    }
    throw "$($Target.Table).$($Target.Column) is still not Date Only after the update."
}

function Publish-Table([string]$Table, [string]$Environment) {
    Invoke-WithTransientRetry { Invoke-PublishXml -Context (Get-DataverseApiContext -EnvironmentUrl $Environment) -ParameterXml "<importexportxml><entities><entity>$Table</entity></entities></importexportxml>" }
    Write-Host "  published $Table" -ForegroundColor Green
}

# id -> stored day. Right after the publish a server can still answer the old shape for a moment, so that is read again.
function Read-StoredDays($Target) {
    for ($i = 0; $true; $i++) {
        $rows = @(Read-DateRows $Target)
        $old = @($rows | Where-Object { $_.Raw -notmatch $IsoDate })
        if ($old.Count -eq 0) { break }
        if ($i -ge 11) { throw "$($Target.Table): $($old.Count) value(s) still come back with a time, for example $($old[0].Id): $($old[0].Raw)." }
        Start-Sleep -Seconds 5
    }
    $days = @{}
    foreach ($r in $rows) { $days[$r.Id] = $r.Raw }
    return $days
}

# Pure. Rows whose stored day is not the wanted one. A row that is gone, or lost its date, since the read is not a wrong day.
function Get-DayDifferences([string]$Table, $Rows, [hashtable]$Corrections, [hashtable]$Days) {
    foreach ($r in @($Rows)) {
        $want = Get-WantedDate $Table $r $Corrections
        if ($Days.ContainsKey($r.id) -and $Days[$r.id] -ne $want) { [pscustomobject]@{ Id = $r.id; Stored = $Days[$r.id]; Wanted = $want; Corrected = $Corrections.ContainsKey("$Table|$($r.id)") } }
    }
}

# One table, from the PUT to the compared values. Every step can be repeated, so an interrupted run starts here again.
function Complete-Table($Target, $Values, [string]$Path, [string]$Environment, [hashtable]$Corrections) {
    $t = $Values.tables[$Target.Table]
    $t.state = 'applying'
    $script:Writing = $true
    Save-ValuesFile $Path $Values
    Set-DateOnlyBehavior $Target
    Publish-Table $Target.Table $Environment
    if (@($t.rows | Where-Object { $_.population -ne 'UtcMidnight' }).Count -eq 0) {
        Write-Host '  no conversion needed: every value was already at midnight UTC' -ForegroundColor Yellow
    }
    else {
        if (-not $t.jobId) {
            $t.jobId = Start-DateConversion $Environment $Target.Table $Target.Column
            Save-ValuesFile $Path $Values
        }
        try { Wait-DateConversion $t.jobId }
        catch {
            if ($_.Exception.Message -match 'ended with status') { $t.jobId = $null; Save-ValuesFile $Path $Values }   # the next run starts a new job
            throw
        }
    }
    foreach ($d in @(Get-DayDifferences $Target.Table $t.rows $Corrections (Read-StoredDays $Target) | Where-Object { $_.Corrected })) {
        # If-Match: never create a row that was deleted meanwhile.
        Invoke-Dv -Path "$($Target.EntitySet)($($d.Id))" -Method PATCH -Body @{ $Target.Column = $d.Wanted } -ExtraHeaders @{ 'If-Match' = '*' } | Out-Null
        Write-Host "  corrected $($d.Id): $($d.Stored) -> $($d.Wanted)" -ForegroundColor Green
    }
    $days = Read-StoredDays $Target
    $wrong = @(Get-DayDifferences $Target.Table $t.rows $Corrections $days)
    if ($wrong.Count -gt 0) { throw "$($Target.Table): $($wrong.Count) value(s) are not the day they should be: $(@($wrong | ForEach-Object { "$($_.Id) is $($_.Stored), expected $($_.Wanted)" }) -join '; '). Edited since the read, or converted wrongly: check each, list the right day in -CorrectionsFile and run again with the same -ValuesFile." }
    foreach ($r in $t.rows) { $r.after = $days[$r.id]; $r.wanted = Get-WantedDate $Target.Table $r $Corrections }
    $t.state = 'done'
    Save-ValuesFile $Path $Values
    $gone = @($t.rows | Where-Object { -not $days.ContainsKey($_.id) }).Count
    $new = $days.Count - ($t.rows.Count - $gone)
    Write-Host "  all $($t.rows.Count - $gone) value(s) are the day they should be$(if ($gone) { "; $gone row(s) deleted or cleared since the read" })$(if ($new) { "; $new row(s) added since the read" })" -ForegroundColor Green
}

# ---------------------------------------------------------------------------------------------------------------
# The three modes
# ---------------------------------------------------------------------------------------------------------------

# Rows that copy a configured value into one of the two columns. After the change such a copy of a timestamp is refused (HTTP 400).
function Get-ConfiguredWriters($Target) {
    foreach ($s in @(@{ Table = 'sprk_fieldmappingrule'; Column = 'sprk_targetfield' }, @{ Table = 'sprk_aitopicregistry'; Column = 'sprk_targetfield' }, @{ Table = 'sprk_emailupdatefield'; Column = 'sprk_targetfieldlogicalname' })) {
        $set = (Get-DvOrNull "EntityDefinitions(LogicalName='$($s.Table)')?`$select=EntitySetName").EntitySetName
        if (-not $set) { continue }
        foreach ($r in @((Invoke-Dv "${set}?`$select=$($s.Table)id&`$filter=$($s.Column) eq '$($Target.Column)'").value)) { if ($r) { "$($s.Table) $($r."$($s.Table)id")" } }
    }
}

function Test-DateOnlyColumns($Values) {
    $gaps = @(foreach ($target in $Targets) {
            $name = "$($target.Table).$($target.Column)"
            $a = Get-DateColumn $target
            if ($a.Format -ne 'DateOnly' -or $a.DateTimeBehavior.Value -ne 'DateOnly') { "$name is $($a.DateTimeBehavior.Value), format $($a.Format)"; continue }
            $rows = @(Read-DateRows $target)
            foreach ($r in @($rows | Where-Object { $_.Raw -notmatch $IsoDate })) { "$name of $($r.Id) answers $($r.Raw)" }
            $t = $Values.tables[$target.Table]
            if ($t) {
                if ($t.state -ne 'done') { "$($target.Table): the values file says the change is not finished (state $($t.state))" }
                $days = @{}; foreach ($r in $rows) { $days[$r.Id] = $r.Raw }
                foreach ($r in $t.rows) {
                    $want = if ($r.wanted) { $r.wanted } else { $r.picked }
                    if ($days.ContainsKey($r.id) -and $days[$r.id] -ne $want) { "$name of $($r.id) is $($days[$r.id]), the values file says $want" }
                }
            }
            Write-Host "  $name`: $($rows.Count) value(s) read"
        })
    if ($gaps.Count -eq 0) { Write-Host 'VERIFY OK: both columns are Date Only.' -ForegroundColor Green; return 0 }
    foreach ($g in $gaps) { Write-Host "  GAP  $g" -ForegroundColor Red }
    return 1
}

function Invoke-DateOnlyChange([string]$Path, [string]$Corrections, [string]$ClientFolder, [string]$Environment, [bool]$Write, [bool]$AllowPending) {
    if (-not $Path) { throw [EscalationException]::new('-ValuesFile is required: it keeps the values as they were before the change.') }
    $values = Read-ValuesFile $Path $Environment
    $fixes = Read-Corrections $Corrections

    # 1. Read and classify both tables, and save, before anything is decided.
    $open = @(foreach ($target in $Targets) {
            $name = "$($target.Table).$($target.Column)"
            $a = Get-DateColumn $target
            if ($a.Format -ne 'DateOnly') { throw [EscalationException]::new("$name has format $($a.Format), expected DateOnly.") }
            switch ($a.DateTimeBehavior.Value) {
                'UserLocal' {
                    if ($a.CanChangeDateTimeBehavior.Value -eq $false) { throw [EscalationException]::new("$name may not change its behaviour (CanChangeDateTimeBehavior is false).") }
                    $rows = @(Get-ClassifiedRows $target)
                    $values.tables[$target.Table] = @{ state = 'read'; readOn = [datetime]::UtcNow.ToString('yyyy-MM-dd HH:mm') + ' UTC'; jobId = $null; rows = $rows }
                    Write-Host "$name is User Local; $($rows.Count) value(s)" -ForegroundColor Cyan
                    foreach ($g in @($rows | Group-Object { "$($_.population) $($_.raw.Substring(11)) $($_.zone)" } | Sort-Object Name)) { Write-Host ("  {0,5}  {1}" -f $g.Count, $g.Name) }
                    $target
                }
                'DateOnly' {
                    $t = $values.tables[$target.Table]
                    if (-not $t) { Write-Host "$name is already Date Only. The values file has no values of it, so whether the old ones were converted cannot be checked here." -ForegroundColor Yellow }
                    elseif ($t.state -eq 'done') { Write-Host "$name is already Date Only and its values were checked." -ForegroundColor Yellow }
                    else { Write-Host "$name is Date Only, but its values are not finished: continuing from the values file." -ForegroundColor Cyan; $target }
                }
                default { throw [EscalationException]::new("$name has behaviour $($a.DateTimeBehavior.Value), expected UserLocal or DateOnly.") }
            }
        })
    if ($open.Count -eq 0) { Write-Host 'Nothing to do.' -ForegroundColor Yellow; return 0 }
    Save-ValuesFile $Path $values
    Write-Host "Values saved to $Path"

    # 2. Everything that must be decided first, for both tables together.
    $stops = [System.Collections.Generic.List[string]]::new()
    foreach ($target in $open) {
        foreach ($s in @(Get-StopReasons $target.Table $values.tables[$target.Table].rows $fixes)) { if ($s) { $stops.Add($s) } }
        foreach ($w in @(Get-ConfiguredWriters $target)) { if ($w) { Write-Host "  WARNING: $w writes $($target.Column); a timestamp it copies is refused after the change" -ForegroundColor DarkYellow } }
        foreach ($p in @(Get-EntityPublishCollateral -Context (Get-DataverseApiContext -EnvironmentUrl $Environment) -Entity $target.Table)) {
            if (-not $p) { continue }
            if ($AllowPending) { Write-Host "  WARNING: also published: $($target.Table) | $p" -ForegroundColor DarkYellow }
            else { $stops.Add("$($target.Table) has an unpublished change that would go live too: $p (-AllowPendingCollateral after its owner agrees)") }
        }
    }
    foreach ($k in $fixes.Keys) {
        $table, $id = $k -split '\|'
        if (@($values.tables[$table].rows | Where-Object { $_.id -eq $id }).Count -eq 0) { $stops.Add("Corrections file: $table $id has no stored value.") }
    }
    if ($stops.Count -gt 0) { throw [EscalationException]::new("$($stops.Count) point(s) to decide first:`n  - $($stops -join "`n  - ")") }
    $convert = @($open | Where-Object { @($values.tables[$_.Table].rows | Where-Object { $_.population -ne 'UtcMidnight' }).Count -gt 0 }).Count -gt 0
    if ($convert) {
        $utcZone = @((Invoke-Dv "timezonedefinitions?`$select=standardname,userinterfacename&`$filter=timezonecode eq $UtcTimeZoneCode").value)[0]
        if ("$($utcZone.standardname) $($utcZone.userinterfacename)" -notmatch '\bUTC\b|Coordinated Universal Time') { throw [EscalationException]::new("Time zone code $UtcTimeZoneCode is '$($utcZone.standardname)' here, not UTC.") }
    }

    if (-not $Write) {
        foreach ($target in $open) { Write-Host "  WOULD change $($target.Table).$($target.Column) to Date Only, publish $($target.Table), convert and compare its values" -ForegroundColor Cyan }
        Write-Host "DRY RUN: Dataverse was not changed. $(if ($convert) { '-Apply needs -DataverseClientFolder.' })" -ForegroundColor Cyan
        return 0
    }
    if ($convert) { Import-DataverseClient $ClientFolder }

    # 3. One table at a time.
    foreach ($target in $open) {
        Write-Host "$($target.Table).$($target.Column)" -ForegroundColor Cyan
        Complete-Table $target $values $Path $Environment $fixes
    }
    return 0
}

function Invoke-DateOnlyScript {
    param([string]$Environment, [bool]$EnvironmentNamed, [string]$Path, [string]$Corrections, [string]$ClientFolder, [bool]$Write, [bool]$Check, [bool]$AllowPending)
    $script:Writing = $false
    try {
        if ($Write -and $Check) { throw [EscalationException]::new('Give -Apply or -Verify, not both.') }
        if ($Write -and -not $EnvironmentNamed) { throw [EscalationException]::new('-Apply is one-way: name the environment with -EnvironmentUrl.') }
        if ($Check) { return Test-DateOnlyColumns (Read-ValuesFile $Path $Environment) }
        return Invoke-DateOnlyChange $Path $Corrections $ClientFolder $Environment $Write $AllowPending
    }
    catch {
        if ($_.Exception -is [EscalationException] -and -not $script:Writing) {
            Write-Host "STOPPED, Dataverse was not changed: $($_.Exception.Message)" -ForegroundColor Red
            return 2
        }
        Write-Host "ERROR: $($_.Exception.Message)" -ForegroundColor Red
        if ($Write) { Write-Host 'Steps already done stay done. Run the same command again with the same -ValuesFile to continue.' -ForegroundColor Red }
        return 1
    }
}

if ($MyInvocation.InvocationName -eq '.') { return }   # dot-sourced by the tests: functions only

$EnvironmentUrl = $EnvironmentUrl.TrimEnd('/')
Initialize-EbillingSchema -EnvironmentUrl $EnvironmentUrl -SolutionUniqueName 'SpaarkeMaster' -DryRun:(-not $Apply) | Out-Null
Write-Host "eBilling #3859 - invoice date and billing event date to Date Only" -ForegroundColor Cyan
Write-Host "Environment: $EnvironmentUrl   Mode: $(if ($Verify) { 'VERIFY (read only)' } elseif ($Apply) { 'APPLY' } else { 'DRY RUN (Dataverse is only read)' })"
exit (Invoke-DateOnlyScript -Environment $EnvironmentUrl -EnvironmentNamed $PSBoundParameters.ContainsKey('EnvironmentUrl') -Path $ValuesFile -Corrections $CorrectionsFile `
        -ClientFolder $DataverseClientFolder -Write ([bool]$Apply) -Check ([bool]$Verify) -AllowPending ([bool]$AllowPendingCollateral))
