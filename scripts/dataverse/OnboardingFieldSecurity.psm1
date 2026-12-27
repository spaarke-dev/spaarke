<#
.SYNOPSIS
    spaarke-data-onboarding-r1 - which field security profiles the migration identity may hold, decided in ONE place for
    Setup-OnboardingBatchSecurity.ps1 (task 049) and Setup-OnboardingBatchSchema.ps1 (task 011).

.DESCRIPTION
    The rule (uac-r2, 2026-12-25):
      - The BFF writer profile ("Spaarke BFF-Managed Field Writers") is refused on every path.
      - The reader profile ("Spaarke BFF-Managed Field Readers") is refused, with one exception: the identity holds it through one team only,
        that team is the default (Owner) team of the business unit the identity is in now, and the profile, read live at that moment, gives
        no create and no update on any column.
      - Whatever cannot be read is refused. A profile without one permission counts as not read: it always holds some.

    Read calls only. Uses the Web API plumbing of scripts/ebilling/EbillingSchema.psm1, so the script calls Initialize-EbillingSchema first.
#>

using module ../ebilling/EbillingSchema.psm1

$ErrorActionPreference = 'Stop'

# Every page of a collection: a truncated member list would hide an extra member. A page that holds no list is an incomplete answer, never
# an empty one.
function Get-DvAll([string]$Path) {
    $rows = [System.Collections.Generic.List[object]]::new()
    $next = $Path
    while ($next) {
        $page = Invoke-Dv -Path $next
        if ($null -eq $page -or -not $page.PSObject.Properties['value']) { throw "the answer to '$next' is incomplete: it holds no list" }
        foreach ($v in @($page.value)) { if ($null -ne $v) { $rows.Add($v) } }
        $next = $page.'@odata.nextLink'
    }
    return , $rows.ToArray()
}

function Format-Id($Value) { return "$Value".Trim('{', '}').ToLowerInvariant() }

function Get-ApplicationUser([string]$ClientId) {
    $rows = Get-DvAll "systemusers?`$select=systemuserid,fullname,applicationid,_businessunitid_value&`$filter=applicationid eq $ClientId"
    if ($rows.Count -gt 1) { throw [EscalationException]::new("$($rows.Count) users carry applicationid $ClientId; exactly one is expected. Nothing was changed.") }
    return $rows | Select-Object -First 1
}

function Get-UserTeams([string]$UserId) { return Get-DvAll "systemusers($UserId)/teammembership_association?`$select=teamid,name,isdefault,teamtype,_businessunitid_value" }

function Get-ProfileMembers([string]$ProfileId) {
    return [pscustomobject]@{
        Users = Get-DvAll "fieldsecurityprofiles($ProfileId)/systemuserprofiles_association?`$select=systemuserid,fullname,applicationid"
        Teams = Get-DvAll "fieldsecurityprofiles($ProfileId)/teamprofiles_association?`$select=teamid,name"
    }
}

# How the migration identity comes to be in a profile: itself (Direct) and through which of its teams (Teams).
function Get-MigrationRoutes($Members, $User, $UserTeams) {
    $profileTeamIds = @($Members.Teams | ForEach-Object { Format-Id $_.teamid })
    return [pscustomobject]@{
        Direct = @($Members.Users | Where-Object { (Format-Id $_.systemuserid) -eq (Format-Id $User.systemuserid) }).Count -gt 0
        Teams  = @($UserTeams | Where-Object { (Format-Id $_.teamid) -in $profileTeamIds })
    }
}

# THE ONE EXCEPTION, decided here and nowhere else (uac-r2, 2026-12-25): why the migration identity may not hold the READER profile by these
# routes, or $null when it may. Every condition must be proven; whatever cannot be read is refused.
function Get-ReaderRouteProblem($Routes, $User, [string]$ProfileId) {
    if ($Routes.Direct) { return 'as a direct member' }
    if (@($Routes.Teams).Count -ne 1) { return "through $(@($Routes.Teams).Count) teams ($(@($Routes.Teams | ForEach-Object { "'$($_.name)'" }) -join ', ')); only its own business unit's default team is accepted" }
    $team = @($Routes.Teams)[0]
    if ($team.isdefault -ne $true -or $null -eq $team.teamtype -or [int]$team.teamtype -ne 0) { return "through the team '$($team.name)', which is no default Owner team" }
    if (-not $User._businessunitid_value -or (Format-Id $team._businessunitid_value) -ne (Format-Id $User._businessunitid_value)) { return "through '$($team.name)', the default team of another business unit than its own" }
    try { $held = Get-DvAll "fieldpermissions?`$select=entityname,attributelogicalname,cancreate,canupdate&`$filter=_fieldsecurityprofileid_value eq $ProfileId" }
    catch { return "through '$($team.name)', and the profile's permissions could not be read ($($_.Exception.Message))" }
    if ($held.Count -eq 0) { return "through '$($team.name)', and the profile's permissions were not read: the answer holds none, which proves nothing about its writes" }
    $writes = @($held | Where-Object { $_.cancreate -ne 0 -or $_.canupdate -ne 0 }) | Select-Object -First 1   # a right that reads empty is "not 0" too
    if ($writes) { return "through '$($team.name)', and the profile gives more than read on $($writes.entityname).$($writes.attributelogicalname) (create=$($writes.cancreate) update=$($writes.canupdate))" }
    return $null
}

# The refusal text for the migration identity in one profile, or $null. -IsReader: the reader profile, the only one with an exception.
function Get-MigrationProblem([string]$ProfileName, [string]$ProfileId, $Members, $User, $UserTeams, [switch]$IsReader) {
    $routes = Get-MigrationRoutes $Members $User $UserTeams
    if (-not $routes.Direct -and $routes.Teams.Count -eq 0) { return $null }
    $why = if ($IsReader) { Get-ReaderRouteProblem $routes $User $ProfileId }
    elseif ($routes.Direct) { 'as a direct member' }
    else { "through the team $(@($routes.Teams | ForEach-Object { "'$($_.name)'" }) -join ', ')" }
    if ($why) { return "the migration identity holds '$ProfileName' $why" }
    Write-Host "  OK       the migration identity reads through '$ProfileName' only as a member of its own business unit's default team" -ForegroundColor Green
    return $null
}

Export-ModuleMember -Function 'Get-DvAll', 'Format-Id', 'Get-ApplicationUser', 'Get-UserTeams', 'Get-ProfileMembers', 'Get-MigrationRoutes', 'Get-MigrationProblem'
