<#
.SYNOPSIS
    Creates sprk_iptrademarkclass and sprk_ipdesignitem (spaarke-ip-module-r1 task 050: FR-12): one Nice class row per
    class on a trademark right (with its own filing basis and use dates) and one design item row per design in a design
    filing (with its own number, Locarno class, status and representation document). DRY RUN by default; -Apply writes;
    -Verify checks (read-only, exit 0 / 1); -Probe writes and then deletes a few test rows to prove the keys.

.DESCRIPTION
    Design: projects/spaarke-ip-module-r1/design.md 5.2 (the two tables), 5.5.6 (single-class and single-design offices),
    11 (classes with filing basis per class and design items are rules-engine facts) and notes/ip-fact-contract-v1.md 1.7
    and 1.8 (the fact names). Data-model docs: docs/data-model/sprk_iptrademarkclass.md and docs/data-model/sprk_ipdesignitem.md.
    Additive and idempotent: every item is check-then-create; a second -Apply reports everything as skipped and writes
    nothing (no publish either). A conflicting existing item stops the run with exit 2.

    Tables (both UserOwned with audit enabled, like the right they hang under)
      sprk_iptrademarkclass  right (SystemRequired lookup), Nice class number 1-45 (SystemRequired: a key member), Nice
                             edition, goods and services text, filing basis (US 1(a), 1(b), 44(d), 44(e), 66(a)), first
                             use date, first use in commerce date, status, the family stamp sprk_regardingipfamily, and
                             the onboarding landing columns.
      sprk_ipdesignitem      right (SystemRequired lookup), item number within the filing (SystemRequired: a key member),
                             design number as printed and normalised, Locarno class, product indication, status, the
                             representation document (lookup to sprk_document), the family stamp, and the landing columns.
    Alternate keys (never a printed number, because a slash breaks retrieve and upsert by key):
      sprk_iptrademarkclass_rightclass   right + Nice class number     (one row per class per right)
      sprk_ipdesignitem_rightitem        right + item number           (one row per item per right)
      sprk_iptrademarkclass_source / sprk_ipdesignitem_source   source system + source id (onboarding landing contract)
    The office's "one class / one design per application" flag is on the office row (task 011); this script adds no limit
    column. The single-class and single-design refusals are BFF rules (task 051, ADR-002).

    What it never creates: a plugin, a plugin-backed Custom API, a column holding a renewal, fee or rule (FR-21: -Verify
    fails on any renewal- or annuity-named column), a hierarchical relationship, a global choice, or a solution ZIP.

    The onboarding lookup sprk_importbatchid (-> sprk_importbatch) is added to both tables only when onboarding's
    sprk_importbatch table exists in the environment; otherwise it is reported as DEFERRED (a later column-only change).
    Its relationship is Delete = Restrict (a batch with rows cannot be deleted): -Apply also corrects an existing one and
    publishes; -Verify fails on any other value.

    Solution (ADR-027): everything is created under the -SolutionUniqueName header (default SpaarkeMaster). The unpacked
    source sync and the solution version bump are task 046, not this script. Forms and views are task 054, not this script.

.PARAMETER EnvironmentUrl
    Dataverse environment URL. Default: $env:DATAVERSE_URL, else the dev environment. Another environment needs the owner's OK.

.PARAMETER SolutionUniqueName
    Unmanaged solution the components are added to. Default SpaarkeMaster.

.PARAMETER Apply
    Create what is missing, wait for the key indexes, publish, then run the checks.

.PARAMETER Verify
    Read-only check of every column, relationship, key, the negative checks and solution membership.

.PARAMETER Probe
    Writes test rows (one family, two rights, class and design item rows), proves two classes on one right with different
    filing bases, the duplicate refusals and retrieve by key, then deletes every test row it wrote. Run after -Apply.

.EXAMPLE
    pwsh scripts/Set-IpClassDesignSchema.ps1               # dry run
    pwsh scripts/Set-IpClassDesignSchema.ps1 -Apply
    pwsh scripts/Set-IpClassDesignSchema.ps1 -Verify
    pwsh scripts/Set-IpClassDesignSchema.ps1 -Probe

.NOTES
    OPERATOR-RUN. Auth: the operator's own `az login` (System Administrator in the environment). No secrets.
    Needs sprk_ipfamily and sprk_ipright (task 012) and sprk_document (platform table).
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
$Class = 'sprk_iptrademarkclass'
$Item = 'sprk_ipdesignitem'
$Right = 'sprk_ipright'
$Family = 'sprk_ipfamily'
$Document = 'sprk_document'
$ImportBatchTable = 'sprk_importbatch'

# FR-21 negative check: neither table may carry a renewal-, fee- or rule-named column (no exception list: the engine owns them).
$RenewalAllowed = @()

# ── Choices (local to each column; the labels are the contract the BFF maps to the engine's codes) ──────────────
# Filing basis: the five US bases (fact contract 1.7: US-1A, US-1B, US-44D, US-44E, US-66A). Other offices leave it empty.
$FilingBasisLabels = @('Use in commerce (1(a))', 'Intent to use (1(b))', 'Priority claim (44(d))', 'Foreign registration (44(e))', 'Madrid extension (66(a))')
$ClassStatusLabels = @('Pending', 'Registered', 'Refused', 'Abandoned', 'Surrendered', 'Cancelled', 'Expired')
$ItemStatusLabels = @('Pending', 'Registered', 'Refused', 'Withdrawn', 'Surrendered', 'Cancelled', 'Expired')

# ── Column specification (the one list apply, verify and docs read) ──────────────────────────────────────────────
# K: Str | Memo | Date | DateTime | Int | Local | Lookup
function S([string]$N, [string]$S, [string]$D, [int]$Max, [string]$Desc) { @{ K = 'Str'; N = $N; S = $S; D = $D; Max = $Max; Desc = $Desc } }
function Dt([string]$N, [string]$S, [string]$D, [string]$Desc) { @{ K = 'Date'; N = $N; S = $S; D = $D; Desc = $Desc } }
function I([string]$N, [string]$S, [string]$D, [int]$Min, [int]$Max, [string]$Desc, [string]$Level = 'None') { @{ K = 'Int'; N = $N; S = $S; D = $D; Min = $Min; Max = $Max; Desc = $Desc; Level = $Level } }
function L([string]$N, [string]$S, [string]$D, [string]$Target, [string]$Desc, [string]$Delete = 'Restrict', [string]$Menu = 'DoNotDisplay', [string]$Rel = '', [string]$Level = 'None') {
    @{ K = 'Lookup'; N = $N; S = $S; D = $D; Target = $Target; Desc = $Desc; Delete = $Delete; Menu = $Menu; Rel = $Rel; Level = $Level }
}

function Get-LandingColumns {
    @(
        S 'sprk_sourcesystem' 'sprk_SourceSystem' 'Source System' 50 'Landing contract: the system the record was imported from. Null for records created in Spaarke.'
        S 'sprk_sourceid' 'sprk_SourceId' 'Source Id' 100 'Landing contract: the record id in the source system (URL-safe). Alternate key with Source System.'
        S 'sprk_sourceetag' 'sprk_SourceEtag' 'Source ETag' 100 'Landing contract: the source record version used to skip unchanged rows on re-import.'
        @{ K = 'DateTime'; N = 'sprk_sourceasof'; S = 'sprk_SourceAsOf'; D = 'Source As Of'; Desc = 'Landing contract: the date and time the source data was current.' }
    )
}

$ClassColumns = @(
    L 'sprk_rightid' 'sprk_RightId' 'Right' $Right 'The trademark right the class row belongs to. Required. A right has one row per class (alternate key with the Nice class number).' -Menu 'UseCollectionName' -Rel 'sprk_ipright_iptrademarkclass_right' -Level 'SystemRequired'
    I 'sprk_niceclass' 'sprk_NiceClass' 'Nice Class' 1 45 'Nice class number, 1 to 45. Required: a member of the alternate key with the right.' -Level 'SystemRequired'
    S 'sprk_niceedition' 'sprk_NiceEdition' 'Nice Edition' 20 'The Nice Classification edition the class was filed under (for example 12-2024). Optional.'
    @{ K = 'Memo'; N = 'sprk_goodsservices'; S = 'sprk_GoodsServices'; D = 'Goods and Services'; Max = 20000; Desc = 'The goods and services text of the class as filed. Never sent to the rules engine (fact contract 6).' }
    @{ K = 'Local'; N = 'sprk_filingbasis'; S = 'sprk_FilingBasis'; D = 'Filing Basis'; Labels = $FilingBasisLabels; Desc = 'Per-class filing basis (US 1(a), 1(b), 44(d), 44(e), 66(a)). Two classes of one right may differ. Empty where the office has no basis.' }
    Dt 'sprk_firstusedate' 'sprk_FirstUseDate' 'First Use Date' 'Date of first use of the mark for the goods or services of the class, anywhere. Where the country needs it.'
    Dt 'sprk_firstuseincommercedate' 'sprk_FirstUseInCommerceDate' 'First Use In Commerce Date' 'Date of first use in commerce (US) for the class. Where the country needs it.'
    @{ K = 'Local'; N = 'sprk_status'; S = 'sprk_Status'; D = 'Status'; Labels = $ClassStatusLabels; Desc = 'Status of this class on its own (a class can be refused, abandoned or surrendered without the whole right).' }
    L 'sprk_regardingipfamily' 'sprk_RegardingIPFamily' 'Regarding IP Family' $Family 'The family core-ancestor stamp (ADR-034): the family of the right. Written by the BFF.' -Rel 'sprk_ipfamily_iptrademarkclass_regardingipfamily'
) + (Get-LandingColumns)

$ItemColumns = @(
    L 'sprk_rightid' 'sprk_RightId' 'Right' $Right 'The design right (the filing) the item belongs to. Required. A right has one row per item number (alternate key).' -Menu 'UseCollectionName' -Rel 'sprk_ipright_ipdesignitem_right' -Level 'SystemRequired'
    I 'sprk_itemnumber' 'sprk_ItemNumber' 'Item Number' 1 1000 'Number of the design within the filing (1 to 50 at the EU office, to 100 in a Hague filing). A single-design filing has item 1. Required: a member of the alternate key with the right.' -Level 'SystemRequired'
    S 'sprk_designnumber' 'sprk_DesignNumber' 'Design Number' 100 'The design number as the office prints it (for example 002345678-0001).'
    S 'sprk_designnumbernorm' 'sprk_DesignNumberNorm' 'Design Number (Normalised)' 100 'Normalised design number (shared normalisation function, FR-10). Written by the BFF. Not a key.'
    S 'sprk_locarnoclass' 'sprk_LocarnoClass' 'Locarno Class' 20 'Locarno class and subclass of the design, for example 14-03.'
    S 'sprk_productindication' 'sprk_ProductIndication' 'Product Indication' 500 'The indication of the product the design is applied to. Never sent to the rules engine (fact contract 6).'
    @{ K = 'Local'; N = 'sprk_status'; S = 'sprk_Status'; D = 'Status'; Labels = $ItemStatusLabels; Desc = 'Status of this design on its own (a design is renewed or surrendered independently of the others in the filing).' }
    L 'sprk_representationdocumentid' 'sprk_RepresentationDocumentId' 'Representation Document' $Document 'The document holding the representation (the drawing or photograph) of the design. Never sent to the rules engine.' -Delete 'RemoveLink' -Rel 'sprk_document_ipdesignitem_representation'
    L 'sprk_regardingipfamily' 'sprk_RegardingIPFamily' 'Regarding IP Family' $Family 'The family core-ancestor stamp (ADR-034): the family of the right. Written by the BFF.' -Rel 'sprk_ipfamily_ipdesignitem_regardingipfamily'
) + (Get-LandingColumns)

$Tables = @(
    @{ Name = $Class; Display = 'IP Trademark Class'; Plural = 'IP Trademark Classes'; Ownership = 'UserOwned'; PrimaryLen = 400; Primary = 'Class title'
       Desc = 'One Nice class on one trademark right, with its own filing basis, use dates and status (design 5.2, FR-12). A right has one row per class; at a single-class office a right has exactly one.'
       Columns = $ClassColumns
       Keys = @(
           @{ Schema = 'sprk_iptrademarkclass_rightclass'; Display = 'Right and Nice class (unique)'; Attrs = @('sprk_rightid', 'sprk_niceclass') }
           @{ Schema = 'sprk_iptrademarkclass_source'; Display = 'Class source system and id (landing)'; Attrs = @('sprk_sourcesystem', 'sprk_sourceid') }
       ) }
    @{ Name = $Item; Display = 'IP Design Item'; Plural = 'IP Design Items'; Ownership = 'UserOwned'; PrimaryLen = 400; Primary = 'Design title'
       Desc = 'One design within a design right (design 5.2, FR-12): its own number, Locarno class, status and representation. One filing holds up to 50 (EU) or 100 (Hague) designs, each renewed or surrendered on its own.'
       Columns = $ItemColumns
       Keys = @(
           @{ Schema = 'sprk_ipdesignitem_rightitem'; Display = 'Right and item number (unique)'; Attrs = @('sprk_rightid', 'sprk_itemnumber') }
           @{ Schema = 'sprk_ipdesignitem_source'; Display = 'Item source system and id (landing)'; Attrs = @('sprk_sourcesystem', 'sprk_sourceid') }
       ) }
)

# ── Local definition builders ────────────────────────────────────────────────────────────────────────────────────
function New-IntDef([string]$Schema, [string]$Display, [string]$Description, [int]$Min, [int]$Max) {
    @{ '@odata.type' = 'Microsoft.Dynamics.CRM.IntegerAttributeMetadata'; SchemaName = $Schema; DisplayName = New-Label $Display
       Description = New-Label $Description; RequiredLevel = @{ Value = 'None' }; Format = 'None'; MinValue = $Min; MaxValue = $Max }
}

$ModeText = if ($Apply) { 'APPLY' } elseif ($Verify) { 'VERIFY (read-only)' } elseif ($Probe) { 'PROBE (writes and deletes test rows)' } else { 'DRY RUN (read-only; pass -Apply to write)' }
Write-Host ''
Write-Host "Set-IpClassDesignSchema  -  $ModeText" -ForegroundColor White
Write-Host "Environment: $EnvironmentUrl   Tables: $Class, $Item   Solution: $SolutionUniqueName"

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

function Add-SpecColumn([string]$Table, $c) {
    switch ($c.K) {
        'Str' { Add-Column $c.N (New-StringDef $c.S $c.D $c.Desc $c.Max) 'String' }
        'Memo' { Add-Column $c.N (New-MemoDef $c.S $c.D $c.Desc $c.Max) 'Memo' }
        'Date' { Add-Column $c.N (New-DateOnlyDef $c.S $c.D $c.Desc) 'DateTime' }
        'DateTime' { Add-Column $c.N (New-DateTimeDef $c.S $c.D $c.Desc) 'DateTime' }
        'Int' {
            Add-Column $c.N (New-IntDef $c.S $c.D $c.Desc $c.Min $c.Max) 'Integer'
            if ($c.Level -ne 'None') { Set-IntegerRequiredLevel -Table $Table -Column $c.N -Level $c.Level }
        }
        'Local' { Add-LocalChoice -Column $c.N -Schema $c.S -Display $c.D -Description $c.Desc -Labels $c.Labels }
        'Lookup' {
            $rel = if ($c.Rel) { $c.Rel } else { "sprk_$($c.Target)_$($Table)_$($c.N)" }
            Add-Lookup -Column $c.N -SchemaName $c.S -RelSchema $rel -Target $c.Target -Display $c.D -Description $c.Desc -DeleteBehavior $c.Delete -MenuBehavior $c.Menu
            if ($c.Level -ne 'None') { Set-LookupRequiredLevel -Table $Table -Column $c.N -Level $c.Level }
        }
    }
}

# ── Verify helpers ───────────────────────────────────────────────────────────────────────────────────────────────
$AttrType = @{ Str = 'String'; Memo = 'Memo'; Date = 'DateTime'; DateTime = 'DateTime'; Int = 'Integer'; Local = 'Picklist'; Lookup = 'Lookup' }

function Read-TableChecks($t) {
    $table = $t.Name
    Write-Host "  -- $table" -ForegroundColor White
    $script:Step = "checking table $table"
    $ent = Get-DvOrNull "EntityDefinitions(LogicalName='$table')?`$select=MetadataId,LogicalName,OwnershipType,PrimaryNameAttribute,IsAuditEnabled" -Retries 2
    if (-not $ent) { Report 'MISSING' "table $table"; return $null }
    if ($ent.OwnershipType -ne $t.Ownership) { Report 'FAIL' "$table is $($ent.OwnershipType), expected $($t.Ownership)" } else { Report 'OK' "table $table ($($t.Ownership), primary name $($ent.PrimaryNameAttribute))" }
    if ($ent.IsAuditEnabled.Value -ne $true) { Report 'FAIL' "$table audit is not enabled" } else { Report 'OK' "$table audit enabled" }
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
        elseif ($c.K -eq 'Int') {
            $ia = Get-DvOrNull "EntityDefinitions(LogicalName='$table')/Attributes(LogicalName='$($c.N)')/Microsoft.Dynamics.CRM.IntegerAttributeMetadata?`$select=MinValue,MaxValue" -Retries 2
            if (-not $ia -or [int]$ia.MinValue -ne $c.Min -or [int]$ia.MaxValue -ne $c.Max) { Report 'FAIL' "$table.$($c.N) range is $($ia.MinValue)..$($ia.MaxValue), expected $($c.Min)..$($c.Max)"; continue }
            if ($c.Level -ne 'None' -and $a.RequiredLevel.Value -ne $c.Level) { Report 'FAIL' "$table.$($c.N) is '$($a.RequiredLevel.Value)', expected $($c.Level)"; continue }
            $extra = ", $($c.Min)..$($c.Max)$(if ($c.Level -ne 'None') { ', ' + $c.Level })"
        }
        elseif ($c.K -eq 'Local') {
            $have = @(Get-PicklistLabels $table $c.N)
            if ($have.Count -ne $c.Labels.Count -or @($have | Where-Object { $_ -notin $c.Labels }).Count -gt 0) { Report 'FAIL' "$table.$($c.N) options are [$($have -join ', ')], expected [$($c.Labels -join ', ')]"; continue }
            $extra = " ($($have.Count) options)"
        }
        Report 'OK' "$table.$($c.N) ($($c.K)$extra)"
    }
    return $ent
}

function Read-Checks {
    $script:Gaps.Clear()
    $ents = @{}
    foreach ($t in $Tables) { $ents[$t.Name] = Read-TableChecks $t }
    if ($script:Gaps | Where-Object { $_ -like 'table *' }) { return }

    Write-Host '  -- relationships' -ForegroundColor White
    # No hierarchical relationship on either new table; sprk_ipright keeps exactly its one (sprk_parentrightid).
    foreach ($name in @($Class, $Item, $Right)) {
        $h = Get-IpList "EntityDefinitions(LogicalName='$name')/OneToManyRelationships?`$filter=IsHierarchical eq true&`$select=SchemaName,ReferencingAttribute,ReferencedEntity,ReferencingEntity" "the hierarchical relationships of $name"
        if (-not $h) { continue }
        $list = @($h.Rows)
        if ($name -eq $Right) {
            if ($list.Count -ne 1) { Report 'FAIL' "$Right has $($list.Count) hierarchical relationships, expected exactly 1 (classes and items are rows, never a second hierarchy)" }
            elseif ($list[0].ReferencingAttribute -ne 'sprk_parentrightid') { Report 'FAIL' "$Right hierarchical relationship is on $($list[0].ReferencingAttribute), expected sprk_parentrightid" }
            else { Report 'OK' "$Right still has exactly one hierarchical self-relationship ($($list[0].SchemaName)); the new lookups are plain" }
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
    if ($script:Gaps.Count -eq $gapsBefore) { Report 'INFO' 'relationship delete behaviours match the specification (Restrict on the right and family lookups, RemoveLink on the representation document)' }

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

    Write-Host '  -- negative checks (no renewal, fee or rule column; no plugin)' -ForegroundColor White
    foreach ($t in $Tables) {
        $columns = Get-IpList "EntityDefinitions(LogicalName='$($t.Name)')/Attributes?`$select=LogicalName,DisplayName,AttributeOf" "the columns of $($t.Name)"
        if ($columns) {
            $labelled = @($columns.Rows | Where-Object { $_.LogicalName -like 'sprk_*' -and -not $_.AttributeOf })
            $hits = @($labelled | Where-Object { "$($_.LogicalName) $($_.DisplayName.UserLocalizedLabel.Label)" -match 'renew|annuit|fee|rule|deadline' -and $_.LogicalName -notin $RenewalAllowed -and $_.LogicalName -notlike '*_base' })
            if ($hits.Count -gt 0) { Report 'FAIL' "$($t.Name) has renewal-, fee- or rule-named column(s): $(($hits | ForEach-Object { $_.LogicalName }) -join ', ') (FR-21)" }
            else { Report 'OK' "$($t.Name): no renewal, fee or rule column" }
        }
        Test-IpPluginSteps $t.Name
    }

    Write-Host '  -- onboarding lookup' -ForegroundColor White
    $script:Step = "checking table $ImportBatchTable"
    $ib = Get-DvOrNull "EntityDefinitions(LogicalName='$ImportBatchTable')?`$select=LogicalName" -Retries 1
    foreach ($t in $Tables) {
        if (-not $ib) { Report 'DEFERRED' "$ImportBatchTable does not exist in this environment: $($t.Name).sprk_importbatchid not added (notes/defer-issues.md DEF-1; later column-only change)" }
        elseif (-not (Get-Attr $t.Name 'sprk_importbatchid')) { Report 'MISSING' "$($t.Name).sprk_importbatchid (onboarding's $ImportBatchTable exists)" }
        else {
            $gap = Get-LookupDeleteGap $t.Name 'sprk_importbatchid' 'Restrict'
            if ($gap) { Report 'FAIL' $gap } else { Report 'OK' "$($t.Name).sprk_importbatchid (delete Restrict)" }
        }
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

# ── Probe (proves the two tables with real rows, then deletes them) ──────────────────────────────────────────────
function Invoke-Probe {
    $set = @{}
    foreach ($n in @($Class, $Item, $Right, $Family)) {
        $script:Step = "-Probe: reading table $n"
        $set[$n] = (Get-DvOrNull "EntityDefinitions(LogicalName='$n')?`$select=EntitySetName" -Retries 2).EntitySetName
        if (-not $set[$n]) { throw "Table $n does not exist yet; run task 012 / -Apply first." }
    }
    $script:Step = '-Probe: reading the option sets'
    $iptype = { param($label) (Get-DvOrNull "GlobalOptionSetDefinitions(Name='sprk_iptype')/Microsoft.Dynamics.CRM.OptionSetMetadata?`$select=Options").Options |
        Where-Object { $_.Label.UserLocalizedLabel.Label -eq $label } | Select-Object -First 1 }
    $tm = & $iptype 'Trademark'
    $des = & $iptype 'Design'
    $basisOpt = @{}; foreach ($o in ((Get-DvOrNull "EntityDefinitions(LogicalName='$Class')/Attributes(LogicalName='sprk_filingbasis')/Microsoft.Dynamics.CRM.PicklistAttributeMetadata?`$select=LogicalName&`$expand=OptionSet(`$select=Options)").OptionSet.Options)) { $basisOpt[$o.Label.UserLocalizedLabel.Label] = $o.Value }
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
        $famT = Add-ProbeRow $Family @{ sprk_name = 'IP050 PROBE trademark family'; sprk_iptype = $tm.Value }
        $rT = Add-ProbeRow $Right @{ sprk_name = 'IP050 PROBE trademark right'; 'sprk_FamilyId@odata.bind' = "/$($set[$Family])($famT)"; sprk_iptype = $tm.Value }
        $rT2 = Add-ProbeRow $Right @{ sprk_name = 'IP050 PROBE trademark right 2'; 'sprk_FamilyId@odata.bind' = "/$($set[$Family])($famT)"; sprk_iptype = $tm.Value }
        $famD = Add-ProbeRow $Family @{ sprk_name = 'IP050 PROBE design family'; sprk_iptype = $des.Value }
        $rD = Add-ProbeRow $Right @{ sprk_name = 'IP050 PROBE design right'; 'sprk_FamilyId@odata.bind' = "/$($set[$Family])($famD)"; sprk_iptype = $des.Value }

        # A: two classes on one right with different filing bases (1(a) and 44(e)) and use dates.
        $c9 = Add-ProbeRow $Class @{ sprk_name = 'IP050 PROBE class 9'; sprk_niceclass = 9; sprk_niceedition = '12-2024'; sprk_goodsservices = 'Computer software'
                                     sprk_filingbasis = $basisOpt['Use in commerce (1(a))']; sprk_firstusedate = '2020-01-15'; sprk_firstuseincommercedate = '2020-03-01'
                                     'sprk_RightId@odata.bind' = "/$($set[$Right])($rT)"; 'sprk_RegardingIPFamily@odata.bind' = "/$($set[$Family])($famT)" }
        $c42 = Add-ProbeRow $Class @{ sprk_name = 'IP050 PROBE class 42'; sprk_niceclass = 42; sprk_filingbasis = $basisOpt['Foreign registration (44(e))']
                                      'sprk_RightId@odata.bind' = "/$($set[$Right])($rT)" }
        $script:Step = "-Probe: reading back the test rows of $Class"
        $rows = @((Invoke-Dv "$($set[$Class])?`$select=sprk_niceclass,sprk_filingbasis,sprk_firstusedate,sprk_firstuseincommercedate&`$filter=_sprk_rightid_value eq $rT&`$orderby=sprk_niceclass asc").value)
        if ($rows.Count -eq 2 -and $rows[0].sprk_filingbasis -eq $basisOpt['Use in commerce (1(a))'] -and $rows[1].sprk_filingbasis -eq $basisOpt['Foreign registration (44(e))'] -and $rows[0].sprk_firstusedate -eq '2020-01-15' -and $rows[0].sprk_firstuseincommercedate -eq '2020-03-01') {
            $results.Add('PASS  two class rows on one right carry different filing bases (1(a) and 44(e)) and the use dates read back')
        } else { $failed = $true; $results.Add("FAIL  per-class filing basis did not read back as written ($($rows.Count) rows)") }

        # B: the same right and class number twice is refused by the key; the same class number on another right is fine.
        $dup = Test-Refused { Add-ProbeRow $Class @{ sprk_name = 'IP050 PROBE class 9 again'; sprk_niceclass = 9; 'sprk_RightId@odata.bind' = "/$($set[$Right])($rT)" } }
        if (Test-IpKeyRefusal $script:RefusalStatus $dup) { $results.Add('PASS  a second class row with the same right and class number was refused (alternate key)') }
        else { $failed = $true; $results.Add("FAIL  a duplicate right + class number was not refused (message: $(if ($dup) { Get-IpStatusText $script:RefusalStatus }))") }
        $other = Test-Refused { Add-ProbeRow $Class @{ sprk_name = 'IP050 PROBE class 9 on another right'; sprk_niceclass = 9; 'sprk_RightId@odata.bind' = "/$($set[$Right])($rT2)" } }
        if (-not $other) { $results.Add('PASS  the same class number on another right was written') } else { $failed = $true; $results.Add("FAIL  class 9 on another right was refused (message: $(Get-IpStatusText $script:RefusalStatus))") }

        # C: a class without a right or without a class number is refused (SystemRequired).
        # The platform refuses a missing required value with HTTP 400; a failure of any other kind shows nothing about the column.
        $noRight = Test-Refused { Add-ProbeRow $Class @{ sprk_name = 'IP050 PROBE no right'; sprk_niceclass = 5 } }
        if ($noRight -and $script:RefusalStatus -eq 400) { $results.Add('PASS  a class row with no right was refused') }
        elseif ($noRight) { $failed = $true; $results.Add("FAIL  a class row with no right was not shown to be refused (message: $(Get-IpStatusText $script:RefusalStatus))") }
        else { $failed = $true; $results.Add('FAIL  a class row with no right was accepted') }
        $noClass = Test-Refused { Add-ProbeRow $Class @{ sprk_name = 'IP050 PROBE no class'; 'sprk_RightId@odata.bind' = "/$($set[$Right])($rT)" } }
        if ($noClass -and $script:RefusalStatus -eq 400) { $results.Add('PASS  a class row with no class number was refused') }
        elseif ($noClass) { $failed = $true; $results.Add("FAIL  a class row with no class number was not shown to be refused (message: $(Get-IpStatusText $script:RefusalStatus))") }
        else { $failed = $true; $results.Add('FAIL  a class row with no class number was accepted') }
        $badClass = Test-Refused { Add-ProbeRow $Class @{ sprk_name = 'IP050 PROBE class 46'; sprk_niceclass = 46; 'sprk_RightId@odata.bind' = "/$($set[$Right])($rT)" } }
        if ($badClass -and $script:RefusalStatus -eq 400) { $results.Add('PASS  class number 46 (outside 1-45) was refused') }
        elseif ($badClass) { $failed = $true; $results.Add("FAIL  class number 46 was not shown to be refused (message: $(Get-IpStatusText $script:RefusalStatus))") }
        else { $failed = $true; $results.Add('FAIL  class number 46 was accepted') }

        # D: retrieve by the right + class key.
        $byKey = Test-Refused { Invoke-Dv -Path "$($set[$Class])(_sprk_rightid_value=$rT,sprk_niceclass=42)?`$select=sprk_name" -NoRetry }
        if (-not $byKey) { $results.Add('PASS  retrieve by the right + class key works (_sprk_rightid_value form)') } else { $failed = $true; $results.Add("FAIL  retrieve by the right + class key failed: $(Get-IpStatusText $script:RefusalStatus)") }

        # E: design items: two items on one right, the duplicate refused, retrieve by key.
        $i1 = Add-ProbeRow $Item @{ sprk_name = 'IP050 PROBE design 1'; sprk_itemnumber = 1; sprk_designnumber = '002345678-0001'; sprk_designnumbernorm = '0023456780001'; sprk_locarnoclass = '14-03'
                                    sprk_productindication = 'Mobile phone'; 'sprk_RightId@odata.bind' = "/$($set[$Right])($rD)"; 'sprk_RegardingIPFamily@odata.bind' = "/$($set[$Family])($famD)" }
        $i2 = Add-ProbeRow $Item @{ sprk_name = 'IP050 PROBE design 2'; sprk_itemnumber = 2; sprk_locarnoclass = '09-01'; 'sprk_RightId@odata.bind' = "/$($set[$Right])($rD)" }
        $script:Step = "-Probe: reading back the test rows of $Item"
        $n = @((Invoke-Dv "$($set[$Item])?`$select=sprk_name&`$filter=_sprk_rightid_value eq $rD").value).Count
        $read1 = Invoke-Dv "$($set[$Item])($i1)?`$select=sprk_itemnumber,sprk_designnumber,sprk_locarnoclass,_sprk_regardingipfamily_value"
        if ($n -eq 2 -and $read1.sprk_itemnumber -eq 1 -and $read1.sprk_locarnoclass -eq '14-03' -and $read1._sprk_regardingipfamily_value -eq $famD) { $results.Add('PASS  two design items on one right saved with their own number, Locarno class and family stamp') }
        else { $failed = $true; $results.Add("FAIL  design items did not read back as written ($n rows)") }
        $dupI = Test-Refused { Add-ProbeRow $Item @{ sprk_name = 'IP050 PROBE design 1 again'; sprk_itemnumber = 1; 'sprk_RightId@odata.bind' = "/$($set[$Right])($rD)" } }
        if (Test-IpKeyRefusal $script:RefusalStatus $dupI) { $results.Add('PASS  a second design item with the same right and item number was refused (alternate key)') }
        else { $failed = $true; $results.Add("FAIL  a duplicate right + item number was not refused (message: $(if ($dupI) { Get-IpStatusText $script:RefusalStatus }))") }
        $noRightI = Test-Refused { Add-ProbeRow $Item @{ sprk_name = 'IP050 PROBE no right'; sprk_itemnumber = 9 } }
        if ($noRightI -and $script:RefusalStatus -eq 400) { $results.Add('PASS  a design item with no right was refused') }
        elseif ($noRightI) { $failed = $true; $results.Add("FAIL  a design item with no right was not shown to be refused (message: $(Get-IpStatusText $script:RefusalStatus))") }
        else { $failed = $true; $results.Add('FAIL  a design item with no right was accepted') }
        $byKeyI = Test-Refused { Invoke-Dv -Path "$($set[$Item])(_sprk_rightid_value=$rD,sprk_itemnumber=2)?`$select=sprk_name" -NoRetry }
        if (-not $byKeyI) { $results.Add('PASS  retrieve by the right + item number key works') } else { $failed = $true; $results.Add("FAIL  retrieve by the right + item key failed: $(Get-IpStatusText $script:RefusalStatus)") }

        # F: source key (landing contract) on both tables: a duplicate system + id is refused; null sources are both written (above).
        foreach ($spec in @(@{ T = $Class; Right = $rT; Col = 'sprk_niceclass'; V1 = 10; V2 = 11 }, @{ T = $Item; Right = $rD; Col = 'sprk_itemnumber'; V1 = 10; V2 = 11 })) {
            $b1 = @{ sprk_name = "IP050 PROBE source $($spec.V1)"; sprk_sourcesystem = 'IP050PROBE'; sprk_sourceid = 'S1'; 'sprk_RightId@odata.bind' = "/$($set[$Right])($($spec.Right))" }
            $b1[$spec.Col] = $spec.V1
            $b2 = @{ sprk_name = "IP050 PROBE source $($spec.V2)"; sprk_sourcesystem = 'IP050PROBE'; sprk_sourceid = 'S1'; 'sprk_RightId@odata.bind' = "/$($set[$Right])($($spec.Right))" }
            $b2[$spec.Col] = $spec.V2
            Add-ProbeRow $spec.T $b1 | Out-Null
            $dupS = Test-Refused { Add-ProbeRow $spec.T $b2 }
            if (Test-IpKeyRefusal $script:RefusalStatus $dupS) { $results.Add("PASS  $($spec.T): a second row with the same source system and id was refused (alternate key)") }
            else { $failed = $true; $results.Add("FAIL  $($spec.T): a duplicate source key was not refused (message: $(if ($dupS) { Get-IpStatusText $script:RefusalStatus }))") }
            $bySrc = Test-Refused { Invoke-Dv -Path "$($set[$spec.T])(sprk_sourcesystem='IP050PROBE',sprk_sourceid='S1')?`$select=sprk_name" -NoRetry }
            if (-not $bySrc) { $results.Add("PASS  $($spec.T): retrieve by the source key works") } else { $failed = $true; $results.Add("FAIL  $($spec.T): retrieve by the source key failed: $(Get-IpStatusText $script:RefusalStatus)") }
        }
    }
    catch { $failed = $true; $results.Add("FAIL  probe stopped: $(Get-DvFailure $_ $script:Step)") }
    finally {
        # Delete in reverse creation order: classes and items, rights, families (Restrict relationships).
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
    Write-Host 'PROBE PASS: class and design item rows, the required lookups, the per-class filing basis and the keys behave as designed.' -ForegroundColor Green
}

# ── Main ─────────────────────────────────────────────────────────────────────────────────────────────────────────
# Where the run is, for the message of a failed call.
$Step = 'reading Dataverse'
try {
    if ($Probe) { Invoke-Probe; exit 0 }

    if (-not $Verify) {
        Write-Host ''
        Write-Host '1. Prerequisites' -ForegroundColor Cyan
        foreach ($need in @($Right, $Family, $Document)) {
            $Step = "reading table $need"
            if (-not (Test-TableKnown $need)) { throw "Table $need does not exist in $EnvironmentUrl (task 012 creates the IP tables; $Document is a platform table)." }
            Write-Host "  found    table $need" -ForegroundColor Yellow
        }

        Write-Host ''
        Write-Host '2. Tables' -ForegroundColor Cyan
        foreach ($t in $Tables) {
            $Step = "table $($t.Name)"
            Add-Table -Table $t.Name -Display $t.Display -Plural $t.Plural -Description $t.Desc -PrimaryColumn 'sprk_name' -PrimaryDisplay 'Name' `
                -PrimaryDescription $t.Primary -PrimaryLength $t.PrimaryLen -Ownership $t.Ownership -PrimarySchema 'sprk_name'
            Set-PrimaryNameLength -Table $t.Name -Column 'sprk_name' -Wanted $t.PrimaryLen
            Set-PrimaryNameRequired -Table $t.Name -Column 'sprk_name'
            Set-TableAudit $t.Name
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
            $Step = "column $($t.Name).sprk_importbatchid"
            if (Test-TableKnown $ImportBatchTable) {
                Add-Lookup -Column 'sprk_importbatchid' -SchemaName 'sprk_ImportBatchId' -RelSchema "sprk_importbatch_$($t.Name)_importbatchid" -Target $ImportBatchTable `
                    -Display 'Import Batch' -Description 'Landing contract: the onboarding import batch that created the record.' -MenuBehavior DoNotDisplay -DeleteBehavior 'Restrict' -EnforceDelete
            }
            else { Write-Host "  DEFERRED $($t.Name).sprk_importbatchid: $ImportBatchTable does not exist yet (notes/defer-issues.md DEF-1)" -ForegroundColor DarkYellow }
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
        Write-Host "PASS: every column, relationship and alternate key of $Class and $Item is present and Active." -ForegroundColor Green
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
