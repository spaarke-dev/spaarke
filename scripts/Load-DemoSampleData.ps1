#!/usr/bin/env pwsh
<#
.SYNOPSIS
    Loads (or resets) the Spaarke demo dataset on a DEMO customer stamp. Operator script: never part of provisioning.

.DESCRIPTION
    Data plan Tier 4 (projects/customer-provisioning-orchestration-r1/notes/data-setup-plan.md, task D6). Writes the
    records in scripts/demo-data/demo-records.json (a coherent legal-department story: organizations, contacts, matters,
    projects, events, to-dos, communications and document records) into one stamp's Dataverse, so the product can be
    demonstrated, and removes them again with -Reset.

    SAFETY, in the order the script applies it:
      1. The operator's own az sign-in is used (NFR-11). A service principal is refused. No secret is read or written.
      2. DEMO GUARD. The target's row in the environment registry (sprk_dataverseenvironment on the admin environment)
         must be Environment Type = Demo and active. Anything else is refused unless -AllowNonDemo is given (with a
         warning). A Production row is refused even with -AllowNonDemo. -CustomerId resolves the stamp from that row;
         -DataverseUrl names it directly and is checked against the same registry. A registry read that FAILS stops
         the script: it is never taken as "no row" (-AllowNonDemo accepts "registry read OK, no row for this URL",
         and nothing else about a failed read). The refusal is a throw in Assert-DemoTargetAllowed, called before the
         target is read. URLs are compared by host, lower case, without a trailing dot, with the *.api.crm*.dynamics.com
         alias mapped to the organization host, on both sides.
         The operator must also be a System Administrator on the target (Dataverse hides rows the caller cannot read):
         -Reset refuses otherwise, a load warns.
      3. Everything the dataset references is resolved on the target BEFORE anything is written: the taxonomy rows by
         name (matter types, practice areas, project/contact/organization types), the event types by code, the record
         types, the choice labels, the schema, and the owner team. Every missing value is listed, and nothing is written.
      4. Every row is TAGGED (standard column importsequencenumber, see scripts/demo-data/DemoDataLib.ps1). Re-running
         matches by tag + natural key and creates nothing new. -Reset deletes only tagged rows, children first, and keeps
         a tagged row while anything this reset does not delete still points at it (any 1:N relationship, including
         system tables and cascade-delete children such as notes and activities, and any many-to-many association to
         a row that is not itself a demo row). A relationship it cannot read keeps every row of that table.
      5. Rows are owned by the customer's business unit default team, so users of that unit (who read at Deep) see them.

    A load writes documents as METADATA ONLY (no file). -Files then gives each tagged document row its file through the
    stamp's BFF, the way the Console's upload wizard does, with the operator's own user token (browser sign-in). See
    scripts/demo-data/README.md ("Documents and files").

    What this script no longer does (the v1 script did): AI seed data, chart definitions, SPE uploads, AI Search
    indexing. AI content and chart definitions are product configuration (H12a / H12b seed them per stamp); the index
    sync pointed at the production search service. -Force is gone: run -Reset, then load again.

.PARAMETER CustomerId
    The customer id (registry column sprk_customerid), for example 'acme'. The Dataverse URL and the owner come from the
    customer's registry row. Use this or -DataverseUrl.

.PARAMETER DataverseUrl
    The stamp's Dataverse URL, host only (https://<org>.crm.dynamics.com). Alias: -EnvironmentUrl. Checked against the
    registry (the row with that URL must be a Demo row, or -AllowNonDemo is needed).

.PARAMETER RegistryUrl
    The admin environment that holds the registry. Default: environments.dev.dataverseUrl in config/environments.json.

.PARAMETER Reset
    Delete the tagged demo rows instead of loading. Honours -WhatIf.

.PARAMETER Redate
    Keep the loaded dates current instead of loading: shift every date column the loader wrote, on tagged rows only, forward
    by whole days so the dataset reads as if it were loaded today (a demo loaded weeks ago otherwise shows overdue
    deadlines). A DRY RUN unless -Apply is given: it prints the plan (rows x date columns, the shift in days) and writes
    nothing. Idempotent (a second run on the same day finds a shift of 0 and writes nothing) and needs no record of the
    load day: it is read from the rows themselves (see "Redate" in scripts/demo-data/DemoDataLib.ps1). A row whose date
    columns no longer move together (edited by hand) is skipped and reported. Same demo guard as a load. Not with -Reset.

.PARAMETER Files
    Give the tagged document rows their files instead of loading (demo environment plan W3). For each document the dataset
    names a 'file' for (Markdown under scripts/demo-data/documents/), it builds a .docx and, through the stamp's BFF as
    the operator: uploads it under the row's matter or project, attaches it to the row, queues the row's Document Profile
    (AI summary) and indexes it for search. The operator signs in once in a browser (the "Spaarke Operator Tools (Demo)"
    client, which provisioning pre-authorizes on Demo stamps only). Only rows the operator created can take a file (the
    BFF attaches a file only for the row's creator). A row that has a file already is left alone, or only re-indexed if
    its indexing never finished. Same demo guard as a load. Honours -WhatIf (prints the plan, signs in to nothing).

.PARAMETER Personas
    Give the demo's people their own data instead of loading (demo environment plan W6). The dataset's 'personas' section
    names the internal people (General Counsel, Associate General Counsel, Legal Operations Manager). Each is matched to
    one enabled user of the customer's business unit with the same name (or the user -PersonaUser names), that user is
    linked to the persona's contact in both directions (systemuser.sprk_primarycontact, which the Daily Briefing reads,
    and contact.sprk_systemuser, which Smart To Do and invoice approval read), and the
    tagged rows the dataset already files under that person become theirs (My Work reads the owner): matters and projects
    by their internal lawyer, events and to-dos by their assignee, documents by their matter or project (communications
    stay with the team: users read them at Basic depth). Only rows the load's team still owns are re-owned; a persona with no matching user is reported and its rows
    stay with the team. Re-running changes nothing. Same demo guard as a load. Honours -WhatIf.

.PARAMETER Billing
    Submit the demo invoices instead of loading (demo environment plan W5). For each invoice in the dataset's 'billing'
    section it renders a PDF (scripts/demo-data/DemoPdf.ps1; never written to disk) and, as the operator, submits it to the
    stamp BFF's own invoice intake under the invoice's matter or project and firm, the way the Console does. The intake's
    background job reads each PDF and alone writes the invoice, its lines, the findings and the signals; an accepted invoice
    is In Review. Preflight (reads only): the system policy BILL-SYSTEM-SUBMISSION is present and on, every billing code the
    invoices use is active on the target (and the one planted as unknown is not), and the tables exist; a real run stops
    before sending anything when one fails. An invoice already submitted for the same record, firm and number is never sent
    again. The intake has no delete: -Reset leaves the invoices (and so keeps their matters and firms). The budgets are part
    of the ordinary load. Same demo guard as a load. Honours -WhatIf (prints the plan, signs in to nothing).

.PARAMETER BillingWaitSeconds
    How long -Billing waits for the intake to finish reading the invoices it sent (polling each one). Default 180; 0 does not
    wait. An invoice still being read is reported Pending; run -Billing again later to see it end.

.PARAMETER PersonaUser
    With -Personas: persona key -> the e-mail address or UPN of the user to use instead of the name match, for example
    @{ gc = 'sarah.chen@contoso.com' }.

.PARAMETER BffUrl
    With -Files, -Billing (or a -Reset that meets documents with files): the stamp BFF, https://<host>. Default: the registry row's
    App Service default host.

.PARAMETER BffAppId
    The stamp BFF's application (client) id. Default: the registry row's sprk_bffappid.

.PARAMETER SignInTimeoutSeconds
    How long -Files waits for the browser sign-in to come back. Default 300.

.PARAMETER Apply
    With -Redate: actually write the shifted dates. Without it -Redate only prints the plan. -WhatIf still wins over -Apply.

.PARAMETER AllowNonDemo
    Operator override for a target the registry does not mark as an active Demo environment. Warns. Never overrides Production.

.PARAMETER OwnerBusinessUnitName
    Business unit whose default team owns the rows. Default: the registry row's sprk_businessunitname, else its sprk_name
    (the customer's display name, which H10 names the customer's unit with).

.PARAMETER OwnerTeamName
    An explicit owner team in that unit (default: the unit's default team).

.PARAMETER OwnerIsOperator
    Leave the operator as owner (the rows land in the operator's own business unit and are invisible to users of a child
    unit). Only for a stamp with no customer unit.

.PARAMETER SkipDocuments / SkipCommunications
    Leave a section out of a load or reset.

.PARAMETER DryRun
    Same as -WhatIf (kept from the v1 script). Reads, writes nothing.

.EXAMPLE
    .\Load-DemoSampleData.ps1 -CustomerId acme -WhatIf
    # Resolve ACME from the registry, check everything, print what would be created. Writes nothing.

.EXAMPLE
    .\Load-DemoSampleData.ps1 -CustomerId acme
    # Load. Re-running creates nothing new.

.EXAMPLE
    .\Load-DemoSampleData.ps1 -CustomerId acme -Reset
    # Remove the tagged demo rows (children first).

.EXAMPLE
    .\Load-DemoSampleData.ps1 -CustomerId acme -Redate
    # Dry run: print which tagged rows and date columns would move, and by how many days. Writes nothing.

.EXAMPLE
    .\Load-DemoSampleData.ps1 -CustomerId acme -Redate -Apply
    # Shift the tagged dates to today. Running it again the same day changes nothing.

.EXAMPLE
    .\Load-DemoSampleData.ps1 -CustomerId acme -Personas -WhatIf
    # Print which users the personas match and which rows would become theirs. Writes nothing.

.EXAMPLE
    .\Load-DemoSampleData.ps1 -CustomerId acme -Files -WhatIf
    # Print which documents would get a file and why the others would not. Signs in to nothing, writes nothing.

.EXAMPLE
    .\Load-DemoSampleData.ps1 -CustomerId acme -Files
    # Sign in once (browser), then upload, attach, profile and index each document. Re-running finishes what is left.

.EXAMPLE
    .\Load-DemoSampleData.ps1 -CustomerId acme -Billing -WhatIf
    # Check the eBilling prerequisites and print which invoices would be submitted. Signs in to nothing, sends nothing.

.EXAMPLE
    .\Load-DemoSampleData.ps1 -CustomerId acme -Billing
    # Sign in once (browser), submit each invoice through the intake and wait for it to be read. Re-running sends nothing twice.
#>

#Requires -Version 7.0
[CmdletBinding(SupportsShouldProcess, ConfirmImpact = 'Medium')]
param(
    [string]$CustomerId,

    [Alias('EnvironmentUrl')]
    [string]$DataverseUrl,

    [string]$RegistryUrl,

    [string]$DataFile,

    [switch]$Reset,
    [switch]$Redate,
    [switch]$Files,
    [switch]$Personas,
    [switch]$Billing,
    [switch]$Apply,

    [int]$BillingWaitSeconds = 180,

    [hashtable]$PersonaUser,

    [string]$BffUrl,
    [string]$BffAppId,
    [int]$SignInTimeoutSeconds = 300,
    [switch]$AllowNonDemo,

    [string]$OwnerBusinessUnitName,
    [string]$OwnerTeamName,
    [switch]$OwnerIsOperator,

    [switch]$SkipDocuments,
    [switch]$SkipCommunications,

    [switch]$DryRun
)

$ErrorActionPreference = 'Stop'
if ($DryRun) { $WhatIfPreference = $true }
# -Redate is a dry run until -Apply says otherwise (a load and a reset write by default; a date shift is the one mode that does not).
if ($Redate -and -not $Apply) { $WhatIfPreference = $true }

. (Join-Path $PSScriptRoot 'demo-data' 'DemoDataLib.ps1')
. (Join-Path $PSScriptRoot 'demo-data' 'DemoDocx.ps1')
. (Join-Path $PSScriptRoot 'demo-data' 'DemoBffAuth.ps1')
. (Join-Path $PSScriptRoot 'demo-data' 'DemoBffClient.ps1')
. (Join-Path $PSScriptRoot 'demo-data' 'DemoPdf.ps1')

if (-not $DataFile) { $DataFile = Join-Path $PSScriptRoot 'demo-data' 'demo-records.json' }

# ============================================================================
# HTTP (the only place that talks to Dataverse)
# ============================================================================

$script:Tokens = @{}

function Get-DvToken {
    param([Parameter(Mandatory)][string]$Url)
    if (-not $script:Tokens.ContainsKey($Url)) {
        $t = & az account get-access-token --resource $Url --query accessToken -o tsv 2>$null
        if ($LASTEXITCODE -ne 0 -or -not $t) { throw "Could not get an access token for $Url with the operator's az sign-in. Run 'az login' as yourself and check you can sign in to that environment." }
        $script:Tokens[$Url] = "$t".Trim()
    }
    return $script:Tokens[$Url]
}

function Format-DvError {
    param($ErrorRecord)
    $status = $null
    try { $status = [int]$ErrorRecord.Exception.Response.StatusCode } catch { $null = $_ }
    $msg = $ErrorRecord.Exception.Message
    try {
        $detail = $ErrorRecord.ErrorDetails.Message
        if ($detail) { $parsed = $detail | ConvertFrom-Json; if ($parsed.error.message) { $msg = $parsed.error.message } }
    }
    catch { $null = $_ }
    return "HTTP $status $msg"
}

function Invoke-Dv {
    <# One Dataverse Web API call with the operator's token; retries throttling (429) and 503/504. #>
    param(
        [Parameter(Mandatory)][string]$Url,
        [Parameter(Mandatory)][string]$PathAndQuery,
        [ValidateSet('GET', 'POST', 'DELETE', 'PATCH')][string]$Method = 'GET',
        $Body,
        [switch]$ReturnHeaders
    )
    $uri = if ($PathAndQuery -match '^https://') { $PathAndQuery } else { "$Url/api/data/v9.2/$PathAndQuery" }
    $headers = @{
        Authorization      = "Bearer $(Get-DvToken $Url)"
        Accept             = 'application/json'
        'OData-MaxVersion' = '4.0'
        'OData-Version'    = '4.0'
        Prefer             = 'odata.include-annotations="*"'
    }
    if ($Method -in 'POST', 'PATCH') { $headers['Prefer'] = 'return=minimal' }
    # If-Match: * makes a PATCH update-only: a row deleted since it was read is an error, never re-created by the PATCH (upsert).
    if ($Method -eq 'PATCH') { $headers['If-Match'] = '*' }
    $params = @{ Uri = $uri; Method = $Method; Headers = $headers }
    if ($null -ne $Body) { $params['Body'] = ($Body | ConvertTo-Json -Depth 6 -Compress); $params['ContentType'] = 'application/json; charset=utf-8' }
    for ($attempt = 1; ; $attempt++) {
        try {
            if ($ReturnHeaders) { $null = Invoke-RestMethod @params -ResponseHeadersVariable rh; return $rh }
            return Invoke-RestMethod @params
        }
        catch {
            $status = $null
            try { $status = [int]$_.Exception.Response.StatusCode } catch { $null = $_ }
            if ($status -in 429, 503, 504 -and $attempt -lt 5) { Start-Sleep -Seconds ([math]::Min(30, 3 * $attempt)); continue }
            throw (Format-DvError $_)
        }
    }
}

function Invoke-DvWrite {
    <# POST, PATCH or DELETE. Refuses under -WhatIf even if a caller forgot ShouldProcess: a dry run never writes. #>
    param([string]$Url, [string]$PathAndQuery, [ValidateSet('POST', 'PATCH', 'DELETE')][string]$Method, $Body, [switch]$ReturnHeaders)
    if ($WhatIfPreference) { throw 'Internal error: a write was attempted under -WhatIf.' }
    return Invoke-Dv -Url $Url -PathAndQuery $PathAndQuery -Method $Method -Body $Body -ReturnHeaders:$ReturnHeaders
}

function Get-DvAll {
    param([Parameter(Mandatory)][string]$Url, [Parameter(Mandatory)][string]$PathAndQuery)
    $all = New-Object System.Collections.Generic.List[object]
    $next = $PathAndQuery
    while ($next) {
        $r = Invoke-Dv -Url $Url -PathAndQuery $next
        foreach ($v in @($r.value)) { $all.Add($v) }
        $next = $r.'@odata.nextLink'
    }
    return $all.ToArray()
}

# ============================================================================
# OPERATOR, REGISTRY, GUARD
# ============================================================================

function Get-DefaultRegistryUrl {
    $cfg = Join-Path $PSScriptRoot '..' 'config' 'environments.json'
    if (-not (Test-Path $cfg)) { throw "config/environments.json not found; pass -RegistryUrl." }
    $url = (Get-Content $cfg -Raw | ConvertFrom-Json).environments.dev.dataverseUrl
    if (-not $url) { throw "environments.dev.dataverseUrl is not set in config/environments.json; pass -RegistryUrl." }
    return $url
}

$registrySelect = 'sprk_dataverseenvironmentid,sprk_name,sprk_customerid,sprk_dataverseurl,sprk_environmenttype,sprk_isactive,sprk_setupstatus,sprk_businessunitname,sprk_teamname,sprk_appservicename,sprk_bffappid'

function Get-RegistryRowByCustomer {
    param([string]$Registry, [string]$Customer)
    $rows = @(Get-DvAll -Url $Registry -PathAndQuery (ConvertTo-DemoQuery -Set 'sprk_dataverseenvironments' -Select $registrySelect -Filter "sprk_customerid eq '$(ConvertTo-DemoODataString $Customer)'"))
    if ($rows.Count -eq 0) { throw "No registry row has sprk_customerid '$Customer' on $Registry." }
    if ($rows.Count -gt 1) { throw "$($rows.Count) registry rows have sprk_customerid '$Customer'; refusing to guess." }
    return $rows[0]
}

function Get-RegistryRows {
    <# Every registry row. A failure (token, network, 4xx) throws; the guard (Assert-DemoTargetAllowed) turns it into a refusal, never into "no row". #>
    param([string]$Registry)
    return @(Get-DvAll -Url $Registry -PathAndQuery (ConvertTo-DemoQuery -Set 'sprk_dataverseenvironments' -Select $registrySelect))
}

# ============================================================================
# TARGET RESOLUTION (schema, reference values, owner)
# ============================================================================

function Get-TargetSchema {
    <# For each table the dataset writes: which columns exist, and each lookup column's navigation property. #>
    param([string]$Url, $Specs)
    $schema = @{}
    $problems = New-Object System.Collections.Generic.List[string]
    foreach ($spec in $Specs) {
        $entity = $spec.Logical
        try {
            $attrs = Invoke-Dv -Url $Url -PathAndQuery "EntityDefinitions(LogicalName='$entity')/Attributes?`$select=LogicalName"
            $rels = Invoke-Dv -Url $Url -PathAndQuery "EntityDefinitions(LogicalName='$entity')/ManyToOneRelationships?`$select=ReferencingAttribute,ReferencingEntityNavigationPropertyName"
        }
        catch {
            $problems.Add("Table '$entity' is not readable on the target ($_). Is SpaarkeMaster imported?")
            continue
        }
        $have = New-Object 'System.Collections.Generic.HashSet[string]'
        foreach ($a in $attrs.value) { $null = $have.Add($a.LogicalName) }
        $nav = @{}
        foreach ($r in $rels.value) { $nav[$r.ReferencingAttribute] = $r.ReferencingEntityNavigationPropertyName }
        $schema[$entity] = $nav
        $missing = @(Get-DemoSpecColumns $spec | Where-Object { -not $have.Contains($_) })
        if ($missing.Count -gt 0) { $problems.Add("Table '$entity' has no column(s): $($missing -join ', ').") }
        $noNav = @(Get-DemoLookupColumns $spec | Where-Object { $have.Contains($_) -and -not $nav.ContainsKey($_) })
        if ($noNav.Count -gt 0) { $problems.Add("Table '$entity': no navigation property for lookup column(s): $($noNav -join ', ').") }
    }
    return [pscustomobject]@{ Nav = $schema; Problems = $problems.ToArray() }
}

function Resolve-TargetReferences {
    <# Resolves every reference the dataset needs. Returns the id/value maps plus EVERY missing value. #>
    param([string]$Url, $Requirements)
    $refIds = @{}
    $optionValues = @{}
    $missing = New-Object System.Collections.Generic.List[string]
    $taxonomy = Get-DemoTaxonomyTables

    foreach ($group in ($Requirements | Where-Object { $_.Kind -eq 'taxonomy' } | Group-Object Table)) {
        $t = $taxonomy[$group.Name]
        $refIds[$group.Name] = @{}
        try { $rows = @(Get-DvAll -Url $Url -PathAndQuery (ConvertTo-DemoQuery -Set $t.EntitySet -Select "$($t.IdColumn),$($t.NameColumn)" -Filter 'statecode eq 0')) }
        catch { $missing.Add("$($group.Name): table not readable on the target ($_)"); continue }
        $byName = @{}
        foreach ($r in $rows) {
            $n = "$($r.($t.NameColumn))"
            if (-not $byName.ContainsKey($n)) { $byName[$n] = New-Object System.Collections.Generic.List[string] }
            $byName[$n].Add($r.($t.IdColumn))
        }
        foreach ($req in $group.Group) {
            if (-not $byName.ContainsKey($req.Name)) { $missing.Add("$($group.Name) ($($t.Label)): '$($req.Name)' not found") }
            elseif ($byName[$req.Name].Count -gt 1) { $missing.Add("$($group.Name) ($($t.Label)): '$($req.Name)' is ambiguous ($($byName[$req.Name].Count) active rows)") }
            else { $refIds[$group.Name][$req.Name] = $byName[$req.Name][0] }
        }
    }

    foreach ($group in ($Requirements | Where-Object { $_.Kind -eq 'option' } | Group-Object { "$($_.Entity).$($_.Column)" })) {
        $first = $group.Group[0]
        # statuscode (D-28, #3246: an event's status lives there, not in the deprecated custom status column) is a status-reason
        # column, read through its own metadata type. Only its Active-state reasons are offered: the row is created in the
        # Active state, and an Inactive reason would need its statecode too.
        $isStatus = $first.Column -eq 'statuscode'
        $metadataType = if ($isStatus) { 'StatusAttributeMetadata' } else { 'PicklistAttributeMetadata' }
        try {
            $o = Invoke-Dv -Url $Url -PathAndQuery "EntityDefinitions(LogicalName='$($first.Entity)')/Attributes(LogicalName='$($first.Column)')/Microsoft.Dynamics.CRM.$($metadataType)?`$select=LogicalName&`$expand=OptionSet(`$select=Options)"
        }
        catch { $missing.Add("$($group.Name): not a readable choice column on the target ($_)"); continue }
        $options = @($o.OptionSet.Options)
        if ($isStatus) { $options = @($options | Where-Object { [int]$_.State -eq 0 }) }
        # English (1033) labels, not the label in the signed-in operator's own language.
        $map = Get-DemoOptionMap -Options $options
        $optionValues[$group.Name] = $map
        foreach ($req in $group.Group) {
            if (-not $map.ContainsKey($req.Name)) { $missing.Add("$($group.Name) (choice): label '$($req.Name)' not found") }
            elseif ($map[$req.Name] -lt 0) { $missing.Add("$($group.Name) (choice): label '$($req.Name)' is ambiguous (two options share it)") }
        }
    }
    return [pscustomobject]@{ RefIds = $refIds; OptionValues = $optionValues; Missing = $missing.ToArray() }
}

function Resolve-OwnerTeam {
    param([string]$Url, $Plan)
    if (-not $Plan.BusinessUnitName) { throw 'No owner business unit is known (the registry row names none). Pass -OwnerBusinessUnitName, or -OwnerIsOperator.' }
    if (Test-DemoReservedBusinessUnit $Plan.BusinessUnitName) { throw "'$($Plan.BusinessUnitName)' is a reserved business unit; demo rows are never owned there." }
    $bus = @(Get-DvAll -Url $Url -PathAndQuery (ConvertTo-DemoQuery -Set 'businessunits' -Select 'businessunitid,name,_parentbusinessunitid_value' -Filter "name eq '$(ConvertTo-DemoODataString $Plan.BusinessUnitName)' and isdisabled eq false"))
    if ($bus.Count -ne 1) { throw "Expected exactly one business unit named '$($Plan.BusinessUnitName)' on the target, found $($bus.Count)." }
    if (-not $bus[0]._parentbusinessunitid_value) { throw "'$($Plan.BusinessUnitName)' is the root business unit; demo rows belong in the customer's own unit." }
    $filter = "_businessunitid_value eq $($bus[0].businessunitid) and teamtype eq 0"
    if ($Plan.TeamName) { $filter += " and name eq '$(ConvertTo-DemoODataString $Plan.TeamName)'" } else { $filter += ' and isdefault eq true' }
    $teams = @(Get-DvAll -Url $Url -PathAndQuery (ConvertTo-DemoQuery -Set 'teams' -Select 'teamid,name' -Filter $filter))
    if ($teams.Count -ne 1) { throw "Expected exactly one owner team ($(if ($Plan.TeamName) { "named '$($Plan.TeamName)'" } else { 'the default team' })) in business unit '$($Plan.BusinessUnitName)', found $($teams.Count)." }
    return [pscustomobject]@{ TeamId = $teams[0].teamid; TeamName = $teams[0].name; BusinessUnitId = $bus[0].businessunitid; BusinessUnitName = $bus[0].name }
}

# ============================================================================
# MAIN
# ============================================================================

$summary = [ordered]@{}
$problemsFound = $false

function Write-Section { param([string]$Text) Write-Host ''; Write-Host "--- $Text ---" -ForegroundColor Cyan }

Write-Host ''
Write-Host '========================================' -ForegroundColor Cyan
Write-Host '  Spaarke demo data loader (dataset v2)' -ForegroundColor Cyan
Write-Host '========================================' -ForegroundColor Cyan

if ([bool]$CustomerId -eq [bool]$DataverseUrl) { throw 'Give exactly one of -CustomerId or -DataverseUrl.' }
if (@($Redate, $Reset, $Files, $Personas, $Billing | Where-Object { $_ }).Count -gt 1) { throw '-Reset, -Redate, -Files, -Personas and -Billing are different modes: give one.' }
if ($PSBoundParameters.ContainsKey('BillingWaitSeconds') -and -not $Billing) { throw '-BillingWaitSeconds belongs to -Billing.' }
if ($BillingWaitSeconds -lt 0 -or $BillingWaitSeconds -gt 3600) { throw '-BillingWaitSeconds is 0 to 3600.' }
if ($PersonaUser -and -not $Personas) { throw '-PersonaUser belongs to -Personas.' }
if ($Apply -and -not $Redate) { throw '-Apply belongs to -Redate (a load and a reset write by default; use -WhatIf for a dry run of those).' }
if (-not (Test-Path $DataFile)) { throw "Data file not found: $DataFile" }

# 1. Dataset
$dataset = Get-Content $DataFile -Raw -Encoding UTF8 | ConvertFrom-Json
# Names are checked against the D4 taxonomy pack and the event-type seed themselves (not a copy), so a rename in a pack stops the load here.
$reference = Get-DemoSeedReference -ScriptsRoot $PSScriptRoot
$datasetErrors = @(Test-DemoDataset -Dataset $dataset -Reference $reference)
if ($datasetErrors.Count -gt 0) {
    Write-Host "The dataset is invalid ($($datasetErrors.Count) problem(s)):" -ForegroundColor Red
    $datasetErrors | ForEach-Object { Write-Host "  $_" -ForegroundColor Red }
    exit 1
}
Write-Host "Dataset:     $($dataset.datasetName) $($dataset.datasetVersion)"

# 2. Operator identity (own user, never a service principal)
$account = (& az account show 2>$null | ConvertFrom-Json)
if (-not $account) { throw "az is not signed in. Run 'az login' as yourself." }
$identity = Test-DemoOperatorIdentity -Account $account
if (-not $identity.Allowed) { throw $identity.Reason }
Write-Host "Operator:    $($account.user.name)"

# 3. Target + demo guard
if (-not $RegistryUrl) { $RegistryUrl = Get-DefaultRegistryUrl }
$RegistryUrl = Resolve-DemoDataverseUrl $RegistryUrl
$customerRow = $null
if ($CustomerId) {
    $customerRow = Get-RegistryRowByCustomer -Registry $RegistryUrl -Customer $CustomerId
    if (-not $customerRow.sprk_dataverseurl) { throw "Registry row '$($customerRow.sprk_name)' has no sprk_dataverseurl." }
    $targetUrl = Resolve-DemoDataverseUrl $customerRow.sprk_dataverseurl
}
else { $targetUrl = Resolve-DemoDataverseUrl $DataverseUrl }

# The guard. Assert-DemoTargetAllowed (DemoDataLib.ps1) THROWS when the target is not an active Demo stamp (Production
# always; anything else unless -AllowNonDemo), and when the registry read fails (token, network, two active rows): a
# failed read is never "no row", because "no row" is what -AllowNonDemo accepts. It runs here, unconditionally, before
# the script reads anything from the target. Both sides of the URL match are reduced to the host the same way.
$resolvedTarget = Assert-DemoTargetAllowed -ReadRows { Get-RegistryRows -Registry $RegistryUrl } -Target $targetUrl -CustomerRow $customerRow -AllowNonDemo:$AllowNonDemo
$registryRow = $resolvedTarget.Row
$guard = $resolvedTarget.Guard
Write-Host "Target:      $targetUrl"
if ($registryRow) {
    Write-Host ("Registry:    '{0}' customerId='{1}' type={2} active={3} setup={4}" -f $registryRow.sprk_name, $registryRow.sprk_customerid, (Get-DemoEnvironmentTypeName $registryRow.sprk_environmenttype), $registryRow.sprk_isactive, $registryRow.'sprk_setupstatus@OData.Community.Display.V1.FormattedValue')
}
else { Write-Host 'Registry:    (registry read OK, no row for this URL)' -ForegroundColor Yellow }

foreach ($w in $guard.Warnings) { Write-Host "WARNING: $w" -ForegroundColor Yellow }

if ($Redate -and $WhatIfPreference) { Write-Host 'Mode:        REDATE DRY RUN (reads only, writes nothing; add -Apply to write)' -ForegroundColor Yellow }
elseif ($WhatIfPreference) { Write-Host 'Mode:        WHATIF (reads only, writes nothing)' -ForegroundColor Yellow }
elseif ($Files) { Write-Host 'Mode:        FILES (uploads and attaches the document files through the stamp BFF)' -ForegroundColor Green }
elseif ($Personas) { Write-Host 'Mode:        PERSONAS (links the persona users to their contacts and gives them their rows)' -ForegroundColor Green }
elseif ($Billing) { Write-Host 'Mode:        BILLING (submits the demo invoices through the stamp BFF invoice intake)' -ForegroundColor Green }
elseif ($Reset) { Write-Host 'Mode:        RESET (deletes tagged demo rows)' -ForegroundColor Yellow }
elseif ($Redate) { Write-Host 'Mode:        REDATE (-Apply: shifts the dates of tagged demo rows)' -ForegroundColor Yellow }
else { Write-Host 'Mode:        LOAD' -ForegroundColor Green }

# 4. Sections in scope
$skip = @()
if ($SkipDocuments) { $skip += 'documents' }
if ($SkipCommunications) { $skip += 'communications' }
$specs = @(Get-DemoTableSpecs | Where-Object { $_.Section -notin $skip })
if ($Reset) { $specs = @(Get-DemoResetOrder | Where-Object { $_ -notin $skip } | ForEach-Object { $s = $_; Get-DemoTableSpecs | Where-Object { $_.Section -eq $s } }) }
# Only the tables the loader writes a date column on (taken from the same table specs the load writes by).
if ($Redate) { $specs = @($specs | Where-Object { @($_.Dates).Count -gt 0 }) }
if ($Files) {
    if ('documents' -in $skip) { throw '-Files works on documents; -SkipDocuments leaves nothing to do.' }
    $specs = @(Get-DemoTableSpecs | Where-Object { $_.Section -eq 'documents' })
}

# 5. The target must have the product
try { $null = Invoke-Dv -Url $targetUrl -PathAndQuery 'sprk_matters?$top=1&$select=sprk_matterid' }
catch { throw "The target has no Spaarke tables ($_). Import SpaarkeMaster first (solution-authoring/Import-SpaarkeMasterPackage.ps1)." }

# Every read of the target below goes through this one reader (path -> every row, paged).
$reader = { param($PathAndQuery) Get-DvAll -Url $targetUrl -PathAndQuery $PathAndQuery }

# Dataverse silently hides rows the caller cannot read. A reset by a user who cannot see an untagged row that points at a
# demo row would delete the demo row and edit that row; a load would not see the demo rows it already made. So the
# operator must be a System Administrator on the target: -Reset refuses otherwise (and when the roles cannot be read);
# a load warns.
$who = Invoke-Dv -Url $targetUrl -PathAndQuery 'WhoAmI'
$access = Test-DemoOperatorSeesAllRows -Get $reader -UserId "$($who.UserId)"
if ($access.IsSystemAdministrator) { Write-Host "Operator role: System Administrator on the target" }
else {
    $why = if ($access.Problem) { $access.Problem } else { "the operator holds no System Administrator role on the target (roles: $(@($access.Roles) -join ', '))" }
    if ($Reset) { throw "REFUSED: $why. A reset must see every row to know what still points at a demo row, and Dataverse hides rows the caller cannot read. Run it as a System Administrator." }
    Write-Host "WARNING: $why. Rows this user cannot read are invisible to the loader (it would not see demo rows already loaded)." -ForegroundColor Yellow
}

# ============================================================================
# BFF SIGN-IN (-Files, and a reset that meets a document with a file)
# ============================================================================

function Get-OperatorObjectId {
    $oid = & az ad signed-in-user show --query id -o tsv 2>$null
    if ($LASTEXITCODE -ne 0 -or -not $oid) { throw "Could not read the operator's Entra object id with az. Run 'az login' as yourself." }
    return "$oid".Trim()
}

$script:DemoBffSessionError = $null

function Connect-DemoBffSession {
    <#
      One browser sign-in per run, as the az operator (the token's user must be the operator, or the run stops). A
      sign-in that failed is not asked for again: a reset calls this once per document with a file, and each new prompt
      would wait the whole -SignInTimeoutSeconds. The first failure is thrown again at once.
    #>
    if ($script:DemoBffSession) { return }
    if ($script:DemoBffSessionError) { throw "The BFF sign-in failed earlier in this run: $script:DemoBffSessionError" }
    try {
        $appId = if ($BffAppId) { $BffAppId } elseif ($registryRow) { "$($registryRow.sprk_bffappid)" } else { '' }
        if (-not $appId) { throw 'The BFF application id is not known (the registry row names none); pass -BffAppId.' }
        $base = Resolve-DemoBffBaseUrl -BffUrl $BffUrl -AppServiceName $(if ($registryRow) { "$($registryRow.sprk_appservicename)" })
        $operatorOid = Get-OperatorObjectId
        Write-Host "BFF:         $base (app $appId)"
        $tok = Get-DemoBffUserToken -BffAppId $appId -LoginHint "$($account.user.name)" -TimeoutSeconds $SignInTimeoutSeconds
        if ($tok.ObjectId -ne $operatorOid) { throw "The browser signed in as $($tok.Upn), not as the az operator $($account.user.name). Sign in as yourself." }
    }
    catch {
        $script:DemoBffSessionError = $_.Exception.Message
        throw
    }
    Write-Host "Signed in:   $($tok.Upn) (token valid until $($tok.ExpiresOn.ToString('HH:mm')) UTC)" -ForegroundColor Green
    $script:DemoBffSession = @{ BaseUrl = $base; Token = $tok }
}

# ============================================================================
# FILES
# ============================================================================

if ($Files) {
    $docSpec = $specs[0]
    Write-Section 'Documents and files'
    $rows = @(Get-DemoTaggedRows -Get $reader -Spec $docSpec -ExtraColumns (Get-DemoDocumentFileColumns))
    $creatorOids = @{}
    foreach ($c in @($rows | ForEach-Object { "$($_.Raw._createdby_value)" } | Where-Object { $_ } | Select-Object -Unique)) {
        $creatorOids[$c] = "$((Invoke-Dv -Url $targetUrl -PathAndQuery "systemusers($c)?`$select=azureactivedirectoryobjectid").azureactivedirectoryobjectid)"
    }
    $filePlan = @(Get-DemoDocumentFilePlan -DatasetDocuments @($dataset.documents) -TaggedRows $rows -CreatorObjectIds $creatorOids -CallerObjectId (Get-OperatorObjectId) -DocumentsRoot (Join-Path $PSScriptRoot 'demo-data' 'documents'))
    $counts = [ordered]@{ Attached = 0; Reindexed = 0; Done = 0; Planned = 0; Skipped = 0; Errors = 0 }
    $summary['files'] = $counts
    foreach ($item in $filePlan) {
        switch ($item.Action) {
            'Attach' { Write-Host ("  ATTACH   '{0}' -> {1} under {2}" -f $item.Name, $item.FileName, $item.ParentEntity) }
            'Finish' { Write-Host "  REINDEX  '$($item.Name)' (has a file, indexing never finished$(if ($item.SetFileName) { "; sets its file name to $($item.SetFileName)" }))" }
            'Done' { Write-Host "  DONE     '$($item.Name)' (has a file, indexed)" -ForegroundColor DarkGray; $counts.Done++ }
            default { Write-Host "  SKIP     '$($item.Name)': $($item.Reason)" -ForegroundColor Yellow; $counts.Skipped++ }
        }
    }
    $todo = @($filePlan | Where-Object { $_.Action -in 'Attach', 'Finish' })
    if ($todo.Count -gt 0 -and $WhatIfPreference) { $counts.Planned = $todo.Count }
    elseif ($todo.Count -gt 0) {
        # The per-document steps run in DemoDataLib.ps1 (Invoke-DemoDocumentFiles) against these callbacks, so the tests
        # drive the same code with fakes. Every BFF call and the Dataverse write happen inside a callback the lib calls
        # only after -Approve (ShouldProcess) said yes for that document.
        $run = Invoke-DemoDocumentFiles -Items $todo `
            -Connect { Connect-DemoBffSession } `
            -Approve { param($Target, $Action) $PSCmdlet.ShouldProcess($Target, $Action) } `
            -Upload {
                param($Item)
                $markdown = Get-Content -LiteralPath $Item.Source -Raw -Encoding UTF8
                $bytes = ConvertTo-DemoDocxBytes -Markdown $markdown -Title $Item.Name
                $attached = Send-DemoDocumentFile -Item $Item -Bytes $bytes
                @{ UploadedName = $attached.UploadedName; Size = $bytes.Length }
            } `
            -WriteFields { param($Item, $Fields) Invoke-DvWrite -Url $targetUrl -PathAndQuery "$($docSpec.EntitySet)($($Item.DocumentId))" -Method PATCH -Body $Fields } `
            -Profile { param($Item) $null = Request-DemoDocumentProfile -DocumentId $Item.DocumentId } `
            -Index {
                param($Ids)
                $tenantId = "$((ConvertFrom-DemoJwtPayload $script:DemoBffSession.Token.AccessToken).tid)"
                Request-DemoDocumentIndex -DocumentIds $Ids -TenantId $tenantId
            } `
            -Say { param($Text, $Color) Write-Host $Text -ForegroundColor $Color }
        foreach ($k in 'Attached', 'Reindexed', 'Planned', 'Errors') { $counts[$k] += $run[$k] }
    }
}

# ============================================================================
# PERSONAS
# ============================================================================

elseif ($Personas) {
    Write-Section 'Personas'
    if (-not $dataset.PSObject.Properties['personas'] -or @($dataset.personas).Count -eq 0) { throw 'The dataset names no personas (section "personas").' }
    if ($OwnerIsOperator) { throw '-Personas matches users of the customer''s business unit and re-owns rows the unit''s team owns; it does not go with -OwnerIsOperator.' }
    $owner = Resolve-OwnerTeam -Url $targetUrl -Plan (Get-DemoOwnerPlan -RegistryRow $registryRow -OwnerBusinessUnitName $OwnerBusinessUnitName -OwnerTeamName $OwnerTeamName)
    Write-Host "Unit:        '$($owner.BusinessUnitName)', team '$($owner.TeamName)' (persona users are matched in this unit; rows this team owns can become theirs)"
    $navRows = @(& $reader (ConvertTo-DemoQuery -Set "EntityDefinitions(LogicalName='systemuser')/ManyToOneRelationships" -Select 'ReferencingAttribute,ReferencingEntityNavigationPropertyName' -Filter "ReferencingAttribute eq 'sprk_primarycontact'"))
    if ($navRows.Count -ne 1) { throw 'The target has no systemuser.sprk_primarycontact lookup (To Do and the Daily Briefing find the user''s contact through it). Is SpaarkeMaster current?' }
    $userNav = "$($navRows[0].ReferencingEntityNavigationPropertyName)"
    $backRows = @(& $reader (ConvertTo-DemoQuery -Set "EntityDefinitions(LogicalName='contact')/ManyToOneRelationships" -Select 'ReferencingAttribute,ReferencingEntityNavigationPropertyName' -Filter "ReferencingAttribute eq 'sprk_systemuser'"))
    if ($backRows.Count -ne 1) { throw 'The target has no contact.sprk_systemuser lookup (Smart To Do and invoice approval find the user''s contact through it). Is SpaarkeMaster current?' }
    $contactNav = "$($backRows[0].ReferencingEntityNavigationPropertyName)"
    $users = @(& $reader (ConvertTo-DemoQuery -Set 'systemusers' -Select 'systemuserid,fullname,internalemailaddress,domainname,_sprk_primarycontact_value' -Filter "_businessunitid_value eq $($owner.BusinessUnitId) and isdisabled eq false and applicationid eq null"))
    $match = Resolve-DemoPersonaUsers -Personas @($dataset.personas) -Contacts @($dataset.contacts) -Users $users -Overrides $(if ($PersonaUser) { $PersonaUser } else { @{} })
    if ($match.Problems.Count -gt 0) {
        foreach ($p in $match.Problems) { Write-Host "  $p" -ForegroundColor Red }
        throw 'Fix -PersonaUser; nothing was written.'
    }
    foreach ($b in $match.Bindings) {
        if ($b.Problem) { Write-Host ("  {0,-9} {1}: NOT MATCHED, {2}" -f $b.Key, $b.Name, $b.Problem) -ForegroundColor Yellow }
        else { Write-Host ("  {0,-9} {1} -> user '{2}'" -f $b.Key, $b.Name, $b.UserName) }
    }

    # The tagged rows on the target, by dataset key (natural key match, as a load does).
    $rowOwners = Get-DemoPersonaRowOwners -Dataset $dataset
    foreach ($s in $skip) { if ($rowOwners.Contains($s)) { $rowOwners.Remove($s) } }
    $rowsBySection = @{}
    $contactIds = @{}
    foreach ($spec in @(Get-DemoTableSpecs | Where-Object { $_.Section -in (@($rowOwners.Keys) + 'contacts') })) {
        $tagged = @{}
        foreach ($r in (Get-DemoTaggedRows -Get $reader -Spec $spec -ExtraColumns '_ownerid_value')) { $tagged[$r.Name.ToLowerInvariant()] = $r }
        $rowsBySection[$spec.Section] = @{}
        foreach ($row in @($dataset.($spec.Section))) {
            $t = $tagged[(Get-DemoNaturalKeyValue -Spec $spec -Row $row).ToLowerInvariant()]
            if (-not $t) { continue }
            if ($spec.Section -eq 'contacts') { $contactIds["$($row.key)"] = $t.Id; continue }
            $display = if ($spec.DisplayName) { "$((Get-DemoRowProperty $row 'fields')[$spec.DisplayName])" } else { $t.Name }
            $rowsBySection[$spec.Section]["$($row.key)"] = @{ Id = $t.Id; Name = $display; OwnerId = "$($t.Raw._ownerid_value)"; EntitySet = $spec.EntitySet; Logical = $spec.Logical }
        }
    }
    # Every user linked to a persona's contact, in any unit, enabled or not: the candidate list above cannot show them,
    # and a contact two users link to stands for nobody (To Do's assignee resolves it to one user).
    $contactHolders = @{}
    foreach ($b in $match.Bindings) {
        $cid = $contactIds[$b.ContactKey]
        if (-not $cid) { continue }
        $cid = "$cid".ToLowerInvariant()
        $contactHolders[$cid] = @(& $reader (ConvertTo-DemoQuery -Set 'systemusers' -Select 'systemuserid' -Filter "_sprk_primarycontact_value eq $cid") | ForEach-Object { "$($_.systemuserid)".ToLowerInvariant() })
    }
    # The other direction (contact.sprk_systemuser, which Smart To Do and invoice approval read): the user each persona
    # contact names, and every contact that names each bound user (any contact, tagged or not).
    $contactUsers = @{}
    $userContacts = @{}
    foreach ($b in $match.Bindings) {
        $cid = $contactIds[$b.ContactKey]
        if ($cid) {
            $cid = "$cid".ToLowerInvariant()
            $contactUsers[$cid] = "$(@(& $reader (ConvertTo-DemoQuery -Set 'contacts' -Select 'contactid,_sprk_systemuser_value' -Filter "contactid eq $cid"))[0]._sprk_systemuser_value)".ToLowerInvariant()
        }
        if ($b.UserId) {
            $userContacts[$b.UserId] = @(& $reader (ConvertTo-DemoQuery -Set 'contacts' -Select 'contactid' -Filter "_sprk_systemuser_value eq $($b.UserId)") | ForEach-Object { "$($_.contactid)".ToLowerInvariant() })
        }
    }
    $personaPlan = @(Get-DemoPersonaPlan -Bindings $match.Bindings -RowOwners $rowOwners -Rows $rowsBySection -ContactIds $contactIds -ContactHolders $contactHolders -ContactUsers $contactUsers -UserContacts $userContacts -LoadOwnerId "$($owner.TeamId)")
    foreach ($i in $personaPlan) {
        $who = if ($i.UserName) { $i.UserName } else { "persona $($i.Persona)" }
        $what = switch ($i.Kind) { 'Link' { "$who -> contact '$($i.Name)'" } 'BackLink' { "contact '$($i.Name)' -> $who" } default { "$($i.Section) '$($i.Name)' -> $who" } }
        switch ($i.Action) {
            'Link' { Write-Host "  LINK     $what" }
            'Assign' { Write-Host "  ASSIGN   $what" }
            'Done' { Write-Host "  DONE     $what" -ForegroundColor DarkGray }
            'Unbound' { if ($i.Kind -eq 'Link') { Write-Host "  SKIP     persona $($i.Persona) ($($i.Name)): $($i.Reason); its rows stay with the team" -ForegroundColor Yellow } }
            default { Write-Host "  SKIP     $($what): $($i.Reason)" -ForegroundColor Yellow }
        }
    }
    # Every write is a callback Invoke-DemoPersonas (DemoDataLib.ps1) calls only after -Approve (ShouldProcess) said yes for that item.
    $summary['personas'] = Invoke-DemoPersonas -Items $personaPlan `
        -Approve { param($Target, $Action) $PSCmdlet.ShouldProcess($Target, $Action) } `
        -Link { param($Item) Invoke-DvWrite -Url $targetUrl -PathAndQuery "systemusers($($Item.UserId))" -Method PATCH -Body @{ "$userNav@odata.bind" = "/contacts($($Item.ContactId))" } } `
        -BackLink { param($Item) Invoke-DvWrite -Url $targetUrl -PathAndQuery "contacts($($Item.ContactId))" -Method PATCH -Body @{ "$contactNav@odata.bind" = "/systemusers($($Item.UserId))" } } `
        -Assign { param($Item) Invoke-DvWrite -Url $targetUrl -PathAndQuery "$($Item.EntitySet)($($Item.RowId))" -Method PATCH -Body @{ 'ownerid@odata.bind' = "/systemusers($($Item.UserId))" } } `
        -Say { param($Text, $Color) Write-Host $Text -ForegroundColor $Color }
}

# ============================================================================
# BILLING (eBilling invoices through the product's own intake)
# ============================================================================

elseif ($Billing) {
    Write-Section 'eBilling: preflight'
    $billingProp = $dataset.PSObject.Properties['billing']
    if (-not $billingProp -or @($billingProp.Value.invoices).Count -eq 0) { throw 'The dataset names no invoices (section "billing").' }
    $billingProblems = New-Object System.Collections.Generic.List[string]

    # "Already submitted" is a read of the submissions, and Dataverse hides the rows the caller cannot read; the intake has no
    # delete. An operator who cannot see every submission would send the same invoices again, so -Billing refuses, as -Reset does.
    if (-not $access.IsSystemAdministrator) { $billingProblems.Add('The operator is not a System Administrator on the target, so the invoices already submitted may be invisible and would be sent again (the intake cannot delete them). Run -Billing as a System Administrator.') }

    # The system policy turns what the submission job finds into signals; without it the invoices land with no findings to show.
    try {
        $policyRows = @(& $reader (ConvertTo-DemoQuery -Set 'sprk_policies' -Select 'sprk_policyid,sprk_enabled,statecode' -Filter "sprk_policycode eq 'BILL-SYSTEM-SUBMISSION'"))
        if ($policyRows.Count -eq 0) { $billingProblems.Add('The eBilling system policy BILL-SYSTEM-SUBMISSION is missing. Seed it: scripts/ebilling/Seed-BillingSystemPolicy.ps1 -CustomerBusinessUnit <unit>.') }
        elseif ($policyRows.Count -gt 1) { $billingProblems.Add('More than one sprk_policy has the code BILL-SYSTEM-SUBMISSION.') }
        elseif ($policyRows[0].statecode -ne 0 -or -not $policyRows[0].sprk_enabled) { $billingProblems.Add('The eBilling system policy BILL-SYSTEM-SUBMISSION is turned off or inactive; an administrator turns it on.') }
        else {
            # The job uses the policy only with a version in force on the day the invoice is received (today).
            $today = (Get-Date).ToUniversalTime().Date
            $versions = @(& $reader (ConvertTo-DemoQuery -Set 'sprk_policyversions' -Select 'sprk_policyversionid,sprk_inforcefrom,sprk_inforceto' -Filter "_sprk_policy_value eq $($policyRows[0].sprk_policyid)"))
            $inForce = @($versions | Where-Object {
                    $from = if ($_.sprk_inforcefrom) { (ConvertFrom-DemoDateColumnValue $_.sprk_inforcefrom).Date } else { [datetime]::MinValue }
                    $to = if ($_.sprk_inforceto) { (ConvertFrom-DemoDateColumnValue $_.sprk_inforceto).Date } else { [datetime]::MaxValue }
                    $from -le $today -and $to -ge $today
                })
            if ($inForce.Count -eq 0) { $billingProblems.Add('The eBilling system policy BILL-SYSTEM-SUBMISSION has no version in force today; re-run scripts/ebilling/Seed-BillingSystemPolicy.ps1.') }
            else { Write-Host '  OK       system policy BILL-SYSTEM-SUBMISSION (enabled, a version in force)' }
        }
    }
    catch { $billingProblems.Add("The policies could not be read ($_).") }

    # The codes the invoices print must be the target's (UTBMS); the one planted as unknown must not be.
    try {
        $targetCodes = @(& $reader (ConvertTo-DemoQuery -Set 'sprk_billingcodes' -Select 'sprk_code' -Filter 'statecode eq 0') | ForEach-Object { "$($_.sprk_code)" })
        $codeProblems = @(Test-DemoBillingCodes -Use (Get-DemoBillingCodeUse $dataset) -TargetCodes $targetCodes)
        foreach ($p in $codeProblems) { $billingProblems.Add($p) }
        if ($codeProblems.Count -eq 0) { Write-Host "  OK       billing codes ($($targetCodes.Count) active on the target; every code the invoices use is there)" }
    }
    catch { $billingProblems.Add("The billing codes could not be read ($_). Is SpaarkeMaster current?") }

    # The tagged records and firms the invoices go under (a load makes them).
    $firmIds = @{}
    $orgSpec = Get-DemoTableSpecs | Where-Object { $_.Section -eq 'organizations' }
    $taggedOrgs = @{}
    foreach ($r in (Get-DemoTaggedRows -Get $reader -Spec $orgSpec)) { $taggedOrgs[$r.Name.ToLowerInvariant()] = $r.Id }
    foreach ($o in @($dataset.organizations)) {
        $id = $taggedOrgs[(Get-DemoNaturalKeyValue -Spec $orgSpec -Row $o).ToLowerInvariant()]
        if ($id) { $firmIds["$($o.key)"] = $id }
    }
    $parents = @{}
    foreach ($section in 'matters', 'projects') {
        $spec = Get-DemoTableSpecs | Where-Object { $_.Section -eq $section }
        $tagged = @{}
        foreach ($r in (Get-DemoTaggedRows -Get $reader -Spec $spec -ExtraColumns '_sprk_assignedlawfirm1_value', '_sprk_assignedlawfirm2_value')) { $tagged[$r.Name.ToLowerInvariant()] = $r }
        foreach ($row in @($dataset.$section)) {
            $t = $tagged[(Get-DemoNaturalKeyValue -Spec $spec -Row $row).ToLowerInvariant()]
            if (-not $t) { continue }
            $parents["$section|$($row.key)"] = @{
                Id = $t.Id; Name = "$((Get-DemoRowProperty $row 'fields')[$spec.DisplayName])"
                Firm1 = "$($t.Raw._sprk_assignedlawfirm1_value)"; Firm2 = "$($t.Raw._sprk_assignedlawfirm2_value)"
            }
        }
    }

    # Submissions already made for the demo firms (by anyone), so a re-run sends nothing twice.
    $submissions = @()
    $firmFilter = @(@($dataset.billing.invoices) | ForEach-Object { $firmIds["$($_.firm)"] } | Where-Object { $_ } | Select-Object -Unique | ForEach-Object { "_sprk_vendororg_value eq $_" })
    try {
        if ($firmFilter.Count -gt 0) {
            $submissions = @(& $reader (ConvertTo-DemoQuery -Set 'sprk_invoicesubmissions' -Select 'sprk_invoicesubmissionid,sprk_firminvoicenumber,_sprk_vendororg_value,sprk_regardingrecordid,sprk_processingstatus,sprk_trackingnumber' -Filter ($firmFilter -join ' or ')))
        }
        else { $null = Invoke-Dv -Url $targetUrl -PathAndQuery 'sprk_invoicesubmissions?$top=1&$select=sprk_invoicesubmissionid' }
    }
    catch { $billingProblems.Add("The invoice submissions could not be read ($_). Is SpaarkeMaster current (eBilling)?") }

    Write-Section 'eBilling: invoices'
    $invoicePlan = @(Get-DemoInvoicePlan -Invoices @($dataset.billing.invoices) -Parents $parents -Firms $firmIds -Submissions $submissions)
    $counts = [ordered]@{ Submitted = 0; Accepted = 0; Rejected = 0; Pending = 0; Done = 0; Planned = 0; NotRun = 0; Skipped = 0; Errors = 0 }
    $summary['billing'] = $counts
    foreach ($item in $invoicePlan) {
        $on = "$($item.ParentEntity) '$($item.ParentName)'"
        switch ($item.Action) {
            'Submit' { Write-Host "  SUBMIT   '$($item.FirmInvoiceNumber)' ($($item.Key)) on $on as $($item.FileName)" }
            'Done' { Write-Host "  DONE     '$($item.FirmInvoiceNumber)' on $on (accepted, $($item.TrackingNumber))" -ForegroundColor DarkGray; $counts.Done++ }
            'Pending' { Write-Host "  PENDING  '$($item.FirmInvoiceNumber)' on $on ($($item.Status), $($item.TrackingNumber); the intake is still reading it)" -ForegroundColor DarkGray; $counts.Pending++ }
            default { Write-Host "  SKIP     '$($item.FirmInvoiceNumber)' ($($item.Key)): $($item.Reason)" -ForegroundColor Yellow; $counts.Skipped++ }
        }
    }

    if ($billingProblems.Count -gt 0) {
        $problemsFound = $true
        Write-Host ''
        Write-Host "The target cannot take the invoices yet: $($billingProblems.Count) problem(s)." -ForegroundColor Red
        foreach ($p in $billingProblems) { Write-Host "  $p" -ForegroundColor Red }
    }
    $todo = @($invoicePlan | Where-Object { $_.Action -eq 'Submit' })
    if ($WhatIfPreference) {
        $counts.Planned = $todo.Count
        if ($billingProblems.Count -gt 0) { Write-Host 'WHATIF: a real run would stop here and send nothing.' -ForegroundColor Yellow }
        Write-Host '  WHATIF: no sign-in, so whether the stamp BFF has the invoice intake (and eBilling turned on) is checked only by a real run, at its first submission.' -ForegroundColor Yellow
    }
    elseif ($billingProblems.Count -gt 0) { Write-Host 'Nothing was sent.' -ForegroundColor Red }
    elseif ($todo.Count -gt 0) {
        $billingToday = (Get-Date).ToUniversalTime().Date
        # Every BFF call happens inside a callback Invoke-DemoInvoiceSubmissions (DemoDataLib.ps1) calls only after -Approve
        # (ShouldProcess) said yes for that invoice. The PDF is made in memory and never written to disk.
        $run = Invoke-DemoInvoiceSubmissions -Items $todo -WaitSeconds $BillingWaitSeconds `
            -Connect { Connect-DemoBffSession } `
            -Approve { param($Target, $Action) $PSCmdlet.ShouldProcess($Target, $Action) } `
            -Submit { param($Item) Submit-DemoInvoice -Item $Item -Dataset $dataset -Today $billingToday } `
            -Status { param($Id) Get-DemoInvoiceSubmissionStatus -SubmissionId $Id } `
            -Say { param($Text, $Color) Write-Host $Text -ForegroundColor $Color }
        foreach ($k in 'Submitted', 'Accepted', 'Rejected', 'Pending', 'Planned', 'NotRun', 'Errors') { $counts[$k] += $run[$k] }
    }
    Write-Host ''
    Write-Host '  An accepted invoice is In Review in the Console (Invoices; Pending Spend on its matter). Its findings and signals come from the' -ForegroundColor Gray
    Write-Host '  system policy. The intake has no delete: -Reset leaves the invoices, and keeps the matters and firms they point at.' -ForegroundColor Gray
}

# ============================================================================
# RESET
# ============================================================================

elseif ($Reset) {
    # The whole reset runs in DemoDataLib.ps1 (Invoke-DemoResetSection) against these callbacks, so the tests drive the
    # same code with a fake Dataverse. Deletes happen only inside -Delete, which the lib calls only after -Approve
    # (ShouldProcess) said yes, and only for rows found by the tag filter.
    # A document with a file goes through the BFF, which deletes the SharePoint Embedded file AND the row (a Dataverse
    # delete would leave the file behind in the container). Every other row is a Dataverse delete.
    $deleter = {
        param($Spec, $Row)
        if ($Spec.Section -eq 'documents') {
            $pointer = Invoke-Dv -Url $targetUrl -PathAndQuery "$($Spec.EntitySet)($($Row.Id))?`$select=sprk_graphitemid,sprk_graphdriveid"
            if ($pointer.sprk_graphitemid -or $pointer.sprk_graphdriveid) {
                Connect-DemoBffSession
                $null = Invoke-DemoDocumentDelete -DocumentId $Row.Id
                return
            }
        }
        Invoke-DvWrite -Url $targetUrl -PathAndQuery "$($Spec.EntitySet)($($Row.Id))" -Method DELETE
    }
    $confirmer = { param($Target, $Action) $PSCmdlet.ShouldProcess($Target, $Action) }
    $say = { param($Text, $Color) Write-Host $Text -ForegroundColor $Color }
    $gone = New-Object 'System.Collections.Generic.HashSet[string]'
    $keptParents = New-Object System.Collections.Generic.List[object]
    foreach ($spec in $specs) {
        Write-Section "Reset: $($spec.Section) ($($spec.EntitySet))"
        $result = Invoke-DemoResetSection -Spec $spec -Get $reader -Delete $deleter -Approve $confirmer -Gone $gone -Say $say
        $summary[$spec.Section] = $result.Counts
        foreach ($k in $result.Kept) { $keptParents.Add($k) }
    }
}

# ============================================================================
# REDATE
# ============================================================================

elseif ($Redate) {
    # The whole redate runs in DemoDataLib.ps1 (Invoke-DemoRedateSection) against these callbacks, as the reset does. A PATCH
    # happens only inside -Patch, which the lib calls only after -Approve (ShouldProcess; false for a dry run) said yes, and
    # only for rows found by the tag filter.
    $patcher = { param($Spec, $Row, $Body) Invoke-DvWrite -Url $targetUrl -PathAndQuery "$($Spec.EntitySet)($($Row.Id))" -Method PATCH -Body $Body }
    $confirmer = { param($Target, $Action) $PSCmdlet.ShouldProcess($Target, $Action) }
    $say = { param($Text, $Color) Write-Host $Text -ForegroundColor $Color }
    $redateToday = (Get-Date).ToUniversalTime().Date
    Write-Host "Today (UTC): $($redateToday.ToString('yyyy-MM-dd'))"
    $redatePlans = New-Object System.Collections.Generic.List[object]
    foreach ($spec in $specs) {
        Write-Section "Redate: $($spec.Section) ($($spec.EntitySet))"
        $result = Invoke-DemoRedateSection -Spec $spec -DatasetRows @($dataset.($spec.Section)) -Get $reader -Patch $patcher -Approve $confirmer -Today $redateToday -Say $say
        $summary[$spec.Section] = $result.Counts
        foreach ($p in $result.Plans) { $redatePlans.Add($p) }
    }
}

# ============================================================================
# LOAD
# ============================================================================

else {
    # Resolve everything first.
    Write-Section 'Resolving the target'
    $schema = Get-TargetSchema -Url $targetUrl -Specs $specs
    $work = [pscustomobject]@{}
    foreach ($p in $dataset.PSObject.Properties) { $work | Add-Member -NotePropertyName $p.Name -NotePropertyValue $p.Value }
    foreach ($s in $skip) { $work.$s = @() }
    $requirements = @(Get-DemoReferenceRequirements $work)
    $resolved = Resolve-TargetReferences -Url $targetUrl -Requirements $requirements

    $ownerTeamId = $null
    $ownerProblem = $null
    if ($OwnerIsOperator) {
        Write-Host 'WARNING: -OwnerIsOperator: rows are owned by the operator and sit in the operator''s business unit.' -ForegroundColor Yellow
    }
    else {
        $plan = Get-DemoOwnerPlan -RegistryRow $registryRow -OwnerBusinessUnitName $OwnerBusinessUnitName -OwnerTeamName $OwnerTeamName
        try {
            $owner = Resolve-OwnerTeam -Url $targetUrl -Plan $plan
            $ownerTeamId = $owner.TeamId
            Write-Host "Owner:       team '$($owner.TeamName)' in business unit '$($owner.BusinessUnitName)' (from $($plan.Source))"
        }
        catch { $ownerProblem = "Owner team: $_" }
    }

    $allProblems = @($schema.Problems) + @($resolved.Missing | ForEach-Object { "Missing reference value - $_" })
    if ($ownerProblem) { $allProblems += $ownerProblem }
    if ($allProblems.Count -gt 0) {
        $problemsFound = $true
        Write-Host ''
        Write-Host "The target cannot take the dataset yet: $($allProblems.Count) problem(s)." -ForegroundColor Red
        $byTable = $resolved.Missing | Group-Object { ($_ -split ' ')[0] }
        foreach ($p in $schema.Problems) { Write-Host "  $p" -ForegroundColor Red }
        foreach ($g in $byTable) {
            Write-Host "  $($g.Name) - $($g.Count) missing:" -ForegroundColor Red
            $g.Group | ForEach-Object { Write-Host "    $($_.Substring($g.Name.Length).Trim())" -ForegroundColor Red }
        }
        if ($ownerProblem) { Write-Host "  $ownerProblem" -ForegroundColor Red }
        Write-Host '  Seed the missing values (data plan D2/D4: ISS-039 event types, the legal-standard taxonomy pack) and re-run.' -ForegroundColor Red
        if (-not $WhatIfPreference) { Write-Host 'Nothing was written.' -ForegroundColor Red; exit 1 }
        Write-Host 'WHATIF: a real run would stop here and write nothing. The plan below shows what it would create once these are fixed.' -ForegroundColor Yellow
        # Placeholders so the plan can be printed in full (nothing below writes under -WhatIf).
        foreach ($req in ($requirements | Where-Object { $_.Kind -eq 'taxonomy' })) {
            if (-not $resolved.RefIds.ContainsKey($req.Table)) { $resolved.RefIds[$req.Table] = @{} }
            if (-not $resolved.RefIds[$req.Table].ContainsKey($req.Name)) { $resolved.RefIds[$req.Table][$req.Name] = [guid]::Empty.ToString() }
        }
        foreach ($req in ($requirements | Where-Object { $_.Kind -eq 'option' })) {
            $k = "$($req.Entity).$($req.Column)"
            if (-not $resolved.OptionValues.ContainsKey($k)) { $resolved.OptionValues[$k] = @{} }
            if (-not $resolved.OptionValues[$k].ContainsKey($req.Name)) { $resolved.OptionValues[$k][$req.Name] = 0 }
        }
        foreach ($spec in $specs) {
            if (-not $schema.Nav.ContainsKey($spec.Logical)) { $schema.Nav[$spec.Logical] = @{} }
            foreach ($c in (Get-DemoLookupColumns $spec)) { if (-not $schema.Nav[$spec.Logical].ContainsKey($c)) { $schema.Nav[$spec.Logical][$c] = "placeholder_$c" } }
        }
    }

    # Create, parents first.
    $ctx = @{
        Today        = (Get-Date).ToUniversalTime().Date
        OwnerTeamId  = $ownerTeamId
        Nav          = $schema.Nav
        RefIds       = $resolved.RefIds
        OptionValues = $resolved.OptionValues
        KeyIds       = @{}
        KeyInfo      = @{}
    }
    foreach ($spec in (Get-DemoTableSpecs)) {
        $ctx.KeyIds[$spec.Section] = @{}
        $ctx.KeyInfo[$spec.Section] = @{}
        foreach ($row in @($dataset.($spec.Section))) {
            $f = Get-DemoRowProperty $row 'fields'
            $ctx.KeyInfo[$spec.Section][$row.key] = @{ Name = $(if ($spec.DisplayName) { "$($f[$spec.DisplayName])" }); Number = $(if ($spec.DisplayNumber) { "$($f[$spec.DisplayNumber])" }) }
        }
    }

    foreach ($spec in $specs) {
        Write-Section "$($spec.Section) ($($spec.EntitySet))"
        $counts = [ordered]@{ Created = 0; Planned = 0; Existing = 0; Skipped = 0; Errors = 0 }
        $summary[$spec.Section] = $counts

        $existing = @{}
        try {
            foreach ($r in (Get-DemoTaggedRows -Get $reader -Spec $spec)) { $existing[$r.Name.ToLowerInvariant()] = $r.Id }
        }
        catch { Write-Host "  Could not read existing tagged rows ($_)" -ForegroundColor Red; $counts.Errors++; continue }

        foreach ($row in @($dataset.($spec.Section))) {
            $nk = Get-DemoNaturalKeyValue -Spec $spec -Row $row
            if ($existing.ContainsKey($nk.ToLowerInvariant())) {
                $ctx.KeyIds[$spec.Section][$row.key] = $existing[$nk.ToLowerInvariant()]
                $counts.Existing++
                Write-Host "  EXISTS   '$nk'" -ForegroundColor DarkGray
                continue
            }
            try { $payload = New-DemoPayload -Spec $spec -Row $row -Context $ctx }
            catch {
                $counts.Skipped++
                Write-Host "  SKIPPED  '$nk': $_" -ForegroundColor Yellow
                continue
            }
            Write-Verbose ("POST {0}: {1}" -f $spec.EntitySet, ($payload | ConvertTo-Json -Depth 4 -Compress))
            if ($PSCmdlet.ShouldProcess("$($spec.Logical) '$nk'", 'Create tagged demo row')) {
                try {
                    $h = Invoke-DvWrite -Url $targetUrl -PathAndQuery $spec.EntitySet -Method POST -Body $payload -ReturnHeaders
                    $entityId = "$($h['OData-EntityId'])"
                    if ($entityId -notmatch '\(([0-9a-fA-F-]{36})\)') { throw "Created, but the response named no row id ($entityId)." }
                    $ctx.KeyIds[$spec.Section][$row.key] = $Matches[1]
                    $counts.Created++
                    Write-Host "  CREATED  '$nk'" -ForegroundColor Green
                }
                catch {
                    $counts.Errors++
                    $hint = if ("$_" -match 'already exists|duplicate|0x80060892') { ' (an untagged row already uses this key; the loader never adopts or changes untagged rows)' } else { '' }
                    Write-Host "  ERROR    '$nk': $_$hint" -ForegroundColor Red
                }
            }
            else {
                $counts.Planned++
                $ctx.KeyIds[$spec.Section][$row.key] = [guid]::Empty.ToString()
            }
        }
    }

    if ('documents' -notin $skip) {
        Write-Section 'Documents and files'
        Write-Host "  Document rows are metadata only. To give them their files (AI summary, search), run this script again with -Files."
    }
}

# ============================================================================
# SUMMARY
# ============================================================================

Write-Host ''
Write-Host '========================================' -ForegroundColor Cyan
Write-Host '  Summary' -ForegroundColor Cyan
Write-Host '========================================' -ForegroundColor Cyan
$totals = @{}
foreach ($name in $summary.Keys) {
    $line = ($summary[$name].GetEnumerator() | ForEach-Object { "$($_.Key)=$($_.Value)"; $totals[$_.Key] = [int]$totals[$_.Key] + [int]$_.Value }) -join '  '
    Write-Host ("  {0,-15} {1}" -f $name, $line)
}
Write-Host ("  {0,-15} {1}" -f 'TOTAL', (($totals.GetEnumerator() | Sort-Object Name | ForEach-Object { "$($_.Key)=$($_.Value)" }) -join '  '))
if ($WhatIfPreference) {
    if ($Reset) { Write-Host '  (WhatIf: WouldDelete = would be deleted; nothing was deleted.)' -ForegroundColor Yellow }
    elseif ($Redate) { Write-Host '  (Dry run: WouldShift = would be shifted; nothing was written. Add -Apply to write.)' -ForegroundColor Yellow }
    elseif ($Files) { Write-Host '  (WhatIf: Planned = would get its file or be re-indexed; no sign-in, nothing was written.)' -ForegroundColor Yellow }
    elseif ($Personas) { Write-Host '  (WhatIf: Planned = would be linked or re-owned; nothing was written.)' -ForegroundColor Yellow }
    elseif ($Billing) { Write-Host '  (WhatIf: Planned = would be submitted; no sign-in, nothing was sent.)' -ForegroundColor Yellow }
    else { Write-Host '  (WhatIf: Planned = would be created; nothing was written.)' -ForegroundColor Yellow }
}
if ($Redate) {
    # The plan in one line: rows x date values, and the shift in days.
    Write-Host ''
    if ($redatePlans.Count -eq 0) { Write-Host '  Redate plan: nothing to shift.' }
    else {
        $dayValues = @($redatePlans | ForEach-Object { $_.Days })
        $columnTotal = [int](($redatePlans | Measure-Object -Property Columns -Sum).Sum)
        $range = if (($dayValues | Measure-Object -Minimum).Minimum -eq ($dayValues | Measure-Object -Maximum).Maximum) { "+$($dayValues[0])" } else { "+$(($dayValues | Measure-Object -Minimum).Minimum) to +$(($dayValues | Measure-Object -Maximum).Maximum)" }
        Write-Host "  Redate plan: $($redatePlans.Count) row(s), $columnTotal date value(s), shift $range day(s) (to $($redateToday.ToString('yyyy-MM-dd')) UTC)."
    }
}
if ($Reset) {
    # Kept parents: tagged rows the reset did not delete, and why. Does not change the exit code (a kept row is the safe outcome).
    Write-Host ''
    if ($keptParents.Count -eq 0) { Write-Host '  Kept: 0 tagged rows (nothing outside this reset points at a demo row).' }
    else {
        Write-Host "  KEPT: $($keptParents.Count) tagged row(s) were NOT deleted, because rows this reset does not delete still reference them (or a relationship could not be read):" -ForegroundColor Yellow
        foreach ($k in $keptParents) { Write-Host ("    {0,-15} '{1}' <- {2}" -f $k.Section, $k.Name, (@($k.Reasons | Select-Object -Unique) -join ', ')) -ForegroundColor Yellow }
        Write-Host '  Remove or re-file those rows (or fix the unreadable relationship), then run -Reset again.' -ForegroundColor Yellow
    }
}

if ($problemsFound -or $totals['Errors'] -gt 0) { exit 1 }
exit 0
