#!/usr/bin/env pwsh
#Requires -Version 7.0
<#
.SYNOPSIS
    Rights on sprk_systemalert (admin-monitoring-list-r1 task 004): creates the role "Spaarke System Alert Administrator" and adds
    the four rights on the table to the application's own role "Spaarke Ontology Service". DRY RUN by default; -Apply writes;
    -Verify checks (read-only, exit 0 / 1).

.DESCRIPTION
    WHAT IT WRITES. The names, the ids, the rights and the depths come from the two role files in
    src/dataverse/solutions/SpaarkeMaster/Roles, which FeatureRolePrivilegeGuardTests pins:
      1. The new role, with the id of its role file, in the root business unit and in the solution, with exactly its five rights.
      2. On the application's role: the rights on sprk_systemalert that it does not hold yet. Nothing else on that role changes.
    Each step is read back, on the root role and on every business-unit copy, before the next one starts. When a step fails the
    script stops there with exit 1.

    WHAT IT NEVER DOES. It gives no role to anyone, removes no right, imports no role file and creates no table.

    WHAT IT REFUSES (exit 2, nothing written). The table does not exist yet (run Set-SystemAlertSchema.ps1 first); a role with the
    name but another id, or the id but another name; a new role that holds a right outside its five; a right held at another depth;
    no application role in the root business unit; a right that Dataverse spells differently from the role file.

    Dataverse adds a fixed set of platform rights to a role by itself. They are listed, never removed and never a gap.

.PARAMETER EnvironmentUrl
    Dataverse environment URL. Default: $env:DATAVERSE_URL, else the dev environment. -Apply runs on dev only; other environments
    get the roles with the SpaarkeMaster package.

.PARAMETER SolutionUniqueName
    Unmanaged solution the new role is added to. Default SpaarkeMaster.

.PARAMETER Apply
    Write the two steps, each with its read-back.

.PARAMETER Verify
    Read-only: both roles, every business-unit copy and the solution membership. Exit 1 names each gap.

.EXAMPLE
    pwsh scripts/Set-SystemAlertRole.ps1               # dry run
    pwsh scripts/Set-SystemAlertRole.ps1 -Apply
    pwsh scripts/Set-SystemAlertRole.ps1 -Verify

.NOTES
    OPERATOR-RUN. Auth: the operator's own `az login` (System Administrator in the environment). No secrets.
    The live apply waits for the owner's yes for that environment, for one commit; it runs from a clean export of that commit.
    Dataverse caches rights: a check with the application's own identity can lag behind the read-back.
    Exit codes: 0 = done / nothing to do / dry run / VERIFY PASS; 1 = VERIFY FAIL or an error; 2 = refused, nothing written.
#>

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
if ($Apply -and ([uri]$EnvironmentUrl).Host -ne 'spaarkedev1.crm.dynamics.com') {
    throw "Refusing -Apply on $EnvironmentUrl : this script writes to the dev environment only. Other environments get the roles through the SpaarkeMaster package."
}
. (Join-Path $PSScriptRoot 'common/DataverseSolutionMembership.ps1')

$Table = 'sprk_systemalert'
$RoleComponentType = 20
$ReadBackTries = 8
$ReadBackWaitSeconds = 4
# Added to a role by the platform: listed, never removed, never a gap. The same list as in
# scripts/ebilling/Set-BffDecisionRecordReaderRole.ps1 (pinned by tests/scripts/Set-SystemAlertRole.Tests.ps1).
$PlatformAdded = 'prvReadPluginAssembly', 'prvReadPluginType', 'prvReadSdkMessage', 'prvReadSdkMessageProcessingStep',
'prvReadSdkMessageProcessingStepImage', 'prvCreateSharePointData', 'prvReadSharePointData', 'prvWriteSharePointData', 'prvReadSharePointDocument'

# ── The specification: the two role files ───────────────────────────────────────────────────────────────────
function Read-RoleFile([string]$Name) {
    $path = Join-Path $PSScriptRoot '..' 'src' 'dataverse' 'solutions' 'SpaarkeMaster' 'Roles' "$Name.xml"
    $role = ([xml](Get-Content -LiteralPath $path -Raw -Encoding utf8)).Role
    [pscustomobject]@{
        Id = ([guid]$role.id).ToString(); Name = [string]$role.name; Description = [string]$role.Description
        Rights = @($role.RolePrivileges.RolePrivilege | ForEach-Object { [pscustomobject]@{ Name = [string]$_.name; Depth = [string]$_.level } })
    }
}
$NewRole = Read-RoleFile 'Spaarke System Alert Administrator'
$AppRole = Read-RoleFile 'Spaarke Ontology Service'
$AppRights = @($AppRole.Rights | Where-Object { $_.Name -like "prv*$Table" })
if ($NewRole.Rights.Count -ne 5 -or $AppRights.Count -ne 4) {
    throw "The role files hold $($NewRole.Rights.Count) and $($AppRights.Count) rights; reviewed are 5 and 4. Nothing was read or written."
}

# ── Dataverse: the operator's own az CLI identity. No secrets. ──────────────────────────────────────────────
$Api = "$EnvironmentUrl/api/data/v9.2"
$token = az account get-access-token --resource $EnvironmentUrl --query accessToken -o tsv 2>$null
if (-not $token) { throw "No Dataverse token for $EnvironmentUrl. Run 'az login' and retry." }
$headers = @{
    Authorization = "Bearer $token"; Accept = 'application/json'; 'OData-MaxVersion' = '4.0'; 'OData-Version' = '4.0'
    Consistency = 'Strong'; 'Content-Type' = 'application/json; charset=utf-8'
}
function Invoke-DvGet([string]$Path) { Invoke-RestMethod -Uri "$Api/$Path" -Headers $headers -Method Get }
function Invoke-DvPost([string]$Path, [object]$Body, [hashtable]$ExtraHeaders = @{}) {
    Invoke-RestMethod -Uri "$Api/$Path" -Headers ($headers + $ExtraHeaders) -Method Post -Body ([Text.Encoding]::UTF8.GetBytes(($Body | ConvertTo-Json -Depth 6))) | Out-Null
}

function Get-HeldRights([string]$RoleId) {
    @((Invoke-DvGet "RetrieveRolePrivilegesRole(RoleId=@p)?@p=$RoleId").RolePrivileges | ForEach-Object {
            [pscustomobject]@{ Name = [string]$_.PrivilegeName; Depth = [string]$_.Depth } })
}
function Format-Right($Right) { "$($Right.Name) at $($Right.Depth)" }
function Test-Held([object[]]$Held, $Right) { @($Held | Where-Object { $_.Name -eq $Right.Name -and $_.Depth -eq $Right.Depth }).Count -gt 0 }

# What is wrong with a role's rights. $Allowed: the rights it may hold beside the platform's; $null = do not look at other rights.
function Get-RightProblems([object[]]$Held, [object[]]$Wanted, [object[]]$Allowed, [string]$Label) {
    foreach ($right in $Wanted) {
        if (Test-Held $Held $right) { continue }
        $other = $Held | Where-Object Name -EQ $right.Name | Select-Object -First 1
        if ($other) { "$Label holds $(Format-Right $other), not at $($right.Depth)" } else { "$Label does not hold $(Format-Right $right)" }
    }
    if ($null -eq $Allowed) { return }
    foreach ($right in $Held) {
        if ($PlatformAdded -contains $right.Name -or @($Allowed | Where-Object Name -EQ $right.Name).Count -gt 0) { continue }
        "$Label holds $(Format-Right $right), outside its set"
    }
}

# ── The state: every read before any write ──────────────────────────────────────────────────────────────────
function Read-State {
    $state = [pscustomobject]@{
        RootUnit = $null; SolutionId = $null; PrivilegeIds = @{}; MissingPrivileges = @(); Refusals = [System.Collections.Generic.List[string]]::new()
        NewExists = $false; NewHeld = @(); NewInSolution = $false; AppHeld = @()
    }
    $units = @((Invoke-DvGet 'businessunits?$select=businessunitid&$filter=_parentbusinessunitid_value eq null').value)
    if ($units.Count -ne 1) { throw "Expected one root business unit; found $($units.Count)." }
    $state.RootUnit = [string]$units[0].businessunitid

    $solutions = @((Invoke-DvGet "solutions?`$select=solutionid,ismanaged&`$filter=uniquename eq '$SolutionUniqueName'").value)
    if ($solutions.Count -ne 1 -or $solutions[0].ismanaged) { throw "Unmanaged solution '$SolutionUniqueName' was not found." }
    $state.SolutionId = [string]$solutions[0].solutionid

    foreach ($name in @($NewRole.Rights.Name + $AppRights.Name | Sort-Object -Unique)) {
        $found = @((Invoke-DvGet "privileges?`$select=privilegeid,name,canbeglobal&`$filter=name eq '$name'").value)
        if ($found.Count -eq 0) { $state.MissingPrivileges += $name; continue }
        if ($found[0].name -cne $name) { $state.Refusals.Add("Dataverse spells $name as $($found[0].name): correct the role files and the code first") }
        if ($found[0].canbeglobal -ne $true) { $state.Refusals.Add("$name can't be held at Global here") }
        $state.PrivilegeIds[$name] = [string]$found[0].privilegeid
    }
    if ($state.MissingPrivileges.Count -gt 0) {
        $state.Refusals.Add("rights that don't exist yet: $($state.MissingPrivileges -join ', '). Create the table first (scripts/Set-SystemAlertSchema.ps1)")
    }

    # The new role: by name and by id, so that a namesake or a renamed role is seen.
    $matching = @((Invoke-DvGet "roles?`$select=roleid,name&`$filter=(name eq '$($NewRole.Name)' or roleid eq $($NewRole.Id)) and _businessunitid_value eq $($state.RootUnit)").value)
    foreach ($role in $matching) {
        if ([string]$role.roleid -ne $NewRole.Id) { $state.Refusals.Add("a role '$($role.name)' exists with another id ($($role.roleid)); its role file has $($NewRole.Id)") }
        elseif ($role.name -cne $NewRole.Name) { $state.Refusals.Add("the role with id $($NewRole.Id) is named '$($role.name)', not '$($NewRole.Name)'") }
        else { $state.NewExists = $true }
    }
    if ($state.NewExists) {
        $state.NewHeld = Get-HeldRights $NewRole.Id
        Get-RightProblems $state.NewHeld $NewRole.Rights $NewRole.Rights "'$($NewRole.Name)'" | Where-Object { $_ -notmatch 'does not hold' } | ForEach-Object { $state.Refusals.Add($_) }
        $membership = Get-DvSolutionMembership -Api $Api -Headers $headers -SolutionId $state.SolutionId
        $state.NewInSolution = $null -ne (Test-DvInSolution -Membership $membership -ComponentId $NewRole.Id)
    }

    # The application's role by its name in the root business unit: its id can differ from the file's.
    $app = @((Invoke-DvGet "roles?`$select=roleid,name&`$filter=name eq '$($AppRole.Name)' and _businessunitid_value eq $($state.RootUnit)").value)
    if ($app.Count -ne 1) { $state.Refusals.Add("expected one role '$($AppRole.Name)' in the root business unit; found $($app.Count)") }
    else {
        $script:AppRoleId = [string]$app[0].roleid
        $state.AppHeld = Get-HeldRights $script:AppRoleId
        Get-RightProblems $state.AppHeld $AppRights $null "'$($AppRole.Name)'" | Where-Object { $_ -notmatch 'does not hold' } | ForEach-Object { $state.Refusals.Add($_) }
    }
    return $state
}

# The problems of the root role and of every business-unit copy.
$script:CopyCounts = [ordered]@{}
function Write-CopyCounts { foreach ($name in $script:CopyCounts.Keys) { Write-Host "  '$name': $($script:CopyCounts[$name])" -ForegroundColor DarkGray } }
function Get-RoleProblems([string]$RoleId, [string]$Name, [object[]]$Wanted, [object[]]$Allowed) {
    $copies = @((Invoke-DvGet "roles?`$select=roleid&`$filter=_parentrootroleid_value eq $RoleId and roleid ne $RoleId").value)
    # One copy per business unit below the root: a copy that does not exist yet would otherwise pass unseen.
    $units = @((Invoke-DvGet 'businessunits?$select=businessunitid&$filter=_parentbusinessunitid_value ne null').value)
    $script:CopyCounts[$Name] = "$($copies.Count) business-unit copies, $($units.Count) business units below the root"
    if ($copies.Count -ne $units.Count) { "'$Name' has $($script:CopyCounts[$Name])" }
    Get-RightProblems (Get-HeldRights $RoleId) $Wanted $Allowed "'$Name'"
    foreach ($copy in $copies) { Get-RightProblems (Get-HeldRights $copy.roleid) $Wanted $Allowed "'$Name' (business-unit copy $($copy.roleid))" }
}
# Copies follow the root role with a delay, so a read-back is repeated before it counts as a failure.
function Wait-RoleProblems([scriptblock]$Read) {
    for ($try = 1; ; $try++) {
        $problems = @(& $Read)
        if ($problems.Count -eq 0 -or $try -ge $ReadBackTries) { return $problems }
        Start-Sleep -Seconds $ReadBackWaitSeconds
    }
}
function Add-Rights([string]$RoleId, [object[]]$Rights) {
    Invoke-DvPost "roles($RoleId)/Microsoft.Dynamics.CRM.AddPrivilegesRole" @{
        Privileges = @($Rights | ForEach-Object {
                @{ '@odata.type' = 'Microsoft.Dynamics.CRM.RolePrivilege'; Depth = $_.Depth; PrivilegeId = $state.PrivilegeIds[$_.Name]; PrivilegeName = $_.Name; BusinessUnitId = $state.RootUnit }
            })
    }
}
function Stop-Step([string]$Step, [object[]]$Problems) {
    foreach ($p in $Problems) { Write-Host "  GAP  $p" -ForegroundColor Red }
    Write-Host "`nSTOPPED at $Step. Nothing after it was written." -ForegroundColor Red
}

Write-Host "Environment : $EnvironmentUrl"
Write-Host "Mode        : $(if ($Verify) { 'VERIFY (read-only)' } elseif ($Apply) { 'APPLY' } else { 'DRY RUN (no writes)' })"

try {
    $state = Read-State
    $newMissing = @($NewRole.Rights | Where-Object { -not (Test-Held $state.NewHeld $_) })
    $appMissing = @($AppRights | Where-Object { -not (Test-Held $state.AppHeld $_) })
    foreach ($r in @($state.NewHeld | Where-Object { $PlatformAdded -contains $_.Name })) { Write-Host "  '$($NewRole.Name)' holds $(Format-Right $r): added by the platform, accepted" -ForegroundColor DarkGray }

    if ($Verify) {
        $gaps = @($state.Refusals)
        if (-not $state.NewExists) { $gaps += "role '$($NewRole.Name)' does not exist" }
        else {
            $gaps += @(Get-RoleProblems $NewRole.Id $NewRole.Name $NewRole.Rights $NewRole.Rights)
            if (-not $state.NewInSolution) { $gaps += "role '$($NewRole.Name)' is not in $SolutionUniqueName" }
        }
        if ($script:AppRoleId) { $gaps += @(Get-RoleProblems $script:AppRoleId $AppRole.Name $AppRights $null) }
        $gaps = @($gaps | Select-Object -Unique)
        Write-CopyCounts
        foreach ($g in $gaps) { Write-Host "  GAP  $g" -ForegroundColor Red }
        if ($gaps.Count -gt 0) { Write-Host "`nVERIFY FAIL ($($gaps.Count) gap(s))" -ForegroundColor Red; exit 1 }
        Write-Host "`nVERIFY PASS: '$($NewRole.Name)' holds exactly its $($NewRole.Rights.Count) rights, and '$($AppRole.Name)' holds its $($AppRights.Count) rights on $Table." -ForegroundColor Green
        exit 0
    }

    Write-Host "`nPLAN"
    Write-Host "  1. Role '$($NewRole.Name)' ($($NewRole.Id))"
    if (-not $state.NewExists) { Write-Host "     create in the root business unit and in $SolutionUniqueName" -ForegroundColor Cyan }
    elseif (-not $state.NewInSolution) { Write-Host "     add to $SolutionUniqueName" -ForegroundColor Cyan }
    foreach ($r in $newMissing) { Write-Host "     add $(Format-Right $r)" -ForegroundColor Cyan }
    if ($state.NewExists -and $state.NewInSolution -and $newMissing.Count -eq 0) { Write-Host '     nothing to do' }
    Write-Host "  2. Role '$($AppRole.Name)' ($($state.AppHeld.Count) rights held now; they stay as they are)"
    foreach ($r in $appMissing) { Write-Host "     add $(Format-Right $r)" -ForegroundColor Cyan }
    if ($appMissing.Count -eq 0) { Write-Host '     nothing to do' }
    foreach ($r in $state.Refusals) { Write-Host "  BLOCKS -Apply: $r" -ForegroundColor Yellow }

    if (-not $Apply) { Write-Host "`nDRY RUN: nothing was written." -ForegroundColor Cyan; exit 0 }
    if ($state.Refusals.Count -gt 0) { Write-Host "`nREFUSED: nothing was written." -ForegroundColor Red; exit 2 }

    # ── Step 1: the new role ────────────────────────────────────────────────────────────────────────────────
    if (-not $state.NewExists) {
        Invoke-DvPost 'roles' @{
            roleid = $NewRole.Id; name = $NewRole.Name; description = $NewRole.Description; 'businessunitid@odata.bind' = "/businessunits($($state.RootUnit))"
        } @{ 'MSCRM.SolutionUniqueName' = $SolutionUniqueName }
        Write-Host "  created role '$($NewRole.Name)'" -ForegroundColor Green
    }
    elseif (-not $state.NewInSolution) {
        Invoke-DvPost 'AddSolutionComponent' @{ ComponentId = $NewRole.Id; ComponentType = $RoleComponentType; SolutionUniqueName = $SolutionUniqueName; AddRequiredComponents = $false }
        Write-Host "  added role '$($NewRole.Name)' to $SolutionUniqueName" -ForegroundColor Green
    }
    if ($newMissing.Count -gt 0) {
        Add-Rights $NewRole.Id $newMissing
        Write-Host "  added to '$($NewRole.Name)': $(($newMissing | ForEach-Object { Format-Right $_ }) -join ', ')" -ForegroundColor Green
    }
    $problems = Wait-RoleProblems { Get-RoleProblems $NewRole.Id $NewRole.Name $NewRole.Rights $NewRole.Rights }
    if ($problems.Count -gt 0) { Stop-Step 'step 1, the new role' $problems; exit 1 }

    # ── Step 2: the application's role ──────────────────────────────────────────────────────────────────────
    if ($appMissing.Count -gt 0) {
        Add-Rights $script:AppRoleId $appMissing
        Write-Host "  added to '$($AppRole.Name)': $(($appMissing | ForEach-Object { Format-Right $_ }) -join ', ')" -ForegroundColor Green
        # On the root role nothing may be lost and nothing else may appear; every copy holds the four.
        $problems = Wait-RoleProblems {
            Get-RoleProblems $script:AppRoleId $AppRole.Name $AppRights $null
            Get-RightProblems (Get-HeldRights $script:AppRoleId) $state.AppHeld @($state.AppHeld + $AppRights) "'$($AppRole.Name)', compared with before,"
        }
        if ($problems.Count -gt 0) { Stop-Step "step 2, the application's role" $problems; exit 1 }
    }
    Write-CopyCounts
    Write-Host "`nDONE. Both roles were read back; run -Verify to confirm." -ForegroundColor Green
    exit 0
}
catch {
    Write-Host "FAILED: $($_.Exception.Message)" -ForegroundColor Red
    exit 1
}
