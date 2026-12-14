<#
.SYNOPSIS
    Creates sprk_ipwizardrun (spaarke-ip-module-r1 task 037b slice b1): the server-written row of one family wizard commit run,
    the audit anchor of the commit (uac-r2 037b condition 1). DRY RUN by default; -Apply writes; -Verify checks (read-only,
    exit 0 / 1).

.DESCRIPTION
    One row per run, written by the BFF alone (IpWizardRunWriter) BEFORE the member rights: the family it is bound to, the run id,
    the caller, the validated inputs, the members as created, the status of the background completion (links, creating Actions,
    the Decision Record), and per member whether its links are complete (linksPending, read by task 061's IpRightFacts).
    Data-model doc: docs/data-model/sprk_ipwizardrun.md.

    Binding (uac-r2 2026-12-11, run-binding): a run row binds to (family, run id), not to a person. The run id is unique across
    the environment (alternate key sprk_ipwizardrun_runid), so the same id under another family is found and refused by the BFF.

    Access: a child of the family (sprk_regardingipfamily, the family stamp; SecureChildLineage), owned through the ownership
    resolver (a run of a walled family is owned by the Secure Record Owners team). Never externally visible. The IP roles hold
    no privilege on this table (Set-IpPartySchema.ps1 $ServerWrittenTables; uac-r2 pass 2 K7): every read and write is the BFF's, as the application.

    What it never holds: a title, a name, a claim, an abstract or any free text (ADR-015): ids, codes, dates, counts and statuses
    only. No landing columns (a run is never imported). No owner, access or secure column. What it never creates: a plugin, a
    hierarchical relationship, a global choice, a solution ZIP.

    Additive and idempotent: every item is check-then-create; a second -Apply writes nothing. A conflicting existing item stops
    the run with exit 2. Solution (ADR-027): everything is created under -SolutionUniqueName (default SpaarkeMaster); the
    unpacked source sync is task 067.

.PARAMETER EnvironmentUrl
    Dataverse environment URL. Default: $env:DATAVERSE_URL, else the dev environment. Another environment needs the owner's OK.

.PARAMETER SolutionUniqueName
    Unmanaged solution the components are added to. Default SpaarkeMaster.

.PARAMETER Apply
    Create what is missing, wait for the key index, publish, then run the checks.

.PARAMETER Verify
    Read-only check of every column, relationship, the key, the negative checks and solution membership.

.EXAMPLE
    pwsh scripts/Set-IpWizardRunSchema.ps1               # dry run
    pwsh scripts/Set-IpWizardRunSchema.ps1 -Apply
    pwsh scripts/Set-IpWizardRunSchema.ps1 -Verify

.NOTES
    OPERATOR-RUN. Auth: the operator's own `az login` (System Administrator in the environment). No secrets.
    Needs sprk_ipfamily and sprk_ipright (task 012). The live apply waits for the owner's go.
    Exit codes: 0 = done / nothing to do / dry run / VERIFY PASS; 1 = VERIFY FAIL or an error; 2 = escalation.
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
$Run = 'sprk_ipwizardrun'
$Right = 'sprk_ipright'
$Family = 'sprk_ipfamily'

# ── Choices (local to the column; the labels are the contract IpWizardRunWriter uses: values 100000000 + index) ───
$StatusLabels = @('Started', 'Completing', 'Completed', 'Failed')

# ── ADR-015 negative check: no column may hold free text about the matter (a title, a name, a claim, an abstract) ──
$FreeTextColumnPattern = 'title|name$|description|abstract|claim|comment|note|subject|text'

function Test-FreeTextColumn([string]$LogicalName) {
    if ($LogicalName -eq 'sprk_name') { return $false } # the primary name: the writer sets "Wizard run <run id>"
    return $LogicalName -match $FreeTextColumnPattern
}

# ── Column specification (the one list apply, verify, the doc and the tests read) ────────────────────────────────
# K: Str | Memo | DateTime | Int | Bool | Local | Lookup
function S([string]$N, [string]$S, [string]$D, [int]$Max, [string]$Desc) { @{ K = 'Str'; N = $N; S = $S; D = $D; Max = $Max; Desc = $Desc } }
function Mm([string]$N, [string]$S, [string]$D, [int]$Max, [string]$Desc) { @{ K = 'Memo'; N = $N; S = $S; D = $D; Max = $Max; Desc = $Desc } }
function Dtm([string]$N, [string]$S, [string]$D, [string]$Desc) { @{ K = 'DateTime'; N = $N; S = $S; D = $D; Desc = $Desc } }
function I([string]$N, [string]$S, [string]$D, [int]$Min, [int]$Max, [string]$Desc) { @{ K = 'Int'; N = $N; S = $S; D = $D; Min = $Min; Max = $Max; Desc = $Desc } }
function B([string]$N, [string]$S, [string]$D, [string]$Desc) { @{ K = 'Bool'; N = $N; S = $S; D = $D; Desc = $Desc } }
function C([string]$N, [string]$S, [string]$D, [string[]]$Labels, [string]$Desc, [int]$Default = -1) { @{ K = 'Local'; N = $N; S = $S; D = $D; Labels = $Labels; Desc = $Desc; Default = $Default } }
function L([string]$N, [string]$S, [string]$D, [string]$Target, [string]$Desc, [string]$Delete, [string]$Rel, [string]$Level = 'None') {
    @{ K = 'Lookup'; N = $N; S = $S; D = $D; Target = $Target; Desc = $Desc; Delete = $Delete; Rel = $Rel; Level = $Level }
}

$RunColumns = @(
    # Binding
    S 'sprk_runid' 'sprk_RunId' 'Run Id' 100 'The wizard run id (a GUID the server knows: minted by the server, or an engine run the server recorded). Unique: one row per run (alternate key). Written by the BFF.'
    L 'sprk_regardingipfamily' 'sprk_RegardingIPFamily' 'Regarding IP Family' $Family 'The family the run is bound to and every member joins: the family stamp (ADR-034) and the row''s parent. Required. Written by the BFF.' 'Restrict' 'sprk_ipfamily_ipwizardrun_regardingipfamily' 'SystemRequired'
    L 'sprk_basisrightid' 'sprk_BasisRightId' 'Basis Right' $Right 'The right the members are created from. A citation, not a parent: the family is the parent. Written by the BFF.' 'RemoveLink' 'sprk_ipright_ipwizardrun_basisright'
    S 'sprk_action' 'sprk_Action' 'Wizard Action' 40 'The wizard action code (paris-filing, pct-national-phase, ep-validation, unitary-effect, divisional, continuation). Written by the BFF.'
    # People
    # The starter: the standard creator-person column (task 146 c1-r1), stamped by RecordOwnerResolution.ApplyTo from the
    # owner context's RequestedBy. Created here, unsecured and empty, in this table's solution (the ebilling precedent);
    # scripts/Set-ChildRecordCreatorPersonSchema.ps1 then secures it (its empty-before-securing gate), grants its profiles and
    # verifies it. Run that script's -Verify before a BFF that writes run rows deploys.
    L 'sprk_createdbyperson' 'sprk_CreatedByPerson' 'Created By (Person)' 'systemuser' 'The PERSON who started the run (the decider of its Decision Record). Stamped by the BFF only (field-secured by scripts/Set-ChildRecordCreatorPersonSchema.ps1): createdby is the BFF application user.' 'RemoveLink' 'sprk_systemuser_sprk_ipwizardrun_createdbyperson'
    L 'sprk_completedbyid' 'sprk_CompletedById' 'Completed By' 'systemuser' 'The user who completed a run another user started (uac-r2 run-binding): set by the BFF from the signed-in completer. Before the run is Completed it holds the pending completer; read it as the completer only when the status is Completed. Empty when the starter completed it.' 'RemoveLink' 'sprk_systemuser_ipwizardrun_completedby'
    # Inputs and members (JSON: ids, codes, dates and flags only; never free text)
    Mm 'sprk_inputs' 'sprk_Inputs' 'Validated Inputs' 100000 'The validated inputs the commit and its completion replay (JSON: members with office, facts, confirmations, approver ids and dates; the matter id). Ids, codes and dates only. Written by the BFF.'
    S 'sprk_inputshash' 'sprk_InputsHash' 'Inputs Hash' 64 'SHA-256 of the canonical validated inputs (hex). Written by the BFF.'
    Mm 'sprk_members' 'sprk_Members' 'Members' 100000 'The members as created (JSON: index, member key, right id, status, refusal code, links pending). Written by the BFF.'
    I 'sprk_membercount' 'sprk_MemberCount' 'Member Count' 0 200 'How many members the run asked for.'
    I 'sprk_createdcount' 'sprk_CreatedCount' 'Created Count' 0 200 'How many member rights exist for the run.'
    # Completion (the ADR-004 job)
    C 'sprk_status' 'sprk_Status' 'Run Status' $StatusLabels 'Started (the row is written, the rights are being created), Completing (the background job writes links, creating Actions and the Decision Record), Completed, Failed (after the last retry; re-drivable by an administrator).' 100000000
    S 'sprk_statusreason' 'sprk_StatusReason' 'Status Reason' 100 'Why the run failed: a reason code, never free text.'
    B 'sprk_linkspending' 'sprk_LinksPending' 'Links Pending' 'Some member''s links are not complete yet (the per-member value is in Members; task 061 marks such a member links-pending).'
    I 'sprk_attempts' 'sprk_Attempts' 'Attempts' 0 1000 'How many times the background job has tried the run.'
    I 'sprk_redrivecount' 'sprk_RedriveCount' 'Re-drive Count' 0 1000 'How many times an administrator re-drove a failed run.'
    Dtm 'sprk_completedon' 'sprk_CompletedOn' 'Completed On' 'When the run reached Completed.'
)

$Tables = @(
    @{ Name = $Run; Display = 'IP Wizard Run'; Plural = 'IP Wizard Runs'; Ownership = 'UserOwned'; PrimaryLen = 100; Primary = 'Run name (Wizard run <run id>)'
       Desc = 'One family wizard commit run (task 037b): the audit anchor written by the BFF before the member rights; the background completion re-derives links, creating Actions and the Decision Record from it. Ids, codes, dates and counts only.'
       Columns = $RunColumns
       Keys = @(
           @{ Schema = 'sprk_ipwizardrun_runid'; Display = 'Wizard run id (unique)'; Attrs = @('sprk_runid') }
       ) }
)

# ── Local definition builders ────────────────────────────────────────────────────────────────────────────────────
function New-IntDef([string]$Schema, [string]$Display, [string]$Description, [int]$Min, [int]$Max) {
    @{ '@odata.type' = 'Microsoft.Dynamics.CRM.IntegerAttributeMetadata'; SchemaName = $Schema; DisplayName = New-Label $Display
       Description = New-Label $Description; RequiredLevel = @{ Value = 'None' }; Format = 'None'; MinValue = $Min; MaxValue = $Max }
}
function New-BoolDef([string]$Schema, [string]$Display, [string]$Description) {
    @{ '@odata.type' = 'Microsoft.Dynamics.CRM.BooleanAttributeMetadata'; SchemaName = $Schema; DisplayName = New-Label $Display
       Description = New-Label $Description; RequiredLevel = @{ Value = 'None' }; DefaultValue = $false
       OptionSet = @{ TrueOption = @{ Value = 1; Label = (New-Label 'Yes') }; FalseOption = @{ Value = 0; Label = (New-Label 'No') } } }
}

$ModeText = if ($Apply) { 'APPLY' } elseif ($Verify) { 'VERIFY (read-only)' } else { 'DRY RUN (read-only; pass -Apply to write)' }
Write-Host ''
Write-Host "Set-IpWizardRunSchema  -  $ModeText" -ForegroundColor White
Write-Host "Environment: $EnvironmentUrl   Table: $Run   Solution: $SolutionUniqueName"

$State = Initialize-EbillingSchema -EnvironmentUrl $EnvironmentUrl -SolutionUniqueName $SolutionUniqueName -DryRun:$DryRun -UnqualifiedTallies
$script:Gaps = [System.Collections.Generic.List[string]]::new()
function Report([string]$Kind, [string]$What) {
    $color = switch ($Kind) { 'OK' { 'Green' } 'INFO' { 'Gray' } default { 'Red' } }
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
    $e.IsAuditEnabled.Value = $true
    Invoke-WhilePropagating { Invoke-Dv -Path $path -Method PUT -Body $e -ExtraHeaders @{ 'MSCRM.MergeLabels' = 'true' } | Out-Null }
    $State.Changed.Add("$Table audit"); Write-Host "  CHANGED  audit enabled on $Table" -ForegroundColor Green
}

function Add-SpecColumn([string]$Table, $c) {
    switch ($c.K) {
        'Str' { Add-Column $c.N (New-StringDef $c.S $c.D $c.Desc $c.Max 'Text') 'String' }
        'Memo' { Add-Column $c.N (New-MemoDef $c.S $c.D $c.Desc $c.Max) 'Memo' }
        'DateTime' { Add-Column $c.N (New-DateTimeDef $c.S $c.D $c.Desc) 'DateTime' }
        'Bool' { Add-Column $c.N (New-BoolDef $c.S $c.D $c.Desc) 'Boolean' }
        'Int' { Add-Column $c.N (New-IntDef $c.S $c.D $c.Desc $c.Min $c.Max) 'Integer' }
        'Local' { Add-LocalChoice -Column $c.N -Schema $c.S -Display $c.D -Description $c.Desc -Labels $c.Labels -DefaultValue $c.Default }
        'Lookup' {
            Add-Lookup -Column $c.N -SchemaName $c.S -RelSchema $c.Rel -Target $c.Target -Display $c.D -Description $c.Desc -DeleteBehavior $c.Delete -MenuBehavior DoNotDisplay
            if ($c.Level -ne 'None') { Set-LookupRequiredLevel -Table $Table -Column $c.N -Level $c.Level }
        }
    }
}

# ── Verify ───────────────────────────────────────────────────────────────────────────────────────────────────────
$AttrType = @{ Str = 'String'; Memo = 'Memo'; DateTime = 'DateTime'; Int = 'Integer'; Bool = 'Boolean'; Local = 'Picklist'; Lookup = 'Lookup' }

function Read-Checks {
    $script:Gaps.Clear()
    $t = $Tables[0]
    Write-Host "  -- $Run" -ForegroundColor White
    $ent = Get-DvOrNull "EntityDefinitions(LogicalName='$Run')?`$select=MetadataId,LogicalName,OwnershipType,PrimaryNameAttribute,IsAuditEnabled" -Retries 2
    if (-not $ent) { Report 'MISSING' "table $Run"; return }
    if ($ent.OwnershipType -ne $t.Ownership) { Report 'FAIL' "$Run is $($ent.OwnershipType), expected $($t.Ownership)" } else { Report 'OK' "table $Run ($($t.Ownership))" }
    if ($ent.IsAuditEnabled.Value -ne $true) { Report 'FAIL' "$Run audit is not enabled" } else { Report 'OK' "$Run audit enabled" }
    foreach ($c in $t.Columns) {
        $a = Get-Attr $Run $c.N 'LogicalName,AttributeType,MetadataId,RequiredLevel'
        if (-not $a) { Report 'MISSING' "$Run.$($c.N) ($($c.K))"; continue }
        if ("$($a.AttributeType)" -ne $AttrType[$c.K]) { Report 'FAIL' "$Run.$($c.N) is $($a.AttributeType), expected $($AttrType[$c.K])"; continue }
        if ($c.K -eq 'Lookup') {
            $lk = Get-DvOrNull "EntityDefinitions(LogicalName='$Run')/Attributes(LogicalName='$($c.N)')/Microsoft.Dynamics.CRM.LookupAttributeMetadata?`$select=Targets"
            if (-not $lk -or @($lk.Targets) -notcontains $c.Target) { Report 'FAIL' "$Run.$($c.N) targets [$(@($lk.Targets) -join ',')], expected $($c.Target)"; continue }
            if ($c.Level -ne 'None' -and $a.RequiredLevel.Value -ne $c.Level) { Report 'FAIL' "$Run.$($c.N) is '$($a.RequiredLevel.Value)', expected $($c.Level)"; continue }
            $rels = Get-DvOrNull "EntityDefinitions(LogicalName='$Run')/ManyToOneRelationships?`$filter=ReferencingAttribute eq '$($c.N)'&`$select=SchemaName,CascadeConfiguration" -Retries 1
            $r = @($rels.value) | Select-Object -First 1
            if ($r -and $r.CascadeConfiguration.Delete -ne $c.Delete) { Report 'FAIL' "$Run.$($c.N) delete behaviour is $($r.CascadeConfiguration.Delete), expected $($c.Delete)"; continue }
        }
        elseif ($c.K -eq 'Local') {
            $have = @(Get-PicklistLabels $Run $c.N)
            if (($have -join '|') -ne ($c.Labels -join '|')) { Report 'FAIL' "$Run.$($c.N) options are [$($have -join ', ')], expected [$($c.Labels -join ', ')] in that order"; continue }
        }
        Report 'OK' "$Run.$($c.N) ($($c.K))"
    }

    Write-Host '  -- alternate key' -ForegroundColor White
    $want = $t.Keys[0]
    $k = Get-Keys $Run | Where-Object { $_.SchemaName -eq $want.Schema } | Select-Object -First 1
    if (-not $k) { Report 'MISSING' "key $($want.Schema)" }
    elseif ((@($k.KeyAttributes) -join ',') -ne ($want.Attrs -join ',')) { Report 'FAIL' "key $($want.Schema) is on [$(@($k.KeyAttributes) -join ', ')], expected [$($want.Attrs -join ', ')]" }
    elseif ($k.EntityKeyIndexStatus -ne 'Active') { Report 'FAIL' "key $($want.Schema) index is $($k.EntityKeyIndexStatus), expected Active" }
    else { Report 'OK' "key $($want.Schema) on ($($want.Attrs -join ' + ')), index Active" }

    Write-Host '  -- negative checks (ADR-015 no free-text column; no column outside the specification; no hierarchy; no plugin)' -ForegroundColor White
    $labelled = @((Get-DvOrNull "EntityDefinitions(LogicalName='$Run')/Attributes?`$select=LogicalName,AttributeOf" -Retries 2).value | Where-Object { $_.LogicalName -like 'sprk_*' -and -not $_.AttributeOf })
    $free = @($labelled | Where-Object { Test-FreeTextColumn $_.LogicalName })
    if ($free.Count -gt 0) { Report 'FAIL' "$Run has free-text-named column(s): $(($free | ForEach-Object { $_.LogicalName }) -join ', ') (ADR-015)" } else { Report 'OK' "$Run`: no free-text column" }
    $spec = @($RunColumns | ForEach-Object { $_.N })
    $extra = @($labelled | Where-Object { $_.LogicalName -notin $spec -and $_.LogicalName -notin @('sprk_name', 'sprk_ipwizardrunid') })
    if ($extra.Count -gt 0) { Report 'FAIL' "$Run has custom column(s) the specification does not list: $(($extra | ForEach-Object { $_.LogicalName }) -join ', ')" } else { Report 'OK' "$Run`: no custom column outside the specification" }
    $h = Get-DvOrNull "EntityDefinitions(LogicalName='$Run')/OneToManyRelationships?`$filter=IsHierarchical eq true&`$select=SchemaName"
    if (@($h.value).Count -ne 0) { Report 'FAIL' "$Run has a hierarchical relationship; expected none" } else { Report 'OK' "$Run has no hierarchical relationship" }
    try {
        $steps = Get-DvOrNull "sdkmessageprocessingsteps?`$select=name&`$expand=plugintypeid(`$select=assemblyname)&`$filter=sdkmessagefilterid/primaryobjecttypecode eq '$Run'" -Retries 1
        $custom = @($steps.value | Where-Object { "$($_.plugintypeid.assemblyname)" -notlike 'Microsoft.*' })
        if ($custom.Count -gt 0) { Report 'FAIL' "$Run has $($custom.Count) non-platform plugin step(s) registered (ADR-002)" } else { Report 'OK' "$Run`: no plugin step registered" }
    } catch { Report 'INFO' "$Run`: plugin-step query not available ($($_.Exception.Message))" }

    Write-Host '  -- solution membership' -ForegroundColor White
    . (Join-Path $PSScriptRoot 'common/DataverseSolutionMembership.ps1')
    $api = "$EnvironmentUrl/api/data/v9.2"
    $headers = @{ Authorization = "Bearer $(Get-DataverseToken)"; Accept = 'application/json'; 'OData-MaxVersion' = '4.0'; 'OData-Version' = '4.0'; Consistency = 'Strong' }
    $sol = Invoke-RestMethod -Uri "$api/solutions?`$select=solutionid,ismanaged&`$filter=uniquename eq '$SolutionUniqueName'" -Headers $headers
    if (@($sol.value).Count -eq 0) { Report 'FAIL' "solution $SolutionUniqueName not found"; return }
    $membership = Get-DvSolutionMembership -Api $api -Headers $headers -SolutionId $sol.value[0].solutionid
    if (-not (Test-DvInSolution -Membership $membership -ComponentId $ent.MetadataId)) { Report 'FAIL' "table $Run is not in $SolutionUniqueName"; return }
    $outside = @()
    foreach ($c in $t.Columns) {
        $a = Get-Attr $Run $c.N 'LogicalName,MetadataId'
        if ($a -and -not (Test-DvInSolution -Membership $membership -ComponentId $a.MetadataId -TableMetadataId $ent.MetadataId)) { $outside += $c.N }
    }
    if ($outside.Count -gt 0) { Report 'FAIL' "${Run}: not in ${SolutionUniqueName}: $($outside -join ', ')" } else { Report 'OK' "$Run and all its columns ship in $SolutionUniqueName" }
}

# ── Main ─────────────────────────────────────────────────────────────────────────────────────────────────────────
try {
    if (-not $Verify) {
        Write-Host ''
        Write-Host '1. Prerequisites' -ForegroundColor Cyan
        foreach ($need in @($Family, $Right, 'systemuser')) {
            if (-not (Test-TableKnown $need)) { throw "Table $need does not exist in $EnvironmentUrl (task 012 creates the family and the right)." }
            Write-Host "  found    table $need" -ForegroundColor Yellow
        }

        Write-Host ''
        Write-Host '2. Table' -ForegroundColor Cyan
        foreach ($t in $Tables) {
            Add-Table -Table $t.Name -Display $t.Display -Plural $t.Plural -Description $t.Desc -PrimaryColumn 'sprk_name' -PrimaryDisplay 'Name' `
                -PrimaryDescription $t.Primary -PrimaryLength $t.PrimaryLen -Ownership $t.Ownership -PrimarySchema 'sprk_name'
            Set-PrimaryNameLength -Table $t.Name -Column 'sprk_name' -Wanted $t.PrimaryLen
            Set-PrimaryNameRequired -Table $t.Name -Column 'sprk_name'
            Set-TableAudit $t.Name
        }

        Write-Host ''
        Write-Host '3. Columns and lookups' -ForegroundColor Cyan
        foreach ($t in $Tables) {
            Set-EbEntity $t.Name
            if ($DryRun -and ($State.Planned -contains $t.Name)) {
                foreach ($c in $t.Columns) { $State.Created.Add((Format-Tally $t.Name $c.N)); Write-Host "  WOULD CREATE $($c.N) ($($c.K)$(if ($c.Target) { ' -> ' + $c.Target }))" -ForegroundColor Cyan }
                continue
            }
            foreach ($c in $t.Columns) { Add-SpecColumn $t.Name $c }
        }

        Write-Host ''
        Write-Host '4. Alternate key' -ForegroundColor Cyan
        foreach ($t in $Tables) {
            foreach ($k in $t.Keys) { Add-AlternateKey -Table $t.Name -Schema $k.Schema -Display $k.Display -Attributes $k.Attrs }
        }

        if (-not $DryRun) {
            Write-Host ''
            Write-Host '5. Publish' -ForegroundColor Cyan
            Invoke-Dv -Path 'PublishXml' -Method POST -Body @{ ParameterXml = "<importexportxml><entities><entity>$Run</entity></entities></importexportxml>" } | Out-Null
            Write-Host '  customizations published' -ForegroundColor Green
        }

        Write-Host ''
        Write-Host ("created : {0}, changed : {1}, skipped : {2}{3}" -f $State.Created.Count, $State.Changed.Count, $State.Skipped.Count, $(if ($DryRun) { ', DRY RUN: nothing was written' } else { '' }))
        if ($DryRun) { exit 0 }
    }

    Write-Host ''
    Write-Host 'Checks' -ForegroundColor Cyan
    Read-Checks
    if ($script:Gaps.Count -gt 0) { Write-Host "VERIFY FAIL ($($script:Gaps.Count) gap(s))" -ForegroundColor Red; exit 1 }
    Write-Host 'VERIFY PASS' -ForegroundColor Green
    exit 0
}
catch [EscalationException] {
    Write-Host "ESCALATION: $($_.Exception.Message)" -ForegroundColor Red
    exit 2
}
catch {
    Write-Host "ERROR: $($_.Exception.Message)" -ForegroundColor Red
    exit 1
}
