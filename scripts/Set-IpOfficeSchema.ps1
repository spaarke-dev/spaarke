<#
.SYNOPSIS
    Extends sprk_countryregion_ref so each row can be an IP office: ST.3 code (alternate key), kind, treaty flags,
    filing limits, regional office, default agent, content version and source note. DRY RUN by default; -Apply writes;
    -Verify checks (read-only, exit 0 / 1).

.DESCRIPTION
    spaarke-ip-module-r1 task 011 (FR-03, D-IP-07, NFR-08; design 5.4). Additive and idempotent: every item is
    check-then-create; a second -Apply reports every item as skipped and writes nothing (no publish either). Never
    deletes, renames or changes an existing column, row or key. A column or key that exists with another shape stops
    the script with exit 2 (escalation); nothing further is changed.

    Columns added to sprk_countryregion_ref (SpaarkeMaster unless -SolutionUniqueName says otherwise):
      sprk_st3code                  Text 10     WIPO ST.3 office code (US, EP, WO, EM ...). ALTERNATE KEY sprk_countryregion_ref_st3code_key.
      sprk_officekind               Choice      National 100000000, Regional 100000001, International 100000002.
      sprk_treatypct .. sprk_treatyeu           Yes/No (default No): PCT, EPC, Unitary Patent, Madrid, Hague, Paris, EU.
      sprk_oneclassperapplication   Yes/No      One trademark class per application (FR-12).
      sprk_maxclasses               Whole 1-45  Optional maximum number of classes per application.
      sprk_onedesignperapplication  Yes/No      One design per design application (FR-12).
      sprk_regionaloffice           Lookup -> sprk_countryregion_ref (self; delete Restrict).
      sprk_defaultagent             Lookup -> sprk_organization (delete RemoveLink).
      sprk_contentversion           Text 20     Reference content version (NFR-08).
      sprk_sourcenote               Text 500    Where the row's content came from (NFR-08).
    No annuity or renewal rule column is added (FR-21). Column names are the ones in notes/ip-fact-contract-v1.md 1.3
    (treaty flag names are the spec FR-03 list).

    The Dataverse plumbing is the shared scripts/ebilling/EbillingSchema.psm1 (one copy of the retry, propagation and
    alternate-key code); this script only declares the columns.

    The unpacked SpaarkeMaster source sync and the solution version bump are task 046, not this script.

.PARAMETER EnvironmentUrl
    Dataverse environment URL. Default: $env:DATAVERSE_URL, else the dev environment.

.PARAMETER SolutionUniqueName
    Unmanaged solution the columns are added to (header MSCRM.SolutionUniqueName). Default SpaarkeMaster.

.PARAMETER Apply
    Create what is missing, wait for the key index, publish, then run the checks.

.PARAMETER Verify
    Read-only check of every column, the lookup targets, the key (Active) and solution membership.

.EXAMPLE
    pwsh scripts/Set-IpOfficeSchema.ps1               # dry run
    pwsh scripts/Set-IpOfficeSchema.ps1 -Apply
    pwsh scripts/Set-IpOfficeSchema.ps1 -Verify

.NOTES
    OPERATOR-RUN. Auth: the operator's own `az login` (System Administrator in the environment). No secrets.
    Exit codes: 0 = done / nothing to do / dry run / VERIFY PASS; 1 = VERIFY FAIL or an error; 2 = escalation (a conflicting
    existing item; nothing further changed).
#>

using module .\ebilling\EbillingSchema.psm1

[CmdletBinding()]
param(
    [string]$EnvironmentUrl = $(if ($env:DATAVERSE_URL) { $env:DATAVERSE_URL } else { 'https://spaarkedev1.crm.dynamics.com' }),
    [string]$SolutionUniqueName = 'SpaarkeMaster',
    [switch]$Apply,
    [switch]$Verify
)

$ErrorActionPreference = 'Stop'
if ($Apply -and $Verify) { throw '-Apply and -Verify are separate modes; pass at most one.' }
$EnvironmentUrl = $EnvironmentUrl.TrimEnd('/')
$DryRun = -not $Apply
$Table = 'sprk_countryregion_ref'
$KeySchemaName = 'sprk_countryregion_ref_st3code_key'
$KeyColumn = 'sprk_st3code'

# ── Column definitions (the one list the apply and the verify both read) ─────────────────────────────────────
function New-BoolDef([string]$Schema, [string]$Display, [string]$Description) {
    return @{
        '@odata.type'  = 'Microsoft.Dynamics.CRM.BooleanAttributeMetadata'
        SchemaName     = $Schema
        DisplayName    = New-Label $Display
        Description    = New-Label $Description
        RequiredLevel  = @{ Value = 'None' }
        DefaultValue   = $false
        OptionSet      = @{
            TrueOption  = @{ Value = 1; Label = (New-Label 'Yes') }
            FalseOption = @{ Value = 0; Label = (New-Label 'No') }
        }
    }
}

function New-IntDef([string]$Schema, [string]$Display, [string]$Description, [int]$Min, [int]$Max) {
    return @{
        '@odata.type'  = 'Microsoft.Dynamics.CRM.IntegerAttributeMetadata'
        SchemaName     = $Schema
        DisplayName    = New-Label $Display
        Description    = New-Label $Description
        RequiredLevel  = @{ Value = 'None' }
        Format         = 'None'
        MinValue       = $Min
        MaxValue       = $Max
    }
}

$KindLabels = @('National', 'Regional', 'International')
$Treaties = @(
    @{ Col = 'sprk_treatypct'; Schema = 'sprk_TreatyPCT'; Display = 'PCT Member'; Desc = 'Patent Cooperation Treaty: a national office, or a regional office that takes PCT regional-phase entry.' },
    @{ Col = 'sprk_treatyepc'; Schema = 'sprk_TreatyEPC'; Display = 'EPC State'; Desc = 'European Patent Convention contracting state (a national office; not the EPO row itself).' },
    @{ Col = 'sprk_treatyup'; Schema = 'sprk_TreatyUP'; Display = 'Unitary Patent State'; Desc = 'State taking part in the Unitary Patent (a national office; not the EPO row itself).' },
    @{ Col = 'sprk_treatymadrid'; Schema = 'sprk_TreatyMadrid'; Display = 'Madrid Member'; Desc = 'Madrid Protocol contracting party (national or regional office that can be designated).' },
    @{ Col = 'sprk_treatyhague'; Schema = 'sprk_TreatyHague'; Display = 'Hague Member'; Desc = 'Hague Agreement contracting party (national or regional office that can be designated).' },
    @{ Col = 'sprk_treatyparis'; Schema = 'sprk_TreatyParis'; Display = 'Paris Convention Member'; Desc = 'Paris Convention state (priority claims).' },
    @{ Col = 'sprk_treatyeu'; Schema = 'sprk_TreatyEU'; Display = 'EU Member State'; Desc = 'European Union member state (a national office).' }
)
$Expected = @(
    @{ Col = 'sprk_st3code'; Type = 'String' },
    @{ Col = 'sprk_officekind'; Type = 'Picklist' }
) + @($Treaties | ForEach-Object { @{ Col = $_.Col; Type = 'Boolean' } }) + @(
    @{ Col = 'sprk_oneclassperapplication'; Type = 'Boolean' },
    @{ Col = 'sprk_maxclasses'; Type = 'Integer' },
    @{ Col = 'sprk_onedesignperapplication'; Type = 'Boolean' },
    @{ Col = 'sprk_regionaloffice'; Type = 'Lookup'; Target = 'sprk_countryregion_ref' },
    @{ Col = 'sprk_defaultagent'; Type = 'Lookup'; Target = 'sprk_organization' },
    @{ Col = 'sprk_contentversion'; Type = 'String' },
    @{ Col = 'sprk_sourcenote'; Type = 'String' }
)

$ModeText = if ($Apply) { 'APPLY' } elseif ($Verify) { 'VERIFY (read-only)' } else { 'DRY RUN (read-only; pass -Apply to write)' }
Write-Host ''
Write-Host "Set-IpOfficeSchema  -  $ModeText" -ForegroundColor White
Write-Host "Environment: $EnvironmentUrl   Table: $Table   Solution: $SolutionUniqueName"

$State = Initialize-EbillingSchema -EnvironmentUrl $EnvironmentUrl -SolutionUniqueName $SolutionUniqueName -DryRun:$DryRun -Entity $Table -UnqualifiedTallies

function Read-Checks {
    # Read-only: every column present with the right type, lookup targets, choice options, the key Active, solution membership.
    $bad = [System.Collections.Generic.List[string]]::new()
    $ent = Get-DvOrNull "EntityDefinitions(LogicalName='$Table')?`$select=MetadataId,LogicalName" -Retries 2
    if (-not $ent) { $bad.Add("$Table does not exist"); return , $bad }

    foreach ($e in $Expected) {
        $a = Get-Attr $Table $e.Col 'LogicalName,AttributeType,MetadataId'
        if (-not $a) { $bad.Add("$($e.Col) is missing"); Write-Host ("  MISSING  {0}" -f $e.Col) -ForegroundColor Yellow; continue }
        if ("$($a.AttributeType)" -ne $e.Type) { $bad.Add("$($e.Col) is $($a.AttributeType), expected $($e.Type)"); Write-Host ("  FAIL     {0}: {1} (want {2})" -f $e.Col, $a.AttributeType, $e.Type) -ForegroundColor Red; continue }
        $extra = ''
        if ($e.Type -eq 'Lookup') {
            $lk = Get-DvOrNull "EntityDefinitions(LogicalName='$Table')/Attributes(LogicalName='$($e.Col)')/Microsoft.Dynamics.CRM.LookupAttributeMetadata?`$select=Targets"
            if (-not $lk -or @($lk.Targets) -notcontains $e.Target) { $bad.Add("$($e.Col) does not target $($e.Target)"); Write-Host ("  FAIL     {0}: targets [{1}] (want {2})" -f $e.Col, (@($lk.Targets) -join ','), $e.Target) -ForegroundColor Red; continue }
            $extra = " -> $($e.Target)"
        }
        if ($e.Col -eq 'sprk_officekind') {
            $have = @(Get-PicklistLabels $Table $e.Col)
            if ($have.Count -ne $KindLabels.Count -or @($have | Where-Object { $_ -notin $KindLabels }).Count -gt 0) { $bad.Add("sprk_officekind options are [$($have -join ', ')], expected [$($KindLabels -join ', ')]"); continue }
            $extra = " ($($have -join '/'))"
        }
        Write-Host ("  OK       {0} ({1}{2})" -f $e.Col, $e.Type, $extra) -ForegroundColor Green
    }

    $k = Get-Keys $Table | Where-Object { $_.SchemaName -eq $KeySchemaName } | Select-Object -First 1
    if (-not $k) { $bad.Add("alternate key $KeySchemaName is missing"); Write-Host "  MISSING  key $KeySchemaName" -ForegroundColor Yellow }
    elseif ((@($k.KeyAttributes) -join ',') -ne $KeyColumn) { $bad.Add("key $KeySchemaName is on [$(@($k.KeyAttributes) -join ', ')], expected [$KeyColumn]") }
    elseif ($k.EntityKeyIndexStatus -ne 'Active') { $bad.Add("key $KeySchemaName index is $($k.EntityKeyIndexStatus), expected Active"); Write-Host "  FAIL     key $KeySchemaName index $($k.EntityKeyIndexStatus)" -ForegroundColor Red }
    else { Write-Host "  OK       alternate key $KeySchemaName on ($KeyColumn), index Active" -ForegroundColor Green }

    # Solution membership (the shared helper: a column of a table held with rootcomponentbehavior 0 has no row of its own).
    . (Join-Path $PSScriptRoot 'common/DataverseSolutionMembership.ps1')
    $api = "$EnvironmentUrl/api/data/v9.2"
    $headers = @{ Authorization = "Bearer $(Get-DataverseToken)"; Accept = 'application/json'; 'OData-MaxVersion' = '4.0'; 'OData-Version' = '4.0'; Consistency = 'Strong' }
    $sol = Invoke-RestMethod -Uri "$api/solutions?`$select=solutionid&`$filter=uniquename eq '$SolutionUniqueName'" -Headers $headers
    if (@($sol.value).Count -eq 0) { $bad.Add("solution $SolutionUniqueName not found"); return , $bad }
    $membership = Get-DvSolutionMembership -Api $api -Headers $headers -SolutionId $sol.value[0].solutionid
    $outside = @()
    foreach ($e in $Expected) {
        $a = Get-Attr $Table $e.Col 'LogicalName,AttributeType,MetadataId'
        if (-not $a) { continue }
        if (-not (Test-DvInSolution -Membership $membership -ComponentId $a.MetadataId -TableMetadataId $ent.MetadataId)) { $outside += $e.Col }
    }
    if ($outside.Count -gt 0) { $bad.Add("not in ${SolutionUniqueName}: $($outside -join ', ')"); Write-Host "  FAIL     not in ${SolutionUniqueName}: $($outside -join ', ')" -ForegroundColor Red }
    else { Write-Host "  OK       all columns ship in $SolutionUniqueName" -ForegroundColor Green }
    return , $bad
}

try {
    if (-not (Get-DvOrNull "EntityDefinitions(LogicalName='$Table')?`$select=LogicalName" -Retries 4)) { throw "$Table does not exist in $EnvironmentUrl." }

    if (-not $Verify) {
        Write-Host ''
        Write-Host '1. Columns' -ForegroundColor Cyan
        Add-Column 'sprk_st3code' (New-StringDef 'sprk_ST3Code' 'ST.3 Code' 'WIPO ST.3 office code (US, EP, WO, EM). Alternate key. Codes, not labels, are what rules and fixtures name.' 10) 'String'
        Add-LocalChoice -Column 'sprk_officekind' -Schema 'sprk_OfficeKind' -Display 'Office Kind' -Description 'National, regional or international office.' -Labels $KindLabels
        foreach ($t in $Treaties) { Add-Column $t.Col (New-BoolDef $t.Schema $t.Display $t.Desc) 'Boolean' }
        Add-Column 'sprk_oneclassperapplication' (New-BoolDef 'sprk_OneClassPerApplication' 'One Class Per Application' 'The office accepts one trademark class per application: a multi-class instruction becomes one right per class (FR-12).') 'Boolean'
        Add-Column 'sprk_maxclasses' (New-IntDef 'sprk_MaxClasses' 'Maximum Classes' 'Optional maximum number of classes in one trademark application at this office.' 1 45) 'Integer'
        Add-Column 'sprk_onedesignperapplication' (New-BoolDef 'sprk_OneDesignPerApplication' 'One Design Per Application' 'The office accepts one design per design application: a multi-design instruction becomes one right per design (FR-12).') 'Boolean'
        Add-Lookup -Column 'sprk_regionaloffice' -SchemaName 'sprk_RegionalOffice' -RelSchema 'sprk_countryregion_ref_regionaloffice' -Target $Table `
            -Display 'Regional Office' -Description 'The regional office this national office belongs to (e.g. DE -> EP).' -DeleteBehavior 'Restrict'
        Add-Lookup -Column 'sprk_defaultagent' -SchemaName 'sprk_DefaultAgent' -RelSchema 'sprk_organization_countryregion_ref_defaultagent' -Target 'sprk_organization' `
            -Display 'Default Agent' -Description 'Default local agent or firm for filings at this office.'
        Add-Column 'sprk_contentversion' (New-StringDef 'sprk_ContentVersion' 'Content Version' 'Version of the reference content on this row (NFR-08), e.g. 1.0.0.' 20) 'String'
        Add-Column 'sprk_sourcenote' (New-StringDef 'sprk_SourceNote' 'Source Note' 'Where this row''s office content came from (NFR-08).' 500) 'String'

        Write-Host ''
        Write-Host '2. Alternate key on the ST.3 code' -ForegroundColor Cyan
        Add-AlternateKey -Table $Table -Schema $KeySchemaName -Display 'ST.3 Code' -Attributes @($KeyColumn)

        Write-Host ''
        Write-Host '3. Publish' -ForegroundColor Cyan
        if ($DryRun) { Write-Host '  dry run: publish skipped' -ForegroundColor Cyan }
        elseif (($State.Created.Count + $State.Changed.Count) -eq 0) { Write-Host '  nothing changed - no publish' -ForegroundColor Yellow }
        else {
            Invoke-Dv -Path 'PublishXml' -Method POST -Body @{ ParameterXml = "<importexportxml><entities><entity>$Table</entity></entities></importexportxml>" } | Out-Null
            Write-Host '  customizations published' -ForegroundColor Green
        }
    }

    if ($Apply -or $Verify) {
        Write-Host ''
        Write-Host 'Checks' -ForegroundColor Cyan
        $bad = Read-Checks
        if ($bad.Count -gt 0) {
            Write-Host ''
            Write-Host "FAIL ($($bad.Count)):" -ForegroundColor Red
            $bad | ForEach-Object { Write-Host "  - $_" -ForegroundColor Red }
            exit 1
        }
        Write-Host ''
        Write-Host "PASS: every office column is present on $Table with the right type and the ST.3 alternate key is Active." -ForegroundColor Green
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
