<#
.SYNOPSIS
    Test fixture for tests/scripts/Setup-OnboardingBatchSecurity.Tests.ps1 (spaarke-data-onboarding-r1 task 049): runs
    scripts/dataverse/Setup-OnboardingBatchSecurity.ps1 in THIS process against a fake, STATEFUL Dataverse. No network call is made.

.DESCRIPTION
    Invoke-RestMethod (and `az`, Start-Sleep) are replaced by global functions, so the shared module's Invoke-Dv reaches the fake. Any GET
    or write the fake does not know throws, so a new call in the script fails the test loudly instead of being answered with a guess.
    Every write is recorded AND applied. The fake keeps the platform's own rules: a field permission on an unsecured column is refused
    (0x8004f508); securing a column gives the platform's System Administrator profile its own row; RetrievePrincipalAttributePrivileges is
    COMPUTED from the world (the user's profiles, direct and through teams, on secured columns), never scripted. EVERY collection comes one
    row per page, so a script that reads only the first page misses the second row.

    Prints the script's output, then per run "RUNNER-RUN-n-EXIT: code" and "RUNNER-RUN-n-NONGET: count", every write of all runs as
    "RUNNER-WRITE: ..." in order, and the final world: "RUNNER-ATTR: column [secured] [delete=X audit=on|off]", "RUNNER-PERM: profile column r/c/u",
    "RUNNER-PROFILE: name", "RUNNER-MEMBER: profile member", "RUNNER-STATUSOPTIONS: count".

.PARAMETER World
    Done     the world after a complete -Apply. Fresh   before the first one: neither new profile, none of the four lookups the script creates, nothing secured.
    Members  Fresh, plus the two new profiles with their exact members: ready to secure.
    In all three the scripts that own the person columns have run: these are secured, with the BFF profiles' permissions. The run's person,
    sprk_processingjob.sprk_createdbyperson, is called run_createdbyperson here, in -With and in every RUNNER line.

.PARAMETER With
    Changes to that world, separated by commas (see the switch below). -After applies the same names after the first run.

.PARAMETER FailWrite
    Regexes separated by ';;'. A write whose RUNNER-WRITE text matches one is refused (HTTP 400). -FailTimes limits how often.

.PARAMETER FailRead
    A regex: a GET whose path matches is refused (HTTP 403), once -FailReadAfterWrites writes were made (default 0: always).

.PARAMETER LoadingAfterWrites
    A batch becomes Loading once this many writes were made.
#>
param(
    [Parameter(Mandatory)][string]$ScriptPath,
    [ValidateSet('Done', 'Fresh', 'Members')][string]$World = 'Done',
    [string]$With = '',
    [string]$After = '',
    [string]$FailWrite = '',
    [int]$FailTimes = 1000,
    [string]$FailRead = '',
    [int]$FailReadAfterWrites = 0,
    [int]$LoadingAfterWrites = 0,
    [int]$Runs = 1,
    [switch]$Apply, [switch]$Verify, [switch]$Rollback,
    [switch]$NoIds, [switch]$SameIds, [switch]$NoOrdinary, [switch]$NoConfirm,
    [string]$Url = 'https://spaarkedev1.crm.dynamics.com'
)

$BffApp1 = '0bff0000-0000-4000-8000-000000000001'
$BffApp2 = '0bff0000-0000-4000-8000-000000000002'
$MigApp = '5b3a1f10-0000-4000-8000-0000000000aa'
$OrdinaryId = '0dd00000-0000-4000-8000-000000000001'

function global:az { $global:LASTEXITCODE = 0; 'fake-token' }
function global:Start-Sleep { }

$global:W = @{
    Writes = [System.Collections.Generic.List[string]]::new(); FailWrite = @($FailWrite -split ';;' | Where-Object { $_ }); FailLeft = $FailTimes; FailRead = $FailRead; FailReadAfter = $FailReadAfterWrites
    LoadingAfter = $LoadingAfterWrites; Drift = @{}; NextPerm = 0; NoAnswer = $false; AbsentFor = @(); UnknownFor = @(); EmptyReader = $false; NoShareList = $false
    Shares = [System.Collections.Generic.List[string]]::new(); Page = 0; Uri = ''
    Attrs = [ordered]@{
        sprk_approval = @{ Type = 'Lookup'; Target = 'sprk_decisionrecord'; Delete = 'RemoveLink' }
        sprk_approvedmappingversion = @{ Type = 'Integer' }; sprk_approvedreporthash = @{ Type = 'String' }; sprk_triggerpolicyhash = @{ Type = 'String' }
        sprk_triggerpolicyrequest = @{ Type = 'Memo' }
        sprk_batchstatus = @{ Type = 'Picklist' }; sprk_reporthash = @{ Type = 'String' }; sprk_mappingversion = @{ Type = 'Integer' }; sprk_triggerpolicy = @{ Type = 'Memo' }
        sprk_statuschangedon = @{ Type = 'DateTime' }
        sprk_stagedby = @{ Type = 'Lookup'; Target = 'systemuser'; Delete = 'RemoveLink' }; sprk_releasedby = @{ Type = 'Lookup'; Target = 'systemuser'; Delete = 'RemoveLink' }
        sprk_rolledbackby = @{ Type = 'Lookup'; Target = 'systemuser'; Delete = 'RemoveLink' }; sprk_createdbyperson = @{ Type = 'Lookup'; Target = 'systemuser'; Delete = 'RemoveLink' }
        sprk_triggerpolicyrequestedby = @{ Type = 'Lookup'; Target = 'systemuser'; Delete = 'RemoveLink' }; run_createdbyperson = @{ Type = 'Lookup'; Target = 'systemuser'; Delete = 'RemoveLink' }
    }
    StatusOptions = 11
    Users = @{
        'u-bff1' = @{ App = $BffApp1; Name = 'BFF one'; Bu = 'bu-root' }; 'u-bff2' = @{ App = $BffApp2; Name = 'BFF two'; Bu = 'bu-root' }
        'u-mig' = @{ App = $MigApp; Name = 'Migration'; Bu = 'bu-main' }; $OrdinaryId = @{ App = $null; Name = 'Ordinary'; Bu = 'bu-main' }
        'u-admin' = @{ App = $null; Name = 'Administrator'; Bu = 'bu-root' }
    }
    Teams = [ordered]@{
        'team-main' = @{ Name = 'Main unit'; Default = $true; Type = 0; Bu = 'bu-main'; Users = @('u-mig', $OrdinaryId); Roles = @() }
        'team-other' = @{ Name = 'Other unit'; Default = $true; Type = 0; Bu = 'bu-other'; Users = @(); Roles = @() }
        'team-extra' = @{ Name = 'Extra team'; Default = $false; Type = 0; Bu = 'bu-main'; Users = @(); Roles = @() }
    }
    Roles = @{ $OrdinaryId = @(); 'u-admin' = @('other-role', '627090ff-40a3-4053-8790-584edc5be201') }
    Profiles = [ordered]@{
        'prof-writer' = @{ Name = 'Spaarke BFF-Managed Field Writers'; Users = @('u-bff1', 'u-bff2'); Teams = @() }
        'prof-reader' = @{ Name = 'Spaarke BFF-Managed Field Readers'; Users = @(); Teams = @('team-main', 'team-other') }
        '572329c1-a042-4e22-be47-367c6374ea45' = @{ Name = 'System Administrator'; Users = @('u-admin'); Teams = @() }
    }
    Perms = [System.Collections.Generic.List[object]]::new()
    Batches = @(@{ Id = 'batch-1'; Status = 100000003 }, @{ Id = 'batch-2'; Status = 100000007 })
    Runs = @(@{ Id = 'run-1'; Status = 2; Key = 'onboarding-stage-1' }, @{ Id = 'run-2'; Status = 3; Key = 'onboarding-stage-2' }, @{ Id = 'run-3'; Status = 4; Key = 'onboarding-stage-3' }, @{ Id = 'claim-1'; Status = 0; Key = 'onb-sig:batch-1:load' })
}

# The world's name of a column: its own on the batch, run_* on the stage run.
function global:Get-Key([string]$Table, [string]$Column) { return $(if ($Table -eq 'sprk_processingjob') { $Column -replace '^sprk_', 'run_' } else { $Column }) }
function global:Add-Perm([string]$Prof, [string]$Column, [int]$R, [int]$C, [int]$U) {
    $global:W.NextPerm++
    $global:W.Perms.Add([pscustomobject]@{ Id = "perm-$($global:W.NextPerm)"; Prof = $Prof; Table = $(if ($Column -like 'run_*') { 'sprk_processingjob' } else { 'sprk_importbatch' }); Column = $Column; R = $R; C = $C; U = $U })
}
function global:Set-Secured([string]$Column, [bool]$Value) {
    $global:W.Attrs[$Column].Secured = $Value
    $admin = '572329c1-a042-4e22-be47-367c6374ea45'
    if ($Value -and @($global:W.Perms | Where-Object { $_.Prof -eq $admin -and $_.Column -eq $Column }).Count -eq 0) { Add-Perm $admin $Column 4 4 4 }
}
function global:Remove-Perm([string]$Prof, [string]$Column) { [void]$global:W.Perms.RemoveAll([Predicate[object]] { param($x) $x.Prof -eq $Prof -and $x.Column -eq $Column }) }
function global:Get-Perm([string]$Prof, [string]$Column) { return @($global:W.Perms | Where-Object { $_.Prof -eq $Prof -and $_.Column -eq $Column })[0] }

# The reader profile already holds a row on a column of another project (read only).
$global:W.Perms.Add([pscustomobject]@{ Id = 'perm-0'; Prof = 'prof-reader'; Table = 'sprk_matter'; Column = 'sprk_other'; R = 4; C = 0; U = 0 })
foreach ($c in 'sprk_stagedby', 'sprk_releasedby', 'sprk_rolledbackby', 'sprk_createdbyperson', 'sprk_triggerpolicyrequestedby', 'run_createdbyperson') { Set-Secured $c $true; Add-Perm 'prof-writer' $c 4 4 4; Add-Perm 'prof-reader' $c 4 0 0 }
if ($World -in 'Done', 'Members') {
    $global:W.Profiles['prof-shared'] = @{ Name = 'Spaarke Import Batch Shared Field Writers'; Users = @('u-bff1', 'u-bff2', 'u-mig'); Teams = @() }
    $global:W.Profiles['prof-mig'] = @{ Name = 'Spaarke Onboarding Migration Field Readers'; Users = @('u-mig'); Teams = @() }
}
if ($World -eq 'Done') {
    foreach ($c in 'sprk_loadedby', 'sprk_fallbackteam', 'sprk_fallbackteamby', 'sprk_approvedfallbackteam') { $global:W.Attrs[$c] = @{ Type = 'Lookup'; Target = $(if ($c -like '*by') { 'systemuser' } else { 'team' }); Delete = 'Restrict'; Audit = $true } }
    foreach ($c in 'sprk_approval', 'sprk_approvedmappingversion', 'sprk_approvedreporthash', 'sprk_triggerpolicyhash', 'sprk_triggerpolicyrequest', 'sprk_loadedby', 'sprk_fallbackteam', 'sprk_fallbackteamby', 'sprk_approvedfallbackteam') {
        Set-Secured $c $true; Add-Perm 'prof-writer' $c 4 4 4; Add-Perm 'prof-reader' $c 4 0 0; Add-Perm 'prof-mig' $c 4 0 0
    }
    foreach ($c in 'sprk_batchstatus', 'sprk_reporthash', 'sprk_mappingversion', 'sprk_triggerpolicy', 'sprk_statuschangedon') { Set-Secured $c $true; Add-Perm 'prof-shared' $c 4 4 4; Add-Perm 'prof-reader' $c 4 0 0 }
    foreach ($c in 'sprk_stagedby', 'sprk_rolledbackby', 'run_createdbyperson') { Add-Perm 'prof-mig' $c 4 0 0 }
}

function Edit-World([string]$Names) {
    $w = $global:W
    foreach ($n in @($Names -split ',' | Where-Object { $_ })) {
        switch -Regex ($n) {
            '^Unsecured:(\w+)$' { $w.Attrs[$Matches[1]].Secured = $false; continue }
            '^NoPerm:([\w-]+):(\w+)$' { Remove-Perm $Matches[1] $Matches[2]; continue }
            '^Perm:([\w-]+):(\w+):(\d)(\d)(\d)$' { $m = $Matches; Remove-Perm $m[1] $m[2]; Add-Perm $m[1] $m[2] ([int]$m[3]) ([int]$m[4]) ([int]$m[5]); continue }
            '^Member:([\w-]+):([\w-]+)$' { $w.Profiles[$Matches[1]].Users += $Matches[2]; continue }
            '^NotMember:([\w-]+):([\w-]+)$' { $m = $Matches; $w.Profiles[$m[1]].Users = @($w.Profiles[$m[1]].Users | Where-Object { $_ -ne $m[2] }); continue }
            '^TeamOn:([\w-]+):([\w-]+)$' { $w.Profiles[$Matches[1]].Teams += $Matches[2]; continue }
            '^InTeam:([\w-]+):([\w-]+)$' { $w.Teams[$Matches[1]].Users += $Matches[2]; continue }
            '^NotInTeam:([\w-]+):([\w-]+)$' { $m = $Matches; $w.Teams[$m[1]].Users = @($w.Teams[$m[1]].Users | Where-Object { $_ -ne $m[2] }); continue }
            '^MainTeamType:(\d*)$' { $w.Teams['team-main'].Type = if ($Matches[1]) { [int]$Matches[1] } else { $null }; continue }
            '^MainTeamNotDefault$' { $w.Teams['team-main'].Default = $false; continue }
            '^MigrationUnitUnknown$' { $w.Users['u-mig'].Bu = $null; continue }
            '^ReaderWritesElsewhere:(create|update|unknown)$' {
                $w.Perms.Add([pscustomobject]@{ Id = 'perm-x'; Prof = 'prof-reader'; Table = 'sprk_matter'; Column = 'sprk_elsewhere'; R = 4; C = $(if ($Matches[1] -eq 'create') { 4 } else { 0 }); U = $(switch ($Matches[1]) { 'update' { 4 } 'unknown' { $null } default { 0 } }) }); continue
            }
            '^NoColumn:(\w+)$' { $w.Attrs.Remove($Matches[1]); continue }
            '^Type:(\w+):(\w+)$' { $w.Attrs[$Matches[1]].Type = $Matches[2]; continue }
            # The world of an environment where the script ran before it knew the fallback team columns.
            '^NoFallbackTeam$' { foreach ($c in 'sprk_fallbackteam', 'sprk_fallbackteamby', 'sprk_approvedfallbackteam') { $w.Attrs.Remove($c); foreach ($prof in @($w.Profiles.Keys)) { Remove-Perm $prof $c } }; continue }
            '^Delete:(\w+):(\w+)$' { $w.Attrs[$Matches[1]].Delete = $Matches[2]; continue }
            '^AuditOff:(\w+)$' { $w.Attrs[$Matches[1]].Audit = $false; continue }
            '^Target:(\w+):(\w+)$' { $w.Attrs[$Matches[1]].Target = $Matches[2]; continue }
            '^NoProfile:([\w-]+)$' { $w.Profiles.Remove($Matches[1]); continue }
            '^OtherProfile$' { $w.Profiles['prof-else'] = @{ Name = 'Another profile'; Users = @(); Teams = @() }; continue }
            '^TwinProfile:([\w-]+)$' { $w.Profiles['prof-twin'] = @{ Name = $w.Profiles[$Matches[1]].Name; Users = @(); Teams = @() }; continue }
            '^NoUser:([\w-]+)$' { $w.Users.Remove($Matches[1]); continue }
            '^BatchStatus:(\d*)$' { $w.Batches += @{ Id = 'batch-x'; Status = $(if ($Matches[1]) { [int]$Matches[1] } else { $null }) }; continue }
            '^RunStatus:(\d*)$' { $w.Runs += @{ Id = 'run-x'; Status = $(if ($Matches[1]) { [int]$Matches[1] } else { $null }); Key = 'onboarding-stage-x' }; continue }
            '^OrdinaryAdmin$' { $w.Roles[$OrdinaryId] = @('627090ff-40a3-4053-8790-584edc5be201'); continue }
            '^OrdinaryAdminByTeam$' { $w.Teams['team-main'].Roles = @('627090ff-40a3-4053-8790-584edc5be201'); continue }
            '^OrdinaryDisabled$' { $w.Users[$OrdinaryId].Disabled = $true; continue }
            '^OrdinaryIsApp$' { $w.Users[$OrdinaryId].App = '0aaa0000-0000-4000-8000-000000000001'; continue }
            '^NoAnswer$' { $w.NoAnswer = $true; continue }
            '^NoAnswerFor:(\w+)$' { $w.AbsentFor += $Matches[1]; continue }          # the platform's answer leaves the column out
            '^UnknownAnswerFor:(\w+)$' { $w.UnknownFor += $Matches[1]; continue }    # the platform's answer holds it without values
            '^EmptyReaderPermissions$' { $w.EmptyReader = $true; continue }          # the reader profile's permission list comes back empty
            '^AdminRole:([\w-]+)$' { $w.Roles[$Matches[1]] = @('other-role', '627090ff-40a3-4053-8790-584edc5be201'); continue }
            '^NoRole:([\w-]+)$' { $w.Roles[$Matches[1]] = @('other-role'); continue }
            '^Share:(\w+)$' { $w.Shares.Add($Matches[1]); continue }
            '^NoShareList$' { $w.NoShareList = $true; continue }                     # the answer about shares holds no list
            '^NoMetadataId:(\w+)$' { $w.Attrs[$Matches[1]].NoId = $true; continue }
            # What a write does beyond what was asked: Stored:<profile>:<rcu> = that profile's next rows are stored with other rights;
            # Extra = a row of another profile appears with a grant; LoseOption = the status choice loses an option when it is secured;
            # SecureNotKept / AuditNotKept = the definition update is accepted and that property is not stored; UnsecureNotKept = the same for
            # an update that unsecures; SecuredReadsStale = it is stored, and the column goes on reading as not secured.
            '^Stored:([\w-]+):(\d\d\d)$' { $w.Drift[$Matches[1]] = $Matches[2]; continue }
            '^(Extra|LoseOption|SecureNotKept|UnsecureNotKept|SecuredReadsStale|AuditNotKept)$' { $w.Drift[$Matches[1]] = $true; continue }
            default { throw "FIXTURE: unknown change '$n'" }
        }
    }
}
Edit-World $With

function global:Stop-Fake([int]$Status, [string]$Text) {
    $ex = [System.Exception]::new($Text)
    $ex | Add-Member -NotePropertyName Response -NotePropertyValue ([pscustomobject]@{ StatusCode = $Status })
    throw $ex
}
# One row per page, for every collection.
function global:New-Page($Items) {
    $all = @($Items | Where-Object { $null -ne $_ }); $n = $global:W.Page
    $r = [pscustomobject]@{ value = @(if ($n -lt $all.Count) { $all[$n] }) }
    if ($n + 1 -lt $all.Count) { $r | Add-Member -NotePropertyName '@odata.nextLink' -NotePropertyValue "$($global:W.Uri)&page=$($n + 1)" }
    return $r
}

function global:Invoke-RestMethod {
    [CmdletBinding()]
    param([string]$Uri, [string]$Method = 'GET', $Headers, $Body, [string]$ContentType)
    $w = $global:W
    $p = $Uri -replace '^https://[^/]+/api/data/v9\.2/', ''
    if ($Method -ne 'GET') {
        $json = if ($Body) { $Body | ConvertFrom-Json } else { $null }
        $col = if ($p -match "^EntityDefinitions\(LogicalName='(\w+)'\)/Attributes\(LogicalName='(\w+)'\)") { Get-Key $Matches[1] $Matches[2] } else { '' }
        $prof = if ($json.'fieldsecurityprofileid@odata.bind' -match '\(([\w-]+)\)') { $Matches[1] } else { '' }
        $text = switch -Regex ("$Method $p") {
            '^PUT EntityDefinitions' { $on = [bool]$json.IsAuditEnabled.Value; "PUT $col secured=$($json.IsSecured)$(if ($on -ne [bool]$w.Attrs[$col].Audit) { " audit $(if ($on) { 'on' } else { 'off' })" })"; break }
            '^POST fieldpermissions$' { "POST fieldpermissions $prof $(Get-Key $json.entityname $json.attributelogicalname) $($json.canread)/$($json.cancreate)/$($json.canupdate)"; break }
            '^DELETE fieldpermissions\(([\w-]+)\)$' { $id = $Matches[1]; $x = @($w.Perms | Where-Object { $_.Id -eq $id })[0]; "DELETE fieldpermissions $($x.Prof) $($x.Column)"; break }
            '^POST RelationshipDefinitions$' { "POST RelationshipDefinitions $($json.Lookup.SchemaName) $($json.ReferencingEntity)->$($json.ReferencedEntity) $($json.SchemaName) delete=$($json.CascadeConfiguration.Delete)"; break }
            '^POST fieldsecurityprofiles$' { "POST fieldsecurityprofiles $($json.name)"; break }
            '^POST PublishXml$' { "POST PublishXml $($json.ParameterXml)"; break }
            default { throw "FAKE: unexpected write $Method $p" }
        }
        $w.Writes.Add($text)
        if ($w.LoadingAfter -gt 0 -and $w.Writes.Count -ge $w.LoadingAfter) { $w.Batches[0].Status = 100000004 }
        if ($w.FailLeft -gt 0 -and @($w.FailWrite | Where-Object { $text -match $_ }).Count -gt 0) { $w.FailLeft--; Stop-Fake 400 "FAKE: refused $text" }
        switch -Regex ($text) {
            '^PUT ' {
                if ($p -notmatch "\.$($w.Attrs[$col].Type)AttributeMetadata$") { Stop-Fake 400 "FAKE: $col is not of the type in $p" }
                if ($w.Attrs[$col].Type -eq 'DateTime' -and $json.DateTimeBehavior.Value -ne 'UserLocal') { throw 'FAKE: a date column PUT that lost its DateTimeBehavior' }
                if ($Headers['MSCRM.MergeLabels'] -ne 'true') { throw 'FAKE: a column PUT without MSCRM.MergeLabels would drop labels' }
                if (-not ($w.Drift.SecureNotKept -and $json.IsSecured) -and -not ($w.Drift.UnsecureNotKept -and -not $json.IsSecured)) { Set-Secured $col ([bool]$json.IsSecured) }
                if ($w.Drift.SecuredReadsStale) { $w.Attrs[$col].Stale = $true }
                if (-not $w.Drift.AuditNotKept) { $w.Attrs[$col].Audit = [bool]$json.IsAuditEnabled.Value }
                if ($w.Drift.LoseOption -and $col -eq 'sprk_batchstatus' -and $json.IsSecured) { $w.StatusOptions = 10 }
            }
            '^POST fieldpermissions' {
                $c = Get-Key $json.entityname $json.attributelogicalname
                if (-not $w.Attrs[$c].Secured) { Stop-Fake 400 "0x8004f508: $c is NOT secured" }
                if ($json.entityname -notin 'sprk_importbatch', 'sprk_processingjob' -or -not $w.Profiles.Contains($prof)) { throw "FAKE: a grant on $($json.entityname) for '$prof'" }
                $rcu = if ($w.Drift[$prof]) { $w.Drift[$prof] } else { "$($json.canread)$($json.cancreate)$($json.canupdate)" }
                Add-Perm $prof $c ([int]"$($rcu[0])") ([int]"$($rcu[1])") ([int]"$($rcu[2])")
                if ($w.Drift.Extra) { Add-Perm 'prof-else' $c 4 0 0; $w.Drift.Remove('Extra') }
            }
            '^DELETE ' { if ($p -match '\(([\w-]+)\)') { $id = $Matches[1]; [void]$w.Perms.RemoveAll([Predicate[object]] { param($x) $x.Id -eq $id }) } }
            '^POST Rel' { $w.Attrs[([string]$json.Lookup.SchemaName).ToLowerInvariant()] = @{ Type = 'Lookup'; Target = $json.ReferencedEntity; Delete = $json.CascadeConfiguration.Delete } }
            '^POST fieldsecurityprofiles' {
                if ($Headers['MSCRM.SolutionUniqueName'] -ne 'SpaarkeMaster') { throw 'FAKE: a profile created outside the solution' }
                $w.Profiles[$(if ($json.name -match 'Shared') { 'prof-shared' } else { 'prof-mig' })] = @{ Name = $json.name; Users = @(); Teams = @() }
            }
        }
        return $null
    }

    $w.Page = if ($p -match '&page=(\d+)$') { [int]$Matches[1] } else { 0 }
    $w.Uri = $Uri -replace '&page=\d+$', ''; $p = $p -replace '&page=\d+$', ''
    if ($w.FailRead -and $w.Writes.Count -ge $w.FailReadAfter -and $p -match $w.FailRead) { Stop-Fake 403 "FAKE: read refused $p" }
    if ($p -match "^EntityDefinitions\(LogicalName='(sprk_importbatch|sprk_processingjob)'\)/Attributes\(LogicalName='(\w+)'\)(?:/Microsoft\.Dynamics\.CRM\.(\w+)AttributeMetadata)?(\?.*)?$") {
        $typed = $Matches[3]; $c = Get-Key $Matches[1] $Matches[2]; $a = $w.Attrs[$c]
        if (-not $a -or ($typed -and $typed -ne $a.Type)) { Stop-Fake 404 'Not Found' }
        $o = [pscustomobject]@{ LogicalName = $c; AttributeType = $a.Type; MetadataId = $(if (-not $a.NoId) { "META-$c" }); Targets = @($a.Target); IsSecured = ([bool]$a.Secured -and -not $a.Stale); IsAuditEnabled = [pscustomobject]@{ Value = [bool]$a.Audit }; CanBeSecuredForRead = $true; CanBeSecuredForCreate = $true; CanBeSecuredForUpdate = $true }
        if ($a.Type -eq 'DateTime') { $o | Add-Member -NotePropertyName DateTimeBehavior -NotePropertyValue ([pscustomobject]@{ Value = 'UserLocal' }) }
        if ($a.Type -eq 'Picklist') { $o | Add-Member -NotePropertyName OptionSet -NotePropertyValue ([pscustomobject]@{ Options = @(0..($w.StatusOptions - 1) | ForEach-Object { [pscustomobject]@{ Value = 100000000 + $_ } }) }) }
        return $o
    }
    if ($p -match "/ManyToOneRelationships\?.*ReferencingAttribute eq '(\w+)'") {
        $a = $w.Attrs[$Matches[1]]
        return New-Page ([pscustomobject]@{ SchemaName = 'rel'; ReferencedEntity = $a.Target; CascadeConfiguration = [pscustomobject]@{ Delete = $a.Delete } })
    }
    if ($p -match "^EntityDefinitions\(LogicalName='(sprk_importbatch|systemuser|team)'\)\?") { return [pscustomobject]@{ LogicalName = $Matches[1] } }
    if ($p -match '^sprk_importbatches\?') { return New-Page ($w.Batches | ForEach-Object { [pscustomobject]@{ sprk_importbatchid = $_.Id; sprk_batchstatus = $_.Status } }) }
    if ($p -match '^sprk_processingjobs\?.*sprk_jobtype eq 8$') { return New-Page ($w.Runs | ForEach-Object { [pscustomobject]@{ sprk_processingjobid = $_.Id; sprk_status = $_.Status; sprk_idempotencykey = $_.Key } }) }
    if ($p -match '^systemusers\?.*applicationid eq ([\w-]+)$') {
        $app = $Matches[1]
        return New-Page (@($w.Users.Keys | Where-Object { $w.Users[$_].App -eq $app }) | ForEach-Object { [pscustomobject]@{ systemuserid = $_; fullname = $w.Users[$_].Name; applicationid = $w.Users[$_].App; _businessunitid_value = $w.Users[$_].Bu } })
    }
    if ($p -match '^systemusers\(([\w-]+)\)\?') {
        $u = $w.Users[$Matches[1]]
        if (-not $u) { Stop-Fake 404 'Not Found' }
        return [pscustomobject]@{ systemuserid = $Matches[1]; applicationid = $u.App; isdisabled = [bool]$u.Disabled }
    }
    if ($p -match '^systemusers\(([\w-]+)\)/teammembership_association\?') {
        $id = $Matches[1]
        return New-Page (@($w.Teams.Keys | Where-Object { $w.Teams[$_].Users -contains $id }) | ForEach-Object { [pscustomobject]@{ teamid = $_; name = $w.Teams[$_].Name; isdefault = $w.Teams[$_].Default; teamtype = $w.Teams[$_].Type; _businessunitid_value = $w.Teams[$_].Bu } })
    }
    if ($p -match '^systemusers\(([\w-]+)\)/systemuserroles_association\?') { return New-Page ($w.Roles[$Matches[1]] | ForEach-Object { [pscustomobject]@{ name = 'role'; _roletemplateid_value = $_ } }) }
    if ($p -match '^teams\(([\w-]+)\)/teamroles_association\?') { return New-Page ($w.Teams[$Matches[1]].Roles | ForEach-Object { [pscustomobject]@{ name = 'role'; _roletemplateid_value = $_ } }) }
    if ($p -match '^systemusers\(([\w-]+)\)/Microsoft\.Dynamics\.CRM\.RetrievePrincipalAttributePrivileges\(\)$') {
        if ($w.NoAnswer) { return [pscustomobject]@{ AttributePrivileges = @() } }
        $id = $Matches[1]
        $mine = @($w.Profiles.Keys | Where-Object { $x = $w.Profiles[$_]; $x.Users -contains $id -or @($x.Teams | Where-Object { $w.Teams[$_].Users -contains $id }).Count -gt 0 })
        return [pscustomobject]@{ AttributePrivileges = @($w.Attrs.Keys | Where-Object { $w.Attrs[$_].Secured } | ForEach-Object {
                    $c = $_; if ($c -in $w.AbsentFor) { return }
                    if ($c -in $w.UnknownFor) { return [pscustomobject]@{ AttributeId = "meta-$c"; CanRead = $null; CanCreate = $null; CanUpdate = $null } }
                    $rows = @($w.Perms | Where-Object { $_.Column -eq $c -and $_.Prof -in $mine })
                    if ($rows.Count -gt 0) { [pscustomobject]@{ AttributeId = "meta-$c"; CanRead = ($rows.R | Measure-Object -Maximum).Maximum; CanCreate = ($rows.C | Measure-Object -Maximum).Maximum; CanUpdate = ($rows.U | Measure-Object -Maximum).Maximum } }
                }) }
    }
    if ($p -match "^fieldsecurityprofiles\?.*name eq '([^']+)'$") {
        $name = $Matches[1]
        return New-Page (@($w.Profiles.Keys | Where-Object { $w.Profiles[$_].Name -eq $name }) | ForEach-Object { [pscustomobject]@{ fieldsecurityprofileid = $_; name = $name } })
    }
    if ($p -match '^fieldsecurityprofiles\(([\w-]+)\)/systemuserprofiles_association\?') { return New-Page ($w.Profiles[$Matches[1]].Users | ForEach-Object { [pscustomobject]@{ systemuserid = $_; fullname = $w.Users[$_].Name; applicationid = $w.Users[$_].App } }) }
    if ($p -match '^fieldsecurityprofiles\(([\w-]+)\)/teamprofiles_association\?') { return New-Page ($w.Profiles[$Matches[1]].Teams | ForEach-Object { [pscustomobject]@{ teamid = $_; name = $w.Teams[$_].Name } }) }
    if ($p -match '^principalobjectattributeaccessset\?.*attributeid eq meta-(\w+)$') { $c = $Matches[1]; if ($w.NoShareList) { return [pscustomobject]@{} }; return New-Page ($w.Shares | Where-Object { $_ -eq $c } | ForEach-Object { [pscustomobject]@{ principalobjectattributeaccessid = "share-$c" } }) }
    if ($p -match "^fieldpermissions\?.*\`$expand=.*entityname eq '(\w+)' and attributelogicalname eq '(\w+)'$") {
        $t = $Matches[1]; $c = Get-Key $t $Matches[2]
        return New-Page (@($w.Perms | Where-Object { $_.Table -eq $t -and $_.Column -eq $c }) | ForEach-Object { [pscustomobject]@{ fieldpermissionid = $_.Id; canread = $_.R; cancreate = $_.C; canupdate = $_.U; fieldsecurityprofileid = [pscustomobject]@{ fieldsecurityprofileid = $_.Prof; name = $w.Profiles[$_.Prof].Name } } })
    }
    if ($p -match '^fieldpermissions\?.*_fieldsecurityprofileid_value eq ([\w-]+)$') {
        $prof = $Matches[1]
        if ($w.EmptyReader -and $prof -eq 'prof-reader') { return New-Page @() }
        return New-Page (@($w.Perms | Where-Object { $_.Prof -eq $prof }) | ForEach-Object { [pscustomobject]@{ entityname = $_.Table; attributelogicalname = $_.Column; cancreate = $_.C; canupdate = $_.U } })
    }
    if ($p -match "^privileges\?.*prvWritesprk_importbatch'$") { return New-Page ([pscustomobject]@{ privilegeid = 'priv-w'; name = 'prvWritesprk_importbatch' }) }
    if ($p -match '^roleprivilegescollection\?.*privilegeid eq priv-w') { return New-Page @([pscustomobject]@{ roleid = 'role-a'; privilegedepthmask = 8 }, [pscustomobject]@{ roleid = 'role-a-copy'; privilegedepthmask = 8 }, [pscustomobject]@{ roleid = 'role-b'; privilegedepthmask = 2 }) }
    if ($p -match '^roles\(([\w-]+)\)\?') {
        $id = $Matches[1]
        return [pscustomobject]@{ name = $(if ($id -eq 'role-b') { 'Role B' } else { 'Role A' }); _parentrootroleid_value = $(if ($id -eq 'role-b') { 'role-b' } else { 'role-a' }) }
    }
    throw "FAKE: unexpected GET $p"
}

$call = @{ DataverseUrl = $Url }
if ($Apply) { $call.Apply = $true; if (-not $NoConfirm) { $call.ConfirmBffAndJobLive = $true } }
if ($Verify) { $call.Verify = $true }
if ($Rollback) { $call.Rollback = $true }
if (-not $NoIds) { $call.BffApplicationIds = "$BffApp1,$BffApp2"; $call.MigrationClientId = $(if ($SameIds) { $BffApp1 } else { $MigApp }) }
if ($Verify -and -not $NoOrdinary) { $call.OrdinaryUserId = $OrdinaryId }
$all = [System.Collections.Generic.List[string]]::new()
for ($run = 1; $run -le $Runs; $run++) {
    $global:W.Writes.Clear()
    "RUNNER-RUN-BEGIN: $run"
    & $ScriptPath @call
    "RUNNER-RUN-$run-EXIT: $LASTEXITCODE"
    "RUNNER-RUN-$run-NONGET: $($global:W.Writes.Count)"
    $all.AddRange($global:W.Writes)
    if ($run -eq 1) { $global:W.FailLeft = 0; Edit-World $After }
}
$all | ForEach-Object { "RUNNER-WRITE: $_" }
foreach ($c in $global:W.Attrs.Keys) { "RUNNER-ATTR: $c$(if ($global:W.Attrs[$c].Secured) { ' secured' })$(if ($c -match '^sprk_(loadedby|(approved)?fallbackteam(by)?)$') { " delete=$($global:W.Attrs[$c].Delete) audit=$(if ($global:W.Attrs[$c].Audit) { 'on' } else { 'off' })" })" }
$global:W.Perms | ForEach-Object { "RUNNER-PERM: $($_.Prof) $($_.Column) $($_.R)/$($_.C)/$($_.U)" }
foreach ($k in $global:W.Profiles.Keys) { "RUNNER-PROFILE: $k $($global:W.Profiles[$k].Name)"; foreach ($m in @($global:W.Profiles[$k].Users) + @($global:W.Profiles[$k].Teams)) { if ($m) { "RUNNER-MEMBER: $k $m" } } }
"RUNNER-STATUSOPTIONS: $($global:W.StatusOptions)"
