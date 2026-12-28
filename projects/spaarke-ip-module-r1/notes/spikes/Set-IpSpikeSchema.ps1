#!/usr/bin/env pwsh
#Requires -Version 7
<#
.SYNOPSIS
    THROWAWAY Phase 0 spike schema for spaarke-ip-module-r1 task 001 (FR-01). Creates, verifies and removes the
    sprk_ipspike* tables in ONE dev environment. Never a product script; never run outside dev.

.DESCRIPTION
    Modes (exactly one):
      -Plan    (default) prints what -Apply would create. Zero writes.
      -Apply   creates the spike artefacts (idempotent: an artefact that exists is skipped).
      -Verify  read-only: reports every spike artefact as PRESENT or ABSENT. Exit 1 if any is PRESENT
               (use it after -Remove to prove the deletion).
      -Remove  deletes every spike artefact in the owner's order (2026-12-07): sprk_event test rows, then the
               temporary sprk_event lookup, then the spike tables (rows, keys, forms and relationships go with
               them), then the spike web resource. Then runs -Verify.

    Artefacts (all spike-only, names start sprk_ipspike or carry "ipspike"):
      * table sprk_ipspikefamily  (primary name only)
      * table sprk_ipspikeright   with columns
            sprk_iptype (local choice), sprk_officecode (ST.3 code, text), sprk_filingtype (local choice, the 47
            filing types of design 5.5.4), sprk_applicationnumber (printed), sprk_applicationnumbernorm
            (normalised), sprk_entitysize / sprk_markform (local choices), sprk_designcount (whole number)
      * relationship sprk_ipspikefamily_ipspikeright  (lookup sprk_regardingipspikefamily on the right)
      * relationship sprk_ipspikeright_parent         (lookup sprk_parentright; the ONE hierarchical self-relationship)
      * relationship sprk_ipspikeright_sprk_event     (TEMPORARY lookup sprk_regardingipspikeright on sprk_event, item c)
      * alternate key sprk_ipspikeright_identity  (office + normalised number + IP type)  - item b, expected to work
      * alternate key sprk_ipspikeright_printed   (office + PRINTED number + IP type)     - item b, negative control
      * main form of sprk_ipspikeright (the auto-created one, rewritten): three type sections + form script (item d)
      * web resource sprk_/ipspike/ipspikeright_form.js (item d)

    Created WITHOUT a solution header (Default Solution only); never added to SpaarkeMaster (ADR-027).
    No plugin, plugin-backed Custom API or low-code plugin (ADR-002).

.PARAMETER EnvironmentUrl
    Dev only: https://spaarkedev1.crm.dynamics.com (config/environments.json "dev").

.NOTES
    Auth: the operator's own az CLI identity. No secrets are read, printed or stored.
    Removed at project wrap-up by /repo-cleanup with the rest of notes/spikes/.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidatePattern('^https://spaarkedev1\.crm\.dynamics\.com/?$')][string]$EnvironmentUrl,
    [switch]$Apply,
    [switch]$Verify,
    [switch]$Remove
)

$ErrorActionPreference = 'Stop'
if (@($Apply, $Verify, $Remove | Where-Object { $_ }).Count -gt 1) { throw 'Choose one mode: -Apply, -Verify or -Remove.' }
$EnvironmentUrl = $EnvironmentUrl.TrimEnd('/')
$Api = "$EnvironmentUrl/api/data/v9.2"
$ScriptDir = $PSScriptRoot

# ── Names ────────────────────────────────────────────────────────────────────────────────────────────────────
$FamilyTable = 'sprk_ipspikefamily'
$RightTable = 'sprk_ipspikeright'
$RelFamily = 'sprk_ipspikefamily_ipspikeright'
$RelParent = 'sprk_ipspikeright_parent'
$RelEvent = 'sprk_ipspikeright_sprk_event'
$EventLookup = 'sprk_regardingipspikeright'
$KeyIdentity = 'sprk_ipspikeright_identity'
$KeyPrinted = 'sprk_ipspikeright_printed'
$WebResourceName = 'sprk_/ipspike/ipspikeright_form.js'
$WebResourceFile = Join-Path $ScriptDir 'ipspikeright_form.js'
$TestEventPrefix = 'IP SPIKE TEST'
$OptionBase = 659490000   # Spaarke publisher option-value prefix 65949

# The 47 filing types of design 5.5.4 (24 patent + utility model + SPC, 13 trademark, 10 design). Label = "CODE  Name".
$FilingTypes = @(
    'US-PAT-PROV|Provisional application', 'US-PAT-UTIL|Utility application', 'US-PAT-CON|Continuation',
    'US-PAT-CIP|Continuation-in-part', 'US-PAT-DIV|Divisional', 'US-PAT-NS|PCT national stage',
    'US-PAT-BYP|Bypass continuation of a PCT', 'US-PAT-RE|Reissue', 'US-PAT-PLANT|Plant patent application',
    'WO-PAT-PCT|PCT application', 'EP-PAT-APP|European application', 'EP-PAT-EPCT|Euro-PCT regional phase',
    'EP-PAT-DIV|European divisional', 'EP-PAT-UP|Unitary Patent', 'XX-PAT-VAL|EP validation',
    'XX-PAT-REG|Regional application', 'XX-PAT-REGPCT|Regional phase of a PCT', 'XX-PAT-APP|National application',
    'XX-PAT-NP|PCT national phase', 'XX-PAT-DIV|Divisional', 'XX-UM-APP|Utility model application',
    'XX-UM-NP|Utility model from a PCT', 'DE-UM-BRANCH|Utility model branch-off', 'XX-SPC|Supplementary protection certificate',
    'US-TM-APP|US application', 'US-TM-DIV|Divided application', 'WO-TM-IR|Madrid international registration',
    'XX-TM-MD|Madrid designation', 'XX-TM-TRANS|Application from a Madrid transformation', 'EM-TM-EUTM|EU trade mark',
    'XX-TM-CONV|Application from an EUTM conversion', 'BX-TM-APP|Benelux trade mark', 'XX-TM-APP|National application',
    'XX-TM-DIV|Divisional', 'GB-TM-COMP|Comparable UK trade mark', 'XX-TM-REREG|Re-registration',
    'XX-TM-SERIES|Series mark application',
    'US-DES-APP|Design patent application', 'US-DES-CON|Design continuation', 'US-DES-DIV|Design divisional',
    'WO-DES-IR|Hague international registration', 'XX-DES-HD|Hague designation', 'EM-DES-RCD|EU design',
    'XX-DES-APP|National design application', 'XX-DES-DIV|Division of a multiple design',
    'GB-DES-REREG|Re-registered UK design', 'XX-DES-REREG|Re-registration'
)
if ($FilingTypes.Count -ne 47) { throw "Filing type list has $($FilingTypes.Count) rows; design 5.5.4 has 47." }
$IpTypes = @('Patent', 'Utility model', 'Design', 'Trademark', 'SPC')
$EntitySizes = @('Large', 'Small', 'Micro')
$MarkForms = @('Word', 'Figurative', 'Combined')

# ── Auth + helpers ───────────────────────────────────────────────────────────────────────────────────────────
$token = az account get-access-token --resource $EnvironmentUrl --query accessToken -o tsv 2>$null
if (-not $token) { throw "No Dataverse token for $EnvironmentUrl. Run 'az login' and retry." }
$headers = @{
    Authorization      = "Bearer $token"
    Accept             = 'application/json'
    'OData-MaxVersion' = '4.0'
    'OData-Version'    = '4.0'
    'Content-Type'     = 'application/json; charset=utf-8'
}
function Invoke-Dv([string]$Method, [string]$Path, $Body = $null) {
    $json = if ($null -eq $Body) { $null } else { $Body | ConvertTo-Json -Depth 30 -Compress }
    Invoke-RestMethod -Uri "$Api/$Path" -Headers $headers -Method $Method -Body $json
}
function Test-Dv([string]$Path) {
    try { Invoke-RestMethod -Uri "$Api/$Path" -Headers $headers -Method Get | Out-Null; return $true }
    catch { if ($_.Exception.Response.StatusCode.value__ -eq 404) { return $false } else { throw } }
}
function New-Label([string]$Text) {
    @{ '@odata.type' = 'Microsoft.Dynamics.CRM.Label'
       LocalizedLabels = @(@{ '@odata.type' = 'Microsoft.Dynamics.CRM.LocalizedLabel'; Label = $Text; LanguageCode = 1033 }) }
}
function New-Options([string[]]$Labels) {
    $i = 0
    @($Labels | ForEach-Object {
        @{ Value = $OptionBase + $i; Label = (New-Label $_) }; $i++
    })
}
function New-Picklist([string]$Schema, [string]$Display, [string[]]$Labels) {
    @{ '@odata.type' = 'Microsoft.Dynamics.CRM.PicklistAttributeMetadata'; SchemaName = $Schema
       DisplayName = (New-Label $Display); Description = (New-Label 'IP spike (task 001), throwaway')
       RequiredLevel = @{ Value = 'None' }
       OptionSet = @{ '@odata.type' = 'Microsoft.Dynamics.CRM.OptionSetMetadata'; IsGlobal = $false; OptionSetType = 'Picklist'
                      Options = (New-Options $Labels) } }
}
function New-Text([string]$Schema, [string]$Display, [int]$Max = 100) {
    @{ '@odata.type' = 'Microsoft.Dynamics.CRM.StringAttributeMetadata'; SchemaName = $Schema; MaxLength = $Max
       FormatName = @{ Value = 'Text' }; DisplayName = (New-Label $Display)
       Description = (New-Label 'IP spike (task 001), throwaway'); RequiredLevel = @{ Value = 'None' } }
}
function New-Cascade { @{ Assign = 'NoCascade'; Delete = 'RemoveLink'; Merge = 'NoCascade'; Reparent = 'NoCascade'; Share = 'NoCascade'; Unshare = 'NoCascade' } }
function New-OneToMany([string]$Schema, [string]$Referenced, [string]$Referencing, [string]$LookupSchema, [string]$LookupDisplay, [bool]$Hierarchical = $false) {
    @{ '@odata.type' = 'Microsoft.Dynamics.CRM.OneToManyRelationshipMetadata'; SchemaName = $Schema
       ReferencedEntity = $Referenced; ReferencedAttribute = "${Referenced}id"; ReferencingEntity = $Referencing
       IsHierarchical = $Hierarchical; CascadeConfiguration = (New-Cascade)
       Lookup = @{ '@odata.type' = 'Microsoft.Dynamics.CRM.LookupAttributeMetadata'; SchemaName = $LookupSchema
                   DisplayName = (New-Label $LookupDisplay); Description = (New-Label 'IP spike (task 001), throwaway')
                   RequiredLevel = @{ Value = 'None' } } }
}
function Write-Step([string]$State, [string]$Text) { Write-Host ("[{0,-7}] {1}" -f $State, $Text) }

# ── State ───────────────────────────────────────────────────────────────────────────────────────────────────
function Get-SpikeState {
    $s = [ordered]@{}
    $s.FamilyTable = Test-Dv "EntityDefinitions(LogicalName='$FamilyTable')?`$select=LogicalName"
    $s.RightTable = Test-Dv "EntityDefinitions(LogicalName='$RightTable')?`$select=LogicalName"
    $s.RelFamily = Test-Dv "RelationshipDefinitions(SchemaName='$RelFamily')?`$select=SchemaName"
    $s.RelParent = Test-Dv "RelationshipDefinitions(SchemaName='$RelParent')?`$select=SchemaName"
    $s.RelEvent = Test-Dv "RelationshipDefinitions(SchemaName='$RelEvent')?`$select=SchemaName"
    $s.EventLookupColumn = Test-Dv "EntityDefinitions(LogicalName='sprk_event')/Attributes(LogicalName='$EventLookup')?`$select=LogicalName"
    $s.KeyIdentity = $false; $s.KeyPrinted = $false; $s.RightForms = 0
    if ($s.RightTable) {
        $keys = @((Invoke-Dv GET "EntityDefinitions(LogicalName='$RightTable')/Keys?`$select=SchemaName,EntityKeyIndexStatus").value)
        $s.KeyIdentity = [bool]($keys | Where-Object { $_.SchemaName -eq $KeyIdentity })
        $s.KeyPrinted = [bool]($keys | Where-Object { $_.SchemaName -eq $KeyPrinted })
        $s.KeyStatus = ($keys | ForEach-Object { "$($_.SchemaName)=$($_.EntityKeyIndexStatus)" }) -join ', '
    }
    # A forms query names the table; Dataverse refuses it for a table that does not exist, so 0 then.
    $s.RightForms = if ($s.RightTable) { @((Invoke-Dv GET "systemforms?`$select=formid&`$filter=objecttypecode eq '$RightTable'").value).Count } else { 0 }
    $s.FamilyForms = if ($s.FamilyTable) { @((Invoke-Dv GET "systemforms?`$select=formid&`$filter=objecttypecode eq '$FamilyTable'").value).Count } else { 0 }
    $wr = @((Invoke-Dv GET "webresourceset?`$select=webresourceid,name&`$filter=name eq '$WebResourceName'").value)
    $s.WebResource = $wr.Count -gt 0
    $s.WebResourceId = if ($wr.Count) { $wr[0].webresourceid } else { $null }
    $s.EventTestRows = @((Invoke-Dv GET "sprk_events?`$select=sprk_eventid&`$filter=startswith(sprk_eventname,'$TestEventPrefix')").value).Count
    return $s
}
function Show-State($s) {
    foreach ($k in $s.Keys) { if ($k -ne 'WebResourceId') { Write-Host ("  {0,-18} {1}" -f $k, $s[$k]) } }
}

Write-Host "Environment : $EnvironmentUrl"
$mode = if ($Apply) { 'APPLY' } elseif ($Remove) { 'REMOVE' } elseif ($Verify) { 'VERIFY' } else { 'PLAN (no writes)' }
Write-Host "Mode        : $mode"
$state = Get-SpikeState
Write-Host 'Current state:'; Show-State $state

# ── PLAN / VERIFY ───────────────────────────────────────────────────────────────────────────────────────────
if (-not $Apply -and -not $Remove) {
    $present = @('FamilyTable', 'RightTable', 'RelFamily', 'RelParent', 'RelEvent', 'EventLookupColumn', 'KeyIdentity', 'KeyPrinted', 'WebResource') |
        Where-Object { $state[$_] }
    if ($state.RightForms -gt 0) { $present += 'RightForms' }
    if ($state.FamilyForms -gt 0) { $present += 'FamilyForms' }
    if ($state.EventTestRows -gt 0) { $present += 'EventTestRows' }
    if ($Verify) {
        if ($present.Count) { Write-Step 'PRESENT' ($present -join ', '); exit 1 }
        Write-Step 'ABSENT' 'no spike artefact remains in the environment'; exit 0
    }
    Write-Step 'PLAN' "would create: tables $FamilyTable, $RightTable; 4 choices; 3 relationships (one hierarchical, one on sprk_event); 2 keys; 1 web resource; rewrite the right's main form"
    exit 0
}

# ── REMOVE (owner order: sprk_event rows, sprk_event lookup, spike tables, web resource) ──────────────────────
if ($Remove) {
    $rows = @((Invoke-Dv GET "sprk_events?`$select=sprk_eventid,sprk_eventname&`$filter=startswith(sprk_eventname,'$TestEventPrefix')").value)
    foreach ($r in $rows) { Invoke-Dv DELETE "sprk_events($($r.sprk_eventid))" | Out-Null; Write-Step 'DELETED' "sprk_event row $($r.sprk_eventid) '$($r.sprk_eventname)'" }
    if ($state.RelEvent) { Invoke-Dv DELETE "RelationshipDefinitions(SchemaName='$RelEvent')" | Out-Null; Write-Step 'DELETED' "relationship $RelEvent (sprk_event.$EventLookup)" }
    if ($state.RightTable) { Invoke-Dv DELETE "EntityDefinitions(LogicalName='$RightTable')" | Out-Null; Write-Step 'DELETED' "table $RightTable (rows, keys, forms, $RelFamily, $RelParent)" }
    if ($state.FamilyTable) { Invoke-Dv DELETE "EntityDefinitions(LogicalName='$FamilyTable')" | Out-Null; Write-Step 'DELETED' "table $FamilyTable (rows, forms)" }
    if ($state.WebResource) { Invoke-Dv DELETE "webresourceset($($state.WebResourceId))" | Out-Null; Write-Step 'DELETED' "web resource $WebResourceName" }
    $after = Get-SpikeState
    Write-Host 'State after remove:'; Show-State $after
    $left = @('FamilyTable', 'RightTable', 'RelFamily', 'RelParent', 'RelEvent', 'EventLookupColumn', 'KeyIdentity', 'KeyPrinted', 'WebResource') | Where-Object { $after[$_] }
    if ($after.RightForms -or $after.FamilyForms -or $after.EventTestRows) { $left += 'forms/rows' }
    if ($left.Count) { Write-Step 'FAIL' "still present: $($left -join ', ')"; exit 1 }
    Write-Step 'OK' 'every spike artefact is gone'; exit 0
}

# ── APPLY ───────────────────────────────────────────────────────────────────────────────────────────────────
function New-Table([string]$Schema, [string]$Display, [string]$Plural) {
    @{ '@odata.type' = 'Microsoft.Dynamics.CRM.EntityMetadata'; SchemaName = $Schema
       DisplayName = (New-Label $Display); DisplayCollectionName = (New-Label $Plural)
       Description = (New-Label 'IP module Phase 0 spike (task 001). Throwaway: deleted after the report.')
       OwnershipType = 'UserOwned'; HasNotes = $false; HasActivities = $false; IsActivity = $false
       PrimaryNameAttribute = 'sprk_name'
       Attributes = @(@{ '@odata.type' = 'Microsoft.Dynamics.CRM.StringAttributeMetadata'; SchemaName = 'sprk_name'
                         IsPrimaryName = $true; MaxLength = 200; FormatName = @{ Value = 'Text' }
                         RequiredLevel = @{ Value = 'None' }; DisplayName = (New-Label 'Name') }) }
}

if (-not $state.FamilyTable) { Invoke-Dv POST 'EntityDefinitions' (New-Table $FamilyTable 'IP Spike Family' 'IP Spike Families') | Out-Null; Write-Step 'CREATED' "table $FamilyTable" }
else { Write-Step 'SKIP' "table $FamilyTable exists" }
if (-not $state.RightTable) { Invoke-Dv POST 'EntityDefinitions' (New-Table $RightTable 'IP Spike Right' 'IP Spike Rights') | Out-Null; Write-Step 'CREATED' "table $RightTable" }
else { Write-Step 'SKIP' "table $RightTable exists" }

# A just-created table can be missing from the metadata cache for a few seconds (seen live 2026-12-07): retry the read.
$existing = $null
for ($try = 1; $try -le 12 -and $null -eq $existing; $try++) {
    try { $existing = @((Invoke-Dv GET "EntityDefinitions(LogicalName='$RightTable')/Attributes?`$select=LogicalName").value.LogicalName) }
    catch { if ($try -eq 12) { throw }; Start-Sleep -Seconds 5 }
}
$columns = @(
    (New-Picklist 'sprk_iptype' 'IP type' $IpTypes),
    (New-Text 'sprk_officecode' 'Office (ST.3)' 3),
    (New-Picklist 'sprk_filingtype' 'Filing type' ($FilingTypes | ForEach-Object { $p = $_ -split '\|'; "$($p[0])  $($p[1])" })),
    (New-Text 'sprk_applicationnumber' 'Application number (printed)' 50),
    (New-Text 'sprk_applicationnumbernorm' 'Application number (normalised)' 50),
    (New-Picklist 'sprk_entitysize' 'Entity size (US)' $EntitySizes),
    (New-Picklist 'sprk_markform' 'Mark form' $MarkForms),
    @{ '@odata.type' = 'Microsoft.Dynamics.CRM.IntegerAttributeMetadata'; SchemaName = 'sprk_designcount'; Format = 'None'
       MinValue = 0; MaxValue = 100; DisplayName = (New-Label 'Number of designs'); RequiredLevel = @{ Value = 'None' }
       Description = (New-Label 'IP spike (task 001), throwaway') }
)
foreach ($c in $columns) {
    if ($existing -contains $c.SchemaName) { Write-Step 'SKIP' "$RightTable.$($c.SchemaName) exists"; continue }
    Invoke-Dv POST "EntityDefinitions(LogicalName='$RightTable')/Attributes" $c | Out-Null
    Write-Step 'CREATED' "$RightTable.$($c.SchemaName)"
}

if (-not $state.RelFamily) { Invoke-Dv POST 'RelationshipDefinitions' (New-OneToMany $RelFamily $FamilyTable $RightTable 'sprk_regardingipspikefamily' 'Family') | Out-Null; Write-Step 'CREATED' "relationship $RelFamily" }
else { Write-Step 'SKIP' "relationship $RelFamily exists" }
if (-not $state.RelParent) { Invoke-Dv POST 'RelationshipDefinitions' (New-OneToMany $RelParent $RightTable $RightTable 'sprk_parentright' 'Parent right' $true) | Out-Null; Write-Step 'CREATED' "relationship $RelParent (hierarchical)" }
else { Write-Step 'SKIP' "relationship $RelParent exists" }
if (-not $state.RelEvent) { Invoke-Dv POST 'RelationshipDefinitions' (New-OneToMany $RelEvent $RightTable 'sprk_event' $EventLookup 'IP spike right (TEMPORARY)') | Out-Null; Write-Step 'CREATED' "relationship $RelEvent (TEMPORARY sprk_event.$EventLookup)" }
else { Write-Step 'SKIP' "relationship $RelEvent exists" }

$keyDefs = @(
    @{ Schema = $KeyIdentity; Label = 'Identity (office + normalised number + type)'; Attrs = @('sprk_officecode', 'sprk_applicationnumbernorm', 'sprk_iptype') },
    @{ Schema = $KeyPrinted; Label = 'Printed identity (negative control)'; Attrs = @('sprk_officecode', 'sprk_applicationnumber', 'sprk_iptype') }
)
$haveKeys = @((Invoke-Dv GET "EntityDefinitions(LogicalName='$RightTable')/Keys?`$select=SchemaName").value.SchemaName)
foreach ($k in $keyDefs) {
    if ($haveKeys -contains $k.Schema) { Write-Step 'SKIP' "key $($k.Schema) exists"; continue }
    Invoke-Dv POST "EntityDefinitions(LogicalName='$RightTable')/Keys" @{ SchemaName = $k.Schema; DisplayName = (New-Label $k.Label); KeyAttributes = $k.Attrs } | Out-Null
    Write-Step 'CREATED' "key $($k.Schema) ($($k.Attrs -join ' + '))"
}

# Web resource (form script, item d)
$content = [Convert]::ToBase64String([IO.File]::ReadAllBytes($WebResourceFile))
if (-not $state.WebResource) {
    Invoke-Dv POST 'webresourceset' @{ name = $WebResourceName; displayname = 'IP spike right form (task 001, throwaway)'; webresourcetype = 3; content = $content } | Out-Null
    Write-Step 'CREATED' "web resource $WebResourceName"
} else {
    Invoke-Dv PATCH "webresourceset($($state.WebResourceId))" @{ content = $content } | Out-Null
    Write-Step 'UPDATED' "web resource $WebResourceName content"
}
$wrId = (Invoke-Dv GET "webresourceset?`$select=webresourceid&`$filter=name eq '$WebResourceName'").value[0].webresourceid

# Main form: rewrite the auto-created main form with a general section + three type sections.
function Cell([string]$Field, [string]$Label, [string]$ClassId) {
    $g = [guid]::NewGuid()
    "<cell id=`"{$g}`" showlabel=`"true`" locklevel=`"0`"><labels><label description=`"$Label`" languagecode=`"1033`" /></labels><control id=`"$Field`" classid=`"$ClassId`" datafieldname=`"$Field`" /></cell>"
}
function Section([string]$Name, [string]$Label, [string[]]$Cells) {
    $rows = ($Cells | ForEach-Object { "<row>$_</row>" }) -join ''
    "<section name=`"$Name`" showlabel=`"true`" showbar=`"false`" locklevel=`"0`" id=`"{$([guid]::NewGuid())}`" IsUserDefined=`"1`" columns=`"1`"><labels><label description=`"$Label`" languagecode=`"1033`" /></labels><rows>$rows</rows></section>"
}
$txt = '{4273EDBD-AC1D-40d3-9FB2-095C621B552D}'; $lkp = '{270BD3DB-D9AF-4782-9025-509E298DEC0A}'
$pick = '{3EF39988-22BB-4f0b-BBBE-64B5A3748AEE}'; $int = '{C6D124CA-7EDA-4a60-AEA9-7FB8D318B68F}'
$sections = @(
    (Section 'sec_general' 'Right' @((Cell 'sprk_name' 'Name' $txt), (Cell 'sprk_regardingipspikefamily' 'Family' $lkp),
        (Cell 'sprk_iptype' 'IP type' $pick), (Cell 'sprk_officecode' 'Office' $txt), (Cell 'sprk_filingtype' 'Filing type' $pick),
        (Cell 'sprk_parentright' 'Parent right' $lkp), (Cell 'sprk_applicationnumber' 'Application number' $txt),
        (Cell 'sprk_applicationnumbernorm' 'Application number (normalised)' $txt))),
    (Section 'sec_us_patent' 'US patent facts' @((Cell 'sprk_entitysize' 'Entity size' $pick))),
    (Section 'sec_trademark' 'Trademark' @((Cell 'sprk_markform' 'Mark form' $pick))),
    (Section 'sec_design' 'Design' @((Cell 'sprk_designcount' 'Number of designs' $int)))
) -join ''
$formXml = @"
<form><tabs><tab name="tab_general" id="{$([guid]::NewGuid())}" IsUserDefined="1" locklevel="0" showlabel="true" expanded="true"><labels><label description="General" languagecode="1033" /></labels><columns><column width="100%"><sections>$sections</sections></column></columns></tab></tabs><events><event name="onload" application="false" active="false"><Handlers><Handler functionName="IpSpike.onLoad" libraryName="$WebResourceName" handlerUniqueId="{$([guid]::NewGuid())}" enabled="true" parameters="" passExecutionContext="true" /></Handlers></event></events><formLibraries><Library name="$WebResourceName" libraryUniqueId="{$([guid]::NewGuid())}" /></formLibraries></form>
"@
$mainForms = @((Invoke-Dv GET "systemforms?`$select=formid,name&`$filter=objecttypecode eq '$RightTable' and type eq 2").value)
if ($mainForms.Count -lt 1) { throw "No main form found for $RightTable." }
Invoke-Dv PATCH "systemforms($($mainForms[0].formid))" @{ formxml = $formXml; name = 'IP Spike Right (spike form)' } | Out-Null
Write-Step 'UPDATED' "main form $($mainForms[0].formid) of $RightTable (4 sections, onload IpSpike.onLoad)"

Invoke-Dv POST 'PublishXml' @{ ParameterXml = "<importexportxml><entities><entity>$FamilyTable</entity><entity>$RightTable</entity><entity>sprk_event</entity></entities><webresources><webresource>{$wrId}</webresource></webresources></importexportxml>" } | Out-Null
Write-Step 'DONE' 'published spike tables, sprk_event and the web resource'

# Keys are built asynchronously: wait until both are Active (or report Failed).
$deadline = (Get-Date).AddMinutes(10)
do {
    $ks = @((Invoke-Dv GET "EntityDefinitions(LogicalName='$RightTable')/Keys?`$select=SchemaName,EntityKeyIndexStatus").value)
    $pending = @($ks | Where-Object { $_.EntityKeyIndexStatus -notin 'Active', 'Failed' })
    if ($pending.Count) { Start-Sleep -Seconds 10 }
} while ($pending.Count -and (Get-Date) -lt $deadline)
foreach ($k in $ks) { Write-Step $(if ($k.EntityKeyIndexStatus -eq 'Active') { 'OK' } else { 'WARN' }) "key $($k.SchemaName) index status $($k.EntityKeyIndexStatus)" }
Write-Host 'State after apply:'; Show-State (Get-SpikeState)
