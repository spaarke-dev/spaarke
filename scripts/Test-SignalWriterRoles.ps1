#!/usr/bin/env pwsh
#Requires -Version 7.3
<#
.SYNOPSIS
    Read-only live check: only the allow-listed roles can create or write Signals and Decision Records, and the service roles among
    them are held by application users only (field-mapping-server-write-path-r1 #2612; ontology D-204, D-210).

.DESCRIPTION
    The core Signal / Decision Record pair carries no field security, so its integrity rests on roles. The allow-list lives in
    tests/Spaarke.ArchTests/SignalWriterRoleGuardTests.cs, which guards the role definitions in source. This script reads that same
    list (it keeps no copy: that guard also forbids any script to name the privileges) and checks what only the environment knows:

      1. Every security role that holds one of the guarded privileges, at any depth, is on that privilege's allow-list.
      2. Every service role on the list is held only by application users: no person, and no team, whoever its members are.

    The allow-listed platform roles System Administrator and System Customizer are held by people by design: their holders are counted,
    not judged. Every business unit's copy of a role is read. A disabled user who holds a role still counts as a holder.

    It writes nothing to Dataverse. Output names roles and counts only, never a user, a team or an id.
    Run it after every solution import. Auth: the operator's own az CLI identity, which must be a System Administrator, directly or
    through a team: Dataverse leaves out the rows a sign-in may not read without an error, so the script checks this itself and
    stops with exit 2 when it is not so. No secrets.

.PARAMETER EnvironmentUrl
    The Dataverse URL, e.g. https://spaarke-acme.crm.dynamics.com.

.PARAMETER AllowListPath
    The C# file that holds the allow-list. Default: the guard test in this repository.

.EXAMPLE
    pwsh -File scripts/Test-SignalWriterRoles.ps1 -EnvironmentUrl https://spaarke-acme.crm.dynamics.com

.NOTES
    Exit 0 = both rules hold; 1 = a rule is broken (listed); 2 = the check could not run, or could not read everything.
    Pester: Invoke-Pester tests/scripts/Test-SignalWriterRoles.Tests.ps1
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string]$EnvironmentUrl,
    [string]$AllowListPath = (Join-Path $PSScriptRoot '../tests/Spaarke.ArchTests/SignalWriterRoleGuardTests.cs')
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

# Allow-listed roles that people hold by design. Every other allow-listed role is a service role.
$PersonRoles = @('System Administrator', 'System Customizer')

# ============================================================================
# PURE CHECKS (Pester-tested)
# ============================================================================

function Get-SignalWriterAllowList {
    <# privilege name -> allowed role names, read from the guard test's AllowList initializer. Throws when it cannot be read whole. #>
    param([Parameter(Mandatory)] [string]$Source)
    $block = [regex]::Match($Source, '(?s)\bAllowList\s*=\s*new\b[^{]*\{(?<body>.*?)\n\s*\};')
    if (-not $block.Success) { throw 'The AllowList initializer was not found in the guard test.' }
    $list = @{}
    foreach ($m in [regex]::Matches($block.Groups['body'].Value, '\["(?<p>[^"]+)"\]\s*=\s*\[(?<r>[^\]]*)\]')) {
        $roles = @([regex]::Matches($m.Groups['r'].Value, '"([^"]+)"') | ForEach-Object { $_.Groups[1].Value })
        if ($roles.Count -eq 0) { throw 'An AllowList entry names no role.' }
        $list[$m.Groups['p'].Value] = $roles
    }
    $entries = [regex]::Matches($block.Groups['body'].Value, '(?m)^\s*\["').Count
    if ($list.Count -eq 0 -or $list.Count -ne $entries) { throw "Read $($list.Count) of $entries AllowList entries." }
    return $list
}

function Get-UnlistedWriterProblems {
    <# $HoldersByPrivilege: privilege -> role names that hold it. One line per role that is not on that privilege's list. #>
    param([Parameter(Mandatory)] [hashtable]$AllowList, [Parameter(Mandatory)] [hashtable]$HoldersByPrivilege)
    foreach ($privilege in $AllowList.Keys | Sort-Object) {
        foreach ($role in @($HoldersByPrivilege[$privilege]) | Where-Object { $_ } | Sort-Object -Unique) {
            if ($AllowList[$privilege] -notcontains $role) { "role '$role' holds $privilege and is not on its allow-list" }
        }
    }
}

function Get-ServiceRoleHolderProblems {
    <# Problems with who holds one service role. $Users: systemuser rows (applicationid). #>
    param(
        [Parameter(Mandatory)] [string]$Role,
        [Parameter(Mandatory)] [AllowEmptyCollection()] [object[]]$Users,
        [Parameter(Mandatory)] [int]$TeamCount
    )
    $people = @($Users | Where-Object { -not $_.applicationid }).Count
    if ($people -gt 0) { "service role '$Role' is held by $people user(s) who are not application users" }
    if ($TeamCount -gt 0) { "service role '$Role' is held by $TeamCount team(s)" }
}

function Test-SignInIsAdministrator {
    <# Is the signed-in user among the System Administrator holders that were read, directly or as a member of a team that holds it? #>
    param(
        [Parameter(Mandatory)] [guid]$UserId,
        [Parameter(Mandatory)] [AllowEmptyCollection()] [guid[]]$DirectHolderIds,
        [Parameter(Mandatory)] [AllowEmptyCollection()] [guid[]]$TeamMemberIds
    )
    return $UserId -ne [guid]::Empty -and ($DirectHolderIds -contains $UserId -or $TeamMemberIds -contains $UserId)
}

# ============================================================================
# LIVE READS
# ============================================================================

$base = $EnvironmentUrl.TrimEnd('/')

function Invoke-DvGetAll([string]$Path) {
    $next = "$base/api/data/v9.2/$Path"
    while ($next) {
        $page = Invoke-RestMethod -Uri $next -Headers $headers -Method Get
        $page.value
        $next = $page.PSObject.Properties['@odata.nextLink'] ? $page.'@odata.nextLink' : $null
    }
}

try {
    $allowList = Get-SignalWriterAllowList -Source (Get-Content -LiteralPath $AllowListPath -Raw)

    $token = az account get-access-token --resource $base --query accessToken -o tsv 2>$null
    if (-not $token) { throw "No Dataverse token for $base. Run 'az login' and retry." }
    $headers = @{ Authorization = "Bearer $token"; Accept = 'application/json'; 'OData-MaxVersion' = '4.0'; 'OData-Version' = '4.0' }

    Write-Host "Environment: $base"
    $roles = @(Invoke-DvGetAll 'roles?$select=roleid,name')
    $nameById = @{}
    foreach ($r in $roles) { $nameById[$r.roleid] = $r.name }

    Write-Host "`n1. Roles that may create or write Signals and Decision Records"
    $holders = @{}
    foreach ($privilege in $allowList.Keys) {
        $rows = @(Invoke-DvGetAll "privileges?`$select=privilegeid&`$filter=name eq '$privilege'")
        if ($rows.Count -ne 1) { throw "Privilege ${privilege}: expected one, found $($rows.Count). Is SpaarkeMaster installed?" }
        $ids = @(Invoke-DvGetAll "roleprivilegescollection?`$select=roleid&`$filter=privilegeid eq $($rows[0].privilegeid)" | ForEach-Object { $_.roleid })
        if ($ids.Count -eq 0) { throw "No role was read for $privilege, not even System Administrator: this sign-in cannot read role privileges." }
        $unknown = @($ids | Where-Object { -not $nameById.ContainsKey($_) }).Count
        if ($unknown -gt 0) { throw "$unknown role(s) that hold $privilege could not be read." }
        $holders[$privilege] = @($ids | ForEach-Object { $nameById[$_] } | Sort-Object -Unique)
        Write-Host "   ${privilege}: $($holders[$privilege] -join ', ')"
    }
    $problems = @(Get-UnlistedWriterProblems -AllowList $allowList -HoldersByPrivilege $holders)

    Write-Host "`n2. Who holds the allow-listed roles"
    $me = (Invoke-RestMethod -Uri "$base/api/data/v9.2/WhoAmI" -Headers $headers -Method Get).UserId
    $signInIsAdministrator = $false
    foreach ($role in @($allowList.Values | ForEach-Object { $_ }) | Sort-Object -Unique) {
        $copies = @($roles | Where-Object { $_.name -eq $role })
        if ($copies.Count -eq 0) { Write-Host "   ${role}: not in this environment"; continue }
        $users = @{}; $teams = @{}; $members = @{}
        foreach ($copy in $copies) {
            foreach ($u in Invoke-DvGetAll "roles($($copy.roleid))/systemuserroles_association?`$select=systemuserid,applicationid") { $users[$u.systemuserid] = $u }
            foreach ($t in Invoke-DvGetAll "roles($($copy.roleid))/teamroles_association?`$select=teamid") { $teams[$t.teamid] = $t }
        }
        foreach ($id in $teams.Keys) {
            foreach ($u in Invoke-DvGetAll "teams($id)/teammembership_association?`$select=systemuserid") { $members[$u.systemuserid] = $true }
        }
        $apps = @($users.Values | Where-Object { $_.applicationid }).Count
        Write-Host "   ${role}: $apps application user(s), $($users.Count - $apps) other user(s), $($teams.Count) team(s) with $($members.Count) member(s)"
        if ($role -eq 'System Administrator') {
            $signInIsAdministrator = Test-SignInIsAdministrator -UserId $me -DirectHolderIds @($users.Keys) -TeamMemberIds @($members.Keys)
        }
        if ($PersonRoles -notcontains $role) {
            $problems += @(Get-ServiceRoleHolderProblems -Role $role -Users @($users.Values) -TeamCount $teams.Count)
        }
    }
    if (-not $signInIsAdministrator) {
        throw 'This sign-in is not a System Administrator here, so some users or teams may have been left out. Nothing is confirmed; sign in as one and retry.'
    }
}
catch {
    Write-Host "ERROR: $($_.Exception.Message)" -ForegroundColor Red
    exit 2
}

if ($problems.Count -gt 0) {
    Write-Host "`n$($problems.Count) problem(s):" -ForegroundColor Red
    foreach ($p in $problems) { Write-Host "   FAIL $p" -ForegroundColor Red }
    exit 1
}
Write-Host "`nBoth rules hold." -ForegroundColor Green
exit 0
