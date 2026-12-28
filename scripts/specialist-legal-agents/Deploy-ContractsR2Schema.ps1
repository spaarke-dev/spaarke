<#
.SYNOPSIS
    specialist-legal-agents-contracts-r2 task 040 - additive DEV Dataverse deploy: the two agent-profile tables, the
    sprk_playbookrun columns, the msa / dpa agreement types, and the project's four Action rows (agreement-position-plan, -redline-summary,
    -key-terms, -obligations) and their Binding rows (-ActionCodes selects; default all four).
    PLAN MODE BY DEFAULT: it only reads. Writes happen only with -Apply.

.DESCRIPTION
    Source of truth is the repo, not this script's text: table, column, label, description, length and requirement data
    are READ from src/dataverse/solutions/SpaarkeMaster/Entities/{sprk_agentprofile,sprk_agentprofileversion,sprk_playbookrun}/Entity.xml
    at run time. This script adds only what the XML cannot say for a Web API create: the column kind, the lookup target and
    relationship names, and the delete behaviour (taken from Other/Relationships/*.xml and docs/data-model/sprk_agentprofile.md).

    Idempotent and additive. Every item is check-then-create. An existing item that already has the right shape is skipped; an
    existing item of another type, or a text / memo / whole-number column of another length (new tables: not equal; sprk_playbookrun:
    shorter than the store limit) is reported as MISMATCH and NEVER changed. Nothing is deleted, retyped or relabelled.

    Items (-Item selects; default All):
      Tables         1  sprk_agentprofile and sprk_agentprofileversion (user-owned, audit on), every column, choice, lookup
                        (incl. self-lookup sprk_roleprofile, Restrict, and sprk_activeversion, RemoveLink).
      PlaybookRun    2  the seven new sprk_playbookrun columns (sprk_profilehash, sprk_profileversion lookup Restrict,
                        sprk_gatedecision, sprk_routecode, sprk_reviewref, sprk_conversationhash, sprk_agenthash). Lengths must be
                        at least the PlaybookRunRecordStore limits (route code 50, review ref 100, hashes 128, gate decision 100).
      AgreementTypes 3  rows msa and dpa in sprk_agreementtype (pre-minted ids from infra/dataverse/sprk_agreementtype-rows.json).
                        The practice map infra/dataverse/agreement-practice-map.json has NO Dataverse target (a repo file; nothing
                        in src reads it at run time), so nothing is loaded for it.
      Action         4a each selected Action row, through scripts/ebilling/Ensure-ActionRow.ps1 (which calls
                        scripts/Deploy-ActionMirrors.ps1 -Filter <code>: prompt, output schema, input schema).
      Consumer       4b ONLY the <code>/default/* row of sprk_playbookconsumer for each selected code (alternate-key upsert).
                        Load these only after the DEV BFF carries the consumer types (task 041): a Binding row whose consumer type the
                        running BFF lacks makes /healthz/catalog return 503. The shared
                        loader scripts/dataverse/Seed-PlaybookConsumers.ps1 cannot be scoped to one row (it upserts every mirror row
                        and its -DryRun makes no Dataverse call), so this script carries the one-row upsert.
      Roles          5  NOT here. Roles go through scripts/Set-FeatureRolePrivileges.ps1 driven by config/feature-role-privileges.json
                        (gap CR2-AGENTPROFILE), which also pins the role XML files in tests. See the task 040 report.

    Safety: refuses any environment but spaarkedev1; refuses to write the sprk_analysisaction / Binding row keyed
    agreement-review (production); the only Actions it can write are the four in -ActionCodes. Publishes only the entities it touched.

    Baseline of the production row (read-only, run before and after the deploy):
      -BaselinePath <file>        write id, modifiedon, versionnumber of the agreement-review Action and every Binding that uses it
      -VerifyBaselinePath <file>  re-read and compare; exit 1 on any difference to a protected row

.PARAMETER Apply
    Write mode. Without it the script never writes. With it, the script first runs a full plan pass and stops (exit 2) when it finds
    a mismatch, then applies.

.EXAMPLE
    pwsh scripts/specialist-legal-agents/Deploy-ContractsR2Schema.ps1                       # plan (read-only)
    pwsh scripts/specialist-legal-agents/Deploy-ContractsR2Schema.ps1 -Item Tables,PlaybookRun
    pwsh scripts/specialist-legal-agents/Deploy-ContractsR2Schema.ps1 -Item Tables,PlaybookRun -Apply

.NOTES
    Exit codes: 0 = done, 1 = error, 2 = mismatch / escalation (nothing further written).
    Helpers: scripts/ebilling/EbillingSchema.psm1 (shared Web API plumbing; read, not changed).
#>

using module ..\ebilling\EbillingSchema.psm1

[CmdletBinding()]
param(
    [string]$EnvironmentUrl = $(if ($env:DATAVERSE_URL) { $env:DATAVERSE_URL } else { 'https://spaarkedev1.crm.dynamics.com' }),
    [string]$SolutionUniqueName = 'SpaarkeMaster',
    [ValidateSet('All', 'Tables', 'PlaybookRun', 'AgreementTypes', 'Action', 'Consumer')][string[]]$Item = @('All'),
    # The project's Actions (tasks 010, 021, 022, 023). The Action and Consumer items run once per code listed here.
    [ValidateSet('agreement-position-plan', 'agreement-redline-summary', 'agreement-key-terms', 'agreement-obligations')]
    [string[]]$ActionCodes = @('agreement-position-plan', 'agreement-redline-summary', 'agreement-key-terms', 'agreement-obligations'),
    [switch]$Apply,
    [string]$BaselinePath,
    [string]$VerifyBaselinePath
)

$ErrorActionPreference = 'Stop'
$EnvironmentUrl = $EnvironmentUrl.TrimEnd('/')
if ($EnvironmentUrl -ne 'https://spaarkedev1.crm.dynamics.com') { throw "This script targets DEV (spaarkedev1) only; got $EnvironmentUrl." }

$RepoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
$EntitiesDir = Join-Path $RepoRoot 'src\dataverse\solutions\SpaarkeMaster\Entities'
$ProductionKey = 'agreement-review'
# Set per code by Invoke-AllPasses; the Action and Consumer passes read these two.
$ActionCode = $null
$ConsumerKey = $null
$all = $Item -contains 'All'
function Want([string]$n) { return $all -or ($Item -contains $n) }

# Store limits from PlaybookRunRecordStore.cs (RouteCodeMaxLength 50, HashMaxLength 128, ShortTextMaxLength 100).
$StoreMin = @{ sprk_routecode = 50; sprk_reviewref = 100; sprk_profilehash = 128; sprk_conversationhash = 128; sprk_agenthash = 128; sprk_gatedecision = 100 }

# ---------------------------------------------------------------------------------------------------------------
# What the XML cannot say: kind, lookup target, relationship name, delete behaviour, schema-name casing.
# ---------------------------------------------------------------------------------------------------------------
$Tables = @(
    @{ Name = 'sprk_agentprofile'; Item = 'Tables'; Create = $true; Exact = $true; Columns = @(
        @{ C = 'sprk_layer';       S = 'sprk_Layer';       Kind = 'Choice'; Labels = @('Firm', 'Role', 'Person', 'Matter') }
        @{ C = 'sprk_practicekey'; S = 'sprk_PracticeKey'; Kind = 'Text' }
        @{ C = 'sprk_owneruser';   S = 'sprk_OwnerUser';   Kind = 'Lookup'; Target = 'systemuser';              Rel = 'sprk_systemuser_sprk_agentprofile_owneruser'; Delete = 'RemoveLink' }
        @{ C = 'sprk_matter';      S = 'sprk_Matter';      Kind = 'Lookup'; Target = 'sprk_matter';             Rel = 'sprk_agentprofile_matter';                    Delete = 'RemoveLink' }
        @{ C = 'sprk_activeversion'; S = 'sprk_ActiveVersion'; Kind = 'Lookup'; Target = 'sprk_agentprofileversion'; Rel = 'sprk_agentprofile_activeversion';       Delete = 'RemoveLink' }
        @{ C = 'sprk_roleprofile'; S = 'sprk_RoleProfile'; Kind = 'Lookup'; Target = 'sprk_agentprofile';       Rel = 'sprk_agentprofile_roleprofile';               Delete = 'Restrict' }
    ) }
    @{ Name = 'sprk_agentprofileversion'; Item = 'Tables'; Create = $true; Exact = $true; Columns = @(
        @{ C = 'sprk_agentprofile';  S = 'sprk_AgentProfile';  Kind = 'Lookup'; Target = 'sprk_agentprofile'; Rel = 'sprk_agentprofileversion_agentprofile'; Delete = 'Restrict' }
        @{ C = 'sprk_versionnumber'; S = 'sprk_VersionNumber'; Kind = 'Int' }
        @{ C = 'sprk_layerjson';     S = 'sprk_LayerJson';     Kind = 'Memo' }
        @{ C = 'sprk_compiledjson';  S = 'sprk_CompiledJson';  Kind = 'Memo' }
        @{ C = 'sprk_ratchetresult'; S = 'sprk_RatchetResult'; Kind = 'Memo' }
        @{ C = 'sprk_modeltier';     S = 'sprk_ModelTier';     Kind = 'GlobalChoice'; GlobalSet = 'sprk_aimodeltier' }
    ) }
    @{ Name = 'sprk_playbookrun'; Item = 'PlaybookRun'; Create = $false; Exact = $false; Columns = @(
        @{ C = 'sprk_profilehash';       S = 'sprk_ProfileHash';       Kind = 'Text' }
        @{ C = 'sprk_gatedecision';      S = 'sprk_GateDecision';      Kind = 'Text' }
        @{ C = 'sprk_routecode';         S = 'sprk_RouteCode';         Kind = 'Text' }
        @{ C = 'sprk_reviewref';         S = 'sprk_ReviewRef';         Kind = 'Text' }
        @{ C = 'sprk_conversationhash';  S = 'sprk_ConversationHash';  Kind = 'Text' }
        @{ C = 'sprk_agenthash';         S = 'sprk_AgentHash';         Kind = 'Text' }
        @{ C = 'sprk_profileversion';    S = 'sprk_ProfileVersion';    Kind = 'Lookup'; Target = 'sprk_agentprofileversion'; Rel = 'sprk_agentprofileversion_playbookrun_profileversion'; Delete = 'Restrict' }
    ) }
)

# ---------------------------------------------------------------------------------------------------------------
# Source (Entity.xml) readers
# ---------------------------------------------------------------------------------------------------------------
$script:XmlCache = @{}
function Get-SourceEntity([string]$Table) {
    if (-not $script:XmlCache.ContainsKey($Table)) {
        $f = Join-Path $EntitiesDir "$Table\Entity.xml"
        if (-not (Test-Path $f)) { throw "Source not found: $f" }
        [xml]$x = Get-Content $f -Raw -Encoding UTF8
        $script:XmlCache[$Table] = $x.Entity.EntityInfo.entity
    }
    return $script:XmlCache[$Table]
}
function Get-SourceAttr([string]$Table, [string]$Column) {
    $a = (Get-SourceEntity $Table).attributes.attribute | Where-Object { $_.LogicalName -eq $Column } | Select-Object -First 1
    if (-not $a) { throw "$Table.$Column is not in the source Entity.xml." }
    return $a
}
function Get-SrcText($node) { return ([string]$node).Trim() }
function Get-SrcRequired([string]$Table, [string]$Column) {
    switch ((Get-SourceAttr $Table $Column).RequiredLevel) { 'required' { 'ApplicationRequired' } 'systemrequired' { 'SystemRequired' } default { 'None' } }
}

# ---------------------------------------------------------------------------------------------------------------
# Plan bookkeeping
# ---------------------------------------------------------------------------------------------------------------
$script:Plan = [System.Collections.Generic.List[object]]::new()
$script:Dry = $true
$script:StepOverride = $null
$script:HadMismatch = $false
$script:HadError = $false

function Add-PlanRow([string]$Component, [string]$Action, [string]$Detail = '') {
    $script:Plan.Add([pscustomobject]@{ Component = $Component; Action = $Action; Detail = $Detail })
    if ($Action -eq 'mismatch') { $script:HadMismatch = $true }
    if ($Action -eq 'error') { $script:HadError = $true }
}

# Runs one helper call and turns its tally movement into a plan row. A mismatch (EscalationException) stops an -Apply pass and is
# only reported on a plan pass.
function Invoke-Step([string]$Component, [scriptblock]$Body) {
    $script:StepOverride = $null
    $c = $State.Created.Count; $s = $State.Skipped.Count; $x = $State.Changed.Count
    try { & $Body | Out-Null }
    catch [EscalationException] {
        Add-PlanRow $Component 'mismatch' $_.Exception.Message
        if (-not $script:Dry) { throw }
        return
    }
    catch {
        Add-PlanRow $Component 'error' $_.Exception.Message
        if (-not $script:Dry) { throw }
        return
    }
    if ($script:StepOverride) { Add-PlanRow $Component $script:StepOverride.Action $script:StepOverride.Detail; return }
    if ($State.Created.Count -gt $c) { Add-PlanRow $Component 'create' }
    elseif ($State.Changed.Count -gt $x) { Add-PlanRow $Component 'change' }
    elseif ($State.Skipped.Count -gt $s) { Add-PlanRow $Component 'skip' 'exists, same shape' }
    else { Add-PlanRow $Component 'skip' 'nothing to do' }
}

# An existing column of the right type must also have the right size. Reported, never changed.
function Test-ExistingShape([string]$Table, [hashtable]$Col, [bool]$Exact) {
    $attr = Get-Attr $Table $Col.C
    if (-not $attr) { return }                      # not there: the create path owns it
    $a = Get-SourceAttr $Table $Col.C
    $base = "EntityDefinitions(LogicalName='$Table')/Attributes(LogicalName='$($Col.C)')"
    $want = $null; $have = $null; $label = ''
    switch ($Col.Kind) {
        'Text' { $want = [int]$a.MaxLength; $have = (Get-DvOrNull "$base/Microsoft.Dynamics.CRM.StringAttributeMetadata?`$select=MaxLength").MaxLength; $label = 'text length' }
        'Memo' { $want = [int]$a.MaxLength; $have = (Get-DvOrNull "$base/Microsoft.Dynamics.CRM.MemoAttributeMetadata?`$select=MaxLength").MaxLength; $label = 'memo length' }
        'Int'  {
            $i = Get-DvOrNull "$base/Microsoft.Dynamics.CRM.IntegerAttributeMetadata?`$select=MinValue,MaxValue"
            if ($i -and ([int]$i.MinValue -ne [int]$a.MinValue -or [int]$i.MaxValue -ne [int]$a.MaxValue)) {
                $script:StepOverride = @{ Action = 'mismatch'; Detail = "whole number range $($i.MinValue)..$($i.MaxValue), source $($a.MinValue)..$($a.MaxValue)" }
            }
            return
        }
        default { return }
    }
    if ($null -eq $have) { return }
    $floor = if ($StoreMin.ContainsKey($Col.C)) { [Math]::Max($want, $StoreMin[$Col.C]) } else { $want }
    if ($Exact) {
        if ([int]$have -ne $want) { $script:StepOverride = @{ Action = 'mismatch'; Detail = "$label is $have, source says $want (not changed)" } }
    } elseif ([int]$have -lt $floor) {
        $script:StepOverride = @{ Action = 'mismatch'; Detail = "$label is $have, needs at least $floor (store limit; not changed)" }
    }
}

# ---------------------------------------------------------------------------------------------------------------
# Table-level helpers
# ---------------------------------------------------------------------------------------------------------------
function Set-TableAudit([string]$Table) {
    $path = "EntityDefinitions(LogicalName='$Table')"
    $ent = Get-DvOrNull $path -Retries 4
    if (-not $ent) {
        if ($script:Dry) { $State.Changed.Add("$Table auditing"); Write-Host "  WOULD SET auditing on $Table" -ForegroundColor Cyan; return }
        throw "$Table was not found."
    }
    if ($ent.IsAuditEnabled.Value -eq $true) { $State.Skipped.Add("$Table auditing"); Write-Host "  skipped  $Table auditing already on" -ForegroundColor Yellow; return }
    if ($script:Dry) { $State.Changed.Add("$Table auditing"); Write-Host "  WOULD SET auditing on $Table" -ForegroundColor Cyan; return }
    $ent.IsAuditEnabled.Value = $true
    Invoke-WhilePropagating { Invoke-Dv -Path "EntityDefinitions($($ent.MetadataId))" -Method PUT -Body $ent -ExtraHeaders @{ 'MSCRM.MergeLabels' = 'true' } | Out-Null }
    $chk = $null
    for ($i = 0; $i -lt 12; $i++) {
        $chk = Get-DvOrNull "$path`?`$select=IsAuditEnabled"
        if ($chk -and $chk.IsAuditEnabled.Value -eq $true) { break }
        Start-Sleep -Seconds 5
    }
    if (-not $chk -or $chk.IsAuditEnabled.Value -ne $true) { throw "$Table auditing is still off after the update." }
    $State.Changed.Add("$Table auditing"); Write-Host "  CHANGED  $Table auditing off -> on" -ForegroundColor Green
}

function Add-GlobalChoiceColumn([string]$Table, [hashtable]$Col, [string]$Display, [string]$Desc, [string]$Required) {
    $set = Get-DvOrNull "GlobalOptionSetDefinitions(Name='$($Col.GlobalSet)')?`$select=MetadataId,Name" -Retries 2
    if (-not $set) { throw [EscalationException]::new("Global option set '$($Col.GlobalSet)' does not exist in $EnvironmentUrl; $Table.$($Col.C) needs it.") }
    $attr = Get-Attr $Table $Col.C
    if ($attr) {
        Assert-AttrType $attr $Col.C 'Picklist'
        $pk = Get-DvOrNull "EntityDefinitions(LogicalName='$Table')/Attributes(LogicalName='$($Col.C)')/Microsoft.Dynamics.CRM.PicklistAttributeMetadata?`$select=LogicalName&`$expand=GlobalOptionSet(`$select=Name)"
        if ($pk.GlobalOptionSet.Name -ne $Col.GlobalSet) {
            throw [EscalationException]::new("$Table.$($Col.C) exists as a choice bound to '$($pk.GlobalOptionSet.Name)', source needs the global set '$($Col.GlobalSet)'.")
        }
    }
    $def = @{
        '@odata.type'                = 'Microsoft.Dynamics.CRM.PicklistAttributeMetadata'
        SchemaName                   = $Col.S
        DisplayName                  = New-Label $Display
        Description                  = New-Label $Desc
        RequiredLevel                = @{ Value = $Required }
        'GlobalOptionSet@odata.bind' = "/GlobalOptionSetDefinitions($($set.MetadataId))"
    }
    Add-Column $Col.C $def 'Picklist'
}

function Add-ColumnFromSource([string]$Table, [hashtable]$Col, [bool]$Exact) {
    $a = Get-SourceAttr $Table $Col.C
    $display = Get-SrcText $a.displaynames.displayname.description
    $desc = Get-SrcText $a.Descriptions.Description.description
    $req = Get-SrcRequired $Table $Col.C
    switch ($Col.Kind) {
        'Text' {
            Add-Column $Col.C (New-StringDef $Col.S $display $desc ([int]$a.MaxLength) 'Text' $req) 'String'
            Test-ExistingShape $Table $Col $Exact
        }
        'Memo' {
            Add-Column $Col.C (New-MemoDef $Col.S $display $desc ([int]$a.MaxLength)) 'Memo'
            Test-ExistingShape $Table $Col $Exact
        }
        'Int' {
            Add-Column $Col.C @{
                '@odata.type' = 'Microsoft.Dynamics.CRM.IntegerAttributeMetadata'
                SchemaName    = $Col.S
                DisplayName   = New-Label $display
                Description   = New-Label $desc
                RequiredLevel = @{ Value = $req }
                Format        = 'None'
                MinValue      = [int]$a.MinValue
                MaxValue      = [int]$a.MaxValue
            } 'Integer'
            Test-ExistingShape $Table $Col $Exact
        }
        'Choice' { Add-LocalChoice -Column $Col.C -Schema $Col.S -Display $display -Description $desc -Labels $Col.Labels -RequiredLevel $req }
        'GlobalChoice' { Add-GlobalChoiceColumn $Table $Col $display $desc $req }
        'Lookup' {
            Add-Lookup -Column $Col.C -SchemaName $Col.S -RelSchema $Col.Rel -Target $Col.Target -Display $display -Description $desc `
                -DeleteBehavior $Col.Delete -RequiredLevel $req
        }
    }
}

function Invoke-TablesPass {
    # Phase A: every table this run creates exists (or is planned) before any column, so cross-table lookups resolve.
    foreach ($t in $Tables) {
        if (-not (Want $t.Item)) { continue }
        $e = Get-SourceEntity $t.Name
        Write-Host ""
        Write-Host "Table $($t.Name)" -ForegroundColor Cyan
        if ($t.Create) {
            Invoke-Step "table $($t.Name)" {
                Add-Table -Table $t.Name -Display (Get-SrcText $e.LocalizedNames.LocalizedName.description) `
                    -Plural (Get-SrcText $e.LocalizedCollectionNames.LocalizedCollectionName.description) `
                    -Description (Get-SrcText $e.Descriptions.Description.description) `
                    -PrimaryColumn 'sprk_name' -PrimaryDisplay 'Name' `
                    -PrimaryDescription (Get-SrcText (Get-SourceAttr $t.Name 'sprk_name').Descriptions.Description.description) `
                    -PrimaryLength ([int](Get-SourceAttr $t.Name 'sprk_name').MaxLength) -Ownership UserOwned
            }
            $created = ($script:Plan[$script:Plan.Count - 1].Action -eq 'create')
            if ($created -and $script:Dry) {
                Add-PlanRow "$($t.Name).sprk_name (length, required)" 'create' 'with the table'
            } else {
                Invoke-Step "$($t.Name).sprk_name (length, required)" {
                    Set-PrimaryNameLength $t.Name 'sprk_name' ([int](Get-SourceAttr $t.Name 'sprk_name').MaxLength)
                    Set-PrimaryNameRequired $t.Name 'sprk_name'
                }
            }
            Invoke-Step "$($t.Name) auditing" { Set-TableAudit $t.Name }
        } else {
            Set-EbEntity $t.Name
            if (-not (Get-DvOrNull "EntityDefinitions(LogicalName='$($t.Name)')?`$select=LogicalName" -Retries 2)) {
                Add-PlanRow $t.Name 'error' 'table does not exist in this environment'
            }
        }
    }
    # Phase B: columns, non-lookups first, lookups last.
    foreach ($t in $Tables) {
        if (-not (Want $t.Item)) { continue }
        Write-Host ""; Write-Host "Columns of $($t.Name)" -ForegroundColor Cyan
        foreach ($col in @($t.Columns | Where-Object { $_.Kind -ne 'Lookup' }) + @($t.Columns | Where-Object { $_.Kind -eq 'Lookup' })) {
            Set-EbEntity $t.Name
            $tt = $t; $cc = $col
            Invoke-Step "$($t.Name).$($col.C) ($($col.Kind)$(if ($col.Target) { " -> $($col.Target), delete $($col.Delete)" }))" { Add-ColumnFromSource $tt.Name $cc $tt.Exact }
        }
    }
}
# ---------------------------------------------------------------------------------------------------------------
# Agreement types
# ---------------------------------------------------------------------------------------------------------------
function Invoke-AgreementTypesPass {
    Write-Host ""; Write-Host "Agreement types (msa, dpa)" -ForegroundColor Cyan
    $mirror = Get-Content (Join-Path $RepoRoot 'infra\dataverse\sprk_agreementtype-rows.json') -Raw -Encoding UTF8 | ConvertFrom-Json
    $seed = Get-Content (Join-Path $RepoRoot 'scripts\seed-data\reference\sprk_agreementtype.json') -Raw -Encoding UTF8 | ConvertFrom-Json
    foreach ($key in 'msa', 'dpa') {
        $row = @($mirror.rows | Where-Object { $_.sprk_key -eq $key })
        if (-not $row) { $row = @($mirror.PSObject.Properties.Value | Where-Object { $_ -is [array] } | ForEach-Object { $_ } | Where-Object { $_.sprk_key -eq $key }) }
        if ($row.Count -ne 1) { Add-PlanRow "sprk_agreementtype $key" 'error' "mirror holds $($row.Count) rows for key $key"; continue }
        $r = $row[0]
        $k = $key; $rr = $r
        Invoke-Step "sprk_agreementtype row $key (id $($r.sprk_agreementtypeid))" {
            $live = Invoke-Dv "sprk_agreementtypes?`$filter=sprk_key eq '$k'&`$select=sprk_agreementtypeid,sprk_key,sprk_name,sprk_isselectable,sprk_isfallback,sprk_sortorder,statecode"
            $live = @($live.value)
            if ($live.Count -gt 1) { throw [EscalationException]::new("sprk_agreementtype has $($live.Count) rows with key '$k'; refusing to guess.") }
            if ($live.Count -eq 1) {
                $l = $live[0]
                if ($l.sprk_agreementtypeid -ne $rr.sprk_agreementtypeid) {
                    $script:StepOverride = @{ Action = 'mismatch'; Detail = "row exists with id $($l.sprk_agreementtypeid), mirror pre-minted $($rr.sprk_agreementtypeid): reconcile the mirror, do not insert" }
                } elseif ($l.sprk_name -ne $rr.sprk_name -or [bool]$l.sprk_isselectable -ne [bool]$rr.sprk_isselectable -or [bool]$l.sprk_isfallback -ne [bool]$rr.sprk_isfallback -or $l.sprk_sortorder -ne $rr.sprk_sortorder) {
                    $script:StepOverride = @{ Action = 'mismatch'; Detail = 'row exists with other name / flags / sort order (not changed)' }
                } else { $State.Skipped.Add("agreementtype $k") }
                return
            }
            if ($script:Dry) { $State.Created.Add("agreementtype $k"); return }
            $body = [ordered]@{
                sprk_agreementtypeid = $rr.sprk_agreementtypeid
                sprk_key             = $rr.sprk_key
                sprk_name            = $rr.sprk_name
                sprk_isselectable    = [bool]$rr.sprk_isselectable
                sprk_isfallback      = [bool]$rr.sprk_isfallback
                sprk_sortorder       = $rr.sprk_sortorder
            }
            Invoke-Dv -Path 'sprk_agreementtypes' -Method POST -Body $body | Out-Null
            $State.Created.Add("agreementtype $k"); Write-Host "  CREATED  agreement type $k" -ForegroundColor Green
        }
    }
    # The seed file must carry the same two ids as the mirror (the load reads the mirror).
    foreach ($key in 'msa', 'dpa') {
        $m = @($mirror.rows | Where-Object { $_.sprk_key -eq $key }); $s = @($seed.rows | Where-Object { $_.sprk_key -eq $key })
        if ($m.Count -eq 1 -and $s.Count -eq 1 -and $m[0].sprk_agreementtypeid -ne $s[0].sprk_agreementtypeid) {
            Add-PlanRow "seed file vs mirror ($key)" 'mismatch' "ids differ: $($m[0].sprk_agreementtypeid) vs $($s[0].sprk_agreementtypeid)"
        }
    }
    Add-PlanRow 'agreement-practice-map.json' 'skip' 'repo file only; no Dataverse table or column to load'
}

# ---------------------------------------------------------------------------------------------------------------
# Action row (through Ensure-ActionRow.ps1) and Binding row (one-row upsert)
# ---------------------------------------------------------------------------------------------------------------
function Assert-NotProduction([string]$Key) {
    if ($Key -eq $ProductionKey) { throw "Refusing to touch '$ProductionKey' (production)." }
}

function Invoke-ActionPass {
    Write-Host ""; Write-Host "Action row $ActionCode" -ForegroundColor Cyan
    Assert-NotProduction $ActionCode
    $def = Get-Content (Join-Path $RepoRoot "infra\dataverse\actions\$ActionCode.action.json") -Raw -Encoding UTF8 | ConvertFrom-Json
    Assert-NotProduction ([string]$def.actionCode)
    if ($def.actionCode -ne $ActionCode) { throw "Mirror actionCode '$($def.actionCode)' is not $ActionCode." }
    $live = (Invoke-Dv "sprk_analysisactions?`$filter=sprk_actioncode eq '$ActionCode'&`$select=sprk_analysisactionid,modifiedon,versionnumber").value
    Add-PlanRow "sprk_analysisaction $ActionCode" $(if (@($live).Count -eq 0) { 'create' } else { 'skip' }) $(if (@($live).Count -eq 0) { 'row missing; Ensure-ActionRow creates it, then Deploy-ActionMirrors writes prompt + schemas' } else { "row $($live[0].sprk_analysisactionid) exists; Ensure-ActionRow patches only drifted columns" })
    $ensure = Join-Path $RepoRoot 'scripts\ebilling\Ensure-ActionRow.ps1'
    if ($script:Dry) { & $ensure -ActionCode $ActionCode -DataverseUrl $EnvironmentUrl -DryRun }
    else { & $ensure -ActionCode $ActionCode -DataverseUrl $EnvironmentUrl }
}

function Invoke-ConsumerPass {
    Write-Host ""; Write-Host "Binding row $($ConsumerKey.Type)/$($ConsumerKey.Code)/$($ConsumerKey.Env)" -ForegroundColor Cyan
    Assert-NotProduction $ConsumerKey.Type
    $rows = (Get-Content (Join-Path $RepoRoot 'infra\dataverse\sprk_playbookconsumer-rows.json') -Raw -Encoding UTF8 | ConvertFrom-Json).rows
    $r = @($rows | Where-Object { $_.consumerType -eq $ConsumerKey.Type -and $_.consumerCode -eq $ConsumerKey.Code -and $_.environment -eq $ConsumerKey.Env })
    if ($r.Count -ne 1) { Add-PlanRow 'sprk_playbookconsumer row' 'error' "mirror holds $($r.Count) rows for the key"; return }
    $r = $r[0]
    Assert-NotProduction ([string]$r.actionCode)
    if ($r.actionCode -ne $ActionCode) { throw "Mirror row points at action '$($r.actionCode)', expected $ActionCode." }
    $ct = [Uri]::EscapeDataString($ConsumerKey.Type); $cc = [Uri]::EscapeDataString($ConsumerKey.Code); $ce = [Uri]::EscapeDataString($ConsumerKey.Env)
    $path = "sprk_playbookconsumers(sprk_consumertype='$ct',sprk_consumercode='$cc',sprk_environment='$ce')"
    $liveRows = (Invoke-Dv "sprk_playbookconsumers?`$filter=sprk_consumertype eq '$($ConsumerKey.Type)' and sprk_consumercode eq '$($ConsumerKey.Code)' and sprk_environment eq '$($ConsumerKey.Env)'&`$select=sprk_playbookconsumerid,sprk_name,sprk_priority,sprk_enabled,_sprk_action_value").value
    $action = @((Invoke-Dv "sprk_analysisactions?`$filter=sprk_actioncode eq '$ActionCode'&`$select=sprk_analysisactionid").value)
    $component = "sprk_playbookconsumer $($ConsumerKey.Type)/$($ConsumerKey.Code)/$($ConsumerKey.Env)"
    if ($action.Count -eq 0) {
        if ($script:Dry) {
            Add-PlanRow $component $(if (@($liveRows).Count -eq 0) { 'create' } else { 'skip' }) 'Action row not in DEV yet; the Binding is bound after the Action row exists (this run creates the Action first)'
            return
        }
        throw "Action row $ActionCode is not in the environment; run the Action item first."
    }
    if (@($liveRows).Count -eq 1 -and $liveRows[0]._sprk_action_value -eq $action[0].sprk_analysisactionid -and $liveRows[0].sprk_priority -eq $r.priority -and [bool]$liveRows[0].sprk_enabled -eq [bool]$r.enabled) {
        Add-PlanRow $component 'skip' 'exists, bound to the Action, same priority and enabled'; return
    }
    Add-PlanRow $component $(if (@($liveRows).Count -eq 0) { 'create' } else { 'change' }) 'upsert by alternate key, one row, action bound by code'
    if ($script:Dry) { return }
    $body = [ordered]@{
        sprk_name = $r.name; sprk_consumertype = $r.consumerType; sprk_consumercode = $r.consumerCode; sprk_environment = $r.environment
        sprk_priority = $r.priority; sprk_enabled = $r.enabled; sprk_ucid = $r.ucid; sprk_disposition = $r.disposition; sprk_risk = $r.risk
        sprk_capturemode = $r.captureMode; sprk_surfaces = $r.surfaces; sprk_chiptransitions = $r.chipTransitions
        sprk_oneventbindings = $r.onEventBindings; sprk_matchconditions = $r.matchConditions; sprk_tooldescription = $r.toolDescription
        'sprk_Action@odata.bind' = "/sprk_analysisactions($($action[0].sprk_analysisactionid))"
    }
    Invoke-Dv -Path $path -Method PATCH -Body $body | Out-Null
    Write-Host "  UPSERTED $component" -ForegroundColor Green
}

# ---------------------------------------------------------------------------------------------------------------
# Baseline of the production row (read-only)
# ---------------------------------------------------------------------------------------------------------------
function Get-ProtectedSnapshot {
    $out = [System.Collections.Generic.List[object]]::new()
    $acts = @((Invoke-Dv "sprk_analysisactions?`$filter=sprk_actioncode eq '$ProductionKey'&`$select=sprk_analysisactionid,sprk_actioncode,sprk_name,statecode,modifiedon,versionnumber").value)
    foreach ($a in $acts) {
        $out.Add([pscustomobject]@{ kind = 'sprk_analysisaction'; key = $a.sprk_actioncode; id = $a.sprk_analysisactionid; name = $a.sprk_name; statecode = $a.statecode; modifiedon = $a.modifiedon; versionnumber = $a.versionnumber; protectedRow = $true })
        $cons = @((Invoke-Dv "sprk_playbookconsumers?`$filter=_sprk_action_value eq $($a.sprk_analysisactionid)&`$select=sprk_playbookconsumerid,sprk_consumertype,sprk_consumercode,sprk_environment,statecode,modifiedon,versionnumber").value)
        foreach ($c in $cons) {
            $out.Add([pscustomobject]@{ kind = 'sprk_playbookconsumer'; key = "$($c.sprk_consumertype)/$($c.sprk_consumercode)/$($c.sprk_environment)"; id = $c.sprk_playbookconsumerid; name = ''; statecode = $c.statecode; modifiedon = $c.modifiedon; versionnumber = $c.versionnumber; protectedRow = $true })
        }
    }
    foreach ($c in @((Invoke-Dv "sprk_playbookconsumers?`$filter=sprk_consumertype eq '$ProductionKey'&`$select=sprk_playbookconsumerid,sprk_consumertype,sprk_consumercode,sprk_environment,statecode,modifiedon,versionnumber").value)) {
        if (-not ($out | Where-Object { $_.id -eq $c.sprk_playbookconsumerid })) {
            $out.Add([pscustomobject]@{ kind = 'sprk_playbookconsumer'; key = "$($c.sprk_consumertype)/$($c.sprk_consumercode)/$($c.sprk_environment)"; id = $c.sprk_playbookconsumerid; name = ''; statecode = $c.statecode; modifiedon = $c.modifiedon; versionnumber = $c.versionnumber; protectedRow = $true })
        }
    }
    foreach ($p in @((Invoke-Dv "sprk_analysisplaybooks?`$filter=sprk_name eq '$ProductionKey'&`$select=sprk_analysisplaybookid,sprk_name,statecode,modifiedon,versionnumber").value)) {
        $out.Add([pscustomobject]@{ kind = 'sprk_analysisplaybook'; key = $p.sprk_name; id = $p.sprk_analysisplaybookid; name = $p.sprk_name; statecode = $p.statecode; modifiedon = $p.modifiedon; versionnumber = $p.versionnumber; protectedRow = $true })
    }
    return $out
}

# ===============================================================================================================
# Run
# ===============================================================================================================
$State = Initialize-EbillingSchema -EnvironmentUrl $EnvironmentUrl -SolutionUniqueName $SolutionUniqueName -DryRun

if ($BaselinePath -or $VerifyBaselinePath) {
    $snap = Get-ProtectedSnapshot
    if ($BaselinePath) {
        $dir = Split-Path -Parent $BaselinePath
        if ($dir -and -not (Test-Path $dir)) { New-Item -ItemType Directory -Path $dir -Force | Out-Null }
        [pscustomobject]@{ capturedAt = (Get-Date).ToUniversalTime().ToString('o'); environment = $EnvironmentUrl; productionKey = $ProductionKey; rows = @($snap) } |
            ConvertTo-Json -Depth 6 | Set-Content -Path $BaselinePath -Encoding UTF8
        Write-Host "Baseline of $($snap.Count) protected row(s) written to $BaselinePath (read-only run)." -ForegroundColor Green
        $snap | Format-Table kind, key, id, modifiedon, versionnumber -AutoSize
    }
    if ($VerifyBaselinePath) {
        $base = Get-Content $VerifyBaselinePath -Raw -Encoding UTF8 | ConvertFrom-Json
        $bad = 0
        foreach ($b in $base.rows) {
            $n = $snap | Where-Object { $_.id -eq $b.id } | Select-Object -First 1
            if (-not $n) { Write-Host "  CHANGED  $($b.kind) $($b.key): row is gone" -ForegroundColor Red; $bad++; continue }
            if ($n.modifiedon -ne $b.modifiedon -or [string]$n.versionnumber -ne [string]$b.versionnumber -or $n.statecode -ne $b.statecode) {
                Write-Host "  CHANGED  $($b.kind) $($b.key): modifiedon $($b.modifiedon) -> $($n.modifiedon), versionnumber $($b.versionnumber) -> $($n.versionnumber)" -ForegroundColor Red; $bad++
            } else { Write-Host "  unchanged $($b.kind) $($b.key) ($($b.id))" -ForegroundColor Green }
        }
        foreach ($n in $snap) { if (-not ($base.rows | Where-Object { $_.id -eq $n.id })) { Write-Host "  NEW      $($n.kind) $($n.key) appeared since the baseline" -ForegroundColor Red; $bad++ } }
        if ($bad -gt 0) { exit 1 }
        Write-Host "Protected rows unchanged." -ForegroundColor Green
    }
    exit 0
}

function Invoke-AllPasses([bool]$Dry) {
    $script:Dry = $Dry
    $script:Plan = [System.Collections.Generic.List[object]]::new()
    $script:HadMismatch = $false; $script:HadError = $false
    $script:State2 = Initialize-EbillingSchema -EnvironmentUrl $EnvironmentUrl -SolutionUniqueName $SolutionUniqueName -DryRun:$Dry
    Set-Variable -Name State -Scope Script -Value $script:State2
    Invoke-TablesPass
    if (Want 'AgreementTypes') { Invoke-AgreementTypesPass }
    foreach ($code in $ActionCodes) {
        $script:ActionCode = $code
        $script:ConsumerKey = @{ Type = $code; Code = 'default'; Env = '*' }
        if (Want 'Action') { Invoke-ActionPass }
        if (Want 'Consumer') { Invoke-ConsumerPass }
    }
}

function Show-Plan([string]$Title) {
    Write-Host ""; Write-Host "================ $Title ================" -ForegroundColor Cyan
    $script:Plan | Format-Table Component, Action, Detail -AutoSize -Wrap
    $g = $script:Plan | Group-Object Action | ForEach-Object { "$($_.Name)=$($_.Count)" }
    Write-Host ("Totals: " + ($g -join '  '))
}

try {
    Write-Host ""
    Write-Host "Contracts r2 task 040 - $EnvironmentUrl - $(if ($Apply) { 'APPLY (after a plan pass)' } else { 'PLAN (read-only, no writes)' })" -ForegroundColor Cyan
    Invoke-AllPasses $true
    Show-Plan 'PLAN'
    if ($script:HadMismatch -or $script:HadError) {
        Write-Host "`nSTOP: the plan holds mismatch / error rows. Nothing was written. Owner decision needed (project CLAUDE.md section 6)." -ForegroundColor Red
        exit 2
    }
    if (-not $Apply) { Write-Host "`nPlan only: nothing was written. Re-run with -Apply after the owner's go." -ForegroundColor Cyan; exit 0 }

    Invoke-AllPasses $false
    Show-Plan 'APPLIED'

    # Publish only what was touched.
    $touched = foreach ($e in 'sprk_agentprofile', 'sprk_agentprofileversion', 'sprk_playbookrun') {
        $hit = @($State.Created + $State.Changed) | Where-Object { $_ -eq "table $e" -or $_ -like "$e.*" -or $_ -like "$e *" }
        if ($hit) { $e }
    }
    if ($touched) {
        Invoke-Dv -Path 'PublishXml' -Method POST -Body @{ ParameterXml = "<importexportxml><entities>$(($touched | ForEach-Object { "<entity>$_</entity>" }) -join '')</entities></importexportxml>" } | Out-Null
        Write-Host "Published: $($touched -join ', ')" -ForegroundColor Green
    } else { Write-Host 'Nothing changed in metadata - no publish.' -ForegroundColor Yellow }

    # Read-back of every column this run owns.
    $bad = [System.Collections.Generic.List[string]]::new()
    foreach ($e in $State.Expect) {
        $a = $null
        for ($i = 0; $i -lt 12 -and -not $a; $i++) { $a = Get-Attr $e.Table $e.Column; if (-not $a) { Start-Sleep -Seconds 5 } }
        if (-not $a) { $bad.Add("$($e.Table).$($e.Column) missing") } elseif ($a.AttributeType -ne $e.Type) { $bad.Add("$($e.Table).$($e.Column) is $($a.AttributeType), expected $($e.Type)") }
    }
    if ($bad.Count -gt 0) { throw "Verification failed: $($bad -join '; ')" }
    Write-Host "Verify: $($State.Expect.Count) columns present with the expected type." -ForegroundColor Green
}
catch [EscalationException] {
    Write-Host "`nESCALATION - STOPPED, nothing further was changed: $($_.Exception.Message)" -ForegroundColor Red
    exit 2
}
catch {
    Write-Host "`nERROR: $($_.Exception.Message)" -ForegroundColor Red
    Write-Host 'Items already created stay (the script is re-runnable).' -ForegroundColor Red
    exit 1
}
exit 0
