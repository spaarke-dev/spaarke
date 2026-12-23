<#
.SYNOPSIS
    Rules Engine R1 task 302 (FR-13, FR-15; notes/policy-store-fit.md 4.2-4.3, U-06 approved 2026-12-09 with the reviewers'
    conditions) - extends the shared policy store for the rules engine: the sprk_ruleset scope Official, the six release-manifest
    columns on sprk_ruleset (field-secured, BFF-write-only), and the sprk_policyversion.sprk_ruletype option DocketingSettings.
    -PlanOnly lists the plan with no connection, -WhatIf is a read-only dry run, -Apply writes, -Verify checks.

.DESCRIPTION
    WRITTEN ONLY IN TASK 302; NEVER RUN BY IT. The live apply is task 700, with the owner's go.

    Idempotent, additive Dataverse Web API metadata script. Every item is check-then-create; a second -Apply run reports every
    schema item as skipped. Nothing is deleted, renamed, retyped or relabelled, and no row is written.

    sprk_ruleset and its sprk_scope choice are ebilling-r1's; sprk_policy / sprk_policyversion are spaarke-ontology-platform-r1's.
    This script only ADDS (review of both, notes/policy-store-fit.md 10.1 and 10.3):

      1  sprk_ruleset.sprk_scope option 100000004 Official: the manifest of one rules release (release bundle). Values 100000000-
         100000003 (Client default, Firm, Record, Firm record) are not touched and not required here. 100000004 under another label,
         or the label Official under another value, is an escalation.
      2  sprk_policyversion.sprk_ruletype option 100000022 DocketingSettings: the Docketing system rule type (the settings policy).
         R1 adds ONLY this value (ontology-r1 review Q4): 100000017-100000021 are reserved for R2 and never inserted here; a value in
         that range that already exists is reported (it is not ours) and left alone.
      3  sprk_ruleset columns (all optional; no alternate key: the row id is deterministic, Services/Rules/Release/ReleaseManifestRow.cs):
           sprk_releaseid      text 100   The bundle manifest's release id, e.g. docketing/us/2027.Q1.1.
           sprk_versionlabel   text 50    The human release label, e.g. 2027.Q1.1.
           sprk_contenthash    text 100   sha256: + 64 lower-case hex of the canonical bundle (verified on import and every load).
           sprk_schemaversion  text 20    The rule-schema version the bundle was built against.
           sprk_appliedon      date+time  Record time: when this rules release became the applied one (User Local, stored UTC).
           sprk_appliedby      lookup     -> systemuser, RemoveLink: the approver of the apply.
      4  Field security on the six columns of item 3, in the RULES ENGINE'S OWN profile pair (ebilling-r1 review: never ebilling's or
         uac-r2's pair, P9):
           "Spaarke Rules Engine Field Writers"  Read / Create / Update. Members: the BFF application user(s) only. The Read grant here
                                                 IS the engine identity's read grant (ontology-r1 review: a secured column reads as
                                                 null without it, and the engine's content-hash read fails closed on null).
           "Spaarke Rules Engine Field Readers"  Read. Members: every business unit's default team except the reserved units' (the
                                                 ontology writer's and the External Collaborators', scripts/common/OntologyWriterUnit.ps1).
         The script creates a profile only when it does not exist (with its members). An existing profile's membership is checked,
         never changed: a wrong member is an escalation. Each column is secured and granted back to back (writer first); a failed
         grant reverts the column to not secured and publishes it.

    NOT DONE HERE (on purpose): sprk_domain is NOT field-secured (ontology-r1 review: a null read means Ontology, fail-open; L-3 is a
    known limit). No view is filtered (ebilling-r1 review: views stay unfiltered in R1; an Official set is pickable in the Rule Set
    lookup and every billing reader drops it, failing closed). No sprk_storedfile change (task 303 / ebilling-r1 own it). No
    sprk_procedureassignment change: docketing writes none (L-1; enforced by tests/Spaarke.ArchTests/ProcedureAssignmentWriterTests.cs).

    Publish is entity-scoped (sprk_ruleset and sprk_policyversion), on every -Apply run. ADR-002: no plugin, business rule,
    calculated or rollup column, or flow.

.PARAMETER EnvironmentUrl
    Dataverse environment URL. Defaults to $env:DATAVERSE_URL, else the dev environment.

.PARAMETER SolutionUniqueName
    Unmanaged solution the created components are added to (header MSCRM.SolutionUniqueName). Default SpaarkeMaster.

.PARAMETER BffApplicationIds
    Application (client) ids of the BFF application users: the only members of the writer profile. Default: the two dev ones
    (the same list as scripts/ebilling/Deploy-EbillingProcedureSchema.ps1).

.PARAMETER Apply
    Write: options, columns, profiles, field security; then publish.

.PARAMETER Verify
    Read-only check with a pass / fail exit code; names every gap. Cannot be combined with another mode.

.PARAMETER PlanOnly
    Prints the full plan and exits 0. Makes NO connection. Cannot be combined with another mode.

.EXAMPLE
    pwsh scripts/rules/Deploy-RulesPolicyStoreSchema.ps1 -PlanOnly
    pwsh scripts/rules/Deploy-RulesPolicyStoreSchema.ps1 -WhatIf
    pwsh scripts/rules/Deploy-RulesPolicyStoreSchema.ps1 -Apply
    pwsh scripts/rules/Deploy-RulesPolicyStoreSchema.ps1 -Verify

.NOTES
    Project: spaarke-rules-engine-r1, task 302. Dataverse helpers: scripts/ebilling/EbillingSchema.psm1 (shared; not copied).
    Patterns: scripts/rules/Deploy-RulesEventSchema.ps1 (modes, option insert), scripts/ebilling/Deploy-EbillingPolicyStoreSchema.ps1
    (the policy store), scripts/ebilling/Deploy-EbillingProcedureSchema.ps1 (profiles, secure + grant + revert).
    Tested by tests/scripts/Deploy-RulesPolicyStoreSchema.Tests.ps1 (in-memory Dataverse; no environment).
    Auth: the operator's own az CLI identity. No secrets.
    Exit codes: 0 = pass / done, 1 = a gap or an error, 2 = escalation (a conflicting existing item; nothing further changed).
#>

using module ..\ebilling\EbillingSchema.psm1

[CmdletBinding(SupportsShouldProcess = $true)]
param(
    [string]$EnvironmentUrl = $(if ($env:DATAVERSE_URL) { $env:DATAVERSE_URL } else { 'https://spaarkedev1.crm.dynamics.com' }),
    [string]$SolutionUniqueName = 'SpaarkeMaster',
    [string[]]$BffApplicationIds = @('5967251e-171c-46fe-a6c2-ef843c90309d', '1e40baad-e065-4aea-a8d4-4b7ab273458c'),
    [switch]$Apply,
    [switch]$Verify,
    [switch]$PlanOnly
)

$ErrorActionPreference = 'Stop'
$EnvironmentUrl = $EnvironmentUrl.TrimEnd('/')
$DryRun = [bool]$WhatIfPreference
$modes = @(@($DryRun, [bool]$Apply, [bool]$Verify, [bool]$PlanOnly) | Where-Object { $_ })
if ($modes.Count -eq 0) { throw 'Choose a mode: -PlanOnly (list, no connection), -WhatIf (read-only dry run), -Apply (write) or -Verify (check).' }
if ($modes.Count -gt 1) { throw '-PlanOnly, -WhatIf, -Apply and -Verify are separate modes: choose one.' }
# `pwsh -File` passes a comma list as ONE string: split it.
$BffApplicationIds = @($BffApplicationIds | ForEach-Object { $_ -split ',' } | ForEach-Object { $_.Trim() } | Where-Object { $_ })

# -- Constants ----------------------------------------------------------------------------------------------------------------
$RuleSet = 'sprk_ruleset'
$PolicyVersion = 'sprk_policyversion'
$WriterProfileName = 'Spaarke Rules Engine Field Writers'
$ReaderProfileName = 'Spaarke Rules Engine Field Readers'

# The two options this script inserts (one source for every mode). Reserved values are named so a run can report them.
$Options = @(
    @{ Table = $RuleSet; Column = 'sprk_scope'; Value = 100000004; Label = 'Official'
        Why = 'scope Official: the manifest of one rules release (Docketing only in R1)' }
    @{ Table = $PolicyVersion; Column = 'sprk_ruletype'; Value = 100000022; Label = 'DocketingSettings'
        Why = 'the Docketing system rule type (the settings policy); never authorable, never evaluated' }
)
$ReservedRuleTypeValues = 100000017..100000021

# The closed list of sprk_ruleset release columns (all field-secured). Kind: String (Max), DateTime, Lookup (Target).
$Specs = @(
    @{ Kind = 'String'; Column = 'sprk_releaseid'; Schema = 'sprk_ReleaseId'; Display = 'Release Id'; Max = 100
        Desc = 'Rules release: the bundle manifest''s release id, e.g. docketing/us/2027.Q1.1 (FR-13). Written only by the BFF.' }
    @{ Kind = 'String'; Column = 'sprk_versionlabel'; Schema = 'sprk_VersionLabel'; Display = 'Version Label'; Max = 50
        Desc = 'Rules release: the human release label, e.g. 2027.Q1.1 (FR-13). Written only by the BFF.' }
    @{ Kind = 'String'; Column = 'sprk_contenthash'; Schema = 'sprk_ContentHash'; Display = 'Content Hash'; Max = 100
        Desc = 'Rules release: sha256: and 64 lower-case hex digits of the canonical release bundle, verified on import and on every load (FR-13). Written only by the BFF.' }
    @{ Kind = 'String'; Column = 'sprk_schemaversion'; Schema = 'sprk_SchemaVersion'; Display = 'Schema Version'; Max = 20
        Desc = 'Rules release: the rule-schema version the release bundle was built against. Written only by the BFF.' }
    @{ Kind = 'DateTime'; Column = 'sprk_appliedon'; Schema = 'sprk_AppliedOn'; Display = 'Applied On'
        Desc = 'Rules release record time: when this release became the applied one (FR-15). Written only by the BFF.' }
    @{ Kind = 'Lookup'; Column = 'sprk_appliedby'; Schema = 'sprk_AppliedBy'; Display = 'Applied By'; Target = 'systemuser'
        Rel = 'sprk_systemuser_ruleset_appliedby'
        Desc = 'Rules release: the person who approved the apply (FR-15). Written only by the BFF.' }
)

# The grants of each secured column: writer first (review K2 of the ebilling precedent), then reader. Read = 4 on BOTH: the writer's
# read is the engine identity's read grant (ontology-r1 review), the reader's is every other internal user's.
$Grants = @(
    @{ Profile = $WriterProfileName; Read = 4; Create = 4; Update = 4 }
    @{ Profile = $ReaderProfileName; Read = 4; Create = 0; Update = 0 }
)

$script:Gaps = [System.Collections.Generic.List[string]]::new()
$script:ProfileIds = @{}
$script:ProfilesToCreate = [System.Collections.Generic.List[string]]::new()

function Get-SpecAttributeType($Spec) {
    switch ($Spec.Kind) { 'String' { 'String' } 'DateTime' { 'DateTime' } 'Lookup' { 'Lookup' } default { throw "Unknown kind '$($Spec.Kind)'." } }
}

function Get-SpecText($Spec) {
    switch ($Spec.Kind) {
        'String' { "text, max length $($Spec.Max)" }
        'DateTime' { 'date and time (User Local)' }
        'Lookup' { "lookup -> $($Spec.Target), relationship $($Spec.Rel), delete = RemoveLink" }
    }
}

# The plan, with no connection at all. Pure.
function Write-Plan {
    Write-Host 'Plan (no connection made)' -ForegroundColor Cyan
    $n = 0
    foreach ($o in $Options) { $n++; Write-Host ("  {0,2}. option {1}.{2}: add {3} = {4} ({5})" -f $n, $o.Table, $o.Column, $o.Value, $o.Label, $o.Why) }
    Write-Host ("      reserved, never inserted: {0}.sprk_ruletype {1} (R2)" -f $PolicyVersion, (($ReservedRuleTypeValues | ForEach-Object { "$_" }) -join ', '))
    foreach ($s in $Specs) { $n++; Write-Host ("  {0,2}. {1}.{2,-20} {3}" -f $n, $RuleSet, $s.Column, (Get-SpecText $s)) }
    $n++; Write-Host ("  {0,2}. field security on the {1} columns above:" -f $n, $Specs.Count)
    foreach ($g in $Grants) { Write-Host ("        '{0}' read={1} create={2} update={3}" -f $g.Profile, $g.Read, $g.Create, $g.Update) }
    Write-Host "        writer members: the BFF application user(s) $($BffApplicationIds -join ', ') (its read grant is the engine's)"
    Write-Host '        reader members: every business unit default team except the reserved units'''
    Write-Host '      not field-secured: sprk_domain (ontology-r1 review). Views: unchanged.'
    Write-Host "  Publish: PublishXml for $RuleSet and $PolicyVersion only, on every -Apply run."
}

function Write-Report([string]$StateText, [string]$What) {
    $color = switch ($StateText) { 'OK' { 'Green' } 'WOULD' { 'Cyan' } 'DONE' { 'Green' } 'INFO' { 'Gray' } default { 'Red' } }
    Write-Host ("  {0,-8} {1}" -f $StateText, $What) -ForegroundColor $color
    if ($StateText -in 'MISSING', 'FAIL') { $script:Gaps.Add($What) }
}

# The options of a local choice as value + label pairs. A global choice is an escalation (both are local).
function Get-LocalOptions([string]$Table, [string]$Column) {
    $pk = Get-DvOrNull "EntityDefinitions(LogicalName='$Table')/Attributes(LogicalName='$Column')/Microsoft.Dynamics.CRM.PicklistAttributeMetadata?`$select=LogicalName&`$expand=OptionSet(`$select=Options,IsGlobal,Name)" -Retries 2
    if (-not $pk) { throw [EscalationException]::new("$Table.$Column does not exist or is not a choice. Owner decision needed.") }
    if ($pk.OptionSet.IsGlobal) { throw [EscalationException]::new("$Table.$Column is bound to a GLOBAL choice ($($pk.OptionSet.Name)); expected a local choice. Owner decision needed.") }
    return @($pk.OptionSet.Options | Sort-Object Value | ForEach-Object { [pscustomobject]@{ Value = [int]$_.Value; Label = [string]$_.Label.UserLocalizedLabel.Label } })
}

# Pure. 'insert', 'skip', or throws an EscalationException (the value under another label, or the label under another value).
function Get-OptionStep($Option, $Have) {
    foreach ($o in @($Have | Where-Object { $_.Label -eq $Option.Label -and $_.Value -ne $Option.Value })) {
        throw [EscalationException]::new("$($Option.Table).$($Option.Column) already has the label '$($Option.Label)' as value $($o.Value), but this task needs $($Option.Value). Owner decision needed.")
    }
    $at = @($Have | Where-Object { $_.Value -eq $Option.Value })
    if ($at.Count -gt 0) {
        if ($at[0].Label -cne $Option.Label) { throw [EscalationException]::new("$($Option.Table).$($Option.Column) value $($Option.Value) is labelled '$($at[0].Label)', expected '$($Option.Label)'. Owner decision needed.") }
        return 'skip'
    }
    return 'insert'
}

function Add-OptionValue($Option) {
    $t = $Option.Table; $c = $Option.Column; $v = $Option.Value; $l = $Option.Label; $tag = "$t.$c=$v"
    $have = Get-LocalOptions $t $c
    Write-Host ("  {0}.{1} options now: {2}" -f $t, $c, (($have | ForEach-Object { "$($_.Value)=$($_.Label)" }) -join ', '))
    if ($c -eq 'sprk_ruletype') {
        foreach ($r in @($have | Where-Object { $_.Value -in $ReservedRuleTypeValues })) { Write-Report 'INFO' "$t.$c already has $($r.Value)=$($r.Label) (reserved range; not this script's, left alone)" }
    }
    if ((Get-OptionStep $Option $have) -eq 'skip') { $script:Skipped.Add($tag); Write-Host "  skipped  $v $l (exists)" -ForegroundColor Yellow; return }
    if ($DryRun) { $script:Created.Add($tag); Write-Host "  WOULD INSERT $t.$c option $v $l" -ForegroundColor Cyan; return }
    try {
        Invoke-Dv -Path 'InsertOptionValue' -Method POST -ExtraHeaders @{ 'MSCRM.SolutionUniqueName' = $SolutionUniqueName } -Body @{
            EntityLogicalName = $t; AttributeLogicalName = $c; Value = $v; Label = (New-Label $l); SolutionUniqueName = $SolutionUniqueName
        } | Out-Null
    }
    catch {
        # A stale read hid an option that is already there: the refusal is authoritative, confirm it on a settled read.
        if (-not (Test-DuplicateRefusal $_.Exception.Message -Loose)) { throw }
        $found = $null
        for ($i = 0; $i -lt 12 -and -not $found; $i++) {
            $found = Get-LocalOptions $t $c | Where-Object { $_.Value -eq $v -and $_.Label -ceq $l }
            if (-not $found) { Start-Sleep -Seconds 5 }
        }
        if (-not $found) { throw }
        $script:Skipped.Add($tag); Write-Host "  skipped  $v $l (exists, found via create refusal)" -ForegroundColor Yellow; return
    }
    $script:Created.Add($tag); Write-Host "  INSERTED $t.$c option $v $l" -ForegroundColor Green
}

function Add-SpecColumn($Spec) {
    switch ($Spec.Kind) {
        'String' { Add-Column $Spec.Column (New-StringDef $Spec.Schema $Spec.Display $Spec.Desc $Spec.Max) 'String' }
        'DateTime' { Add-Column $Spec.Column (New-DateTimeDef $Spec.Schema $Spec.Display $Spec.Desc) 'DateTime' }
        'Lookup' {
            Add-Lookup -Column $Spec.Column -SchemaName $Spec.Schema -RelSchema $Spec.Rel -Target $Spec.Target -Display $Spec.Display `
                -Description $Spec.Desc -DeleteBehavior 'RemoveLink' -MenuBehavior 'DoNotDisplay'
        }
    }
}

# -- Field security -----------------------------------------------------------------------------------------------------------

function Get-ProfileByName([string]$Name) {
    $safe = $Name.Replace("'", "''")
    return @((Invoke-Dv "fieldsecurityprofiles?`$select=fieldsecurityprofileid,name&`$filter=name eq '$safe'").value)
}

# Preconditions of the rules engine's profile pair. A failure is an escalation in every mode: nothing is written.
function Test-ProfilePreconditions {
    $problems = [System.Collections.Generic.List[string]]::new()
    $bffUsers = @()
    if ($BffApplicationIds.Count -eq 0) { $problems.Add('-BffApplicationIds is empty: the writer profile must name the BFF application user(s)') }
    foreach ($appId in $BffApplicationIds) {
        $u = @((Invoke-Dv "systemusers?`$select=systemuserid,fullname&`$filter=applicationid eq $appId").value) | Select-Object -First 1
        if ($u) { $bffUsers += $u } else { $problems.Add("no application user for appId $appId in this environment") }
    }

    $allDefaultTeams = @((Invoke-Dv "teams?`$select=teamid,name,_businessunitid_value&`$filter=isdefault eq true&`$expand=businessunitid(`$select=name,isdisabled)").value)
    $dvHeaders = @{ Authorization = "Bearer $(Get-DataverseToken)"; Accept = 'application/json'; 'OData-MaxVersion' = '4.0'; 'OData-Version' = '4.0'; Consistency = 'Strong' }
    $split = Split-DvDefaultTeamsByOntologyWriterUnit -Api $State.ApiBase -Headers $dvHeaders -DefaultTeams $allDefaultTeams
    $reservedTeams = @($split.WriterUnitTeams)
    $readerTeams = @($split.ReaderTeams | Where-Object { -not $_.businessunitid.isdisabled })
    if ($readerTeams.Count -eq 0) { $problems.Add('no business-unit default team was read - the query is wrong') }

    # Writer: exactly the BFF application users; no team, no human, no other application.
    $writers = Get-ProfileByName $WriterProfileName
    if ($writers.Count -gt 1) { $problems.Add("$($writers.Count) profiles are named '$WriterProfileName' - exactly one is allowed") }
    elseif ($writers.Count -eq 1) {
        $id = $writers[0].fieldsecurityprofileid; $script:ProfileIds[$WriterProfileName] = $id
        $members = @((Invoke-Dv "fieldsecurityprofiles($id)/systemuserprofiles_association?`$select=systemuserid,fullname,applicationid").value)
        $allowed = @($bffUsers | ForEach-Object { $_.systemuserid.ToString().ToLowerInvariant() })
        foreach ($u in $bffUsers) {
            if ($members | Where-Object { $_.systemuserid.ToString().ToLowerInvariant() -eq $u.systemuserid.ToString().ToLowerInvariant() }) { Write-Report 'OK' "'$WriterProfileName' holds BFF application user '$($u.fullname)'" }
            else { $problems.Add("BFF application user '$($u.fullname)' is NOT a member of '$WriterProfileName': the engine could neither write nor READ the release columns (a secured column reads as null)") }
        }
        foreach ($m in $members | Where-Object { $_.systemuserid.ToString().ToLowerInvariant() -notin $allowed }) {
            $problems.Add("'$WriterProfileName' has member '$($m.systemuserid)', not a BFF application user - the membership IS the lock")
        }
        foreach ($tm in @((Invoke-Dv "fieldsecurityprofiles($id)/teamprofiles_association?`$select=teamid,name").value)) {
            $problems.Add("'$WriterProfileName' has TEAM '$($tm.name)' as a member - every member of it could write the release columns")
        }
    }
    else { $script:ProfilesToCreate.Add($WriterProfileName); Write-Report 'WOULD' "create '$WriterProfileName' with BFF application user(s) $(($bffUsers | ForEach-Object { $_.fullname }) -join ', ')" }

    # Reader: every non-reserved default team; no reserved unit's team.
    $readers = Get-ProfileByName $ReaderProfileName
    if ($readers.Count -gt 1) { $problems.Add("$($readers.Count) profiles are named '$ReaderProfileName' - exactly one is allowed") }
    elseif ($readers.Count -eq 1) {
        $id = $readers[0].fieldsecurityprofileid; $script:ProfileIds[$ReaderProfileName] = $id
        $on = @((Invoke-Dv "fieldsecurityprofiles($id)/teamprofiles_association?`$select=teamid,name").value | ForEach-Object { $_.teamid.ToString().ToLowerInvariant() })
        foreach ($w in @(Get-DvOntologyWriterUnitTeamsOnProfile -Api $State.ApiBase -Headers $dvHeaders -ProfileId $id -WriterUnitTeams $reservedTeams)) {
            $problems.Add("the reserved unit's default team '$($w.name)' holds '$ReaderProfileName' - it must hold no field-security profile")
        }
        foreach ($t in $readerTeams) {
            if ($on -notcontains $t.teamid.ToString().ToLowerInvariant()) { $problems.Add("default team '$($t.name)' is NOT on '$ReaderProfileName': its users would read the release columns EMPTY. This script never adds a member to an existing profile") }
        }
        if (@($readerTeams | Where-Object { $on -notcontains $_.teamid.ToString().ToLowerInvariant() }).Count -eq 0) { Write-Report 'OK' "'$ReaderProfileName' is on every non-reserved default team ($($readerTeams.Count))" }
    }
    else { $script:ProfilesToCreate.Add($ReaderProfileName); Write-Report 'WOULD' "create '$ReaderProfileName' on $($readerTeams.Count) default team(s); reserved units' teams left out: $($reservedTeams.Count)" }

    if ($problems.Count -gt 0) { throw [EscalationException]::new("Field security profile preconditions failed (nothing was written):`n    - " + ($problems -join "`n    - ")) }
    return @{ BffUsers = $bffUsers; ReaderTeams = $readerTeams }
}

function New-ProfilesIfNeeded($Pre) {
    foreach ($name in $script:ProfilesToCreate) {
        if ($DryRun) { $script:Created.Add("field security profile '$name'"); continue }
        $isWriter = $name -eq $WriterProfileName
        $desc = if ($isWriter) { 'Read/Create/Update on the rules release columns of sprk_ruleset (spaarke-rules-engine-r1 task 302). Members: the BFF application user(s) ONLY; its Read grant is the rules engine''s.' }
        else { 'Read on the rules release columns of sprk_ruleset (spaarke-rules-engine-r1 task 302). On every business unit default team except the reserved units''.' }
        $created = Invoke-Dv -Path 'fieldsecurityprofiles' -Method POST -Body @{ name = $name; description = $desc } -ExtraHeaders (@{ Prefer = 'return=representation' } + $State.SolutionHeader)
        $id = $created.fieldsecurityprofileid; $script:ProfileIds[$name] = $id
        if ($isWriter) { foreach ($u in $Pre.BffUsers) { Invoke-Dv -Path "fieldsecurityprofiles($id)/systemuserprofiles_association/`$ref" -Method POST -Body @{ '@odata.id' = "$($State.ApiBase)/systemusers($($u.systemuserid))" } | Out-Null } }
        else { foreach ($t in $Pre.ReaderTeams) { Invoke-Dv -Path "fieldsecurityprofiles($id)/teamprofiles_association/`$ref" -Method POST -Body @{ '@odata.id' = "$($State.ApiBase)/teams($($t.teamid))" } | Out-Null } }
        $script:Created.Add("field security profile '$name'"); Write-Report 'DONE' "created profile '$name'"
    }
}

function Get-FieldPermission([string]$ProfileId, [string]$Column) {
    return @((Invoke-Dv "fieldpermissions?`$select=fieldpermissionid,canread,cancreate,canupdate&`$filter=_fieldsecurityprofileid_value eq $ProfileId and entityname eq '$RuleSet' and attributelogicalname eq '$Column'").value) | Select-Object -First 1
}

function Grant-FieldPermission([string]$ProfileId, [string]$Column, $Grant) {
    # Securing propagates asynchronously: a grant right after it can be refused 0x8004f508 "... is NOT secured". Retry that one error.
    for ($attempt = 1; ; $attempt++) {
        try {
            Invoke-Dv -Path 'fieldpermissions' -Method POST -Body @{
                entityname = $RuleSet; attributelogicalname = $Column; canread = $Grant.Read; cancreate = $Grant.Create; canupdate = $Grant.Update
                'fieldsecurityprofileid@odata.bind' = "/fieldsecurityprofiles($ProfileId)"
            } | Out-Null
            return
        }
        catch {
            if ("$($_.Exception.Message)" -notmatch '0x8004f508' -or $attempt -ge 12) { throw }
            Start-Sleep -Seconds 5
        }
    }
}

function Set-ColumnSecured([string]$Column, [string]$Kind, [bool]$Value) {
    $path = "EntityDefinitions(LogicalName='$RuleSet')/Attributes(LogicalName='$Column')/Microsoft.Dynamics.CRM.${Kind}AttributeMetadata"
    $a = Get-DvOrNull $path -Retries 4
    if (-not $a) { throw "$RuleSet.$Column was not found ($Kind)." }
    $a.IsSecured = $Value
    Invoke-WhilePropagating { Invoke-Dv -Path $path -Method PUT -Body $a -ExtraHeaders @{ 'MSCRM.MergeLabels' = 'true' } | Out-Null }
}

function Invoke-ColumnSecurity($Spec) {
    $c = $Spec.Column; $tag = "$RuleSet.$c"
    $attr = Get-Attr $RuleSet $c 'LogicalName,AttributeType,IsSecured,CanBeSecuredForRead,CanBeSecuredForCreate,CanBeSecuredForUpdate'
    if (-not $attr) {
        if (-not $DryRun) { throw "$tag is missing after its create; cannot secure it." }
        $script:Changed.Add("secure $tag"); Write-Host "  WOULD SECURE $tag after it is created" -ForegroundColor Cyan
        foreach ($g in $Grants) { $script:Created.Add("field permission $($g.Profile) on $tag"); Write-Host "  WOULD GRANT '$($g.Profile)' on $tag (read=$($g.Read) create=$($g.Create) update=$($g.Update))" -ForegroundColor Cyan }
        return
    }
    if (-not ($attr.CanBeSecuredForRead -and $attr.CanBeSecuredForCreate -and $attr.CanBeSecuredForUpdate)) {
        throw [EscalationException]::new("$tag cannot be secured for read, create and update. Owner decision needed.")
    }
    $needSecure = -not $attr.IsSecured
    $missing = @()
    foreach ($g in $Grants) {
        $id = $script:ProfileIds[$g.Profile]
        $perm = if ($id) { Get-FieldPermission $id $c } else { $null }
        if (-not $perm) { $missing += $g; continue }
        if ($perm.canread -eq $g.Read -and $perm.cancreate -eq $g.Create -and $perm.canupdate -eq $g.Update) { Write-Report 'OK' "'$($g.Profile)' on $tag (read=$($g.Read) create=$($g.Create) update=$($g.Update))" }
        else { throw [EscalationException]::new("'$($g.Profile)' on $tag is read=$($perm.canread) create=$($perm.cancreate) update=$($perm.canupdate); expected read=$($g.Read) create=$($g.Create) update=$($g.Update). This script never edits a permission row. Owner decision needed.") }
    }
    if (-not $needSecure -and $missing.Count -eq 0) { $script:Skipped.Add("secure $tag"); Write-Host "  skipped  $tag (IsSecured, both profiles granted)" -ForegroundColor Yellow; return }
    if ($DryRun) {
        if ($needSecure) { $script:Changed.Add("secure $tag"); Write-Host "  WOULD SECURE $tag" -ForegroundColor Cyan }
        foreach ($g in $missing) { $script:Created.Add("field permission $($g.Profile) on $tag"); Write-Host "  WOULD GRANT '$($g.Profile)' on $tag (read=$($g.Read) create=$($g.Create) update=$($g.Update))" -ForegroundColor Cyan }
        return
    }
    if ($needSecure) { Set-ColumnSecured $c $Spec.Kind $true; $script:Changed.Add("secure $tag"); Write-Report 'DONE' "secured $tag" }
    try {
        foreach ($g in $missing) {
            Grant-FieldPermission $script:ProfileIds[$g.Profile] $c $g
            $script:Created.Add("field permission $($g.Profile) on $tag"); Write-Report 'DONE' "granted '$($g.Profile)' on $tag"
        }
    }
    catch {
        $grantError = $_
        if ($needSecure) {
            # No reader may be left masked: the column goes back to not secured, and is published.
            try {
                Set-ColumnSecured $c $Spec.Kind $false
                Invoke-Dv -Path 'PublishXml' -Method POST -Body @{ ParameterXml = "<importexportxml><entities><entity>$RuleSet</entity></entities></importexportxml>" } | Out-Null
                Write-Host "  REVERTED $tag is NOT field-secured again. Fix the cause, then re-run." -ForegroundColor Yellow
            }
            catch { Write-Host "  !!! RECOVERY REQUIRED NOW - $tag may be field-secured WITHOUT its grants: clear 'Enable column security' on it and publish $RuleSet." -ForegroundColor Red }
        }
        throw $grantError
    }
}

# Every way the environment differs from the plan; empty when it matches. Read only. The writer's read grant is checked as its own
# item: it is the engine's read of the release columns.
function Get-SchemaGaps {
    $gaps = [System.Collections.Generic.List[string]]::new()
    foreach ($o in $Options) {
        try { if ((Get-OptionStep $o (Get-LocalOptions $o.Table $o.Column)) -eq 'insert') { $gaps.Add("$($o.Table).$($o.Column) has no option $($o.Value) ($($o.Label))") } }
        catch [EscalationException] { $gaps.Add($_.Exception.Message) }
    }
    $ids = @{}
    foreach ($name in $WriterProfileName, $ReaderProfileName) {
        $p = Get-ProfileByName $name
        if ($p.Count -ne 1) { $gaps.Add("profile '$name': $($p.Count) found, expected 1") } else { $ids[$name] = $p[0].fieldsecurityprofileid }
    }
    if ($ids[$WriterProfileName]) {
        $members = @((Invoke-Dv "fieldsecurityprofiles($($ids[$WriterProfileName]))/systemuserprofiles_association?`$select=systemuserid,applicationid").value)
        foreach ($appId in $BffApplicationIds) {
            if (-not ($members | Where-Object { "$($_.applicationid)".ToLowerInvariant() -eq $appId.ToLowerInvariant() })) { $gaps.Add("BFF application $appId is not a member of '$WriterProfileName': the engine cannot read the release columns") }
        }
    }
    foreach ($s in $Specs) {
        $c = $s.Column
        $attr = Get-Attr $RuleSet $c 'LogicalName,AttributeType,IsSecured'
        if (-not $attr) { $gaps.Add("$RuleSet.$c does not exist"); continue }
        if ($attr.AttributeType -ne (Get-SpecAttributeType $s)) { $gaps.Add("$RuleSet.$c is '$($attr.AttributeType)', expected $(Get-SpecAttributeType $s)"); continue }
        if (-not $attr.IsSecured) { $gaps.Add("$RuleSet.$c is not field-secured") }
        foreach ($g in $Grants) {
            if (-not $ids[$g.Profile]) { continue }
            $perm = Get-FieldPermission $ids[$g.Profile] $c
            if (-not $perm) { $gaps.Add("'$($g.Profile)' has no permission on $RuleSet.$c"); continue }
            if ($perm.canread -ne $g.Read) { $gaps.Add("'$($g.Profile)' read on $RuleSet.$c is $($perm.canread), expected $($g.Read)$(if ($g.Profile -eq $WriterProfileName) { ' (the engine identity''s read grant)' })") }
            if ($perm.cancreate -ne $g.Create -or $perm.canupdate -ne $g.Update) { $gaps.Add("'$($g.Profile)' on $RuleSet.$c is create=$($perm.cancreate) update=$($perm.canupdate), expected create=$($g.Create) update=$($g.Update)") }
        }
    }
    return , $gaps
}

# -- Run ----------------------------------------------------------------------------------------------------------------------
Write-Host ''
Write-Host 'Rules Engine R1 task 302 - policy store: scope Official, release columns, DocketingSettings' -ForegroundColor Cyan

if ($PlanOnly) {
    Write-Host 'Mode: PLAN ONLY (no connection, nothing read or written)'
    Write-Host ''
    Write-Plan
    exit 0
}

if ($Verify) {
    Write-Host ("Environment: {0}   Mode: VERIFY (read only)" -f $EnvironmentUrl)
    try {
        $State = Initialize-EbillingSchema -EnvironmentUrl $EnvironmentUrl -SolutionUniqueName 'none' -DryRun -Entity $RuleSet
        $gaps = Get-SchemaGaps
    }
    catch { Write-Host "ERROR: $($_.Exception.Message)" -ForegroundColor Red; exit 1 }
    if ($gaps.Count -eq 0) { Write-Host "PASS: options, $($Specs.Count) release columns, field security and the engine's read grant are as specified." -ForegroundColor Green; exit 0 }
    Write-Host 'GAPS:' -ForegroundColor Red
    foreach ($g in $gaps) { Write-Host "  $g" -ForegroundColor Red }
    exit 1
}

Write-Host ("Environment: {0}   Solution: {1}   Mode: {2}" -f $EnvironmentUrl, $SolutionUniqueName, $(if ($DryRun) { 'WHATIF (read only, no writes)' } else { 'APPLY' }))
Write-Host ''

try {
    $State = Initialize-EbillingSchema -EnvironmentUrl $EnvironmentUrl -SolutionUniqueName $SolutionUniqueName -DryRun:$DryRun -Entity $RuleSet
    $script:Created = $State.Created
    $script:Changed = $State.Changed
    $script:Skipped = $State.Skipped
    . (Join-Path $PSScriptRoot '../common/OntologyWriterUnit.ps1')

    foreach ($t in $RuleSet, $PolicyVersion, 'systemuser') {
        if (-not (Get-DvOrNull "EntityDefinitions(LogicalName='$t')?`$select=LogicalName" -Retries 4)) { throw "$t does not exist in $EnvironmentUrl." }
    }

    Write-Host '0. Pre-flight: options and field security profiles' -ForegroundColor Cyan
    foreach ($o in $Options) { $null = Get-OptionStep $o (Get-LocalOptions $o.Table $o.Column) }
    $pre = Test-ProfilePreconditions

    Write-Host '1. Options' -ForegroundColor Cyan
    foreach ($o in $Options) { Add-OptionValue $o }

    Write-Host "2. $RuleSet release columns" -ForegroundColor Cyan
    Set-EbEntity $RuleSet
    foreach ($s in $Specs) { Write-Host ("   {0}: {1}" -f $s.Column, (Get-SpecText $s)) -ForegroundColor DarkGray; Add-SpecColumn $s }

    Write-Host '3. Field security profiles' -ForegroundColor Cyan
    New-ProfilesIfNeeded $pre

    Write-Host '4. Field security on the release columns' -ForegroundColor Cyan
    foreach ($s in $Specs) { Invoke-ColumnSecurity $s }

    Write-Host '5. Publish' -ForegroundColor Cyan
    if ($DryRun) { Write-Host '  WhatIf: publish skipped' -ForegroundColor Cyan }
    else {
        Invoke-Dv -Path 'PublishXml' -Method POST -Body @{ ParameterXml = "<importexportxml><entities><entity>$RuleSet</entity><entity>$PolicyVersion</entity></entities></importexportxml>" } | Out-Null
        Write-Host "  published $RuleSet and $PolicyVersion" -ForegroundColor Green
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
    Write-Host 'Items already created stay (the script is re-runnable).' -ForegroundColor Red
    exit 1
}

Write-Host ''
Write-Host '================ Summary ================' -ForegroundColor Cyan
Write-Host ("created : {0}  {1}" -f $script:Created.Count, ($script:Created -join ', '))
Write-Host ("changed : {0}  {1}" -f $script:Changed.Count, ($script:Changed -join ', '))
Write-Host ("skipped : {0}" -f $script:Skipped.Count)
if ($DryRun) { Write-Host 'WhatIf run: nothing was written.' -ForegroundColor Cyan }
exit 0
