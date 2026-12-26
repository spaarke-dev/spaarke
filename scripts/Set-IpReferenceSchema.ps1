#!/usr/bin/env pwsh
#Requires -Version 7
<#
.SYNOPSIS
    Creates the three IP reference tables of spaarke-ip-module-r1 task 010 (FR-04, FR-06, NFR-08) in one Dataverse
    environment: sprk_ipfilingtype_ref, sprk_ipstage_ref and sprk_ipclosedreason_ref, with their columns, choices and
    alternate keys. Dry run by default; -Apply writes; -Verify checks. Idempotent: a second -Apply changes nothing.

.DESCRIPTION
    Design: projects/spaarke-ip-module-r1/design.md section 5.5.2 (filing-type columns) and 5.5.5 (stages, lifecycle,
    ST.27 state and stage, closed reasons; v0.4.2, Helios review R-03). Data-model docs:
    docs/data-model/sprk_ipfilingtype_ref.md and docs/data-model/sprk_ipstage_ref.md.

    What it creates (all OrganizationOwned reference tables, primary name column sprk_name):
      * four GLOBAL choices shared by every IP table, so the value sets cannot drift between tables:
        sprk_iptype, sprk_iplifecycle, sprk_ipst27state, sprk_ipst27stage;
      * sprk_ipfilingtype_ref   - Spaarke-maintained columns, FIRM-EDITABLE columns kept apart (firm name override, hidden
        flag, firm suffix override), content version and source note; alternate key on sprk_code;
      * sprk_ipstage_ref        - stage code and name, IP type, lifecycle, ST.27 state and stage, order, content version,
        source note;
      * sprk_ipclosedreason_ref - code and name, non-routine flag, ST.27 state, continued-in-later-filings flag, content
        version, source note; alternate key on sprk_code.

    What it never creates: a plugin, a plugin-backed Custom API (ADR-002: validation lives in the BFF write path), a column
    holding an annuity or renewal rule (FR-21; -Verify fails if one appears), or any seed row (tasks 016 and 017 seed; the
    seeds are then exported by scripts/seed-data/reference/Export-ReferenceData.ps1).

    Solution (ADR-027): every component is created under the -SolutionUniqueName header (default SpaarkeMaster, which must be
    UNMANAGED in the target environment; a managed solution is refused). The unpacked SpaarkeMaster source and its version are
    synchronised once, in task 046. Never commit a solution ZIP.

    Order of -Apply: (a) global choices, (b) tables, (c) columns, (d) alternate keys (waits for Active, because a Pending
    key does not yet refuse duplicates), (e) solution membership, (f) publish. An existing column of another type is
    reported FAIL and never altered. A just-created table can be missing from the metadata cache for a few seconds
    (Phase 0 spike finding): the reads retry.

    -Verify exits 1 and names each gap: a missing global choice, table, column (or a column of another type), a missing or
    not-Active alternate key, a component not in the solution, a choice that lacks an expected label, and any column whose
    name or label mentions annuity or renewal.

.PARAMETER EnvironmentUrl
    Dataverse environment URL. Default: https://spaarkedev1.crm.dynamics.com (dev). Another environment needs the owner's OK.

.PARAMETER SolutionUniqueName
    The unmanaged solution the components are created in. Default SpaarkeMaster.

.PARAMETER Apply
    Write mode. Without it (and without -Verify) the script is a dry run that never writes.

.PARAMETER Verify
    Read-only check with a pass/fail exit code. Cannot be combined with -Apply.

.EXAMPLE
    pwsh scripts/Set-IpReferenceSchema.ps1                 # dry run
    pwsh scripts/Set-IpReferenceSchema.ps1 -Apply
    pwsh scripts/Set-IpReferenceSchema.ps1 -Verify

.NOTES
    Project : spaarke-ip-module-r1, task 010. Auth: the operator's own az CLI identity (System Administrator). No secrets.
    Exit codes: 0 = done / dry run complete / VERIFY PASS; 1 = VERIFY FAIL or APPLY left a gap or an unexpected error.
#>

[CmdletBinding()]
param(
    [string]$EnvironmentUrl = 'https://spaarkedev1.crm.dynamics.com',
    [ValidatePattern('^[A-Za-z0-9_]+$')][string]$SolutionUniqueName = 'SpaarkeMaster',
    [switch]$Apply,
    [switch]$Verify
)

$ErrorActionPreference = 'Stop'
if ($Apply -and $Verify) { throw '-Apply and -Verify are separate modes; run -Apply first, then -Verify.' }
$EnvironmentUrl = $EnvironmentUrl.TrimEnd('/')
$Api = "$EnvironmentUrl/api/data/v9.2"
$IsDryRun = -not $Apply.IsPresent -and -not $Verify.IsPresent
$OptionBase = 659490000   # Spaarke publisher option-value prefix 65949

# ── The specification (single source for apply and verify) ───────────────────────────────────────────────────────
$GlobalChoices = @(
    @{ Name = 'sprk_iptype'; Display = 'IP type'; Labels = @('Patent', 'Utility model', 'Design', 'Trademark', 'SPC') },
    @{ Name = 'sprk_iplifecycle'; Display = 'IP lifecycle'; Labels = @('Planned', 'Pending', 'In force', 'Closed') },
    @{ Name = 'sprk_ipst27state'; Display = 'WIPO ST.27 state'; Labels = @('Active', 'Not active', 'Terminated', 'Unspecified') },
    @{ Name = 'sprk_ipst27stage'; Display = 'WIPO ST.27 stage'
       Labels = @('Filing', 'Examination', 'Pre-grant challenge', 'Grant', 'Post-grant challenge', 'Termination', 'Unspecified') }
)

# Column kinds: String (Max), Memo (Max), Pick (Global = name of a global choice, or Labels = local choice), Bool, Int.
$Tables = @(
    @{
        Name = 'sprk_ipfilingtype_ref'; Display = 'IP Filing Type'; Plural = 'IP Filing Types'
        Description = 'One filing type a user can choose for an IP right (design 5.5.2). Spaarke-maintained reference data; a firm may only rename, hide or change the suffix, in the firm columns.'
        Key = @{ Schema = 'sprk_ipfilingtype_code'; Display = 'Filing type code (unique)'; Attribute = 'sprk_code' }
        Columns = @(
            @{ N = 'sprk_code'; D = 'Code'; K = 'String'; Max = 50; Required = $true; Desc = 'Stable identity for rules, import and integration, e.g. US-PAT-CON. Alternate key.' },
            @{ N = 'sprk_iptype'; D = 'IP type'; K = 'Pick'; Global = 'sprk_iptype'; Required = $true; Desc = 'Patent, utility model, design, trademark or SPC.' },
            @{ N = 'sprk_officecodes'; D = 'Offices where valid'; K = 'Memo'; Max = 4000; Desc = 'Comma-separated WIPO ST.3 office codes (codes, never labels). Empty with treaty group None means any national office.' },
            @{ N = 'sprk_treatygroup'; D = 'Treaty group'; K = 'Pick'; Labels = @('Any PCT national office', 'Any EPC state', 'Any Madrid member', 'Any Hague member', 'Any EU member state', 'None'); Desc = 'Offices read from the office treaty flags; combined with the office list.' },
            @{ N = 'sprk_route'; D = 'Route'; K = 'Pick'; Labels = @('National', 'PCT international', 'PCT national phase', 'Regional', 'Regional phase of a PCT', 'Unitary', 'Validation', 'Madrid IR', 'Madrid designation', 'Hague IR', 'Hague designation', 'EU-wide'); Desc = 'Hidden route code that broad rules read.' },
            @{ N = 'sprk_filingkind'; D = 'Filing kind'; K = 'Pick'; Labels = @('Original', 'Provisional', 'Continuation', 'CIP', 'Divisional', 'Reissue', 'Transformation', 'Conversion', 'Re-registration', 'Branch-off'); Desc = 'Hidden filing-kind code that broad rules read.' },
            @{ N = 'sprk_subtype'; D = 'Subtype'; K = 'Pick'; Labels = @('Utility', 'Plant', 'Design patent', 'Utility model', 'SPC'); Desc = 'Hidden subtype code.' },
            @{ N = 'sprk_parentrule'; D = 'Parent rule'; K = 'Pick'; Labels = @('None', 'Optional', 'Required'); Desc = 'Whether the right needs a procedural parent.' },
            @{ N = 'sprk_allowedparentcodes'; D = 'Allowed parent filing types'; K = 'Memo'; Max = 4000; Desc = 'Comma-separated filing-type codes the parent may have.' },
            @{ N = 'sprk_parentsameoffice'; D = 'Parent must be at the same office'; K = 'Bool'; Desc = 'Yes when the parent must sit at the same office.' },
            @{ N = 'sprk_requiredlinktypes'; D = 'Required link types'; K = 'Memo'; Max = 4000; Desc = 'Comma-separated link-type codes that must exist (seeded by task 017).' },
            @{ N = 'sprk_requiredfacts'; D = 'Required facts'; K = 'Memo'; Max = 4000; Desc = 'Comma-separated fact codes needed before the right can leave Planned.' },
            @{ N = 'sprk_expectedchildrows'; D = 'Expected child rows'; K = 'Pick'; Labels = @('None', 'Classes', 'Design items'); Desc = 'Child rows the form expects.' },
            @{ N = 'sprk_formsections'; D = 'Form sections'; K = 'Memo'; Max = 4000; Desc = 'Comma-separated names of the form sections to show.' },
            @{ N = 'sprk_numbersuffix'; D = 'Number suffix'; K = 'String'; Max = 10; Desc = 'Letter added to the right reference number, e.g. P, C, D. Spaarke-maintained; the firm value is in Firm suffix override.' },
            @{ N = 'sprk_identitydiscriminator'; D = 'Identity discriminator part'; K = 'String'; Max = 10; Desc = 'Fixed first part of the identity discriminator: UP on EP-PAT-UP, empty elsewhere. Spaarke-maintained, NOT firm-editable.' },
            @{ N = 'sprk_creatingactioncode'; D = 'Creating Action code'; K = 'String'; Max = 50; Desc = 'Rules engine catalog code of the Action raised when a right of this type gets its base date (task 062): ASSET.FILING.RECORDED or ASSET.NATIONAL_PHASE_ENTRY.RECORDED; NONE means this filing type creates no Action (EP-PAT-UP); a null or empty value is a missing value and fails closed, never the exemption. Spaarke-maintained, NOT firm-editable.' },
            @{ N = 'sprk_contentversion'; D = 'Content version'; K = 'String'; Max = 50; Desc = 'Version of the reference-data release that wrote the row (NFR-08).' },
            @{ N = 'sprk_sourcenote'; D = 'Source note'; K = 'Memo'; Max = 4000; Desc = 'Where the row content comes from (NFR-08).' },
            @{ N = 'sprk_firmnameoverride'; D = 'Firm name override'; K = 'String'; Max = 200; Desc = 'FIRM-EDITABLE. The firm display name; the Spaarke-maintained name is never overwritten.' },
            @{ N = 'sprk_ishidden'; D = 'Hidden'; K = 'Bool'; Desc = 'FIRM-EDITABLE. The firm hides the filing type from its pickers.' },
            @{ N = 'sprk_firmsuffixoverride'; D = 'Firm suffix override'; K = 'String'; Max = 10; Desc = 'FIRM-EDITABLE. The firm number suffix; the Spaarke-maintained suffix is never overwritten.' }
        )
    },
    @{
        Name = 'sprk_ipstage_ref'; Display = 'IP Stage'; Plural = 'IP Stages'
        Description = 'One stage of an IP right (design 5.5.5). Lifecycle is derived from the stage and never written directly.'
        Key = $null
        Columns = @(
            @{ N = 'sprk_code'; D = 'Code'; K = 'String'; Max = 50; Required = $true; Desc = 'Stable stage code, e.g. NATIONAL_PHASE. Not keyed: the same code may be seeded per IP type (task 017 decides).' },
            @{ N = 'sprk_iptype'; D = 'IP type'; K = 'Pick'; Global = 'sprk_iptype'; Required = $true; Desc = 'IP type the stage applies to.' },
            @{ N = 'sprk_lifecycle'; D = 'Lifecycle'; K = 'Pick'; Global = 'sprk_iplifecycle'; Required = $true; Desc = 'Planned, Pending, In force or Closed (also the rules engine volume bucket).' },
            @{ N = 'sprk_st27state'; D = 'ST.27 state'; K = 'Pick'; Global = 'sprk_ipst27state'; Desc = 'WIPO ST.27 state for office data exchange.' },
            @{ N = 'sprk_st27stage'; D = 'ST.27 stage'; K = 'Pick'; Global = 'sprk_ipst27stage'; Desc = 'WIPO ST.27 stage for office data exchange.' },
            @{ N = 'sprk_order'; D = 'Order'; K = 'Int'; Min = 0; Max = 10000; Desc = 'Display order within the lifecycle.' },
            @{ N = 'sprk_contentversion'; D = 'Content version'; K = 'String'; Max = 50; Desc = 'Version of the reference-data release that wrote the row (NFR-08).' },
            @{ N = 'sprk_sourcenote'; D = 'Source note'; K = 'Memo'; Max = 4000; Desc = 'Where the row content comes from (NFR-08).' }
        )
    },
    @{
        Name = 'sprk_ipclosedreason_ref'; Display = 'IP Closed Reason'; Plural = 'IP Closed Reasons'
        Description = 'One reason an IP right is closed (design 5.5.5, Helios review R-03). A non-routine close is a Decision.'
        Key = @{ Schema = 'sprk_ipclosedreason_code'; Display = 'Closed reason code (unique)'; Attribute = 'sprk_code' }
        Columns = @(
            @{ N = 'sprk_code'; D = 'Code'; K = 'String'; Max = 50; Required = $true; Desc = 'Stable identity, e.g. NATIONAL_PHASE_FILED. Alternate key.' },
            @{ N = 'sprk_nonroutine'; D = 'Non-routine'; K = 'Bool'; Desc = 'Yes when closing for this reason needs a Decision (an abandonment).' },
            @{ N = 'sprk_st27state'; D = 'ST.27 state'; K = 'Pick'; Global = 'sprk_ipst27state'; Desc = 'The ST.27 state of a Closed right with this reason.' },
            @{ N = 'sprk_continuedinlaterfilings'; D = 'Continued in later filings'; K = 'Bool'; Desc = 'Yes when the route was completed by later filings, so reports do not count it as a loss.' },
            @{ N = 'sprk_contentversion'; D = 'Content version'; K = 'String'; Max = 50; Desc = 'Version of the reference-data release that wrote the row (NFR-08).' },
            @{ N = 'sprk_sourcenote'; D = 'Source note'; K = 'Memo'; Max = 4000; Desc = 'Where the row content comes from (NFR-08).' }
        )
    }
)

# ── Auth + helpers ───────────────────────────────────────────────────────────────────────────────────────────────
$token = az account get-access-token --resource $EnvironmentUrl --query accessToken -o tsv 2>$null
if (-not $token) { throw "No Dataverse token for $EnvironmentUrl. Run 'az login' and retry." }
$headers = @{
    Authorization      = "Bearer $token"
    Accept             = 'application/json'
    'OData-MaxVersion' = '4.0'
    'OData-Version'    = '4.0'
    'Content-Type'     = 'application/json; charset=utf-8'
}
function Get-ErrorText($err) { "$($err.ErrorDetails.Message) $($err.Exception.Message)" }
function Invoke-DvGet([string]$Path) { Invoke-RestMethod -Uri "$Api/$Path" -Headers $headers -Method Get }
function Test-DvExists([string]$Path) {
    try { Invoke-RestMethod -Uri "$Api/$Path" -Headers $headers -Method Get | Out-Null; return $true }
    catch { if ([int]$_.Exception.Response.StatusCode -eq 404) { return $false }; throw }
}
# Every call through Invoke-DvWrite changes the environment; it is reached only on -Apply paths.
function Invoke-DvWrite([string]$Method, [string]$Path, $Body, [switch]$InSolution) {
    $h = $headers.Clone()
    if ($InSolution) { $h['MSCRM.SolutionUniqueName'] = $SolutionUniqueName }
    $json = if ($null -eq $Body) { $null } else { $Body | ConvertTo-Json -Depth 30 -Compress }
    # Dataverse runs one customization at a time per environment: another session's solution import or metadata write
    # makes this one refuse with 0x80071151. Wait and retry that one error (up to ~5 minutes); anything else throws.
    for ($try = 1; ; $try++) {
        try { return Invoke-RestMethod -Uri "$Api/$Path" -Headers $h -Method $Method -Body $json }
        catch {
            if ($try -ge 20 -or (Get-ErrorText $_) -notmatch '0x80071151') { throw }
            Write-Host "    another customization is running; retrying ($try/20)..."
            Start-Sleep -Seconds 15
        }
    }
}
# Metadata reads right after a metadata write can fail for a few seconds (0x80060888, seen in the Phase 0 spike): retry.
function Invoke-DvGetRetry([string]$Path) {
    for ($try = 1; ; $try++) {
        try { return Invoke-DvGet $Path }
        catch { if ($try -ge 12 -or (Get-ErrorText $_) -notmatch '0x80060888|does not exist') { throw }; Start-Sleep -Seconds 5 }
    }
}
function New-Label([string]$Text) {
    @{ '@odata.type' = 'Microsoft.Dynamics.CRM.Label'; LocalizedLabels = @(@{ '@odata.type' = 'Microsoft.Dynamics.CRM.LocalizedLabel'; Label = $Text; LanguageCode = 1033 }) }
}
function New-Options([string[]]$Labels) {
    $i = 0
    @($Labels | ForEach-Object { @{ Value = $OptionBase + $i; Label = (New-Label $_) }; $i++ })
}

$gaps = [System.Collections.Generic.List[string]]::new()
$metadataWritten = $false
function Report([string]$State, [string]$What) {
    $color = switch ($State) { 'OK' { 'Green' } 'MISSING' { 'Yellow' } 'WOULD' { 'Cyan' } 'DONE' { 'Green' } 'INFO' { 'Gray' } default { 'Red' } }
    Write-Host ("  {0,-8} {1}" -f $State, $What) -ForegroundColor $color
    if ($State -in 'MISSING', 'FAIL') { $gaps.Add($What) }
}

# The solution-membership decision is made one way for every schema script (SchemaScriptSolutionMembershipGuardTests).
. (Join-Path $PSScriptRoot 'common/DataverseSolutionMembership.ps1')

$org = (Invoke-DvGet 'organizations?$select=name').value[0].name
Write-Host "Environment : $EnvironmentUrl (org '$org')"
Write-Host ("Mode        : {0}" -f $(if ($Verify) { 'VERIFY (read-only)' } elseif ($IsDryRun) { 'DRY RUN (no writes)' } else { 'APPLY' }))
Write-Host "Solution    : $SolutionUniqueName"

$solution = @((Invoke-DvGet "solutions?`$select=solutionid,uniquename,ismanaged&`$filter=uniquename eq '$SolutionUniqueName'").value) | Select-Object -First 1
if (-not $solution) { throw "Solution '$SolutionUniqueName' not found in $EnvironmentUrl." }
if ($solution.ismanaged) { throw "Solution '$SolutionUniqueName' is MANAGED here: schema is authored in the unmanaged authoring environment (ADR-027)." }

# ── (a) Global choices ───────────────────────────────────────────────────────────────────────────────────────────
Write-Host "`n== Global choices"
foreach ($g in $GlobalChoices) {
    $path = "GlobalOptionSetDefinitions(Name='$($g.Name)')"
    $have = $null
    if (Test-DvExists "$path`?`$select=Name") { $have = Invoke-DvGet "$path/Microsoft.Dynamics.CRM.OptionSetMetadata?`$select=Name,MetadataId,Options" }
    if ($have) {
        $labels = @($have.Options | ForEach-Object { $_.Label.UserLocalizedLabel.Label })
        $missing = @($g.Labels | Where-Object { $labels -notcontains $_ })
        if ($missing.Count -eq 0) { Report 'OK' "choice $($g.Name) has all $($g.Labels.Count) labels" }
        else { Report 'FAIL' "choice $($g.Name) lacks label(s): $($missing -join ', ') (never altered by this script)" }
    }
    elseif ($Verify) { Report 'MISSING' "global choice $($g.Name)" }
    elseif ($IsDryRun) { Report 'WOULD' "create global choice $($g.Name): $($g.Labels -join ' | ')" }
    else {
        Invoke-DvWrite POST 'GlobalOptionSetDefinitions' @{
            '@odata.type' = 'Microsoft.Dynamics.CRM.OptionSetMetadata'; Name = $g.Name; DisplayName = (New-Label $g.Display)
            Description = (New-Label "IP module: $($g.Display)"); IsGlobal = $true; OptionSetType = 'Picklist'; Options = (New-Options $g.Labels)
        } -InSolution | Out-Null
        $metadataWritten = $true
        Report 'DONE' "created global choice $($g.Name)"
    }
}

# A choice column binds to a global choice by its MetadataId (the Name key is refused: "Guid should contain 32 digits").
$GlobalChoiceIds = @{}
function Get-GlobalChoiceId([string]$Name) {
    if (-not $GlobalChoiceIds.ContainsKey($Name)) {
        $GlobalChoiceIds[$Name] = (Invoke-DvGet "GlobalOptionSetDefinitions(Name='$Name')/Microsoft.Dynamics.CRM.OptionSetMetadata?`$select=MetadataId").MetadataId
    }
    $GlobalChoiceIds[$Name]
}
# ── column bodies ────────────────────────────────────────────────────────────────────────────────────────────────
function New-ColumnBody($t, $c) {
    $common = @{ SchemaName = $c.N; DisplayName = (New-Label $c.D); Description = (New-Label $c.Desc)
                 RequiredLevel = @{ Value = $(if ($c.Required) { 'ApplicationRequired' } else { 'None' }) } }
    switch ($c.K) {
        'String' { $common + @{ '@odata.type' = 'Microsoft.Dynamics.CRM.StringAttributeMetadata'; MaxLength = $c.Max; FormatName = @{ Value = 'Text' } } }
        'Memo' { $common + @{ '@odata.type' = 'Microsoft.Dynamics.CRM.MemoAttributeMetadata'; MaxLength = $c.Max; Format = 'TextArea' } }
        'Int' { $common + @{ '@odata.type' = 'Microsoft.Dynamics.CRM.IntegerAttributeMetadata'; Format = 'None'; MinValue = $c.Min; MaxValue = $c.Max } }
        'Bool' {
            $common + @{ '@odata.type' = 'Microsoft.Dynamics.CRM.BooleanAttributeMetadata'; DefaultValue = $false
                         OptionSet = @{ TrueOption = @{ Value = 1; Label = (New-Label 'Yes') }; FalseOption = @{ Value = 0; Label = (New-Label 'No') }; OptionSetType = 'Boolean' } }
        }
        'Pick' {
            if ($c.Global) { $common + @{ '@odata.type' = 'Microsoft.Dynamics.CRM.PicklistAttributeMetadata'; 'GlobalOptionSet@odata.bind' = "/GlobalOptionSetDefinitions($(Get-GlobalChoiceId $c.Global))" } }
            else { $common + @{ '@odata.type' = 'Microsoft.Dynamics.CRM.PicklistAttributeMetadata'
                                OptionSet = @{ '@odata.type' = 'Microsoft.Dynamics.CRM.OptionSetMetadata'; IsGlobal = $false; OptionSetType = 'Picklist'; Options = (New-Options $c.Labels) } } }
        }
    }
}
$AttributeTypeOf = @{ String = 'String'; Memo = 'Memo'; Int = 'Integer'; Bool = 'Boolean'; Pick = 'Picklist' }

# ── (b) tables, (c) columns, (d) alternate keys ──────────────────────────────────────────────────────────────────
$components = [System.Collections.Generic.List[hashtable]]::new()   # for (e)
foreach ($t in $Tables) {
    Write-Host "`n== $($t.Name)"
    $entityPath = "EntityDefinitions(LogicalName='$($t.Name)')"
    $entity = $null
    if (Test-DvExists "$entityPath`?`$select=LogicalName") { $entity = Invoke-DvGet "$entityPath`?`$select=MetadataId,LogicalName,OwnershipType,PrimaryNameAttribute" }

    if ($entity) {
        Report 'OK' "table exists ($($entity.OwnershipType), primary name $($entity.PrimaryNameAttribute))"
        if ($entity.OwnershipType -ne 'OrganizationOwned') { Report 'FAIL' "table is $($entity.OwnershipType), not OrganizationOwned (never altered)" }
    }
    elseif ($Verify) { Report 'MISSING' "table $($t.Name)" }
    elseif ($IsDryRun) { Report 'WOULD' "create table $($t.Name) (OrganizationOwned, primary name sprk_name)" }
    else {
        Invoke-DvWrite POST 'EntityDefinitions' @{
            '@odata.type' = 'Microsoft.Dynamics.CRM.EntityMetadata'; SchemaName = $t.Name
            DisplayName = (New-Label $t.Display); DisplayCollectionName = (New-Label $t.Plural); Description = (New-Label $t.Description)
            OwnershipType = 'OrganizationOwned'; HasNotes = $false; HasActivities = $false; IsActivity = $false
            PrimaryNameAttribute = 'sprk_name'
            Attributes = @(@{ '@odata.type' = 'Microsoft.Dynamics.CRM.StringAttributeMetadata'; SchemaName = 'sprk_name'; IsPrimaryName = $true
                              MaxLength = 200; FormatName = @{ Value = 'Text' }; RequiredLevel = @{ Value = 'ApplicationRequired' }
                              DisplayName = (New-Label 'Name'); Description = (New-Label 'Name shown to users.') })
        } -InSolution | Out-Null
        $metadataWritten = $true
        $entity = Invoke-DvGetRetry "$entityPath`?`$select=MetadataId,LogicalName,OwnershipType"
        Report 'DONE' "created table $($t.Name)"
    }

    # Columns (the primary name column is created with the table).
    $existing = @{}
    if ($entity) {
        foreach ($a in @((Invoke-DvGetRetry "$entityPath/Attributes?`$select=LogicalName,AttributeType,MetadataId").value)) { $existing[$a.LogicalName] = $a }
        if (-not $existing.ContainsKey('sprk_name')) { Report 'MISSING' "$($t.Name).sprk_name (primary name)" }
        else { $components.Add(@{ Id = $existing['sprk_name'].MetadataId; Type = 2; Label = "$($t.Name).sprk_name"; TableId = $entity.MetadataId; Table = $t.Name }) }
    }
    foreach ($c in $t.Columns) {
        $label = "$($t.Name).$($c.N)"
        $have = $existing[$c.N]
        if ($have) {
            if ($have.AttributeType -ne $AttributeTypeOf[$c.K]) { Report 'FAIL' "$label is $($have.AttributeType), expected $($AttributeTypeOf[$c.K]) (never altered)"; continue }
            # A choice must carry every expected label (a global one is checked above).
            if ($c.K -eq 'Pick' -and -not $c.Global) {
                $p = Invoke-DvGet "$entityPath/Attributes(LogicalName='$($c.N)')/Microsoft.Dynamics.CRM.PicklistAttributeMetadata?`$select=LogicalName&`$expand=OptionSet(`$select=Options)"
                $labels = @($p.OptionSet.Options | ForEach-Object { $_.Label.UserLocalizedLabel.Label })
                $missing = @($c.Labels | Where-Object { $labels -notcontains $_ })
                if ($missing.Count -gt 0) { Report 'FAIL' "$label lacks choice label(s): $($missing -join ', ') (never altered)"; continue }
            }
            Report 'OK' $label
            $components.Add(@{ Id = $have.MetadataId; Type = 2; Label = $label; TableId = $entity.MetadataId; Table = $t.Name })
        }
        elseif ($Verify) { Report 'MISSING' "column $label ($($c.K))" }
        elseif ($IsDryRun) { Report 'WOULD' "create column $label ($($c.K))" }
        else {
            try {
                Invoke-DvWrite POST "$entityPath/Attributes" (New-ColumnBody $t $c) -InSolution | Out-Null
                $metadataWritten = $true
                Report 'DONE' "created column $label ($($c.K))"
            }
            catch {
                # The attribute list can lag a few seconds behind a metadata write (seen live 2026-12-08): 0x80047013 means
                # the column is already there, so the create is skipped, not repeated. -Verify reads the settled state.
                if ((Get-ErrorText $_) -notmatch '0x80047013') { throw }
                Report 'OK' "$label (exists; the attribute list had not caught up)"
            }
        }
    }
    # FR-21 negative check: no column carries a renewal or annuity rule.
    if ($entity) {
        $labelled = @((Invoke-DvGetRetry "$entityPath/Attributes?`$select=LogicalName,DisplayName").value | Where-Object { $_.LogicalName -like 'sprk_*' })
        foreach ($a in $labelled) {
            $text = "$($a.LogicalName) $($a.DisplayName.UserLocalizedLabel.Label)"
            if ($text -match 'renew|annuit') { Report 'FAIL' "$($t.Name).$($a.LogicalName) mentions renewal or annuity: this module holds no such rule (FR-21)" }
        }
    }

    # Alternate key.
    if ($t.Key -and -not $entity -and $IsDryRun) { Report 'WOULD' "create alternate key $($t.Key.Schema) on $($t.Key.Attribute)" }
    if ($t.Key -and $entity) {
        $keys = @((Invoke-DvGetRetry "$entityPath/Keys?`$select=SchemaName,KeyAttributes,EntityKeyIndexStatus,MetadataId").value)
        $key = $keys | Where-Object { @($_.KeyAttributes) -join ',' -eq $t.Key.Attribute } | Select-Object -First 1
        if ($key) {
            if ($key.EntityKeyIndexStatus -eq 'Active') { Report 'OK' "alternate key $($key.SchemaName) on $($t.Key.Attribute) is Active" }
            else { Report 'FAIL' "alternate key $($key.SchemaName) index status is $($key.EntityKeyIndexStatus) (not Active)" }
            $components.Add(@{ Id = $key.MetadataId; Type = 14; Label = "key $($key.SchemaName)"; TableId = $entity.MetadataId; Table = $t.Name })
        }
        elseif ($Verify) { Report 'MISSING' "alternate key on $($t.Name)($($t.Key.Attribute))" }
        elseif ($IsDryRun) { Report 'WOULD' "create alternate key $($t.Key.Schema) on $($t.Key.Attribute)" }
        else {
            Invoke-DvWrite POST "$entityPath/Keys" @{ SchemaName = $t.Key.Schema; DisplayName = (New-Label $t.Key.Display); KeyAttributes = @($t.Key.Attribute) } -InSolution | Out-Null
            $metadataWritten = $true
            $status = $null
            for ($i = 1; $i -le 18; $i++) {
                Start-Sleep -Seconds 10
                $k = @((Invoke-DvGet "$entityPath/Keys?`$select=SchemaName,KeyAttributes,EntityKeyIndexStatus,MetadataId").value) | Where-Object { @($_.KeyAttributes) -join ',' -eq $t.Key.Attribute } | Select-Object -First 1
                $status = $k.EntityKeyIndexStatus
                if ($status -in 'Active', 'Failed') { break }
                Write-Host "    waiting for the $($t.Key.Schema) index ($status, $i/18)..."
            }
            if ($status -eq 'Active') { Report 'DONE' "created $($t.Key.Schema) (Active)"; $components.Add(@{ Id = $k.MetadataId; Type = 14; Label = "key $($t.Key.Schema)"; TableId = $entity.MetadataId; Table = $t.Name }) }
            else { Report 'FAIL' "created $($t.Key.Schema) but its index is $status; re-run -Verify" }
        }
    }
}

# ── (e) Solution membership (decided through the shared helper) ──────────────────────────────────────────────────
Write-Host "`n== Solution $SolutionUniqueName"
$membership = Get-DvSolutionMembership -Api $Api -Headers $headers -SolutionId $solution.solutionid
foreach ($t in $Tables) {
    $e = $null
    if (Test-DvExists "EntityDefinitions(LogicalName='$($t.Name)')?`$select=LogicalName") { $e = Invoke-DvGet "EntityDefinitions(LogicalName='$($t.Name)')?`$select=MetadataId" }
    if ($e) { $components.Add(@{ Id = $e.MetadataId; Type = 1; Label = "table $($t.Name)"; TableId = $null; Table = $t.Name }) }
}
foreach ($g in $GlobalChoices) {
    if (Test-DvExists "GlobalOptionSetDefinitions(Name='$($g.Name)')?`$select=Name") {
        $o = Invoke-DvGet "GlobalOptionSetDefinitions(Name='$($g.Name)')/Microsoft.Dynamics.CRM.OptionSetMetadata?`$select=MetadataId"
        $components.Add(@{ Id = $o.MetadataId; Type = 9; Label = "global choice $($g.Name)"; TableId = $null; Table = $null })
    }
}
foreach ($c in $components) {
    $how = Test-DvInSolution -Membership $membership -ComponentId $c.Id -TableMetadataId $c.TableId
    if ($how -eq 'Direct') { Report 'OK' "$($c.Label) in $SolutionUniqueName"; continue }
    if ($how -eq 'ViaTable') { Report 'OK' "$($c.Label) in $SolutionUniqueName (its table includes subcomponents)"; continue }
    if ($Verify) { Report 'MISSING' "$($c.Label) in $SolutionUniqueName"; continue }
    if ($IsDryRun) { Report 'WOULD' "add $($c.Label) to $SolutionUniqueName"; continue }
    Invoke-DvWrite POST 'AddSolutionComponent' @{ ComponentId = $c.Id; ComponentType = $c.Type; SolutionUniqueName = $SolutionUniqueName; AddRequiredComponents = $false } | Out-Null
    $metadataWritten = $true
    Report 'DONE' "added $($c.Label) to $SolutionUniqueName"
}

# ── (f) Publish, only after a metadata write ─────────────────────────────────────────────────────────────────────
if ($Apply -and $metadataWritten) {
    $entities = ($Tables | ForEach-Object { "<entity>$($_.Name)</entity>" }) -join ''
    Invoke-DvWrite POST 'PublishXml' @{ ParameterXml = "<importexportxml><entities>$entities</entities></importexportxml>" } | Out-Null
    Write-Host "`nPublished the three IP reference tables." -ForegroundColor Green
}

if ($Verify) {
    if ($gaps.Count -eq 0) { Write-Host "`nVERIFY PASS: the IP reference schema is complete." -ForegroundColor Green; exit 0 }
    Write-Host "`nVERIFY FAIL ($($gaps.Count)):" -ForegroundColor Red
    $gaps | ForEach-Object { Write-Host "  - $_" -ForegroundColor Red }
    exit 1
}
if ($gaps.Count -gt 0) {
    Write-Host "`n$($gaps.Count) problem(s) above need attention." -ForegroundColor Red
    exit 1
}
