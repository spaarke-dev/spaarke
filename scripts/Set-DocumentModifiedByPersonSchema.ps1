#!/usr/bin/env pwsh
<#
.SYNOPSIS
    Adds the server-stamped "Modified By (Person)" column -- sprk_modifiedbyperson, a lookup to systemuser -- to sprk_document
    ONLY, so document search can show a PERSON as "Modified by" (owner decision 2026-12-07; GitHub #3677). Dry run by default;
    -Apply writes; -Verify checks. Idempotent. In the pattern of scripts/Set-ChildRecordCreatorPersonSchema.ps1, minus the
    field security: this column is deliberately NOT field-secured (see below).

.DESCRIPTION
    WHY. The BFF writes sprk_document app-only, so a document's `modifiedby` is usually the BFF application user ("Spaarke BFF
    Application"), never the person who changed the document. #3677's first fix filled "Created by" from sprk_createdbyperson but
    could not name a modifier. The BFF now stamps sprk_modifiedbyperson with the calling person (the resolved systemuserid) on the
    changes a person makes through it:
      - a document create on a person's behalf,
      - the document PUT route (rename / refile / metadata edit),
      - a file attach (POST /documents/{id}/file),
      - a Compose save of an existing document,
      - an Office save (new document follow-up and a new file version),
      - a check-in (the person who checked the document back in).
    Writers that act for nobody (background jobs: RAG indexing, inbound mail) never stamp it.

    The search reads, in ONE round trip (a left-outer link on modifiedby that returns the user's applicationid and accessmode):
      (a) the modifiedby user's name when that user is a person (no applicationid, and an access mode that is not Support User
          or Non-interactive) -- a person's own form or client edit is the latest change;
      (b) otherwise the name in sprk_modifiedbyperson;
      (c) otherwise nothing. The application user is never shown as who modified a document.
    A caller who is not an internal user gets neither the creator's nor the modifier's name (SemanticSearchAuthorizationFilter).

    NOT FIELD-SECURED. Unlike sprk_createdbyperson (which an access rule reads, so it is locked to the BFF), this column is
    INFORMATIONAL: nothing decides access from it, it is only displayed. So this script creates no field security profile and
    secures nothing. -Verify FAILs if the column IS secured: a secured column is hidden from every user without a profile, and the
    BFF's own write would be refused. Reported, never changed.

    The script provisions, in order:
      (a) COLUMN    sprk_modifiedbyperson (schema sprk_ModifiedByPerson, navigation property sprk_ModifiedByPerson) on sprk_document:
                    a lookup to systemuser through a 1:N relationship sprk_systemuser_sprk_document_modifiedbyperson whose cascade is
                    NoCascade for Assign/Share/Unshare/Reparent/Merge and RemoveLink for Delete (a user is never deleted, only
                    disabled -- and nothing about the user may move the document).
      (b) SOLUTION  the lookup and its relationship are in -SolutionUniqueName (SpaarkeCore). A column or relationship counts as
                    included when sprk_document is in the solution with rootcomponentbehavior = 0 ("include subcomponents")
                    (scripts/common/DataverseSolutionMembership.ps1).
      (c) PUBLISH   sprk_document.

    INFORMATIONAL (never written): how many existing documents have no sprk_modifiedbyperson. Those rows predate the column;
    there is nobody to backfill, so their "Modified by" shows the modifiedby user's name only when that user is a person, else
    nothing (known limit).

    DEPLOY ORDER -- either order is safe. A BFF build carrying this change reads sprk_modifiedbyperson in the document search
    queries and writes it on stamped document changes. Where the column does not exist yet, Dataverse refuses those; the BFF then
    repeats each one without the column and remembers "absent" for 10 minutes (DocumentModifierPersonAvailability), so searches
    and saves keep working and "Modified by" stays empty until this script has run. Run it -- and see -Verify exit 0 -- in every
    environment that gets such a BFF.

.PARAMETER EnvironmentUrl
    e.g. https://spaarkedev1.crm.dynamics.com

.PARAMETER SolutionUniqueName
    The unmanaged solution that carries the components. Default SpaarkeCore.

.PARAMETER Apply
    Write mode. Without it the script never writes.

.PARAMETER Verify
    Read-only check with a pass/fail exit code (1 names each gap). Cannot be combined with -Apply.

.EXAMPLE
    .\Set-DocumentModifiedByPersonSchema.ps1 -EnvironmentUrl https://spaarkedev1.crm.dynamics.com
    Dry run: every step's present / missing state; zero writes.

.EXAMPLE
    .\Set-DocumentModifiedByPersonSchema.ps1 -EnvironmentUrl https://spaarkedev1.crm.dynamics.com -Apply

.EXAMPLE
    .\Set-DocumentModifiedByPersonSchema.ps1 -EnvironmentUrl https://spaarkedev1.crm.dynamics.com -Verify

.NOTES
    GitHub #3677 ("Modified by" half). Code: src/server/shared/Spaarke.Dataverse/DocumentModifierPersonColumn.cs (the column name,
    navigation property and target) and DataverseServiceClientImpl.AddModifierLink (the read). Data model:
    docs/data-model/sprk_document-modified-by-person.md. Auth: the operator's own az CLI identity (System Administrator in the
    environment). No secrets.
#>

[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$EnvironmentUrl,
    [string]$SolutionUniqueName = 'SpaarkeCore',
    [switch]$Apply,
    [switch]$Verify
)

$ErrorActionPreference = 'Stop'
$EnvironmentUrl = $EnvironmentUrl.TrimEnd('/')
if ($Apply -and $Verify) { throw '-Apply and -Verify are separate modes; run -Apply first, then -Verify.' }
$Api = "$EnvironmentUrl/api/data/v9.2"

# -- Constants (the BFF uses these exact names: DocumentModifierPersonColumn) --------------------------------------------
$Table = 'sprk_document'
$Column = 'sprk_modifiedbyperson'
$ColumnSchemaName = 'sprk_ModifiedByPerson'
$NavigationProperty = 'sprk_ModifiedByPerson'
$TargetEntity = 'systemuser'
# Informational column: nothing decides access from it, so it is NOT field-secured (see .DESCRIPTION).
$ExpectedCascade = [ordered]@{ Assign = 'NoCascade'; Share = 'NoCascade'; Unshare = 'NoCascade'; Reparent = 'NoCascade'; Merge = 'NoCascade'; Delete = 'RemoveLink' }
function RelationshipSchemaName() { "sprk_systemuser_$($Table)_modifiedbyperson" }
# The relationship's name depends on how the lookup was made: this script creates the canonical name above; a lookup an owner adds
# in the maker is named `{table}_ModifiedByPerson_systemuser`. Both are the same relationship, so neither is "created another way".
function Get-ModifierPersonRelationshipNames() { @((RelationshipSchemaName), "$($Table)_ModifiedByPerson_systemuser") }
# Reads each accepted name through $Read (a scriptblock taking the schema name, answering the relationship or $null) and returns the
# first that exists; $null when none does (a name this script does not know: that stays a FAIL for a hand check).
function Find-ModifierPersonRelationship([scriptblock]$Read) {
    foreach ($name in (Get-ModifierPersonRelationshipNames)) {
        $found = & $Read $name
        if ($found) { return $found }
    }
    return $null
}

# -- Auth + helpers --------------------------------------------------------------------------------------------------------
$token = az account get-access-token --resource $EnvironmentUrl --query accessToken -o tsv 2>$null
if (-not $token) { throw "No Dataverse token for $EnvironmentUrl. Run 'az login' and retry." }
$headers = @{
    Authorization      = "Bearer $token"
    Accept             = 'application/json'
    'OData-MaxVersion' = '4.0'
    'OData-Version'    = '4.0'
    'Content-Type'     = 'application/json; charset=utf-8'
    # #2833: strongly consistent reads - attribute metadata is cached per server; a plain read can be stale.
    Consistency        = 'Strong'
}
function Invoke-DvGet([string]$Path) { Invoke-RestMethod -Uri "$Api/$Path" -Headers $headers -Method Get }
# Counts every row a query matches, following @odata.nextLink past Dataverse's 5,000-row page.
function Measure-DvRows([string]$Path) {
    $h = $headers.Clone(); $h['Prefer'] = 'odata.maxpagesize=5000'
    $count = 0; $next = "$Api/$Path"
    while ($next) {
        $page = Invoke-RestMethod -Uri $next -Headers $h -Method Get
        $count += @($page.value).Count
        $next = $page.'@odata.nextLink'
    }
    $count
}
function Invoke-DvWrite([string]$Method, [string]$Path, $Body, [hashtable]$Extra = @{}) {
    $h = $headers.Clone(); foreach ($k in $Extra.Keys) { $h[$k] = $Extra[$k] }
    $json = if ($null -eq $Body) { $null } else { $Body | ConvertTo-Json -Depth 20 -Compress }
    Invoke-RestMethod -Uri "$Api/$Path" -Headers $h -Method $Method -Body $json
}
function Try-DvGet([string]$Path) { try { Invoke-DvGet $Path } catch { $null } }
# Metadata writes propagate asynchronously: poll a read until it answers, or give up loudly -- never treat "not visible yet" as "absent".
function Wait-DvRead([string]$Path, [string]$What, [int]$Attempts = 12, [int]$DelaySeconds = 10) {
    for ($i = 1; $i -le $Attempts; $i++) {
        $r = Try-DvGet $Path
        if ($r) { return $r }
        Write-Host "    waiting for $What to become readable ($i/$Attempts)..."
        Start-Sleep -Seconds $DelaySeconds
    }
    throw "$What was created but is still not readable after $($Attempts * $DelaySeconds)s; re-run the script (it is idempotent)."
}
function New-Label([string]$Text) {
    @{ '@odata.type' = 'Microsoft.Dynamics.CRM.Label'; LocalizedLabels = @(@{ '@odata.type' = 'Microsoft.Dynamics.CRM.LocalizedLabel'; Label = $Text; LanguageCode = 1033 }) }
}

$IsDryRun = -not $Apply.IsPresent
. (Join-Path $PSScriptRoot 'common/DataverseSolutionMembership.ps1')
$gaps = [System.Collections.Generic.List[string]]::new()
function Report([string]$State, [string]$What) {
    $color = switch ($State) { 'OK' { 'Green' } 'MISSING' { 'Yellow' } 'WOULD' { 'Cyan' } 'DONE' { 'Green' } 'INFO' { 'Gray' } default { 'Red' } }
    Write-Host ("  {0,-8} {1}" -f $State, $What) -ForegroundColor $color
    if ($State -in 'MISSING', 'FAIL') { $gaps.Add($What) }
}

$org = (Invoke-DvGet 'organizations?$select=name').value[0].name
Write-Host "Environment : $EnvironmentUrl (org '$org')"
Write-Host ("Mode        : {0}" -f $(if ($Verify) { 'VERIFY (read-only)' } elseif ($IsDryRun) { 'DRY RUN (no writes)' } else { 'APPLY' }))
Write-Host "Solution    : $SolutionUniqueName"
Write-Host "Table       : $Table (the column is informational: NOT field-secured)"

# -- (a) COLUMN ------------------------------------------------------------------------------------------------------------
Write-Host "`n(a) $Column on $Table"
$attrPath = "EntityDefinitions(LogicalName='$Table')/Attributes(LogicalName='$Column')/Microsoft.Dynamics.CRM.LookupAttributeMetadata?`$select=LogicalName,Targets,IsSecured,MetadataId"
$attr = Try-DvGet $attrPath
if ($attr) {
    $targets = @($attr.Targets)
    if ($targets.Count -eq 1 -and $targets[0] -eq $TargetEntity) { Report 'OK' "$Table.$Column (lookup -> $TargetEntity)" }
    else { Report 'FAIL' "$Table.$Column exists but targets [$($targets -join ', ')] -- expected exactly $TargetEntity" }
    # Informational column: it must NOT be secured. A secured column is hidden from every user without a profile and the BFF's own
    # write would be refused. Reported in every mode, never changed here.
    if ($attr.IsSecured -eq $true) { Report 'FAIL' "$Table.$Column is field-secured -- it is informational and must not be: users without a field security profile would not see it, and the BFF's write would be refused; turn field security off by hand" }
    else { Report 'OK' "$Table.$Column is not field-secured (informational: nothing decides access from it)" }
} elseif ($Verify) { Report 'MISSING' "$Table.$Column" }
elseif ($IsDryRun) { Report 'WOULD' "create $Table.$Column (lookup -> $TargetEntity, relationship $(RelationshipSchemaName))" }
else {
    Invoke-DvWrite POST 'RelationshipDefinitions' @{
        '@odata.type'        = 'Microsoft.Dynamics.CRM.OneToManyRelationshipMetadata'
        SchemaName           = (RelationshipSchemaName)
        ReferencedEntity     = $TargetEntity
        ReferencingEntity    = $Table
        ReferencingEntityNavigationPropertyName = $NavigationProperty
        CascadeConfiguration = @{ Assign = 'NoCascade'; Delete = 'RemoveLink'; Merge = 'NoCascade'; Reparent = 'NoCascade'; Share = 'NoCascade'; Unshare = 'NoCascade' }
        AssociatedMenuConfiguration = @{ Behavior = 'DoNotDisplay'; Group = 'Details'; Order = 10000 }
        Lookup               = @{
            '@odata.type' = 'Microsoft.Dynamics.CRM.LookupAttributeMetadata'
            SchemaName    = $ColumnSchemaName
            DisplayName   = (New-Label 'Modified By (Person)')
            Description   = (New-Label 'The PERSON who last changed this document through the BFF. modifiedby is usually the BFF application user (the BFF writes app-only), so this column records the person for document search "Modified by". Stamped by the BFF; informational only (not field-secured; nothing decides access from it). GitHub #3677.')
            RequiredLevel = @{ Value = 'None' }
        }
    } @{ 'MSCRM.SolutionUniqueName' = $SolutionUniqueName } | Out-Null
    Report 'DONE' "created $Table.$Column"
    $attr = Wait-DvRead $attrPath "$Table.$Column metadata"
    Wait-DvRead "$( (Invoke-DvGet "EntityDefinitions(LogicalName='$Table')?`$select=EntitySetName").EntitySetName )?`$select=_$($Column)_value&`$top=1" "$Table.$Column in data queries" | Out-Null
}

# The relationship's cascade and navigation property: nothing about the USER may move, share or reparent the document, and a Web API
# write (check-in) binds the name the BFF uses.
$readRel = { param($name) Try-DvGet "RelationshipDefinitions(SchemaName='$name')/Microsoft.Dynamics.CRM.OneToManyRelationshipMetadata?`$select=SchemaName,ReferencedEntity,ReferencingEntity,ReferencingAttribute,ReferencingEntityNavigationPropertyName,CascadeConfiguration,MetadataId" }
$rel = Find-ModifierPersonRelationship $readRel
# Relationship metadata is read through a cache: right after the create it can still answer 404 although the relationship exists.
# Poll for up to 2 minutes before reporting it missing.
for ($try = 1; -not $rel -and $attr -and $try -le 24; $try++) {
    Start-Sleep -Seconds 5
    $rel = Find-ModifierPersonRelationship $readRel
}
if ($rel) {
    $relName = $rel.SchemaName
    $bad = @($ExpectedCascade.Keys | Where-Object { $rel.CascadeConfiguration.$_ -ne $ExpectedCascade[$_] } |
        ForEach-Object { "$_=$($rel.CascadeConfiguration.$_) (expected $($ExpectedCascade[$_]))" })
    if ($rel.ReferencingAttribute -ne $Column) { Report 'FAIL' "$relName references $($rel.ReferencingAttribute), not $Column" }
    elseif ($rel.ReferencingEntityNavigationPropertyName -ne $NavigationProperty) { Report 'FAIL' "$relName navigation property is $($rel.ReferencingEntityNavigationPropertyName), not $NavigationProperty -- the BFF's Web API binds would be refused" }
    elseif ($bad.Count -gt 0) { Report 'FAIL' "$relName cascade: $($bad -join '; ')" }
    else { Report 'OK' "$relName (navigation $NavigationProperty; no Assign/Share cascade; Delete RemoveLink)" }
} elseif ($attr) { Report 'FAIL' "$Table.$Column exists but none of its relationships ($((Get-ModifierPersonRelationshipNames) -join ', ')) was found -- it was created another way; check its cascade and navigation property by hand" }
elseif ($Verify) { Report 'MISSING' "relationship $(RelationshipSchemaName)" }

# -- (b) SOLUTION ----------------------------------------------------------------------------------------------------------
Write-Host "`n(b) Solution components"
$solution = @((Invoke-DvGet "solutions?`$select=solutionid,uniquename&`$filter=uniquename eq '$SolutionUniqueName'").value) | Select-Object -First 1
if (-not $solution) { Report 'FAIL' "solution '$SolutionUniqueName' not found" }
else {
    # Paged, and a table in the solution with rootcomponentbehavior = 0 ("include subcomponents") carries its columns and
    # relationships implicitly (scripts/common/DataverseSolutionMembership.ps1).
    $membership = Get-DvSolutionMembership -Api $Api -Headers $headers -SolutionId $solution.solutionid
    $tableId = (Invoke-DvGet "EntityDefinitions(LogicalName='$Table')?`$select=MetadataId").MetadataId
    $components = [System.Collections.Generic.List[object]]::new()
    if ($attr) { $components.Add(@{ Id = $attr.MetadataId; Type = 2; Label = "$Table.$Column"; TableId = $tableId }) }
    if ($rel) { $components.Add(@{ Id = $rel.MetadataId; Type = 10; Label = "relationship $($rel.SchemaName)"; TableId = $tableId }) }
    foreach ($c in $components) {
        $how = Test-DvInSolution -Membership $membership -ComponentId $c.Id -TableMetadataId $c['TableId']
        if ($how -eq 'Direct') { Report 'OK' "$($c.Label) in $SolutionUniqueName"; continue }
        if ($how -eq 'ViaTable') { Report 'OK' "$($c.Label) in $SolutionUniqueName (its table includes subcomponents)"; continue }
        if ($Verify) { Report 'MISSING' "$($c.Label) in $SolutionUniqueName"; continue }
        if ($IsDryRun) { Report 'WOULD' "add $($c.Label) to $SolutionUniqueName"; continue }
        Invoke-DvWrite POST 'AddSolutionComponent' @{ ComponentId = $c.Id; ComponentType = $c.Type; SolutionUniqueName = $SolutionUniqueName; AddRequiredComponents = $false } | Out-Null
        Report 'DONE' "added $($c.Label) to $SolutionUniqueName"
    }
}

# -- (c) PUBLISH -----------------------------------------------------------------------------------------------------------
if ($Apply) {
    # (only when the table has the column: publishing is skipped if the create did not complete)
    if ($attr) {
        Invoke-DvWrite POST 'PublishXml' @{ ParameterXml = "<importexportxml><entities><entity>$Table</entity></entities></importexportxml>" } | Out-Null
        Write-Host "`nPublished $Table." -ForegroundColor Green
    }
}

# -- INFORMATIONAL: documents the column cannot help (never written) -------------------------------------------------------
# AFTER the publish, and never fatal: it pages every document, so on a large table it can be slow or throttled, and a failure here
# must not leave an -Apply that already created the column unpublished. A warning is all it is.
Write-Host "`nInformational: documents with no modifier person recorded"
try {
    if ($attr) {
        $set = (Invoke-DvGet "EntityDefinitions(LogicalName='$Table')?`$select=EntitySetName").EntitySetName
        $count = Measure-DvRows "$set`?`$select=$($Table)id&`$filter=_$($Column)_value eq null"
        Report 'INFO' "$Table : $count document(s) with no $Column (modified before the column existed, or only ever changed by the BFF acting for nobody; their 'Modified by' shows the modifiedby user only when that user is a person)"
    } else { Report 'INFO' "$Table.$Column does not exist yet" }
} catch {
    Write-Warning "Could not count the documents with no $Column (informational only; nothing was changed by it): $($_.Exception.Message)"
}

if ($Apply) {
    if ($gaps.Count -gt 0) {
        Write-Host "`nAPPLY INCOMPLETE ($($gaps.Count)) -- not everything could be put in place:" -ForegroundColor Red
        $gaps | ForEach-Object { Write-Host "  - $_" -ForegroundColor Red }
        exit 1
    }
}

if ($Verify) {
    if ($gaps.Count -eq 0) { Write-Host "`nVERIFY PASS: sprk_modifiedbyperson is in place on sprk_document (informational; not field-secured)." -ForegroundColor Green; exit 0 }
    Write-Host "`nVERIFY FAIL ($($gaps.Count)):" -ForegroundColor Red
    $gaps | ForEach-Object { Write-Host "  - $_" -ForegroundColor Red }
    exit 1
}
if ($IsDryRun) {
    Write-Host "`nDRY RUN complete -- nothing was written. Re-run with -Apply." -ForegroundColor Cyan
    # A FAIL in a dry run (e.g. a column that is field-secured) is the same gap -Apply would end on: exit 1.
    if ($gaps.Count -gt 0) {
        Write-Host "`nDRY RUN found $($gaps.Count) problem(s) that -Apply cannot fix by itself:" -ForegroundColor Red
        $gaps | ForEach-Object { Write-Host "  - $_" -ForegroundColor Red }
        exit 1
    }
}
