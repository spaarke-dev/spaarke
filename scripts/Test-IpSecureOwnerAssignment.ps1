<#
.SYNOPSIS
    Proves that Dataverse accepts the 'Secure Record Owners' team as the OWNER of a walled IP family and of a class row and a design
    item under it (spaarke-ip-module-r1 task 051, uac-r2's assignment probe). DRY RUN by default; -Apply writes test rows and deletes them.

.DESCRIPTION
    The BFF write path owns a child of a secure record by the Secure Record Owners team (RecordOwnershipResolver, record-first). Dataverse
    refuses an owner whose roles hold no Read on the row's table ('Read Privilege Check For Owner failed ... is missing prvRead...'). The
    'Secure Record Owner' role was given Read on the IP tables by config/secure-record-owner-role.json (task 050, 48 of 48 verified), but
    no row of the class and design item tables has yet been ASSIGNED to the team. This script does that, as the signed-in caller, who
    creates and so owns the rows:

      1. a trademark family + right + class row, and a design family + right + design item row (test rows, 'IP051 PROBE ...');
      2. the family and the class row (and the design family and item) are assigned to the team with a PATCH of ownerid;
      3. each owner is read back and must be the team;
      4. every test row is deleted, children first (Restrict relationships), and each must read as gone.

    DRY RUN (default) is read-only: it prints the environment, finds the team by name, checks that the team holds a role with Read on the
    four tables, and lists what -Apply would write. No row is created, assigned or deleted.

    This is a LIVE STEP for uac-r2 (it writes test rows to the environment): run -Apply only with the owner's OK, in the environment the
    owner names. The result goes in projects/spaarke-ip-module-r1/notes/task-051-notes.md ("Secure Record Owners assignment probe").

.PARAMETER EnvironmentUrl
    Dataverse environment URL. Default: $env:DATAVERSE_URL, else the dev environment. Another environment needs the owner's OK.

.PARAMETER TeamName
    The named owner team. Default 'Secure Record Owners'.

.PARAMETER Apply
    Run the probe: write the test rows, assign them to the team, read the owners back, delete every test row.

.EXAMPLE
    pwsh scripts/Test-IpSecureOwnerAssignment.ps1            # dry run, no writes
    pwsh scripts/Test-IpSecureOwnerAssignment.ps1 -Apply     # the probe (writes and deletes test rows)
#>

using module .\ebilling\EbillingSchema.psm1

[CmdletBinding()]
param(
    [string]$EnvironmentUrl = $(if ($env:DATAVERSE_URL) { $env:DATAVERSE_URL } else { 'https://spaarkedev1.crm.dynamics.com' }),
    [string]$TeamName = 'Secure Record Owners',
    [switch]$Apply
)

$ErrorActionPreference = 'Stop'
$EnvironmentUrl = $EnvironmentUrl.TrimEnd('/')
$DryRun = -not $Apply
$Tables = @('sprk_ipfamily', 'sprk_ipright', 'sprk_iptrademarkclass', 'sprk_ipdesignitem')

Write-Host ''
Write-Host ("Test-IpSecureOwnerAssignment  -  {0}" -f $(if ($Apply) { 'APPLY (writes and deletes test rows)' } else { 'DRY RUN (read-only; pass -Apply to write)' })) -ForegroundColor White
Write-Host "Environment: $EnvironmentUrl   Team: $TeamName   Tables: $($Tables -join ', ')"

$State = Initialize-EbillingSchema -EnvironmentUrl $EnvironmentUrl -SolutionUniqueName 'SpaarkeMaster' -DryRun:$DryRun -UnqualifiedTallies

$results = [System.Collections.Generic.List[string]]::new()
$failed = $false

# ── Read-only checks (both modes) ────────────────────────────────────────────────────────────────────────────────
$set = @{}
foreach ($t in $Tables) {
    $set[$t] = (Get-DvOrNull "EntityDefinitions(LogicalName='$t')?`$select=EntitySetName" -Retries 2).EntitySetName
    if (-not $set[$t]) { throw "Table $t does not exist in $EnvironmentUrl." }
}
$teams = @((Invoke-Dv "teams?`$select=teamid,name,teamtype&`$filter=name eq '$($TeamName.Replace("'", "''"))'").value)
if ($teams.Count -ne 1) { throw "Expected exactly one team named '$TeamName', found $($teams.Count)." }
$teamId = $teams[0].teamid
Write-Host "  found    team $TeamName ($teamId)" -ForegroundColor Yellow

$roles = @((Invoke-Dv "teams($teamId)/teamroles_association?`$select=roleid,name").value)
Write-Host "  found    $($roles.Count) role(s) on the team: $(($roles | ForEach-Object { $_.name }) -join ', ')" -ForegroundColor Yellow
$held = @{}
foreach ($r in $roles) {
    foreach ($h in @((Invoke-Dv "RetrieveRolePrivilegesRole(RoleId=@p)?@p=$($r.roleid)").RolePrivileges)) { $held[$h.PrivilegeId.ToString().ToLowerInvariant()] = $h }
}
foreach ($t in $Tables) {
    $priv = @((Invoke-Dv "EntityDefinitions(LogicalName='$t')/Privileges").value | Where-Object { $_.PrivilegeType -eq 'Read' }) | Select-Object -First 1
    if (-not $priv) { Write-Host "  MISSING  no Read privilege found in metadata for $t" -ForegroundColor Red; $failed = $true; continue }
    if ($held.ContainsKey($priv.PrivilegeId.ToString().ToLowerInvariant())) { Write-Host "  OK       the team's roles hold $($priv.Name)" -ForegroundColor Green }
    else { Write-Host "  MISSING  the team's roles do not hold $($priv.Name) (Dataverse would refuse the assignment)" -ForegroundColor Red; $failed = $true }
}
if ($DryRun) {
    Write-Host ''
    Write-Host 'WOULD WRITE (with -Apply): 2 families, 2 rights, 1 class row, 1 design item; assign the 2 families and the 2 children to the team; read the owners back; delete all 7 rows.' -ForegroundColor Cyan
    Write-Host $(if ($failed) { 'DRY RUN: a prerequisite above is missing; -Apply would be refused.' } else { 'DRY RUN: prerequisites hold. Nothing was written.' }) -ForegroundColor $(if ($failed) { 'Red' } else { 'Green' })
    if ($failed) { exit 1 }
    exit 0
}
if ($failed) { throw 'A prerequisite is missing; the probe was not run (nothing was written).' }

# ── The probe (-Apply) ───────────────────────────────────────────────────────────────────────────────────────────
$created = [System.Collections.Generic.List[string]]::new()   # "entityset(id)" in creation order
function Add-ProbeRow([string]$Table, $Body) {
    $r = Invoke-Dv -Path $set[$Table] -Method POST -Body $Body -ExtraHeaders @{ Prefer = 'return=representation' } -NoRetry
    $id = $r."${Table}id"
    $created.Add("$($set[$Table])($id)")
    return $id
}
function Assert-OwnedByTeam([string]$Table, [string]$Id, [string]$What) {
    try {
        Invoke-Dv -Path "$($set[$Table])($Id)" -Method PATCH -Body @{ 'ownerid@odata.bind' = "/teams($teamId)" } -NoRetry | Out-Null
        $row = Invoke-Dv "$($set[$Table])($Id)?`$select=_ownerid_value"
        if ($row._ownerid_value -eq $teamId) { $results.Add("PASS  $What was assigned to $TeamName and reads back owned by it") }
        else { $script:failed = $true; $results.Add("FAIL  $What was assigned but its owner reads back as $($row._ownerid_value)") }
    }
    catch { $script:failed = $true; $results.Add("FAIL  $What could not be assigned to ${TeamName}: $($_.Exception.Message)") }
}

try {
    $iptype = (Get-DvOrNull "GlobalOptionSetDefinitions(Name='sprk_iptype')/Microsoft.Dynamics.CRM.OptionSetMetadata?`$select=Options").Options
    $tm = $iptype | Where-Object { $_.Label.UserLocalizedLabel.Label -eq 'Trademark' } | Select-Object -First 1
    $des = $iptype | Where-Object { $_.Label.UserLocalizedLabel.Label -eq 'Design' } | Select-Object -First 1
    $famT = Add-ProbeRow 'sprk_ipfamily' @{ sprk_name = 'IP051 PROBE trademark family'; sprk_iptype = $tm.Value }
    $rT = Add-ProbeRow 'sprk_ipright' @{ sprk_name = 'IP051 PROBE trademark right'; 'sprk_FamilyId@odata.bind' = "/$($set['sprk_ipfamily'])($famT)"; sprk_iptype = $tm.Value }
    $cls = Add-ProbeRow 'sprk_iptrademarkclass' @{ sprk_name = 'IP051 PROBE class 9'; sprk_niceclass = 9; 'sprk_RightId@odata.bind' = "/$($set['sprk_ipright'])($rT)"; 'sprk_RegardingIPFamily@odata.bind' = "/$($set['sprk_ipfamily'])($famT)" }
    $famD = Add-ProbeRow 'sprk_ipfamily' @{ sprk_name = 'IP051 PROBE design family'; sprk_iptype = $des.Value }
    $rD = Add-ProbeRow 'sprk_ipright' @{ sprk_name = 'IP051 PROBE design right'; 'sprk_FamilyId@odata.bind' = "/$($set['sprk_ipfamily'])($famD)"; sprk_iptype = $des.Value }
    $itm = Add-ProbeRow 'sprk_ipdesignitem' @{ sprk_name = 'IP051 PROBE design 1'; sprk_itemnumber = 1; 'sprk_RightId@odata.bind' = "/$($set['sprk_ipright'])($rD)"; 'sprk_RegardingIPFamily@odata.bind' = "/$($set['sprk_ipfamily'])($famD)" }

    Assert-OwnedByTeam 'sprk_ipfamily' $famT 'the trademark family'
    Assert-OwnedByTeam 'sprk_iptrademarkclass' $cls 'the class row'
    Assert-OwnedByTeam 'sprk_ipfamily' $famD 'the design family'
    Assert-OwnedByTeam 'sprk_ipdesignitem' $itm 'the design item'
}
catch { $failed = $true; $results.Add("FAIL  probe stopped: $($_.Exception.Message)") }
finally {
    $order = @($created); [array]::Reverse($order)
    foreach ($ref in $order) {
        try { Invoke-Dv -Path $ref -Method DELETE -NoRetry | Out-Null } catch { $failed = $true; $results.Add("FAIL  could not delete test row $ref : $($_.Exception.Message)") }
    }
    $left = 0
    foreach ($ref in $created) {
        $gone = $false
        try { Invoke-Dv -Path "$ref`?`$select=createdon" -NoRetry | Out-Null } catch { $gone = $true }
        if (-not $gone) { $left++ }
    }
    if ($left -eq 0) { $results.Add("PASS  every test row this probe wrote ($($created.Count)) was deleted and reads as gone") }
    else { $failed = $true; $results.Add("FAIL  $left test row(s) still exist after cleanup") }
}

Write-Host ''
Write-Host 'Probe results' -ForegroundColor Cyan
$results | ForEach-Object { Write-Host "  $_" -ForegroundColor $(if ($_ -like 'FAIL*') { 'Red' } else { 'Green' }) }
if ($failed) { Write-Host 'PROBE FAIL' -ForegroundColor Red; exit 1 }
Write-Host 'PROBE PASS: a walled IP family, a class row and a design item accept the Secure Record Owners team as owner.' -ForegroundColor Green
