#!/usr/bin/env pwsh
#Requires -Version 7.0
<#
.SYNOPSIS
    -Verify: reports, per rules-engine NOTICE GROUP, whether the team grants nothing - an Access team, not a business unit's default
    team, not system-managed, never a uac-r2 security team, zero security roles, zero owned rows, zero shares
    (spaarke-rules-engine-r1 task 407c; owner decision 2026-12-13; uac-r2 round 2 item 9 amended, Path B).
    READ-ONLY, idempotent, no secrets (the operator's own az CLI identity).

.DESCRIPTION
    A notice group is the Dataverse team the docketing settings name for a rules content team role code (settings noticeGroups.groups:
    ANNUITY_TEAM, DOCKETING_TEAM). Its members receive that role's rules notices. It must GRANT NOTHING: membership of it may not give
    anyone a privilege or access to a record. The BFF re-checks the team shape and its roles at every delivery (NoticeGroups.ResolveAsync)
    and falls back to Assigned Paralegal 1 when the team is not eligible; this script checks the same team in an environment, plus the two
    things the BFF cannot check per delivery: owned rows and shares.

    The teams checked are -TeamId, or else every teamId in the noticeGroups of the docketing settings in force (sprk_policy DK-SETTINGS,
    its current sprk_policyversion's sprk_rulebody). Per team it reads:

      TEAM       GET teams(<id>)?$select=name,teamtype,isdefault,systemmanaged. A 404 is "missing" and FAILS.
                 teamtype must be 1 (Access: Dataverse lets an Access team neither own a row nor hold a role); isdefault false (a
                 business unit's default team holds every user of the unit and is a uac-r2 security team); systemmanaged false (a
                 record access-team template's team is not an administrator's list); the name must not be a uac-r2 security owner team
                 (-SecurityTeamNames: Secure Record Owners, Spaarke Restricted Content Owners, Spaarke Product Content Owners by default;
                 pass the environment's configured names when they differ).
      ROLES      GET teams(<id>)/teamroles_association?$select=roleid&$top=1. Must be empty.
      OWNED      For every UserOwned table that is valid for Advanced Find: GET <set>?$select=<pk>&$filter=_owningteam_value eq <id>&$top=1.
                 Every one must be empty. A table whose read fails is named and the team is UNKNOWN (fails). Dataverse lets an Access
                 team own no row at all, so this is belt and braces, and it covers UserOwned tables only: an OrganizationOwned table has
                 no owning team, and a team that is not an Access team already FAILS the type check.
      SHARES     GET principalobjectaccessset?$select=principalobjectaccessid&$filter=principalid eq <id> and (accessrightsmask gt 0 or
                 inheritedaccessrightsmask gt 0)&$top=1. Must be empty (a share to the team would give its members access to that
                 record). Only a row that grants a right counts: a revoked share can leave a zero-mask row behind (uac-r2 407c pass 1 K3).
                 The BFF makes the same read at every delivery (NoticeGroups.SharesQuery, uac-r2 F1) and falls back when it finds one.

    DETECTION LIMITS (what a PASS does and does not prove):
      - It reads one environment at one moment. An administrator can add a role, assign a row or share a record later; re-run after
        every change to a notice group and on a schedule. The BFF refuses a team that gains a role, a live share or another type at the
        next delivery (and falls back); it does not re-check owned rows (an Access team cannot own one).
      - An inherited share (cascade from a parent record) is a principalobjectaccess row and is seen; access a member has through their
        own roles or other teams is not the notice group's and is not judged.
      - A read that fails (HTTP error, unreadable value) is NOT a pass: the team is reported UNKNOWN and fails.

    EXIT CODE: 0 only if every team passes; 1 if any team fails or is unknown (the failing teams are named), or no team was found to
    check; 2 on a usage or authentication error.

.PARAMETER Verify
    Run the check against -EnvironmentUrl.

.PARAMETER EnvironmentUrl
    e.g. https://spaarkedev1.crm.dynamics.com. Needed with -Verify.

.PARAMETER TeamId
    The notice group team ids to check. Default: the teamIds of the docketing settings in force.

.PARAMETER SecurityTeamNames
    The uac-r2 security owner team names (case-insensitive). Default: the three product defaults.

.PARAMETER InputJson
    Offline mode: judge a captured observation instead of reading an environment (no network, no token). Shape:
    { "teams": { "<id>": { "exists": true|false, "name": "<name>", "teamtype": <int|null>, "isdefault": <bool|null>,
                           "systemmanaged": <bool|null>, "roles": <int|null>, "ownedRows": <int|null>, "ownedUnread": [ "<table>" ],
                           "shares": <int|null> } } }
    null means "not read" (UNKNOWN). Used by the Pester tests (tests/scripts/Test-NoticeGroups.Tests.ps1).

.PARAMETER SaveObservation
    With -Verify: also write what was observed to this path, in the -InputJson shape.

.PARAMETER ShowQueries
    Print the Web API reads -Verify makes for each -TeamId (no network, no token), then exit 0. Used by the Pester tests and by an operator
    checking a query before a run.

.EXAMPLE
    pwsh ./scripts/Test-NoticeGroups.ps1 -Verify -EnvironmentUrl https://spaarkedev1.crm.dynamics.com

.EXAMPLE
    pwsh ./scripts/Test-NoticeGroups.ps1 -InputJson ./tests/scripts/fixtures/notice-groups-pass.json
#>
[CmdletBinding()]
param(
    [switch] $Verify,
    [string] $EnvironmentUrl,
    [string[]] $TeamId,
    [string[]] $SecurityTeamNames = @('Secure Record Owners', 'Spaarke Restricted Content Owners', 'Spaarke Product Content Owners'),
    [string] $InputJson,
    [string] $SaveObservation,
    [switch] $ShowQueries
)

$ErrorActionPreference = 'Stop'
$AccessTeamType = 1

function Get-TeamVerdict {
    param([string] $Id, $Observation, [string[]] $SecurityNames)
    $problems = New-Object System.Collections.Generic.List[string]
    $unknown = $false
    if ($null -eq $Observation) {
        return [pscustomobject]@{ Team = $Id; Name = ''; Verdict = 'UNKNOWN'; Problems = @('not observed') }
    }
    if ($Observation.exists -eq $false) {
        return [pscustomobject]@{ Team = $Id; Name = ''; Verdict = 'FAIL'; Problems = @('no team has this id (missing): the BFF falls back to Assigned Paralegal 1') }
    }
    if ($null -eq $Observation.exists) { $unknown = $true; $problems.Add('team not read') }

    $name = [string]$Observation.name
    if ($name -and ($SecurityNames | Where-Object { $_ -ieq $name.Trim() })) { $problems.Add("a uac-r2 security team ($name)") }
    if ($null -eq $Observation.isdefault) { $unknown = $true; $problems.Add('isdefault not read') }
    elseif ($Observation.isdefault -ne $false) { $problems.Add("a business unit's default team (a uac-r2 security team)") }
    if ($null -eq $Observation.teamtype) { $unknown = $true; $problems.Add('teamtype not read') }
    elseif ([int]$Observation.teamtype -ne $AccessTeamType) { $problems.Add("not an Access team (teamtype $($Observation.teamtype)): it can hold roles and own rows") }
    if ($null -eq $Observation.systemmanaged) { $unknown = $true; $problems.Add('systemmanaged not read') }
    elseif ($Observation.systemmanaged -ne $false) { $problems.Add('a system-managed (template) access team') }
    if ($null -eq $Observation.roles) { $unknown = $true; $problems.Add('roles not read') }
    elseif ([int]$Observation.roles -ne 0) { $problems.Add("holds $($Observation.roles) security role(s)") }
    if ($null -eq $Observation.ownedRows) { $unknown = $true; $problems.Add('owned rows not read') }
    elseif ([int]$Observation.ownedRows -ne 0) { $problems.Add("owns rows in $($Observation.ownedRows) table(s)") }
    $unread = @($Observation.ownedUnread | Where-Object { $_ })
    if ($unread.Count -gt 0) { $unknown = $true; $problems.Add("owned rows not read in: $($unread -join ', ')") }
    if ($null -eq $Observation.shares) { $unknown = $true; $problems.Add('shares not read') }
    elseif ([int]$Observation.shares -ne 0) { $problems.Add('records are shared with it (its members get access)') }

    $hard = @($problems | Where-Object { $_ -notmatch 'not read|not observed' })
    $verdict = if ($hard.Count -gt 0) { 'FAIL' } elseif ($unknown) { 'UNKNOWN' } else { 'PASS' }
    return [pscustomobject]@{ Team = $Id; Name = $name; Verdict = $verdict; Problems = @($problems) }
}

# The reads -Verify makes (one place, so -ShowQueries prints exactly what runs).
function Get-TeamQuery([string] $Id) { "teams($Id)?`$select=name,teamtype,isdefault,systemmanaged" }
function Get-RolesQuery([string] $Id) { "teams($Id)/teamroles_association?`$select=roleid&`$top=1" }
function Get-OwnedQuery([string] $EntitySet, [string] $PrimaryId, [string] $Id) { "$EntitySet`?`$select=$PrimaryId&`$filter=_owningteam_value eq $Id&`$top=1" }
function Get-SharesQuery([string] $Id) { "principalobjectaccessset?`$select=principalobjectaccessid&`$filter=principalid eq $Id and (accessrightsmask gt 0 or inheritedaccessrightsmask gt 0)&`$top=1" }

if ($ShowQueries) {
    if (-not $TeamId) { [Console]::Error.WriteLine('-ShowQueries needs -TeamId.'); exit 2 }
    foreach ($id in $TeamId) {
        Write-Host "TEAM   $(Get-TeamQuery $id)"
        Write-Host "ROLES  $(Get-RolesQuery $id)"
        Write-Host "OWNED  $(Get-OwnedQuery '<set>' '<pk>' $id)  (every UserOwned table valid for Advanced Find)"
        Write-Host "SHARES $(Get-SharesQuery $id)"
    }
    exit 0
}

if (-not $Verify -and -not $InputJson) {
    [Console]::Error.WriteLine('Pass -Verify -EnvironmentUrl <url> to check an environment, or -InputJson <file> to judge a capture.')
    exit 2
}
if ($Verify -and $InputJson) { [Console]::Error.WriteLine('-Verify and -InputJson are alternatives.'); exit 2 }
if ($Verify -and [string]::IsNullOrWhiteSpace($EnvironmentUrl)) { [Console]::Error.WriteLine('-Verify needs -EnvironmentUrl.'); exit 2 }

$observations = [ordered]@{}
if ($InputJson) {
    $fixture = Get-Content -Raw -LiteralPath $InputJson | ConvertFrom-Json
    foreach ($p in $fixture.teams.PSObject.Properties) { $observations[$p.Name] = $p.Value }
    if ($TeamId) { foreach ($t in $TeamId) { if (-not $observations.Contains($t)) { $observations[$t] = $null } } }
}
else {
    $EnvironmentUrl = $EnvironmentUrl.TrimEnd('/')
    $token = az account get-access-token --resource $EnvironmentUrl --query accessToken -o tsv 2>$null
    if (-not $token) { [Console]::Error.WriteLine("No Dataverse token for $EnvironmentUrl. Run 'az login' and retry."); exit 2 }
    $headers = @{ Authorization = "Bearer $token"; Accept = 'application/json'; 'OData-MaxVersion' = '4.0'; 'OData-Version' = '4.0' }
    $api = "$EnvironmentUrl/api/data/v9.2"
    function Get-Json([string] $path) { Invoke-RestMethod -Headers $headers -Method Get -Uri "$api/$path" }

    if (-not $TeamId) {
        $policy = (Get-Json "sprk_policies?`$select=_sprk_currentversion_value&`$filter=sprk_policycode eq 'DK-SETTINGS'").value
        if (@($policy).Count -ne 1 -or -not $policy[0]._sprk_currentversion_value) {
            Write-Host 'VERIFY notice groups: NOT MET - no single DK-SETTINGS policy with a current version; pass -TeamId.'
            exit 1
        }
        $version = Get-Json "sprk_policyversions($($policy[0]._sprk_currentversion_value))?`$select=sprk_rulebody"
        $body = $version.sprk_rulebody | ConvertFrom-Json
        $TeamId = @($body.noticeGroups.groups | ForEach-Object { $_.teamId } | Where-Object { $_ } | Select-Object -Unique)
    }

    $ownedTables = @((Get-Json "EntityDefinitions?`$select=LogicalName,EntitySetName,PrimaryIdAttribute,OwnershipType,IsValidForAdvancedFind").value |
        Where-Object { $_.OwnershipType -eq 'UserOwned' -and $_.IsValidForAdvancedFind -and $_.EntitySetName })

    foreach ($id in $TeamId) {
        $o = [ordered]@{ exists = $null; name = $null; teamtype = $null; isdefault = $null; systemmanaged = $null; roles = $null; ownedRows = $null; ownedUnread = @(); shares = $null }
        try {
            $team = Get-Json (Get-TeamQuery $id)
            $o.exists = $true; $o.name = $team.name; $o.teamtype = $team.teamtype; $o.isdefault = $team.isdefault; $o.systemmanaged = $team.systemmanaged
        }
        catch {
            if ($_.Exception.Response -and [int]$_.Exception.Response.StatusCode -eq 404) { $o.exists = $false }
            else { Write-Warning "$id : team read failed ($($_.Exception.Message)); reported UNKNOWN." }
        }
        if ($o.exists) {
            try { $o.roles = @((Get-Json (Get-RolesQuery $id)).value).Count }
            catch { Write-Warning "$id : roles read failed ($($_.Exception.Message))." }
            $owned = 0; $unread = New-Object System.Collections.Generic.List[string]
            foreach ($t in $ownedTables) {
                try {
                    if (@((Get-Json (Get-OwnedQuery $t.EntitySetName $t.PrimaryIdAttribute $id)).value).Count -gt 0) { $owned++ }
                }
                catch { $unread.Add($t.LogicalName) }
            }
            $o.ownedRows = $owned; $o.ownedUnread = @($unread)
            try { $o.shares = @((Get-Json (Get-SharesQuery $id)).value).Count }
            catch { Write-Warning "$id : shares read failed ($($_.Exception.Message))." }
        }
        $observations[$id] = [pscustomobject]$o
    }
    if ($SaveObservation) {
        [ordered]@{ environment = $EnvironmentUrl; teams = $observations } | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath $SaveObservation -Encoding utf8
    }
}

if ($observations.Count -eq 0) {
    Write-Host 'VERIFY notice groups: NOT MET - no notice group team to check (none in the settings in force, none passed).'
    exit 1
}

$rows = @($observations.Keys | ForEach-Object { Get-TeamVerdict -Id $_ -Observation $observations[$_] -SecurityNames $SecurityTeamNames })
$rows | ForEach-Object { [pscustomobject]@{ Team = $_.Team; Name = $_.Name; Verdict = $_.Verdict } } | Format-Table -AutoSize | Out-String -Width 220 | Write-Host
$bad = @($rows | Where-Object { $_.Verdict -ne 'PASS' })
foreach ($r in $bad) { Write-Host ("  {0} {1}: {2}" -f $r.Verdict, $r.Team, ($r.Problems -join '; ')) }
if ($bad.Count -eq 0) {
    Write-Host "VERIFY notice groups: PASS ($($rows.Count) team(s))."
    exit 0
}
Write-Host "VERIFY notice groups: NOT MET - $($bad.Count) of $($rows.Count) team(s): $(($bad | ForEach-Object { $_.Team }) -join ', ')"
exit 1
