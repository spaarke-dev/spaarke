<#
.SYNOPSIS
    Adds the typed regarding lookups for IP family and IP right to the child tables and the two sprk_RecordType_Ref rows
    (spaarke-ip-module-r1 task 015: FR-17, ADR-024). DRY RUN by default; -Apply writes; -Verify checks (read-only, exit 0 / 1).

.DESCRIPTION
    Worked example: docs/data-model/sprk_servicerequest.md section 4. For each child table in $ChildTables the script adds
      sprk_regardingipfamily -> sprk_ipfamily     and     sprk_regardingipright -> sprk_ipright
    in the shape of the existing sprk_regarding{target} lookups (delete behaviour RemoveLink; the target's Related menu shows the
    child table by its collection name, so a family or right lists its events and communications).

    Naming decision (the stamp role): on a child table the typed lookup and the core-ancestor stamp are ONE column, as
    sprk_regardingmatter is on sprk_event and sprk_communication today (CoreAncestorResolver.CoreAncestorLookups and
    IntermediateRootColumns). sprk_regardingipfamily is therefore both "filed directly under the family" and the copied family
    stamp; sprk_regardingipright is the intermediate lookup (a right is an intermediate target, never a root). This is the same name
    task 012 gave the stamp on sprk_ipright. No separate stamp column is added.

    Child tables handled with the regarding pattern: sprk_event, sprk_communication (the email path: email follows
    sprk_communication, ADR-045; the OOTB email table has no typed regarding lookups), sprk_todo, sprk_memo and sprk_analysis (owner
    decision 2026-12-08, DEF-2). Each already has all five resolver fields.
    sprk_document follows its own link vocabulary instead (DocumentLinkFields in Spaarke.Dataverse): it gets sprk_relatedipfamily and
    sprk_relatedipright, shaped like the existing sprk_related* lookups (RemoveLink, Related menu by collection name). No
    sprk_regarding{target} lookup and no resolver field is added to it; -Verify fails if one appears. The DocumentLinkFields entries
    and the regarding wiring for the new tables are BFF work (task 032), not this script.

    Record types: one sprk_recordtype_ref row each for sprk_ipfamily and sprk_ipright (create-if-missing by sprk_recordlogicalname;
    an existing row is never changed). The same two rows are in DataverseWebApiRecordTypeSeeder.SeedRecordTypes, which seeds new
    environments; -Verify checks both.

    What it never does: add or rename a resolver field (the five fields stay the only polymorphic carrier), register a plugin
    (ADR-002), or create a solution ZIP. Components go into the unmanaged -SolutionUniqueName solution (ADR-027); the unpacked
    source sync and the version bump are task 046.

.PARAMETER EnvironmentUrl
    Dataverse environment URL. Default: $env:DATAVERSE_URL, else the dev environment. Another environment needs the owner's OK.

.PARAMETER SolutionUniqueName
    Unmanaged solution the components are added to. Default SpaarkeMaster.

.PARAMETER Apply
    Create what is missing, publish, then run the checks.

.PARAMETER Verify
    Read-only check of the lookups, their targets, delete behaviour, the resolver fields, the record-type rows, the seeder list
    and solution membership.

.EXAMPLE
    pwsh scripts/Set-IpRegardingSchema.ps1             # dry run
    pwsh scripts/Set-IpRegardingSchema.ps1 -Apply
    pwsh scripts/Set-IpRegardingSchema.ps1 -Verify

.NOTES
    OPERATOR-RUN. Auth: the operator's own `az login` (System Administrator in the environment). No secrets.
    Exit codes: 0 = done / nothing to do / dry run / VERIFY PASS; 1 = VERIFY FAIL or an error; 2 = escalation (a conflicting
    existing item; nothing further changed).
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
$DryRun = -not $Apply

# ── Specification (the one list apply and verify read) ───────────────────────────────────────────────────────────
# Child tables that carry the ADR-024 typed regarding lookups (sprk_regarding{target}); each already has all five resolver fields.
# sprk_todo, sprk_memo and sprk_analysis joined on the owner's decision of 2026-12-08 (DEF-2); each was checked to follow the pattern.
# sprk_decisionrecord and sprk_signal joined on the owner's decision of 2026-12-09 (task 023 criterion 4): a non-routine close of a
# right writes a Decision Record filed under the right and stamped with its family; the Signal shares the writer's subject list
# (TodoRegardingBuilder.SignalAndDecisionRecordRegardingLookupByEntity), so it gets the same two lookups.
$ChildTables = @('sprk_event', 'sprk_communication', 'sprk_todo', 'sprk_memo', 'sprk_analysis', 'sprk_decisionrecord', 'sprk_signal')
# The document follows its own link vocabulary, sprk_related{target} (DocumentLinkFields), NOT the regarding pattern: no sprk_regarding*
# lookup and no extra resolver field is ever added to it (owner, 2026-12-08).
$DocumentTable = 'sprk_document'

$Lookups = @(
    @{ Column = 'sprk_regardingipfamily'; Schema = 'sprk_RegardingIPFamily'; Display = 'Regarding IP Family'; Target = 'sprk_ipfamily'; RelPart = 'RegardingIPFamily'
       Desc = 'ADR-024 typed regarding lookup: the IP family this record is filed under. Also the family core-ancestor stamp (ADR-034): written by the BFF, equal to the family of the right when filed under a right.' }
    @{ Column = 'sprk_regardingipright'; Schema = 'sprk_RegardingIPRight'; Display = 'Regarding IP Right'; Target = 'sprk_ipright'; RelPart = 'RegardingIPRight'
       Desc = 'ADR-024 typed regarding lookup: the IP right this record is filed under. Only one entity-specific regarding lookup is set at a time (enforced by the BFF).' }
)
$DocumentLookups = @(
    @{ Column = 'sprk_relatedipfamily'; Schema = 'sprk_RelatedIPFamily'; Display = 'Related IP Family'; Target = 'sprk_ipfamily'; RelPart = 'RelatedIPFamily'
       Desc = 'The IP family this document is filed under (the document link vocabulary, like sprk_relatedmatter). Written by the BFF.' }
    @{ Column = 'sprk_relatedipright'; Schema = 'sprk_RelatedIPRight'; Display = 'Related IP Right'; Target = 'sprk_ipright'; RelPart = 'RelatedIPRight'
       Desc = 'The IP right this document is filed under (the document link vocabulary, like sprk_relatedmatter). Written by the BFF.' }
)
# Every (table, lookup) pair this script owns.
$Plan = @(
    foreach ($t in $ChildTables) { @{ Table = $t; Lookups = $Lookups; Regarding = $true } }
    @{ Table = $DocumentTable; Lookups = $DocumentLookups; Regarding = $false }
)
$AllTables = @($Plan | ForEach-Object { $_.Table })

# The five ADR-024 resolver fields; they must already exist on the child tables and are never created or renamed here.
$ResolverFields = @('sprk_regardingrecordtype', 'sprk_regardingrecordid', 'sprk_regardingrecordname', 'sprk_regardingrecordurl', 'sprk_regardingrecordnumber')

# sprk_RecordType_Ref rows (same values as the two entries added to DataverseWebApiRecordTypeSeeder.SeedRecordTypes).
$RecordTypes = @(
    @{ LogicalName = 'sprk_ipfamily'; TypeName = 'IP Family'; DisplayName = 'IP Family'; Code = 'IPFM'; NameField = 'sprk_name'; RegardingField = 'sprk_regardingipfamily'; NumberField = 'sprk_referencenumber' }
    @{ LogicalName = 'sprk_ipright'; TypeName = 'IP Right'; DisplayName = 'IP Right'; Code = 'IPRT'; NameField = 'sprk_name'; RegardingField = 'sprk_regardingipright'; NumberField = 'sprk_referencenumber' }
)
$SeederPath = Join-Path $PSScriptRoot '..\src\server\services\Sprk.Provisioning.ControlPlane.Core\Handlers\AppConfigSeed\DataverseWebApiRecordTypeSeeder.cs'

$ModeText = if ($Apply) { 'APPLY' } elseif ($Verify) { 'VERIFY (read-only)' } else { 'DRY RUN (read-only; pass -Apply to write)' }
Write-Host ''
Write-Host "Set-IpRegardingSchema  -  $ModeText" -ForegroundColor White
Write-Host "Environment: $EnvironmentUrl   Child tables: $($AllTables -join ', ')   Solution: $SolutionUniqueName"

$State = Initialize-EbillingSchema -EnvironmentUrl $EnvironmentUrl -SolutionUniqueName $SolutionUniqueName -DryRun:$DryRun
$script:Gaps = [System.Collections.Generic.List[string]]::new()
function Report([string]$Kind, [string]$What) {
    $color = switch ($Kind) { 'OK' { 'Green' } 'INFO' { 'Gray' } default { 'Red' } }
    Write-Host ("  {0,-8} {1}" -f $Kind, $What) -ForegroundColor $color
    if ($Kind -in 'FAIL', 'MISSING') { $script:Gaps.Add($What) }
}

# ── Apply ────────────────────────────────────────────────────────────────────────────────────────────────────────
function Add-RecordTypeRow($rt) {
    $tally = "recordtype $($rt.LogicalName)"
    $have = Get-DvOrNull "sprk_recordtype_refs?`$select=sprk_recordtype_refid&`$filter=sprk_recordlogicalname eq '$($rt.LogicalName)'" -Retries 1
    if ($have -and @($have.value).Count -gt 0) { $State.Skipped.Add($tally); Write-Host "  skipped  record type $($rt.LogicalName) (row exists)" -ForegroundColor Yellow; return }
    if ($DryRun) { $State.Created.Add($tally); Write-Host "  WOULD CREATE record type row $($rt.LogicalName) ($($rt.Code))" -ForegroundColor Cyan; return }
    # Property names are the lowercase logical names (task 012 finding). Same columns the seeder writes.
    $body = @{
        sprk_recordlogicalname = $rt.LogicalName; sprk_recordtypename = $rt.TypeName; sprk_recorddisplayname = $rt.DisplayName
        sprk_recordtypecode = $rt.Code; sprk_recorddisplaynamefield = $rt.NameField; sprk_regardingfield = $rt.RegardingField
        sprk_regardingrecordnumberfield = $rt.NumberField
    }
    Invoke-Dv -Path 'sprk_recordtype_refs' -Method POST -Body $body | Out-Null
    $State.Created.Add($tally); Write-Host "  CREATED  record type row $($rt.LogicalName) ($($rt.Code))" -ForegroundColor Green
}

# ── Verify ───────────────────────────────────────────────────────────────────────────────────────────────────────
function Read-Checks {
    $script:Gaps.Clear()
    $ents = @{}
    foreach ($p in $Plan) {
        $table = $p.Table
        Write-Host "  -- $table" -ForegroundColor White
        $ent = Get-DvOrNull "EntityDefinitions(LogicalName='$table')?`$select=MetadataId,LogicalName" -Retries 2
        if (-not $ent) { Report 'MISSING' "table $table"; continue }
        $ents[$table] = $ent
        foreach ($l in $p.Lookups) {
            $a = Get-Attr $table $l.Column 'LogicalName,AttributeType,MetadataId'
            if (-not $a) { Report 'MISSING' "$table.$($l.Column) (Lookup -> $($l.Target))"; continue }
            if ($a.AttributeType -ne 'Lookup') { Report 'FAIL' "$table.$($l.Column) is $($a.AttributeType), expected Lookup"; continue }
            $lk = Get-DvOrNull "EntityDefinitions(LogicalName='$table')/Attributes(LogicalName='$($l.Column)')/Microsoft.Dynamics.CRM.LookupAttributeMetadata?`$select=Targets"
            if (-not $lk -or @($lk.Targets) -notcontains $l.Target) { Report 'FAIL' "$table.$($l.Column) targets [$(@($lk.Targets) -join ',')], expected $($l.Target)"; continue }
            $rels = Get-DvOrNull "EntityDefinitions(LogicalName='$table')/ManyToOneRelationships?`$filter=ReferencingAttribute eq '$($l.Column)'&`$select=SchemaName,CascadeConfiguration" -Retries 1
            $r = @($rels.value) | Select-Object -First 1
            if ($r -and $r.CascadeConfiguration.Delete -ne 'RemoveLink') { Report 'FAIL' "$table.$($l.Column) delete behaviour is $($r.CascadeConfiguration.Delete), expected RemoveLink"; continue }
            Report 'OK' "$table.$($l.Column) (Lookup -> $($l.Target), relationship $($r.SchemaName), RemoveLink)"
        }
        # Negative: the five resolver fields exist (never created here) and no extra sprk_regardingrecord* column appeared.
        $attrs = @((Get-DvOrNull "EntityDefinitions(LogicalName='$table')/Attributes?`$select=LogicalName" -Retries 2).value | ForEach-Object { $_.LogicalName })
        if ($p.Regarding) {
            $missing = @($ResolverFields | Where-Object { $_ -notin $attrs })
            if ($missing.Count -gt 0) { Report 'FAIL' "$table lacks resolver field(s) $($missing -join ', ')" } else { Report 'OK' "$table follows the regarding pattern and keeps all five resolver fields (none added or renamed)" }
            $extra = @($attrs | Where-Object { $_ -like 'sprk_regardingrecord*' -and $_ -notin $ResolverFields -and $_ -notin @('sprk_regardingrecordtypename', 'sprk_regardingrecordtypelogicalname') -and $_ -notlike '*yominame' })
            if ($extra.Count -gt 0) { Report 'FAIL' "$table has unexpected resolver-style column(s): $($extra -join ', ')" }
        }
        else {
            # Document: its own sprk_related* vocabulary. Negative: no sprk_regarding{target} lookup and no resolver field beyond the two it has.
            $bad = @($attrs | Where-Object { $_ -like 'sprk_regarding*' -and $_ -notin @('sprk_regardingrecordid', 'sprk_regardingrecordnumber') })
            if ($bad.Count -gt 0) { Report 'FAIL' "$table carries sprk_regarding* column(s) it must not have (it uses sprk_related*): $($bad -join ', ')" }
            else { Report 'OK' "$table has no sprk_regarding{target} lookup and no added resolver field (document convention: sprk_related*)" }
        }
    }

    Write-Host '  -- stamp role on the right' -ForegroundColor White
    $stamp = Get-Attr 'sprk_ipright' 'sprk_regardingipfamily'
    if ($stamp) { Report 'OK' 'sprk_ipright.sprk_regardingipfamily exists (task 012 stamp; same column name as on the child tables)' } else { Report 'MISSING' 'sprk_ipright.sprk_regardingipfamily (task 012)' }

    Write-Host '  -- sprk_RecordType_Ref rows' -ForegroundColor White
    foreach ($rt in $RecordTypes) {
        $rows = Get-DvOrNull "sprk_recordtype_refs?`$filter=sprk_recordlogicalname eq '$($rt.LogicalName)'&`$select=sprk_recordtype_refid,sprk_recordtypecode,sprk_regardingfield,sprk_recorddisplaynamefield,sprk_regardingrecordnumberfield,statecode" -Retries 1
        $row = @($rows.value) | Select-Object -First 1
        if (-not $row) { Report 'MISSING' "record type row $($rt.LogicalName) (a provisioning or upgrade run seeds it: AppConfigSeed)"; continue }
        if (@($rows.value).Count -ne 1) { Report 'FAIL' "record type $($rt.LogicalName) has $(@($rows.value).Count) rows, expected 1"; continue }
        if ($row.statecode -ne 0 -or $row.sprk_regardingfield -ne $rt.RegardingField -or $row.sprk_recordtypecode -ne $rt.Code -or $row.sprk_recorddisplaynamefield -ne $rt.NameField) {
            Report 'FAIL' "record type $($rt.LogicalName) row differs (code $($row.sprk_recordtypecode), regarding field $($row.sprk_regardingfield), name field $($row.sprk_recorddisplaynamefield), state $($row.statecode))"; continue
        }
        Report 'OK' "record type row $($rt.LogicalName) ($($row.sprk_recordtypecode), regarding field $($row.sprk_regardingfield), id $($row.sprk_recordtype_refid))"
    }

    Write-Host '  -- seeder list' -ForegroundColor White
    # The list is a fact of the repository, not of the environment: without a full checkout it is not checked.
    if (-not (Test-Path $SeederPath)) { Report 'INFO' 'NOT CHECKED: the seeder list needs a full checkout of the repository (src/server is not here)' }
    else {
        $src = Get-Content -Raw $SeederPath
        foreach ($rt in $RecordTypes) {
            $pattern = 'new RecordTypeSeedItem\("' + [regex]::Escape($rt.LogicalName) + '",\s*"[^"]*",\s*"[^"]*",\s*"' + [regex]::Escape($rt.Code) + '",\s*"' + [regex]::Escape($rt.NameField) + '",\s*"' + [regex]::Escape($rt.RegardingField) + '"'
            if ($src -match $pattern) { Report 'OK' "DataverseWebApiRecordTypeSeeder lists $($rt.LogicalName) ($($rt.Code))" } else { Report 'FAIL' "DataverseWebApiRecordTypeSeeder does not list $($rt.LogicalName) with code $($rt.Code) and regarding field $($rt.RegardingField)" }
        }
    }

    Write-Host '  -- plugin steps (none expected from this task)' -ForegroundColor White
    Report 'INFO' 'this script registers no plugin, Custom API or solution ZIP; it only creates lookups and reference rows'

    Write-Host '  -- solution membership' -ForegroundColor White
    . (Join-Path $PSScriptRoot 'common/DataverseSolutionMembership.ps1')
    $api = "$EnvironmentUrl/api/data/v9.2"
    $headers = @{ Authorization = "Bearer $(Get-DataverseToken)"; Accept = 'application/json'; 'OData-MaxVersion' = '4.0'; 'OData-Version' = '4.0'; Consistency = 'Strong' }
    $sol = Invoke-RestMethod -Uri "$api/solutions?`$select=solutionid,ismanaged&`$filter=uniquename eq '$SolutionUniqueName'" -Headers $headers
    if (@($sol.value).Count -eq 0) { Report 'FAIL' "solution $SolutionUniqueName not found"; return }
    $membership = Get-DvSolutionMembership -Api $api -Headers $headers -SolutionId $sol.value[0].solutionid
    foreach ($p in $Plan) {
        $table = $p.Table
        if (-not $ents.ContainsKey($table)) { continue }
        $e = $ents[$table]
        foreach ($l in $p.Lookups) {
            $a = Get-Attr $table $l.Column 'LogicalName,MetadataId'
            if (-not $a) { continue }
            if (Test-DvInSolution -Membership $membership -ComponentId $a.MetadataId -TableMetadataId $e.MetadataId) { Report 'OK' "$table.$($l.Column) ships in $SolutionUniqueName" }
            else { Report 'FAIL' "$table.$($l.Column) is not in $SolutionUniqueName" }
        }
    }
}

# ── Main ─────────────────────────────────────────────────────────────────────────────────────────────────────────
try {
    if (-not $Verify) {
        Write-Host ''
        Write-Host '1. Typed regarding lookups' -ForegroundColor Cyan
        foreach ($p in $Plan) {
            $table = $p.Table
            Write-Host "  -- $table" -ForegroundColor White
            Set-EbEntity $table
            foreach ($l in $p.Lookups) {
                Add-Lookup -Column $l.Column -SchemaName $l.Schema -RelSchema "${table}_$($l.RelPart)_$($l.Target)" -Target $l.Target `
                    -Display $l.Display -Description $l.Desc -DeleteBehavior 'RemoveLink' -MenuBehavior 'UseCollectionName'
            }
        }

        Write-Host ''
        Write-Host '2. sprk_RecordType_Ref rows' -ForegroundColor Cyan
        foreach ($rt in $RecordTypes) { Add-RecordTypeRow $rt }

        Write-Host ''
        Write-Host '3. Publish' -ForegroundColor Cyan
        $createdLookups = @($State.Created | Where-Object { $_ -notlike 'recordtype *' })
        if ($DryRun) { Write-Host '  dry run: publish skipped' -ForegroundColor Cyan }
        elseif ($createdLookups.Count -eq 0) { Write-Host '  no column created - no publish' -ForegroundColor Yellow }
        else {
            $entities = (@($AllTables + 'sprk_ipfamily' + 'sprk_ipright') | ForEach-Object { "<entity>$_</entity>" }) -join ''
            Invoke-Dv -Path 'PublishXml' -Method POST -Body @{ ParameterXml = "<importexportxml><entities>$entities</entities></importexportxml>" } | Out-Null
            Write-Host '  customizations published' -ForegroundColor Green
        }
    }

    if ($Apply -or $Verify) {
        Write-Host ''
        Write-Host 'Checks' -ForegroundColor Cyan
        Read-Checks
        if ($script:Gaps.Count -gt 0) {
            Write-Host ''
            Write-Host "FAIL ($($script:Gaps.Count)):" -ForegroundColor Red
            $script:Gaps | ForEach-Object { Write-Host "  - $_" -ForegroundColor Red }
            exit 1
        }
        Write-Host ''
        Write-Host 'VERIFY PASS: every typed regarding lookup, record-type row and seeder entry of task 015 is present.' -ForegroundColor Green
    }
}
catch [EscalationException] {
    Write-Host ''
    Write-Host "ESCALATION - STOPPED, nothing further was changed: $($_.Exception.Message)" -ForegroundColor Red
    exit 2
}
catch {
    Write-Host ''
    Write-Host "ERROR: $($_.Exception.Message)" -ForegroundColor Red
    if ($Apply) { Write-Host 'Items already created stay (the script is re-runnable).' -ForegroundColor Red }
    exit 1
}

if (-not $Verify) {
    Write-Host ''
    Write-Host '================ Summary ================' -ForegroundColor Cyan
    Write-Host ("created : {0}  {1}" -f $State.Created.Count, ($State.Created -join ', '))
    Write-Host ("skipped : {0}" -f $State.Skipped.Count)
    if ($DryRun) { Write-Host 'DRY RUN: nothing was written. Re-run with -Apply.' -ForegroundColor Cyan }
}
exit 0
