<#
.SYNOPSIS
    Creates sprk_iprightlink and sprk_iplinktype_ref (spaarke-ip-module-r1 task 013: FR-05, FR-11, NFR-08): the link row between
    two rights (or from a right to a filing outside the system) and the link-type reference table. DRY RUN by default;
    -Apply writes; -Verify checks (read-only, exit 0 / 1); -Probe writes and then deletes a few test rows to prove the table.

.DESCRIPTION
    Design: projects/spaarke-ip-module-r1/design.md 5.2 (link row), 6.1-6.3 (links; the type is data, not code), and
    notes/ip-fact-contract-v1.md 1.10 (what the rules engine reads from a link). Data-model docs: docs/data-model/sprk_iprightlink.md
    and docs/data-model/sprk_iplinktype_ref.md. Additive and idempotent: every item is check-then-create; a second -Apply reports
    everything as skipped and writes nothing (no publish either). A conflicting existing item stops the run with exit 2.

    Tables
      sprk_iprightlink     (UserOwned; audit enabled) from right (required), to right (optional), link type (required), the
                           outside target (office, number as printed, number normalised, date), claimed (yes / no), the family
                           stamp sprk_regardingipfamily, and the onboarding landing columns with the source alternate key.
                           A link is a row, never a second hierarchical relationship on sprk_ipright: both right lookups are
                           plain lookups, and -Verify fails if sprk_ipright has anything but its one hierarchical self-relationship.
      sprk_iplinktype_ref  (OrganizationOwned reference data) code (alternate key), name, the four flags the rules engine reads
                           (affects term, affects filing deadline, inherits dates from parent, renewal handled at parent), the
                           applicable right types (multi-select bound to the GLOBAL choice sprk_iptype of task 010), content
                           version and source note. Seeded by task 017, not here.
    Choices: the applicable right types column binds to the task 010 global choice sprk_iptype; this script defines no local
    copy of that value set and creates no global choice.

    What it never creates: a plugin, a plugin-backed Custom API (ADR-002: link rules are BFF validators, task 025), a column
    holding an annuity or renewal RULE (FR-21; the link-type flag sprk_renewalhandledatparent is a yes/no and is the only
    renewal-named column allowed), a second hierarchical relationship, or a solution ZIP.

    The onboarding lookup sprk_importbatchid (-> sprk_importbatch) is added to sprk_iprightlink only when onboarding's
    sprk_importbatch table exists in the environment; otherwise it is reported as DEFERRED (a later column-only change).
    Its relationship is Delete = Restrict (a batch with rows cannot be deleted): -Apply also corrects an existing one and
    publishes; -Verify fails on any other value.

    Solution (ADR-027): everything is created under the -SolutionUniqueName header (default SpaarkeMaster). The unpacked source
    sync and the solution version bump are task 046, not this script.

.PARAMETER EnvironmentUrl
    Dataverse environment URL. Default: $env:DATAVERSE_URL, else the dev environment. Another environment needs the owner's OK.

.PARAMETER SolutionUniqueName
    Unmanaged solution the components are added to. Default SpaarkeMaster.

.PARAMETER Apply
    Create what is missing, wait for the key indexes, publish, then run the checks.

.PARAMETER Verify
    Read-only check of every column, relationship, key, the negative checks and solution membership.

.PARAMETER Probe
    Writes test rows (one link type, one family, two rights, link rows), proves a link with a to-right, a link with an outside
    target and no to-right, and the source key, then deletes every test row it wrote. Run after -Apply.

.EXAMPLE
    pwsh scripts/Set-IpLinkSchema.ps1               # dry run
    pwsh scripts/Set-IpLinkSchema.ps1 -Apply
    pwsh scripts/Set-IpLinkSchema.ps1 -Verify
    pwsh scripts/Set-IpLinkSchema.ps1 -Probe

.NOTES
    OPERATOR-RUN. Auth: the operator's own `az login` (System Administrator in the environment). No secrets.
    Needs sprk_ipfamily and sprk_ipright (task 012) and the global choice sprk_iptype (task 010).
    Exit codes: 0 = done / nothing to do / dry run / VERIFY PASS / PROBE PASS; 1 = VERIFY FAIL, PROBE FAIL or an error;
    2 = escalation (a conflicting existing item, or Dataverse refused a key; nothing further changed).
#>

using module .\ebilling\EbillingSchema.psm1

[CmdletBinding()]
param(
    [string]$EnvironmentUrl = $(if ($env:DATAVERSE_URL) { $env:DATAVERSE_URL } else { 'https://spaarkedev1.crm.dynamics.com' }),
    [ValidatePattern('^[A-Za-z0-9_]+$')][string]$SolutionUniqueName = 'SpaarkeMaster',
    [switch]$Apply,
    [switch]$Verify,
    [switch]$Probe
)

$ErrorActionPreference = 'Stop'
if (@($Apply, $Verify, $Probe | Where-Object { $_ }).Count -gt 1) { throw '-Apply, -Verify and -Probe are separate modes; pass at most one.' }
$EnvironmentUrl = $EnvironmentUrl.TrimEnd('/')
$DryRun = -not $Apply
. (Join-Path $PSScriptRoot 'common/IpSchemaChecks.ps1')
$Link = 'sprk_iprightlink'
$LinkType = 'sprk_iplinktype_ref'
$Right = 'sprk_ipright'
$Family = 'sprk_ipfamily'
$ImportBatchTable = 'sprk_importbatch'

# The only renewal-named column (FR-21 negative check): a yes/no flag the rules engine reads, not a rule.
$RenewalAllowed = @('sprk_renewalhandledatparent')

# ── Column specification (the one list apply, verify and docs read) ──────────────────────────────────────────────
# K: Str | Memo | Date | DateTime | Bool | MultiGlobal | Lookup
function S([string]$N, [string]$S, [string]$D, [int]$Max, [string]$Desc) { @{ K = 'Str'; N = $N; S = $S; D = $D; Max = $Max; Desc = $Desc } }
function Dt([string]$N, [string]$S, [string]$D, [string]$Desc) { @{ K = 'Date'; N = $N; S = $S; D = $D; Desc = $Desc } }
function B([string]$N, [string]$S, [string]$D, [string]$Desc) { @{ K = 'Bool'; N = $N; S = $S; D = $D; Desc = $Desc } }
function L([string]$N, [string]$S, [string]$D, [string]$Target, [string]$Desc, [string]$Delete = 'Restrict', [string]$Menu = 'DoNotDisplay', [string]$Rel = '', [string]$Level = 'None') {
    @{ K = 'Lookup'; N = $N; S = $S; D = $D; Target = $Target; Desc = $Desc; Delete = $Delete; Menu = $Menu; Rel = $Rel; Level = $Level }
}

$LinkColumns = @(
    L 'sprk_fromrightid' 'sprk_FromRightId' 'From Right' $Right 'The right the link starts at (the right that claims the priority, owns the disclaimer, is replaced ...). Required.' -Menu 'UseCollectionName' -Rel 'sprk_ipright_iprightlink_from' -Level 'SystemRequired'
    L 'sprk_torightid' 'sprk_ToRightId' 'To Right' $Right 'The right at the other end, when it is in the portfolio. Empty when the other end is a filing outside the system (see the outside target columns).' -Rel 'sprk_ipright_iprightlink_to'
    L 'sprk_linktypeid' 'sprk_LinkTypeId' 'Link Type' $LinkType 'The link type (reference data): priority claim, seniority, terminal disclaimer, filed together ... Its flags are read by the rules engine. Required.' -Rel 'sprk_iplinktype_ref_iprightlink_linktype' -Level 'SystemRequired'
    L 'sprk_outsideofficeid' 'sprk_OutsideOfficeId' 'Outside Target Office' 'sprk_countryregion_ref' 'Office of a filing outside the system (the first filing of a priority claim the firm does not manage).' -Rel 'sprk_countryregion_ref_iprightlink_outsideoffice'
    S 'sprk_outsidenumber' 'sprk_OutsideNumber' 'Outside Target Number' 100 'Number of the outside filing as printed.'
    S 'sprk_outsidenumbernorm' 'sprk_OutsideNumberNorm' 'Outside Target Number (Normalised)' 100 'Normalised number of the outside filing (the form the rules engine and intake matching read). Written by the BFF.'
    Dt 'sprk_outsidedate' 'sprk_OutsideDate' 'Outside Target Date' 'Date of the outside filing: the priority date or benefit date claimed.'
    B 'sprk_claimed' 'sprk_Claimed' 'Claimed' 'Yes when the priority or benefit is asserted (a flag; never claim text).'
    L 'sprk_regardingipfamily' 'sprk_RegardingIPFamily' 'Regarding IP Family' $Family 'The family core-ancestor stamp (ADR-034): the family of the from right. Written by the BFF (task 030).' -Rel 'sprk_ipfamily_iprightlink_regardingipfamily'
    # spaarke-ip-module-r1 task 037b (b3a; owner approved, uac-r2 ruling): the standard creator-person column (task 146 c1-r1), stamped by
    # RecordOwnerResolution.ApplyTo from the owner context's RequestedBy -- the caller of a link made through RecordCreationService, the run's
    # requester for a link the wizard run job writes. PROVENANCE ONLY: never used for access (RecordCreatorPerson.ProvenanceOnlyTables).
    # Created here, unsecured and empty, in this table's solution (the Set-IpWizardRunSchema.ps1 precedent);
    # scripts/Set-ChildRecordCreatorPersonSchema.ps1 then secures it (its empty-before-securing gate), grants its profiles and verifies it.
    # Run that script's -Verify before a BFF that stamps links deploys.
    L 'sprk_createdbyperson' 'sprk_CreatedByPerson' 'Created By (Person)' 'systemuser' 'The PERSON the link was made for: the caller who created it, or the requester of the family wizard run that wrote it. Provenance only: never used for access. Stamped by the BFF only (field-secured by scripts/Set-ChildRecordCreatorPersonSchema.ps1): createdby is the BFF application user.' -Delete 'RemoveLink' -Menu 'UseCollectionName' -Rel 'sprk_systemuser_sprk_iprightlink_createdbyperson'
    S 'sprk_sourcesystem' 'sprk_SourceSystem' 'Source System' 50 'Landing contract: the system the record was imported from. Null for records created in Spaarke.'
    S 'sprk_sourceid' 'sprk_SourceId' 'Source Id' 100 'Landing contract: the record id in the source system (URL-safe). Alternate key with Source System.'
    S 'sprk_sourceetag' 'sprk_SourceEtag' 'Source ETag' 100 'Landing contract: the source record version used to skip unchanged rows on re-import.'
    @{ K = 'DateTime'; N = 'sprk_sourceasof'; S = 'sprk_SourceAsOf'; D = 'Source As Of'; Desc = 'Landing contract: the date and time the source data was current.' }
)

$LinkTypeColumns = @(
    S 'sprk_code' 'sprk_Code' 'Code' 50 'Stable identity for rules, import and integration, e.g. PRIORITY, SENIORITY, FILED_TOGETHER. Alternate key.'
    B 'sprk_affectsterm' 'sprk_AffectsTerm' 'Affects Term' 'Yes when the link changes the term of the right (e.g. a terminal disclaimer, a priority claim for the 20-year term).'
    B 'sprk_affectsfilingdeadline' 'sprk_AffectsFilingDeadline' 'Affects Filing Deadline' 'Yes when the link moves a filing deadline (e.g. a Paris priority claim).'
    B 'sprk_inheritsdatesfromparent' 'sprk_InheritsDatesFromParent' 'Inherits Dates From Parent' 'Yes when the right takes its term dates from the other end of the link.'
    B 'sprk_renewalhandledatparent' 'sprk_RenewalHandledAtParent' 'Renewal Handled At Parent' 'Yes when renewal of the right is handled at the other end of the link, so the right gets no renewal of its own. A flag the rules engine reads, not a rule.'
    @{ K = 'MultiGlobal'; N = 'sprk_applicablerighttypes'; S = 'sprk_ApplicableRightTypes'; D = 'Applicable Right Types'; Global = 'sprk_iptype'; Desc = 'IP types the link type applies to (Patent, Utility model, Design, Trademark, SPC). The BFF refuses a link of a type not applicable to the right.' }
    S 'sprk_contentversion' 'sprk_ContentVersion' 'Content Version' 50 'Version of the reference-data release that wrote the row (NFR-08).'
    @{ K = 'Memo'; N = 'sprk_sourcenote'; S = 'sprk_SourceNote'; D = 'Source Note'; Max = 4000; Desc = 'Where the row content comes from (NFR-08).' }
)

$Tables = @(
    @{ Name = $LinkType; Display = 'IP Link Type'; Plural = 'IP Link Types'; Ownership = 'OrganizationOwned'; PrimaryLen = 200; Primary = 'Link type name'
       Desc = 'One relationship type between IP rights (design 6.3): its flags tell the rules engine whether the link affects the term or a filing deadline, inherits dates, or leaves renewal to the other right. Reference data; a new type is a row, not a schema change.'
       Columns = $LinkTypeColumns
       Keys = @(@{ Schema = 'sprk_iplinktype_code'; Display = 'Link type code (unique)'; Attrs = @('sprk_code') }) }
    @{ Name = $Link; Display = 'IP Right Link'; Plural = 'IP Right Links'; Ownership = 'UserOwned'; PrimaryLen = 400; Primary = 'Link title'
       Desc = 'One relationship from an IP right to another right or to a filing outside the system: a priority claim, a seniority claim, a terminal disclaimer, a filed-together sibling (design 5.2, 6). Several links per right are allowed; the procedural parent stays on the right.'
       Columns = $LinkColumns
       Keys = @(@{ Schema = 'sprk_iprightlink_source'; Display = 'Link source system and id (landing)'; Attrs = @('sprk_sourcesystem', 'sprk_sourceid') }) }
)

# ── Local definition builders ────────────────────────────────────────────────────────────────────────────────────
function New-BoolDef([string]$Schema, [string]$Display, [string]$Description) {
    @{ '@odata.type' = 'Microsoft.Dynamics.CRM.BooleanAttributeMetadata'; SchemaName = $Schema; DisplayName = New-Label $Display
       Description = New-Label $Description; RequiredLevel = @{ Value = 'None' }; DefaultValue = $false
       OptionSet = @{ TrueOption = @{ Value = 1; Label = (New-Label 'Yes') }; FalseOption = @{ Value = 0; Label = (New-Label 'No') } } }
}
$GlobalIds = @{}
function Get-GlobalChoiceId([string]$Name) {
    if (-not $GlobalIds.ContainsKey($Name)) {
        $g = Get-DvOrNull "GlobalOptionSetDefinitions(Name='$Name')/Microsoft.Dynamics.CRM.OptionSetMetadata?`$select=MetadataId" -Retries 2
        $GlobalIds[$Name] = if ($g) { $g.MetadataId } else { $null }
    }
    return $GlobalIds[$Name]
}
function New-MultiGlobalDef($c) {
    $id = Get-GlobalChoiceId $c.Global
    if (-not $id) { throw "Global choice $($c.Global) does not exist in $EnvironmentUrl (task 010 creates it); this script never creates it." }
    @{ '@odata.type' = 'Microsoft.Dynamics.CRM.MultiSelectPicklistAttributeMetadata'; SchemaName = $c.S; DisplayName = New-Label $c.D
       Description = New-Label $c.Desc; RequiredLevel = @{ Value = 'None' }; 'GlobalOptionSet@odata.bind' = "/GlobalOptionSetDefinitions($id)" }
}

$ModeText = if ($Apply) { 'APPLY' } elseif ($Verify) { 'VERIFY (read-only)' } elseif ($Probe) { 'PROBE (writes and deletes test rows)' } else { 'DRY RUN (read-only; pass -Apply to write)' }
Write-Host ''
Write-Host "Set-IpLinkSchema  -  $ModeText" -ForegroundColor White
Write-Host "Environment: $EnvironmentUrl   Tables: $LinkType, $Link   Solution: $SolutionUniqueName"

$State = Initialize-EbillingSchema -EnvironmentUrl $EnvironmentUrl -SolutionUniqueName $SolutionUniqueName -DryRun:$DryRun -UnqualifiedTallies
$script:Gaps = [System.Collections.Generic.List[string]]::new()
function Report([string]$Kind, [string]$What) {
    $color = switch ($Kind) { 'OK' { 'Green' } 'INFO' { 'Gray' } 'DEFERRED' { 'DarkYellow' } default { 'Red' } }
    Write-Host ("  {0,-8} {1}" -f $Kind, $What) -ForegroundColor $color
    if ($Kind -in 'FAIL', 'MISSING') { $script:Gaps.Add($What) }
}

# ── Apply helpers ────────────────────────────────────────────────────────────────────────────────────────────────
function Set-TableAudit([string]$Table) {
    $path = "EntityDefinitions(LogicalName='$Table')"
    $e = Get-DvOrNull $path -Retries 4
    if (-not $e) { return }
    if ($e.IsAuditEnabled.Value -eq $true) { $State.Skipped.Add("$Table audit"); Write-Host "  skipped  audit on $Table (already enabled)" -ForegroundColor Yellow; return }
    if ($DryRun) { $State.Changed.Add("$Table audit"); Write-Host "  WOULD ENABLE audit on $Table" -ForegroundColor Cyan; return }
    try {
        $e.IsAuditEnabled.Value = $true
        Invoke-WhilePropagating { Invoke-Dv -Path $path -Method PUT -Body $e -ExtraHeaders @{ 'MSCRM.MergeLabels' = 'true' } | Out-Null }
        $State.Changed.Add("$Table audit"); Write-Host "  CHANGED  audit enabled on $Table" -ForegroundColor Green
    } catch {
        $State.Deferred.Add("$Table audit (could not enable: $(Get-DvFailure $_))")
        Write-Host "  WARNING: could not enable audit on $Table ($(Get-DvFailure $_)); reported as deferred" -ForegroundColor DarkYellow
    }
}

function Add-MultiGlobalColumn($c) {
    $table = Get-EbEntity
    if (Get-Attr $table $c.N) { Add-Column $c.N @{} 'Virtual'; return }
    if ($DryRun -and -not (Get-GlobalChoiceId $c.Global)) { $State.Created.Add((Format-Tally $table $c.N)); Write-Host "  WOULD CREATE $($c.N) (multi-select choice -> global $($c.Global))" -ForegroundColor Cyan; return }
    Add-Column $c.N (New-MultiGlobalDef $c) 'Virtual'
}

function Add-SpecColumn([string]$Table, $c) {
    switch ($c.K) {
        'Str' { Add-Column $c.N (New-StringDef $c.S $c.D $c.Desc $c.Max) 'String' }
        'Memo' { Add-Column $c.N (New-MemoDef $c.S $c.D $c.Desc $c.Max) 'Memo' }
        'Date' { Add-Column $c.N (New-DateOnlyDef $c.S $c.D $c.Desc) 'DateTime' }
        'DateTime' { Add-Column $c.N (New-DateTimeDef $c.S $c.D $c.Desc) 'DateTime' }
        'Bool' { Add-Column $c.N (New-BoolDef $c.S $c.D $c.Desc) 'Boolean' }
        'MultiGlobal' { Add-MultiGlobalColumn $c }
        'Lookup' {
            $rel = if ($c.Rel) { $c.Rel } else { "sprk_$($c.Target)_$($Table)_$($c.N)" }
            Add-Lookup -Column $c.N -SchemaName $c.S -RelSchema $rel -Target $c.Target -Display $c.D -Description $c.Desc -DeleteBehavior $c.Delete -MenuBehavior $c.Menu
            if ($c.Level -ne 'None') { Set-LookupRequiredLevel -Table $Table -Column $c.N -Level $c.Level }
        }
    }
}

# ── Verify helpers ───────────────────────────────────────────────────────────────────────────────────────────────
$AttrType = @{ Str = 'String'; Memo = 'Memo'; Date = 'DateTime'; DateTime = 'DateTime'; Bool = 'Boolean'; MultiGlobal = 'Virtual'; Lookup = 'Lookup' }

function Read-TableChecks($t) {
    $table = $t.Name
    Write-Host "  -- $table" -ForegroundColor White
    $script:Step = "checking table $table"
    $ent = Get-DvOrNull "EntityDefinitions(LogicalName='$table')?`$select=MetadataId,LogicalName,OwnershipType,PrimaryNameAttribute,IsAuditEnabled" -Retries 2
    if (-not $ent) { Report 'MISSING' "table $table"; return $null }
    if ($ent.OwnershipType -ne $t.Ownership) { Report 'FAIL' "$table is $($ent.OwnershipType), expected $($t.Ownership)" } else { Report 'OK' "table $table ($($t.Ownership), primary name $($ent.PrimaryNameAttribute))" }
    foreach ($c in $t.Columns) {
        $script:Step = "checking $table.$($c.N)"
        $a = Get-Attr $table $c.N 'LogicalName,AttributeType,MetadataId,RequiredLevel'
        if (-not $a) { Report 'MISSING' "$table.$($c.N) ($($c.K))"; continue }
        if ("$($a.AttributeType)" -ne $AttrType[$c.K]) { Report 'FAIL' "$table.$($c.N) is $($a.AttributeType), expected $($AttrType[$c.K])"; continue }
        $extra = ''
        if ($c.K -eq 'Lookup') {
            $lk = Get-DvOrNull "EntityDefinitions(LogicalName='$table')/Attributes(LogicalName='$($c.N)')/Microsoft.Dynamics.CRM.LookupAttributeMetadata?`$select=Targets"
            if (-not $lk -or @($lk.Targets) -notcontains $c.Target) { Report 'FAIL' "$table.$($c.N) targets [$(@($lk.Targets) -join ',')], expected $($c.Target)"; continue }
            if ($c.Level -ne 'None' -and $a.RequiredLevel.Value -ne $c.Level) { Report 'FAIL' "$table.$($c.N) is '$($a.RequiredLevel.Value)', expected $($c.Level)"; continue }
            $extra = " -> $($c.Target)$(if ($c.Level -ne 'None') { ', ' + $c.Level })"
        }
        elseif ($c.K -eq 'MultiGlobal') {
            $pk = Get-DvOrNull "EntityDefinitions(LogicalName='$table')/Attributes(LogicalName='$($c.N)')/Microsoft.Dynamics.CRM.MultiSelectPicklistAttributeMetadata?`$select=LogicalName&`$expand=OptionSet(`$select=Name,IsGlobal)" -Retries 4
            if (-not $pk.OptionSet.IsGlobal -or $pk.OptionSet.Name -ne $c.Global) { Report 'FAIL' "$table.$($c.N) is not bound to global choice $($c.Global) (found '$($pk.OptionSet.Name)', global=$($pk.OptionSet.IsGlobal))"; continue }
            $extra = " -> global $($c.Global)"
        }
        Report 'OK' "$table.$($c.N) ($($c.K)$extra)"
    }
    return $ent
}

function Read-Checks {
    $script:Gaps.Clear()
    $script:Step = 'global choice sprk_iptype'
    if (-not (Get-GlobalChoiceId 'sprk_iptype')) { Report 'MISSING' 'global choice sprk_iptype (task 010; bound by this task)' }

    $ents = @{}
    foreach ($t in $Tables) { $ents[$t.Name] = Read-TableChecks $t }
    if ($script:Gaps | Where-Object { $_ -like 'table *' }) { return }

    Write-Host '  -- relationships' -ForegroundColor White
    # No hierarchical relationship on either new table; sprk_ipright keeps exactly its one (sprk_parentrightid).
    foreach ($name in @($Link, $LinkType, $Right)) {
        $h = Get-IpList "EntityDefinitions(LogicalName='$name')/OneToManyRelationships?`$filter=IsHierarchical eq true&`$select=SchemaName,ReferencingAttribute,ReferencedEntity,ReferencingEntity" "the hierarchical relationships of $name"
        if (-not $h) { continue }
        $list = @($h.Rows)
        if ($name -eq $Right) {
            if ($list.Count -ne 1) { Report 'FAIL' "$Right has $($list.Count) hierarchical relationships, expected exactly 1 (links are rows, never a second hierarchy)" }
            elseif ($list[0].ReferencingAttribute -ne 'sprk_parentrightid') { Report 'FAIL' "$Right hierarchical relationship is on $($list[0].ReferencingAttribute), expected sprk_parentrightid" }
            else { Report 'OK' "$Right still has exactly one hierarchical self-relationship ($($list[0].SchemaName)); the link lookups are plain" }
        }
        elseif ($list.Count -ne 0) { Report 'FAIL' "$name has a hierarchical relationship; expected none" }
        else { Report 'OK' "$name has no hierarchical relationship" }
    }
    $gapsBefore = $script:Gaps.Count
    foreach ($t in $Tables) {
        foreach ($c in @($t.Columns | Where-Object { $_.K -eq 'Lookup' })) {
            if (-not $c.Delete) { continue }
            $script:Step = "checking the delete behaviour of $($t.Name).$($c.N)"
            $gap = Get-LookupDeleteGap $t.Name $c.N $c.Delete
            if ($gap) { Report 'FAIL' $gap }
        }
    }
    if ($script:Gaps.Count -eq $gapsBefore) { Report 'INFO' 'relationship delete behaviours match the specification (Restrict on every lookup of the link row but sprk_createdbyperson, RemoveLink)' }

    Write-Host '  -- alternate keys' -ForegroundColor White
    foreach ($t in $Tables) {
        $script:Step = "checking the alternate keys of $($t.Name)"
        $keys = Get-Keys $t.Name
        foreach ($want in $t.Keys) {
            $k = $keys | Where-Object { $_.SchemaName -eq $want.Schema } | Select-Object -First 1
            if (-not $k) { Report 'MISSING' "key $($want.Schema)"; continue }
            if ((@($k.KeyAttributes | Sort-Object) -join ',') -ne (@($want.Attrs | Sort-Object) -join ',')) { Report 'FAIL' "key $($want.Schema) is on [$(@($k.KeyAttributes) -join ', ')], expected [$($want.Attrs -join ', ')]"; continue }
            if ($k.EntityKeyIndexStatus -ne 'Active') { Report 'FAIL' "key $($want.Schema) index is $($k.EntityKeyIndexStatus), expected Active"; continue }
            Report 'OK' "key $($want.Schema) on ($($want.Attrs -join ' + ')), index Active"
        }
    }

    Write-Host '  -- negative checks (no renewal rule column, no plugin)' -ForegroundColor White
    foreach ($t in $Tables) {
        $columns = Get-IpList "EntityDefinitions(LogicalName='$($t.Name)')/Attributes?`$select=LogicalName,DisplayName,AttributeOf" "the columns of $($t.Name)"
        if ($columns) {
            $labelled = @($columns.Rows | Where-Object { $_.LogicalName -like 'sprk_*' -and -not $_.AttributeOf })
            $hits = @($labelled | Where-Object { "$($_.LogicalName) $($_.DisplayName.UserLocalizedLabel.Label)" -match 'renew|annuit' -and $_.LogicalName -notin $RenewalAllowed -and $_.LogicalName -notlike '*_base' })
            if ($hits.Count -gt 0) { Report 'FAIL' "$($t.Name) has renewal- or annuity-named column(s) outside the allowed list: $(($hits | ForEach-Object { $_.LogicalName }) -join ', ') (FR-21)" }
            else { Report 'OK' "$($t.Name): no renewal or annuity rule column$(if ($t.Name -eq $LinkType) { ' (only the yes/no flag sprk_renewalhandledatparent)' })" }
        }
        Test-IpPluginSteps $t.Name
    }

    Write-Host '  -- onboarding lookup' -ForegroundColor White
    $script:Step = "checking table $ImportBatchTable"
    $ib = Get-DvOrNull "EntityDefinitions(LogicalName='$ImportBatchTable')?`$select=LogicalName" -Retries 1
    if (-not $ib) { Report 'DEFERRED' "$ImportBatchTable does not exist in this environment: $Link.sprk_importbatchid not added (record in notes/defer-issues.md; later column-only change)" }
    elseif (-not (Get-Attr $Link 'sprk_importbatchid')) { Report 'MISSING' "$Link.sprk_importbatchid (onboarding's $ImportBatchTable exists)" }
    else {
        $gap = Get-LookupDeleteGap $Link 'sprk_importbatchid' 'Restrict'
        if ($gap) { Report 'FAIL' $gap } else { Report 'OK' "$Link.sprk_importbatchid (delete Restrict)" }
    }

    Write-Host '  -- solution membership' -ForegroundColor White
    $script:Step = 'checking the solution membership'
    . (Join-Path $PSScriptRoot 'common/DataverseSolutionMembership.ps1')
    $api = "$EnvironmentUrl/api/data/v9.2"
    $headers = @{ Authorization = "Bearer $(Get-DataverseToken)"; Accept = 'application/json'; 'OData-MaxVersion' = '4.0'; 'OData-Version' = '4.0'; Consistency = 'Strong' }
    $sol = Invoke-RestMethod -Uri "$api/solutions?`$select=solutionid,ismanaged&`$filter=uniquename eq '$SolutionUniqueName'" -Headers $headers
    if (@($sol.value).Count -eq 0) { Report 'FAIL' "solution $SolutionUniqueName not found"; return }
    $membership = Get-DvSolutionMembership -Api $api -Headers $headers -SolutionId $sol.value[0].solutionid
    foreach ($t in $Tables) {
        $e = $ents[$t.Name]
        if (-not (Test-DvInSolution -Membership $membership -ComponentId $e.MetadataId)) { Report 'FAIL' "table $($t.Name) is not in $SolutionUniqueName"; continue }
        $outside = @()
        foreach ($c in $t.Columns) {
            $a = Get-Attr $t.Name $c.N 'LogicalName,MetadataId'
            if ($a -and -not (Test-DvInSolution -Membership $membership -ComponentId $a.MetadataId -TableMetadataId $e.MetadataId)) { $outside += $c.N }
        }
        if ($outside.Count -gt 0) { Report 'FAIL' "$($t.Name): not in ${SolutionUniqueName}: $($outside -join ', ')" } else { Report 'OK' "$($t.Name) and all its columns ship in $SolutionUniqueName" }
    }
}

# ── Probe (proves the link row with real rows, then deletes them) ────────────────────────────────────────────────
function Invoke-Probe {
    $set = @{}
    foreach ($n in @($Link, $LinkType, $Right, $Family, 'sprk_countryregion_ref')) {
        $script:Step = "-Probe: reading table $n"
        $set[$n] = (Get-DvOrNull "EntityDefinitions(LogicalName='$n')?`$select=EntitySetName" -Retries 2).EntitySetName
        if (-not $set[$n]) { throw "Table $n does not exist yet; run task 012 / -Apply first." }
    }
    $script:Step = '-Probe: reading the office and the option sets'
    $office = @((Invoke-Dv "$($set['sprk_countryregion_ref'])?`$select=sprk_countryregion_refid&`$filter=sprk_st3code eq 'US'").value)[0]
    if (-not $office) { throw 'The office US (task 011 seed) is not in sprk_countryregion_ref.' }
    $patent = (Get-DvOrNull "GlobalOptionSetDefinitions(Name='sprk_iptype')/Microsoft.Dynamics.CRM.OptionSetMetadata?`$select=Options").Options |
        Where-Object { $_.Label.UserLocalizedLabel.Label -eq 'Patent' } | Select-Object -First 1
    $created = [System.Collections.Generic.List[string]]::new()   # "entityset(id)" in creation order
    $results = [System.Collections.Generic.List[string]]::new()
    $failed = $false
    function Add-ProbeRow([string]$Table, $Body) {
        $script:Step = "-Probe: writing a test row in $Table"
        $r = Invoke-Dv -Path $set[$Table] -Method POST -Body $Body -ExtraHeaders @{ Prefer = 'return=representation' } -NoRetry
        $id = $r."${Table}id"
        $created.Add("$($set[$Table])($id)")
        if (-not $id) { throw "the write of a test row in $Table returned no id" }
        return $id
    }
    # Returns the failed write's own text, which the checks read and never print; $script:RefusalStatus is its HTTP status.
    function Test-Refused([scriptblock]$Action) { try { & $Action | Out-Null; return $null } catch { $script:RefusalStatus = $_.Exception.Data['Status']; return $_.Exception.Message } }
    try {
        $lt = Add-ProbeRow $LinkType @{ sprk_name = 'IP013 PROBE link type'; sprk_code = 'IP013_PROBE'; sprk_affectsterm = $false; sprk_affectsfilingdeadline = $true
                                        sprk_inheritsdatesfromparent = $false; sprk_renewalhandledatparent = $false; sprk_applicablerighttypes = "$($patent.Value)" }
        $results.Add('PASS  test link type written (code IP013_PROBE, applicable right types = Patent)')
        $dupType = Test-Refused { Add-ProbeRow $LinkType @{ sprk_name = 'IP013 PROBE dup'; sprk_code = 'IP013_PROBE' } }
        if (Test-IpKeyRefusal $script:RefusalStatus $dupType) { $results.Add('PASS  a second link type with the same code was refused (alternate key)') }
        else { $failed = $true; $results.Add("FAIL  a duplicate link type code was not refused (message: $(if ($dupType) { Get-IpStatusText $script:RefusalStatus }))") }

        $fam = Add-ProbeRow $Family @{ sprk_name = 'IP013 PROBE family'; sprk_iptype = $patent.Value }
        $r1 = Add-ProbeRow $Right @{ sprk_name = 'IP013 PROBE right 1'; 'sprk_FamilyId@odata.bind' = "/$($set[$Family])($fam)"; sprk_iptype = $patent.Value }
        $r2 = Add-ProbeRow $Right @{ sprk_name = 'IP013 PROBE right 2'; 'sprk_FamilyId@odata.bind' = "/$($set[$Family])($fam)"; sprk_iptype = $patent.Value }

        # A: link with a to-right (and the family stamp).
        $a = Add-ProbeRow $Link @{ sprk_name = 'IP013 PROBE link to right'; sprk_claimed = $true
                                   'sprk_FromRightId@odata.bind' = "/$($set[$Right])($r1)"; 'sprk_ToRightId@odata.bind' = "/$($set[$Right])($r2)"
                                   'sprk_LinkTypeId@odata.bind' = "/$($set[$LinkType])($lt)"; 'sprk_RegardingIPFamily@odata.bind' = "/$($set[$Family])($fam)" }
        $script:Step = "-Probe: reading back the test rows of $Link"
        $readA = Invoke-Dv "$($set[$Link])($a)?`$select=_sprk_fromrightid_value,_sprk_torightid_value,sprk_claimed,_sprk_regardingipfamily_value"
        if ($readA._sprk_torightid_value -eq $r2 -and $readA._sprk_fromrightid_value -eq $r1 -and $readA.sprk_claimed -eq $true -and $readA._sprk_regardingipfamily_value -eq $fam) { $results.Add('PASS  link row with from right, to right, link type and family stamp saved and read back') }
        else { $failed = $true; $results.Add('FAIL  link row with a to-right did not read back as written') }

        # B: link with no to-right and an outside office, number and date.
        $b = Add-ProbeRow $Link @{ sprk_name = 'IP013 PROBE link outside'; sprk_claimed = $true
                                   'sprk_FromRightId@odata.bind' = "/$($set[$Right])($r1)"; 'sprk_LinkTypeId@odata.bind' = "/$($set[$LinkType])($lt)"
                                   'sprk_OutsideOfficeId@odata.bind' = "/$($set['sprk_countryregion_ref'])($($office.sprk_countryregion_refid))"
                                   sprk_outsidenumber = 'US 62/123,456'; sprk_outsidenumbernorm = '62123456'; sprk_outsidedate = '2025-03-14' }
        $script:Step = "-Probe: reading back the test rows of $Link"
        $readB = Invoke-Dv "$($set[$Link])($b)?`$select=_sprk_torightid_value,_sprk_outsideofficeid_value,sprk_outsidenumber,sprk_outsidenumbernorm,sprk_outsidedate"
        if ($null -eq $readB._sprk_torightid_value -and $readB._sprk_outsideofficeid_value -eq $office.sprk_countryregion_refid -and $readB.sprk_outsidenumber -eq 'US 62/123,456' -and $readB.sprk_outsidedate -eq '2025-03-14') { $results.Add('PASS  link row with no to-right and an outside office, number and date saved and read back') }
        else { $failed = $true; $results.Add("FAIL  outside-target link did not read back as written (to=$($readB._sprk_torightid_value) date=$($readB.sprk_outsidedate))") }

        # C: several links per right are allowed (a third link on right 1, same type).
        $c3 = Add-ProbeRow $Link @{ sprk_name = 'IP013 PROBE second claim'; 'sprk_FromRightId@odata.bind' = "/$($set[$Right])($r1)"; 'sprk_LinkTypeId@odata.bind' = "/$($set[$LinkType])($lt)"
                                    sprk_outsidenumber = 'EP 22 000 001.2'; sprk_outsidedate = '2025-01-02' }
        $script:Step = "-Probe: reading back the test rows of $Link"
        $n = @((Invoke-Dv "$($set[$Link])?`$select=sprk_name&`$filter=_sprk_fromrightid_value eq $r1").value).Count
        if ($n -eq 3) { $results.Add('PASS  three links on one right stored (several claims per right)') } else { $failed = $true; $results.Add("FAIL  expected 3 links on right 1, found $n") }

        # D: a link without a from right or without a link type is refused (SystemRequired).
        # The platform refuses a missing required value with HTTP 400; a failure of any other kind shows nothing about the column.
        $noFrom = Test-Refused { Add-ProbeRow $Link @{ sprk_name = 'IP013 PROBE no from'; 'sprk_LinkTypeId@odata.bind' = "/$($set[$LinkType])($lt)" } }
        if ($noFrom -and $script:RefusalStatus -eq 400) { $results.Add('PASS  a link with no from right was refused') }
        elseif ($noFrom) { $failed = $true; $results.Add("FAIL  a link with no from right was not shown to be refused (message: $(Get-IpStatusText $script:RefusalStatus))") }
        else { $failed = $true; $results.Add('FAIL  a link with no from right was accepted') }
        $noType = Test-Refused { Add-ProbeRow $Link @{ sprk_name = 'IP013 PROBE no type'; 'sprk_FromRightId@odata.bind' = "/$($set[$Right])($r1)" } }
        if ($noType -and $script:RefusalStatus -eq 400) { $results.Add('PASS  a link with no link type was refused') }
        elseif ($noType) { $failed = $true; $results.Add("FAIL  a link with no link type was not shown to be refused (message: $(Get-IpStatusText $script:RefusalStatus))") }
        else { $failed = $true; $results.Add('FAIL  a link with no link type was accepted') }

        # E: source key (landing contract): the same system + id twice is refused; two links with null sources are both written (done above).
        $s1 = Add-ProbeRow $Link @{ sprk_name = 'IP013 PROBE source 1'; sprk_sourcesystem = 'IP013PROBE'; sprk_sourceid = 'L1'
                                    'sprk_FromRightId@odata.bind' = "/$($set[$Right])($r1)"; 'sprk_LinkTypeId@odata.bind' = "/$($set[$LinkType])($lt)" }
        $dupSrc = Test-Refused { Add-ProbeRow $Link @{ sprk_name = 'IP013 PROBE source 2'; sprk_sourcesystem = 'IP013PROBE'; sprk_sourceid = 'L1'
                                                      'sprk_FromRightId@odata.bind' = "/$($set[$Right])($r1)"; 'sprk_LinkTypeId@odata.bind' = "/$($set[$LinkType])($lt)" } }
        if (Test-IpKeyRefusal $script:RefusalStatus $dupSrc) { $results.Add('PASS  a second link with the same source system and id was refused (alternate key)') }
        else { $failed = $true; $results.Add("FAIL  a duplicate source key was not refused (message: $(if ($dupSrc) { Get-IpStatusText $script:RefusalStatus }))") }
        $byKey = Test-Refused { Invoke-Dv -Path "$($set[$Link])(sprk_sourcesystem='IP013PROBE',sprk_sourceid='L1')?`$select=sprk_name" -NoRetry }
        if (-not $byKey) { $results.Add('PASS  retrieve by the source key works') } else { $failed = $true; $results.Add("FAIL  retrieve by the source key failed: $(Get-IpStatusText $script:RefusalStatus)") }
    }
    catch { $failed = $true; $results.Add("FAIL  probe stopped: $(Get-DvFailure $_ $script:Step)") }
    finally {
        # Delete in reverse creation order: links, rights, family, link type (Restrict relationships).
        $order = @($created); [array]::Reverse($order)
        foreach ($ref in $order) {
            try { Invoke-Dv -Path $ref -Method DELETE -NoRetry | Out-Null } catch { $failed = $true; $results.Add("FAIL  could not delete test row $ref : $(Get-DvFailure $_)") }
        }
        $left = 0
        foreach ($ref in $created) {
            if (-not (Test-IpRowGone $ref)) { $left++ }
        }
        if ($left -eq 0) { $results.Add("PASS  every test row this probe wrote ($($created.Count)) was deleted and reads as gone") }
        else { $failed = $true; $results.Add("FAIL  $left test row(s) are not shown to be gone after cleanup") }
    }
    Write-Host ''
    Write-Host 'Probe results' -ForegroundColor Cyan
    $results | ForEach-Object { Write-Host "  $_" -ForegroundColor $(if ($_ -like 'FAIL*') { 'Red' } elseif ($_ -like 'INFO*') { 'Gray' } else { 'Green' }) }
    if ($failed) { Write-Host 'PROBE FAIL' -ForegroundColor Red; exit 1 }
    Write-Host 'PROBE PASS: link rows with and without a to-right, the required lookups and the keys behave as designed.' -ForegroundColor Green
}

# ── Main ─────────────────────────────────────────────────────────────────────────────────────────────────────────
# Where the run is, for the message of a failed call.
$Step = 'reading Dataverse'
try {
    if ($Probe) { Invoke-Probe; exit 0 }

    if (-not $Verify) {
        Write-Host ''
        Write-Host '1. Prerequisites' -ForegroundColor Cyan
        foreach ($need in @($Right, $Family, 'sprk_countryregion_ref')) {
            $Step = "reading table $need"
            if (-not (Test-TableKnown $need)) { throw "Table $need does not exist in $EnvironmentUrl (task 012 / 011 create it)." }
            Write-Host "  found    table $need" -ForegroundColor Yellow
        }
        $Step = 'global choice sprk_iptype'
        if (-not (Get-GlobalChoiceId 'sprk_iptype')) { throw "Global choice sprk_iptype does not exist in $EnvironmentUrl; task 010 creates it and this script never does." }
        Write-Host '  bound    global choice sprk_iptype exists' -ForegroundColor Yellow

        Write-Host ''
        Write-Host '2. Tables' -ForegroundColor Cyan
        foreach ($t in $Tables) {
            $Step = "table $($t.Name)"
            Add-Table -Table $t.Name -Display $t.Display -Plural $t.Plural -Description $t.Desc -PrimaryColumn 'sprk_name' -PrimaryDisplay 'Name' `
                -PrimaryDescription $t.Primary -PrimaryLength $t.PrimaryLen -Ownership $t.Ownership -PrimarySchema 'sprk_name'
            Set-PrimaryNameLength -Table $t.Name -Column 'sprk_name' -Wanted $t.PrimaryLen
            Set-PrimaryNameRequired -Table $t.Name -Column 'sprk_name'
            if ($t.Name -eq $Link) { Set-TableAudit $t.Name }
        }

        Write-Host ''
        Write-Host '3. Columns and lookups' -ForegroundColor Cyan
        foreach ($t in $Tables) {
            Write-Host "  -- $($t.Name)" -ForegroundColor White
            Set-EbEntity $t.Name
            if ($DryRun -and ($State.Planned -contains $t.Name)) {
                # The table does not exist yet: every read of a missing column is slow, so the plan is listed from the spec.
                foreach ($c in $t.Columns) { $State.Created.Add((Format-Tally $t.Name $c.N)); Write-Host "  WOULD CREATE $($c.N) ($($c.K)$(if ($c.Target) { ' -> ' + $c.Target }))" -ForegroundColor Cyan }
                continue
            }
            foreach ($c in $t.Columns) { $Step = "column $($t.Name).$($c.N)"; Add-SpecColumn $t.Name $c }
            if ($t.Name -eq $Link) {
                $Step = "column $($t.Name).sprk_importbatchid"
                if (Test-TableKnown $ImportBatchTable) {
                    Add-Lookup -Column 'sprk_importbatchid' -SchemaName 'sprk_ImportBatchId' -RelSchema "sprk_importbatch_${Link}_importbatchid" -Target $ImportBatchTable `
                        -Display 'Import Batch' -Description 'Landing contract: the onboarding import batch that created the record.' -MenuBehavior DoNotDisplay -DeleteBehavior 'Restrict' -EnforceDelete
                }
                else { Write-Host "  DEFERRED $Link.sprk_importbatchid: $ImportBatchTable does not exist yet (record in notes/defer-issues.md)" -ForegroundColor DarkYellow }
            }
        }

        Write-Host ''
        Write-Host '4. Alternate keys' -ForegroundColor Cyan
        foreach ($t in $Tables) {
            Write-Host "  -- $($t.Name)" -ForegroundColor White
            foreach ($k in $t.Keys) { $Step = "alternate key $($k.Schema) of $($t.Name)"; Add-AlternateKey -Table $t.Name -Schema $k.Schema -Display $k.Display -Attributes $k.Attrs }
        }

        Write-Host ''
        Write-Host '5. Publish' -ForegroundColor Cyan
        if ($DryRun) { Write-Host '  dry run: publish skipped' -ForegroundColor Cyan }
        elseif (($State.Created.Count + $State.Changed.Count) -eq 0) { Write-Host '  nothing changed - no publish' -ForegroundColor Yellow }
        else {
            $Step = "publishing $(($Tables | ForEach-Object { $_.Name }) -join ', ')"
            $entities = ($Tables | ForEach-Object { "<entity>$($_.Name)</entity>" }) -join ''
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
        Write-Host "PASS: every column, relationship and alternate key of $LinkType and $Link is present and Active." -ForegroundColor Green
    }
}
catch [EscalationException] {
    Write-Host ''
    Write-Host "ESCALATION - STOPPED, nothing further was changed: $(Get-DvFailure $_)" -ForegroundColor Red
    exit 2
}
catch {
    Write-Host ''
    Write-Host "ERROR: $(Get-DvFailure $_ $Step)" -ForegroundColor Red
    if ($Apply) {
        if ($_.Exception.Message -match '(?i)alternate key|EntityKey|/Keys|hierarch') { Write-Host 'ESCALATION: Dataverse refused or failed a key; do not change the key design. Report to the owner.' -ForegroundColor Red; exit 2 }
        Write-Host 'Items already created stay (the script is re-runnable).' -ForegroundColor Red
    }
    exit 1
}

if (-not $Verify) {
    Write-Host ''
    Write-Host '================ Summary ================' -ForegroundColor Cyan
    Write-Host ("created : {0}" -f $State.Created.Count)
    Write-Host ("changed : {0}  {1}" -f $State.Changed.Count, ($State.Changed -join ', '))
    Write-Host ("skipped : {0}" -f $State.Skipped.Count)
    if ($State.Deferred.Count -gt 0) { Write-Host ("deferred: {0}  {1}" -f $State.Deferred.Count, ($State.Deferred -join '; ')) -ForegroundColor DarkYellow }
    if ($DryRun) { Write-Host 'DRY RUN: nothing was written. Re-run with -Apply.' -ForegroundColor Cyan }
}
exit 0
